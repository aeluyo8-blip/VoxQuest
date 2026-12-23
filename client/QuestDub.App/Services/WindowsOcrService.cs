using System.Buffers;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.RegularExpressions;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace QuestDub.App.Services;

/// <summary>
/// 纯内存、零落盘、零显存占用的 Windows 11 原生离线中文 OCR 服务（zh-Hans-CN）。
/// 采用「描边邻域约束（Stroke-Halo）」提取白字/金字：要求亮色字芯 4px 邻域内必须存在暗色描边/阴影，
/// 从而在雪原强反光、技能爆炸、高频砖墙等复杂背景下彻底剥离伪白噪点。
/// </summary>
public sealed partial class WindowsOcrService : IOcrEngine
{
    private readonly OcrEngine? _engine;
    // WinRT Windows.Media.Ocr.OcrEngine 非重入：同一实例并发 RecognizeAsync 会抛 E_ABORT
    // ("Another RecognizeAsync operation is already running!")，必须串行化保护。
    private readonly SemaphoreSlim _ocrGate = new(1, 1);
    public bool IsAvailable => _engine is not null;
    public string EngineName { get; }

    public WindowsOcrService()
    {
        var zh = new Language("zh-Hans-CN");
        if (OcrEngine.IsLanguageSupported(zh))
        {
            _engine = OcrEngine.TryCreateFromLanguage(zh);
            EngineName = "Windows Offline OCR (zh-Hans-CN · StrokeHalo)";
        }
        else
        {
            _engine = OcrEngine.TryCreateFromUserProfileLanguages();
            EngineName = _engine is not null
                ? $"Windows Offline OCR ({_engine.RecognizerLanguage.LanguageTag})"
                : "Windows OCR 不可用（缺少语言包）";
        }
    }

    public async Task<string> RecognizeRoiAsync(
        CapturedFrame frame,
        double[] normRect,
        OcrPreprocessMode mode,
        CancellationToken ct = default)
    {
        if (_engine is null || normRect.Length < 4 || normRect[2] <= 0 || normRect[3] <= 0)
            return "";
        if (frame.BgraPixels.Length < frame.Width * frame.Height * 4)
            return "";

        int x0 = Math.Clamp((int)(normRect[0] * frame.Width), 0, frame.Width - 1);
        int y0 = Math.Clamp((int)(normRect[1] * frame.Height), 0, frame.Height - 1);
        int x1 = Math.Clamp((int)((normRect[0] + normRect[2]) * frame.Width), x0 + 1, frame.Width);
        int y1 = Math.Clamp((int)((normRect[1] + normRect[3]) * frame.Height), y0 + 1, frame.Height);

        int cropW = x1 - x0;
        int cropH = y1 - y0;
        if (cropW < 8 || cropH < 8) return "";

        int srcStride = frame.Width * 4;
        byte[]? isDark = null;
        byte[]? horiz = null;
        byte[]? nearDark = null;
        byte[]? bgra = null;
        SoftwareBitmap? bitmap = null;

        try
        {
            bool needsHalo = mode is OcrPreprocessMode.WhiteSubtitle or OcrPreprocessMode.GoldSpeaker;
            if (needsHalo)
            {
                // O(W*H) 分离滑窗计算：每个像素 2px 紧邻域内是否存在暗色描边/阴影（lum <= 85）
                const int radius = 2;
                int total = cropW * cropH;
                isDark = ArrayPool<byte>.Shared.Rent(total);
                horiz = ArrayPool<byte>.Shared.Rent(total);
                nearDark = ArrayPool<byte>.Shared.Rent(total);
                Array.Clear(isDark, 0, total);
                Array.Clear(horiz, 0, total);
                Array.Clear(nearDark, 0, total);

                for (int y = 0; y < cropH; y++)
                {
                    int srcRow = (y0 + y) * srcStride;
                    int rowOff = y * cropW;
                    for (int x = 0; x < cropW; x++)
                    {
                        int sIdx = srcRow + (x0 + x) * 4;
                        int lum = (frame.BgraPixels[sIdx] + frame.BgraPixels[sIdx + 1] * 2 + frame.BgraPixels[sIdx + 2]) >> 2;
                        if (lum <= 85) isDark[rowOff + x] = 1;
                    }

                    // 水平滑窗
                    int count = 0;
                    for (int x = 0; x <= Math.Min(radius, cropW - 1); x++) count += isDark[rowOff + x];
                    for (int x = 0; x < cropW; x++)
                    {
                        if (count > 0) horiz[rowOff + x] = 1;
                        int add = x + radius + 1;
                        int rem = x - radius;
                        if (add < cropW) count += isDark[rowOff + add];
                        if (rem >= 0) count -= isDark[rowOff + rem];
                    }
                }

                // 垂直滑窗
                for (int x = 0; x < cropW; x++)
                {
                    int count = 0;
                    for (int y = 0; y <= Math.Min(radius, cropH - 1); y++) count += horiz[y * cropW + x];
                    for (int y = 0; y < cropH; y++)
                    {
                        if (count > 0) nearDark[y * cropW + x] = 1;
                        int add = y + radius + 1;
                        int rem = y - radius;
                        if (add < cropH) count += horiz[add * cropW + x];
                        if (rem >= 0) count -= horiz[rem * cropW + x];
                    }
                }
            }

            // 720p/1080p 字幕区放大 2 倍，显著提升小字识别率
            int scale = cropH < 160 ? 2 : 1;
            int outW = cropW * scale;
            int outH = cropH * scale;
            int bgraLen = outW * outH * 4;
            bgra = ArrayPool<byte>.Shared.Rent(bgraLen);
            int dstStride = outW * 4;

            for (int y = 0; y < cropH; y++)
            {
                int srcRow = (y0 + y) * srcStride;
                int rowOff = y * cropW;
                for (int x = 0; x < cropW; x++)
                {
                    int sIdx = srcRow + (x0 + x) * 4;
                    byte b = frame.BgraPixels[sIdx];
                    byte g = frame.BgraPixels[sIdx + 1];
                    byte r = frame.BgraPixels[sIdx + 2];

                    byte ob, og, orr;
                    if (mode == OcrPreprocessMode.WhiteSubtitle)
                    {
                        int max = Math.Max(r, Math.Max(g, b));
                        int min = Math.Min(r, Math.Min(g, b));
                        bool hasHalo = nearDark![rowOff + x] != 0;
                        // 游戏 UI 纯白字幕核心（>=225, 低饱和）且紧贴黑描边，彻底过滤亮雪背景（170~205）
                        bool isText = hasHalo && max >= 225 && (max - min) <= 45;
                        byte v = isText ? (byte)0 : (byte)255;
                        ob = og = orr = v;
                    }
                    else if (mode == OcrPreprocessMode.GoldSpeaker)
                    {
                        int max = Math.Max(r, Math.Max(g, b));
                        bool hasHalo = nearDark![rowOff + x] != 0;
                        bool isGold = r >= 180 && g >= 140 && b <= 155;
                        bool isWhite = max >= 205 && (max - Math.Min(r, Math.Min(g, b))) <= 50;
                        byte v = (hasHalo && (isGold || isWhite)) ? (byte)0 : (byte)255;
                        ob = og = orr = v;
                    }
                    else if (mode is OcrPreprocessMode.WhiteOnDark or OcrPreprocessMode.DarkOnLight)
                    {
                        byte v = BinarizePixelSimple(r, g, b, mode);
                        ob = og = orr = v;
                    }
                    else
                    {
                        ob = b; og = g; orr = r;
                    }

                    for (int sy = 0; sy < scale; sy++)
                    {
                        int dstRow = (y * scale + sy) * dstStride;
                        for (int sx = 0; sx < scale; sx++)
                        {
                            int dIdx = dstRow + (x * scale + sx) * 4;
                            bgra[dIdx] = ob;
                            bgra[dIdx + 1] = og;
                            bgra[dIdx + 2] = orr;
                            bgra[dIdx + 3] = 255;
                        }
                    }
                }
            }

            ct.ThrowIfCancellationRequested();

            bitmap = SoftwareBitmap.CreateCopyFromBuffer(
                bgra.AsBuffer(0, bgraLen),
                BitmapPixelFormat.Bgra8,
                outW,
                outH,
                BitmapAlphaMode.Premultiplied);
        }
        finally
        {
            if (isDark is not null) ArrayPool<byte>.Shared.Return(isDark);
            if (horiz is not null) ArrayPool<byte>.Shared.Return(horiz);
            if (nearDark is not null) ArrayPool<byte>.Shared.Return(nearDark);
            if (bgra is not null) ArrayPool<byte>.Shared.Return(bgra);
        }

        using (bitmap)
        {
            await _ocrGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var result = await _engine.RecognizeAsync(bitmap).AsTask(ct).ConfigureAwait(false);
                if (result is null || string.IsNullOrWhiteSpace(result.Text)) return "";
                return CleanCjkSpaces(result.Text);
            }
            finally
            {
                _ocrGate.Release();
            }
        }
    }

    internal static byte BinarizePixelSimple(byte r, byte g, byte b, OcrPreprocessMode mode)
    {
        int lum = (b + (g << 1) + r) >> 2;
        int max = Math.Max(r, Math.Max(g, b));
        int min = Math.Min(r, Math.Min(g, b));
        return mode switch
        {
            OcrPreprocessMode.WhiteOnDark => (lum >= 175 && (max - min) <= 60) ? (byte)0 : (byte)255,
            OcrPreprocessMode.DarkOnLight => (lum <= 110 && (max - min) <= 65) ? (byte)0 : (byte)255,
            _ => (byte)255
        };
    }

    private static string CleanCjkSpaces(string raw)
    {
        var collapsed = MultiSpaceRegex().Replace(raw.Trim(), " ");
        return CjkSpaceRegex().Replace(collapsed, "");
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiSpaceRegex();

    [GeneratedRegex(@"(?<=[\u4E00-\u9FFF\u3000-\u303F\uFF00-\uFFEF])\s+(?=[\u4E00-\u9FFF\u3000-\u303F\uFF00-\uFFEF])")]
    private static partial Regex CjkSpaceRegex();
}
