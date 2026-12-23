using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using QuestDub.Core.Capture;

namespace QuestDub.App.Services;

public sealed record WindowTarget(
    nint Hwnd,
    string Title,
    string ProcessName,
    int ProcessId,
    int ClientWidth = 0,
    int ClientHeight = 0,
    bool IsIconic = false)
{
    public long ClientArea => (long)ClientWidth * ClientHeight;

    public override string ToString() => IsIconic
        ? $"[{ProcessName}] {Title} (最小化)"
        : ClientWidth > 0 && ClientHeight > 0
            ? $"[{ProcessName}] {Title} ({ClientWidth}×{ClientHeight})"
            : $"[{ProcessName}] {Title}";
}

public sealed record CapturedFrame(int Width, int Height, byte[] BgraPixels);

/// <summary>
/// 100% 只读、零落盘、零游戏进程注入的外部窗口截屏与 ROI 门控检测服务。
/// 使用双缓冲复用字节数组，消除 10Hz 捕获下的 LOH 分配抖动。
/// </summary>
public sealed class WindowCaptureService : IDisposable
{
    private const uint PW_CLIENTONLY = 0x00000001;
    private const uint PW_RENDERFULLCONTENT = 0x00000002;
    private const uint DIB_RGB_COLORS = 0;
    private const int BI_RGB = 0;
    private const int GWL_EXSTYLE = -20;
    private const int DWMWA_CLOAKED = 14;
    private static readonly nint HGDI_ERROR = new(-1);

    private readonly object _captureGate = new();
    private readonly object _wgcGate = new();
    private WgcCaptureSession? _wgc;
    private nint _wgcFailedHwnd;
    private byte[]? _bufA;
    private byte[]? _bufB;
    private byte[]? _rawPrintBuf;
    private bool _useA = true;

    // 复用的 DWM PrintWindow DIBSection 缓存（尺寸不变时零 GDI 句柄重建开销）
    private nint _pwHdcMem;
    private nint _pwBitmap;
    private nint _pwOldObj;
    private nint _pwBitsPtr;
    private int _pwW;
    private int _pwH;

    /// <summary>
    /// 抓屏后端偏好："dwm"（默认，纯 DWM 离屏，彻底避免 Win11 WGC/MPO 鼠标拖影，黑屏转场绝不切 WGC）、
    /// "wgc"（WGC GPU 优先，仅独占全屏黑屏时手动选用）。
    /// </summary>
    public string PreferredBackend { get; set; } = "dwm";

    public string ActiveBackend { get; private set; } = "DWM (离屏)";

    public void StopSession()
    {
        lock (_captureGate)
        {
            lock (_wgcGate)
            {
                _wgc?.Dispose();
                _wgc = null;
                _wgcFailedHwnd = nint.Zero;
            }
            DisposePrintWindowCache();
        }
    }

    private void DisposePrintWindowCache()
    {
        if (_pwOldObj != nint.Zero && _pwOldObj != HGDI_ERROR && _pwHdcMem != nint.Zero)
            SelectObject(_pwHdcMem, _pwOldObj);
        if (_pwBitmap != nint.Zero) DeleteObject(_pwBitmap);
        if (_pwHdcMem != nint.Zero) DeleteDC(_pwHdcMem);
        _pwOldObj = nint.Zero;
        _pwBitmap = nint.Zero;
        _pwHdcMem = nint.Zero;
        _pwBitsPtr = nint.Zero;
        _pwW = 0;
        _pwH = 0;
    }

    public void Dispose() => StopSession();

    public List<WindowTarget> EnumerateVisibleWindows(
        IReadOnlySet<string>? activeProcessNames = null,
        IReadOnlySet<string>? allProfileProcessNames = null)
    {
        var activeSet = WindowFiltering.BuildNormalizedProcessSet(activeProcessNames);
        var allSet = WindowFiltering.BuildNormalizedProcessSet(allProfileProcessNames ?? activeProcessNames);
        int currentPid = Environment.ProcessId;

        var list = new List<WindowTarget>();
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            int len = GetWindowTextLength(hwnd);
            if (len <= 0) return true;
            var sb = new StringBuilder(len + 1);
            GetWindowText(hwnd, sb, sb.Capacity);
            var title = sb.ToString().Trim();
            if (string.IsNullOrEmpty(title)) return true;

            GetWindowThreadProcessId(hwnd, out uint pid);
            bool iconic = IsIconic(hwnd);
            long exStyle = GetWindowLongPtrCompat(hwnd, GWL_EXSTYLE).ToInt64();
            int cloaked = 0;
            try
            {
                if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cVal, sizeof(int)) == 0)
                    cloaked = cVal;
            }
            catch { }

            int clientW = 0, clientH = 0;
            if (!iconic && GetClientRect(hwnd, out RECT clientRect))
            {
                clientW = clientRect.Right - clientRect.Left;
                clientH = clientRect.Bottom - clientRect.Top;
            }

            int normalW = clientW, normalH = clientH;
            if (iconic)
            {
                var wp = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
                if (GetWindowPlacement(hwnd, ref wp))
                {
                    normalW = wp.rcNormalPosition.Right - wp.rcNormalPosition.Left;
                    normalH = wp.rcNormalPosition.Bottom - wp.rcNormalPosition.Top;
                }
            }

            var candidate = new RawWindowCandidate(
                hwnd, (int)pid, "", title, true, iconic, exStyle, cloaked,
                clientW, clientH, normalW, normalH);

            if (!WindowFiltering.ShouldIncludeWindow(candidate, currentPid))
                return true;

            string procName = "unknown";
            try
            {
                using var proc = Process.GetProcessById((int)pid);
                procName = proc.ProcessName;
            }
            catch { }

            list.Add(new WindowTarget(hwnd, title, procName, (int)pid, clientW, clientH, iconic));
            return true;
        }, nint.Zero);

        return list
            .OrderByDescending(w => WindowFiltering.ComputeRankTier(w.ProcessName, w.Title, activeSet, allSet))
            .ThenByDescending(w => !w.IsIconic)
            .ThenByDescending(w => w.ClientArea)
            .ThenBy(w => w.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static bool IsWindowAlive(nint hwnd) => hwnd != nint.Zero && IsWindow(hwnd);
    public static bool IsWindowMinimized(nint hwnd) => hwnd != nint.Zero && IsIconic(hwnd);

    public CapturedFrame? CaptureClientArea(nint hwnd)
    {
        if (hwnd == nint.Zero || !IsWindow(hwnd) || IsIconic(hwnd)) return null;

        lock (_captureGate)
        {
            string pref = (PreferredBackend ?? "dwm").Trim().ToLowerInvariant();
            if (pref == "wgc")
            {
                var wgcFrame = TryCaptureWithWgc(hwnd);
                if (wgcFrame is not null)
                {
                    ActiveBackend = "WGC (GPU)";
                    return wgcFrame;
                }
                return CaptureLegacyGdi(hwnd);
            }

            // 默认 ("auto") 与 "dwm"：优先使用 DWM 离屏 PrintWindow(PW_RENDERFULLCONTENT)
            // 零 WGC 会话、零 Win11/NVIDIA MPO 鼠标拖影、零黄框、零显存占用，且窗口被遮挡仍可完整抓帧
            if (GetClientRect(hwnd, out RECT cr))
            {
                int cw = cr.Right - cr.Left;
                int ch = cr.Bottom - cr.Top;
                if (cw >= 64 && ch >= 64 && cw <= 7680 && ch <= 4320)
                {
                    var dwmFrame = TryCapturePrintWindowFull(hwnd, cw, ch);
                    if (dwmFrame is not null)
                    {
                        ActiveBackend = "DWM (离屏)";
                        return dwmFrame;
                    }
                }
            }

            // 仅当 "auto" 且 DWM 离屏返回黑屏（如独占全屏 DX12）时，自动回退 WGC
            if (pref == "auto")
            {
                var wgcFallback = TryCaptureWithWgc(hwnd);
                if (wgcFallback is not null)
                {
                    ActiveBackend = "WGC (GPU)";
                    return wgcFallback;
                }
            }

            return CaptureBitBltFallback(hwnd);
        }
    }

    /// <summary>
    /// 截取一帧并返回独立拷贝的 BGRA 缓冲区，供「画面检验」预览与离线 OCR 使用。
    /// 优先使用一次性 DWM PrintWindow 离屏抓帧，避免仅做预览时常驻后台 WGC 会话。
    /// </summary>
    public CapturedFrame? CaptureSnapshotClone(nint hwnd)
    {
        if (hwnd == nint.Zero || !IsWindow(hwnd) || IsIconic(hwnd)) return null;
        lock (_captureGate)
        {
            string pref = (PreferredBackend ?? "dwm").Trim().ToLowerInvariant();
            var frame = CaptureLegacyGdi(hwnd);
            if (frame is null && pref != "dwm")
            {
                frame = TryCaptureWithWgc(hwnd);
                if (frame is not null) ActiveBackend = "WGC (GPU)";
            }
            if (frame is null) return null;
            int bytes = frame.Width * frame.Height * 4;
            if (frame.BgraPixels.Length < bytes) return null;
            var copy = new byte[bytes];
            Buffer.BlockCopy(frame.BgraPixels, 0, copy, 0, bytes);
            return new CapturedFrame(frame.Width, frame.Height, copy);
        }
    }

    private CapturedFrame? TryCaptureWithWgc(nint hwnd)
    {
        WgcCaptureSession? session;
        bool newlyCreated = false;
        lock (_wgcGate)
        {
            if (_wgcFailedHwnd == hwnd) return null;
            if (_wgc is null || _wgc.TargetHwnd != hwnd || !_wgc.IsHealthy)
            {
                _wgc?.Dispose();
                _wgc = WgcCaptureSession.TryCreate(hwnd);
                if (_wgc is null)
                {
                    _wgcFailedHwnd = hwnd;
                    return null;
                }
                newlyCreated = true;
            }
            session = _wgc;
        }

        var frame = session.GetLatestFrame(newlyCreated ? 350 : 0);
        if (frame is not null && !IsNearBlackFrame(frame.BgraPixels, frame.Width, frame.Height))
            return frame;

        return null;
    }

    private CapturedFrame? CaptureLegacyGdi(nint hwnd)
    {
        if (!GetClientRect(hwnd, out RECT clientRect)) return null;

        int width = clientRect.Right - clientRect.Left;
        int height = clientRect.Bottom - clientRect.Top;
        if (width < 64 || height < 64 || width > 7680 || height > 4320) return null;

        // Tier 2: PrintWindow(PW_RENDERFULLCONTENT) 整窗 DWM 离屏合成抓帧 + 客户端精确裁剪
        // 关键：不能叠加 PW_CLIENTONLY，否则 Chromium / 云·原神 / Electron 会返回全黑帧！
        // 该方式支持窗口被遮挡或拖出屏幕边缘后仍获取完整 100% 画面，且无任何黄色边框。
        var dwmFrame = TryCapturePrintWindowFull(hwnd, width, height);
        if (dwmFrame is not null)
        {
            ActiveBackend = "DWM (离屏)";
            return dwmFrame;
        }

        return CaptureBitBltFallback(hwnd);
    }

    private CapturedFrame? CaptureBitBltFallback(nint hwnd)
    {
        if (!GetClientRect(hwnd, out RECT clientRect)) return null;
        int width = clientRect.Right - clientRect.Left;
        int height = clientRect.Bottom - clientRect.Top;
        if (width < 64 || height < 64 || width > 7680 || height > 4320) return null;

        // Tier 3: 极端老旧独占渲染回退桌面 BitBlt（纯 SRCCOPY，不带 CAPTUREBLT 避免光标闪烁）
        int required = width * height * 4;
        byte[] pixels = RentDoubleBuffer(required);

        nint hdcWindow = nint.Zero;
        nint hdcMem = nint.Zero;
        nint hBitmap = nint.Zero;
        nint hOld = nint.Zero;

        try
        {
            hdcWindow = GetDC(hwnd);
            if (hdcWindow == nint.Zero) return null;

            hdcMem = CreateCompatibleDC(hdcWindow);
            if (hdcMem == nint.Zero) return null;

            hBitmap = CreateCompatibleBitmap(hdcWindow, width, height);
            if (hBitmap == nint.Zero) return null;

            hOld = SelectObject(hdcMem, hBitmap);
            if (hOld == nint.Zero || hOld == HGDI_ERROR) return null;

            var bmi = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = width,
                    biHeight = -height,
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = BI_RGB
                }
            };

            int scanLines = 0;
            var pt = new POINT { X = 0, Y = 0 };
            if (ClientToScreen(hwnd, ref pt))
            {
                nint hdcScreen = GetDC(nint.Zero);
                if (hdcScreen != nint.Zero)
                {
                    try
                    {
                        if (BitBlt(hdcMem, 0, 0, width, height, hdcScreen, pt.X, pt.Y, SRCCOPY))
                        {
                            scanLines = GetDIBits(hdcMem, hBitmap, 0, (uint)height, pixels, ref bmi, DIB_RGB_COLORS);
                            ActiveBackend = "BitBlt";
                        }
                    }
                    finally { ReleaseDC(nint.Zero, hdcScreen); }
                }
            }

            return scanLines > 0 ? new CapturedFrame(width, height, pixels) : null;
        }
        finally
        {
            if (hOld != nint.Zero && hOld != HGDI_ERROR && hdcMem != nint.Zero) SelectObject(hdcMem, hOld);
            if (hBitmap != nint.Zero) DeleteObject(hBitmap);
            if (hdcMem != nint.Zero) DeleteDC(hdcMem);
            if (hdcWindow != nint.Zero) ReleaseDC(hwnd, hdcWindow);
        }
    }

    private CapturedFrame? TryCapturePrintWindowFull(nint hwnd, int clientW, int clientH)
    {
        if (!GetWindowRect(hwnd, out RECT winRect)) return null;
        int winW = winRect.Right - winRect.Left;
        int winH = winRect.Bottom - winRect.Top;
        if (winW < 64 || winH < 64 || winW > 7680 || winH > 4320) return null;

        if (_pwHdcMem == nint.Zero || _pwBitmap == nint.Zero || _pwBitsPtr == nint.Zero || _pwW != winW || _pwH != winH)
        {
            DisposePrintWindowCache();
            nint hdcScreen = GetDC(nint.Zero);
            if (hdcScreen == nint.Zero) return null;
            try
            {
                _pwHdcMem = CreateCompatibleDC(hdcScreen);
                if (_pwHdcMem == nint.Zero) return null;

                var bmi = new BITMAPINFO
                {
                    bmiHeader = new BITMAPINFOHEADER
                    {
                        biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                        biWidth = winW,
                        biHeight = -winH,
                        biPlanes = 1,
                        biBitCount = 32,
                        biCompression = BI_RGB
                    }
                };

                _pwBitmap = CreateDIBSection(hdcScreen, ref bmi, DIB_RGB_COLORS, out _pwBitsPtr, nint.Zero, 0);
                if (_pwBitmap == nint.Zero || _pwBitsPtr == nint.Zero)
                {
                    DisposePrintWindowCache();
                    return null;
                }

                _pwOldObj = SelectObject(_pwHdcMem, _pwBitmap);
                if (_pwOldObj == nint.Zero || _pwOldObj == HGDI_ERROR)
                {
                    DisposePrintWindowCache();
                    return null;
                }
                _pwW = winW;
                _pwH = winH;
            }
            finally
            {
                ReleaseDC(nint.Zero, hdcScreen);
            }
        }

        if (!PrintWindow(hwnd, _pwHdcMem, PW_RENDERFULLCONTENT))
            return null;
        GdiFlush();

        int rawReq = winW * winH * 4;
        if (_rawPrintBuf is null || _rawPrintBuf.Length != rawReq)
            _rawPrintBuf = new byte[rawReq];
        var rawBuf = _rawPrintBuf;
        Marshal.Copy(_pwBitsPtr, rawBuf, 0, rawReq);

        var pt = new POINT { X = 0, Y = 0 };
        int offX = 0, offY = 0;
        if (ClientToScreen(hwnd, ref pt))
        {
            offX = Math.Clamp(pt.X - winRect.Left, 0, Math.Max(0, winW - 1));
            offY = Math.Clamp(pt.Y - winRect.Top, 0, Math.Max(0, winH - 1));
        }
        int outW = Math.Min(clientW, winW - offX);
        int outH = Math.Min(clientH, winH - offY);
        if (outW < 64 || outH < 64) return null;

        byte[] dst = RentDoubleBuffer(outW * outH * 4);
        int srcStride = winW * 4;
        int dstStride = outW * 4;
        for (int y = 0; y < outH; y++)
        {
            Buffer.BlockCopy(rawBuf, (offY + y) * srcStride + offX * 4, dst, y * dstStride, dstStride);
        }

        if (IsNearBlackFrame(dst, outW, outH))
            return null;

        return new CapturedFrame(outW, outH, dst);
    }

    private byte[] RentDoubleBuffer(int required)
    {
        if (_useA)
        {
            _useA = false;
            if (_bufA is null || _bufA.Length != required) _bufA = new byte[required];
            return _bufA;
        }
        _useA = true;
        if (_bufB is null || _bufB.Length != required) _bufB = new byte[required];
        return _bufB;
    }

    public static double ComputeRoiMad(CapturedFrame? prev, CapturedFrame curr, double[] normRect)
    {
        if (prev is null || prev.Width != curr.Width || prev.Height != curr.Height || normRect.Length < 4)
            return 255.0;
        if (normRect[2] <= 0 || normRect[3] <= 0) return 0.0;
        int minLen = curr.Width * curr.Height * 4;
        if (prev.BgraPixels.Length < minLen || curr.BgraPixels.Length < minLen) return 0.0;

        int x0 = Math.Clamp((int)(normRect[0] * curr.Width), 0, curr.Width - 1);
        int y0 = Math.Clamp((int)(normRect[1] * curr.Height), 0, curr.Height - 1);
        int x1 = Math.Clamp((int)((normRect[0] + normRect[2]) * curr.Width), x0 + 1, curr.Width);
        int y1 = Math.Clamp((int)((normRect[1] + normRect[3]) * curr.Height), y0 + 1, curr.Height);

        long sumDiff = 0;
        long count = 0;
        int stride = curr.Width * 4;
        for (int y = y0; y < y1; y += 2)
        {
            int row = y * stride;
            for (int x = x0; x < x1; x += 2)
            {
                int idx = row + x * 4;
                int gPrev = (prev.BgraPixels[idx] + prev.BgraPixels[idx + 1] * 2 + prev.BgraPixels[idx + 2]) >> 2;
                int gCurr = (curr.BgraPixels[idx] + curr.BgraPixels[idx + 1] * 2 + curr.BgraPixels[idx + 2]) >> 2;
                sumDiff += Math.Abs(gCurr - gPrev);
                count++;
            }
        }
        return count == 0 ? 0.0 : (double)sumDiff / count;
    }

    public static double ComputeHsvMatchRatio(CapturedFrame frame, double[] normRect, int[] hsvLower, int[] hsvUpper)
    {
        if (normRect.Length < 4 || normRect[2] <= 0 || normRect[3] <= 0 || hsvLower.Length < 3 || hsvUpper.Length < 3)
            return 0.0;
        if (frame.BgraPixels.Length < frame.Width * frame.Height * 4) return 0.0;

        int x0 = Math.Clamp((int)(normRect[0] * frame.Width), 0, frame.Width - 1);
        int y0 = Math.Clamp((int)(normRect[1] * frame.Height), 0, frame.Height - 1);
        int x1 = Math.Clamp((int)((normRect[0] + normRect[2]) * frame.Width), x0 + 1, frame.Width);
        int y1 = Math.Clamp((int)((normRect[1] + normRect[3]) * frame.Height), y0 + 1, frame.Height);

        bool wrapHue = hsvLower[0] > hsvUpper[0];
        int hits = 0;
        int total = 0;
        int stride = frame.Width * 4;
        for (int y = y0; y < y1; y++)
        {
            int row = y * stride;
            for (int x = x0; x < x1; x++)
            {
                int idx = row + x * 4;
                byte b = frame.BgraPixels[idx];
                byte g = frame.BgraPixels[idx + 1];
                byte r = frame.BgraPixels[idx + 2];
                RgbToOpenCvHsv(r, g, b, out int h, out int s, out int v);
                bool hueOk = wrapHue ? (h >= hsvLower[0] || h <= hsvUpper[0]) : (h >= hsvLower[0] && h <= hsvUpper[0]);
                if (hueOk && s >= hsvLower[1] && s <= hsvUpper[1] && v >= hsvLower[2] && v <= hsvUpper[2])
                    hits++;
                total++;
            }
        }
        return total == 0 ? 0.0 : (double)hits / total;
    }

    private static void RgbToOpenCvHsv(byte r, byte g, byte b, out int h, out int s, out int v)
    {
        int max = Math.Max(r, Math.Max(g, b));
        int min = Math.Min(r, Math.Min(g, b));
        int delta = max - min;
        v = max;
        s = max == 0 ? 0 : (delta * 255) / max;
        if (delta == 0)
        {
            h = 0;
            return;
        }

        double hueDeg;
        if (max == r) hueDeg = 60.0 * (((g - b) / (double)delta) % 6.0);
        else if (max == g) hueDeg = 60.0 * (((b - r) / (double)delta) + 2.0);
        else hueDeg = 60.0 * (((r - g) / (double)delta) + 4.0);

        if (hueDeg < 0) hueDeg += 360.0;
        h = (int)Math.Round(hueDeg / 2.0) % 180;
    }

    private delegate bool EnumWindowsProc(nint hwnd, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public int biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
    }

    public static nint GetCurrentForegroundWindow() => GetForegroundWindow();

    /// <summary>
    /// 判断当前前台窗口是否仍属于目标游戏/应用（兼容云原神、Chromium/Electron 多子窗口与同进程浮层）。
    /// </summary>
    public static bool IsSameAppForeground(WindowTarget target)
    {
        nint fg = GetForegroundWindow();
        if (fg == nint.Zero) return false;
        if (fg == target.Hwnd) return true;
        if (GetAncestor(fg, GA_ROOTOWNER) == target.Hwnd) return true;

        GetWindowThreadProcessId(fg, out uint fgPid);
        if ((int)fgPid == target.ProcessId) return true;

        if (!string.IsNullOrWhiteSpace(target.ProcessName) && target.ProcessName != "unknown")
        {
            try
            {
                using var p = Process.GetProcessById((int)fgPid);
                if (string.Equals(p.ProcessName, target.ProcessName, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            catch { }
        }
        return false;
    }

    private static bool IsNearBlackFrame(byte[] pixels, int width, int height)
    {
        if (pixels.Length < width * height * 4) return true;
        int stride = width * 4;
        long sum = 0;
        int samples = 0;
        int stepX = Math.Max(1, width / 12);
        int stepY = Math.Max(1, height / 8);
        for (int y = stepY / 2; y < height; y += stepY)
        {
            int row = y * stride;
            for (int x = stepX / 2; x < width; x += stepX)
            {
                int idx = row + x * 4;
                sum += pixels[idx] + pixels[idx + 1] + pixels[idx + 2];
                samples += 3;
            }
        }
        return samples == 0 || ((double)sum / samples) < 2.0;
    }

    private const uint SRCCOPY = 0x00CC0020;
    private const uint CAPTUREBLT = 0x40000000;
    private const uint GA_ROOTOWNER = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPLACEMENT
    {
        public int length;
        public int flags;
        public int showCmd;
        public POINT ptMinPosition;
        public POINT ptMaxPosition;
        public RECT rcNormalPosition;
    }

    private static nint GetWindowLongPtrCompat(nint hWnd, int nIndex) =>
        IntPtr.Size == 8 ? GetWindowLongPtrW(hWnd, nIndex) : new nint(GetWindowLongW(hWnd, nIndex));

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtrW(nint hWnd, int nIndex);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLongW(nint hWnd, int nIndex);
    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(nint hWnd, ref WINDOWPLACEMENT lpwndpl);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd, uint gaFlags);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint hWnd, ref POINT lpPoint);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(nint hdcDest, int xDest, int yDest, int width, int height, nint hdcSrc, int xSrc, int ySrc, uint rop);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, nint lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hWnd);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint hWnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLength(nint hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint hWnd, StringBuilder lpString, int nMaxCount);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint hWnd, out RECT lpRect);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hWnd, out RECT lpRect);
    [DllImport("user32.dll")] private static extern nint GetDC(nint hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint hWnd, nint hDC);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool PrintWindow(nint hwnd, nint hdcBlt, uint nFlags);
    [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint hdc, ref BITMAPINFO pbmi, uint iUsage, out nint ppvBits, nint hSection, uint dwOffset);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint hdc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint hdc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleBitmap(nint hdc, int cx, int cy);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint hdc, nint h);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint ho);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(nint hdc, nint hbm, uint start, uint cLines, [Out] byte[] lpvBits, ref BITMAPINFO lpbmi, uint usage);
}
