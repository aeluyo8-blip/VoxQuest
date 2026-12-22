using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using QuestDub.App.Services;
using QuestDub.Core.Engine;
using QuestDub.Core.Matching;
using QuestDub.Core.Models;
using QuestDub.Core.Profiles;

namespace QuestDub.App;

/// <summary>
/// 无人值守端到端回归测试器（Headless Chromium 实渲染 + 真实 WinRT OCR + 真实状态机 + 真实 .vpack 音频流校验）：
/// 对 tools/genshin_simulator/live_test.html 的 S1–S10 十大场景逐一实渲 1280×720 画面，
/// 走完整生产识别管线，输出量化延迟、OCR 耗时、0 误触率与 PASS/FAIL 报告。
/// 用法：VoxQuest.exe --regression [vpackPath] [baseUrl]
/// </summary>
internal static class RegressionRunner
{
    private sealed record FrameStep(string Query, int VirtualTimeMs, long SimTimeMs, bool ExpectQuiet, bool RequireArrowGate);

    private sealed record ScenarioOutcome(
        string Code,
        string Name,
        bool Passed,
        int FalsePositives,
        int ValidHits,
        long TriggerConfirmMs,
        long AvgOcrMs,
        string Detail);

    public static async Task<int> RunAsync(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        string root = FindRepoRoot();
        string vpackPath = args.Length >= 2 && File.Exists(args[1])
            ? args[1]
            : Path.Combine(root, "workspace", "releases", "genshin_chapter_10283_v1.vpack");
        string baseUrl = args.Length >= 3 && args[2].StartsWith("http", StringComparison.OrdinalIgnoreCase)
            ? args[2]
            : "http://127.0.0.1:18765/tools/genshin_simulator/live_test.html";

        if (!File.Exists(vpackPath))
        {
            Console.WriteLine($"[ERR] 找不到语音包：{vpackPath}");
            return 2;
        }

        string? edgeExe = FindBrowserExe();
        if (edgeExe is null)
        {
            Console.WriteLine("[ERR] 找不到 Edge/Chrome");
            return 3;
        }

        using var loader = new VPackLoader();
        loader.LoadFromVPack(vpackPath);
        var script = loader.Script!;

        var ocr = new WindowsOcrService();
        if (!ocr.IsAvailable)
        {
            Console.WriteLine("[ERR] Windows.Media.Ocr 不可用");
            return 4;
        }

        string shotDir = Path.Combine(root, "workspace", "logs", "reg_shots");
        Directory.CreateDirectory(shotDir);

        var outcomes = new List<ScenarioOutcome>();

        // 依次执行 S1–S10 十大回归场景
        outcomes.Add(await EvalScenarioAsync("S1", "冷启动开篇", script, loader, ocr, edgeExe, baseUrl, shotDir,
            [
                new("chapter=10283&scenario=S1&phase=0", 0, 1200, ExpectQuiet: true,  RequireArrowGate: true),
                new("chapter=10283&scenario=S1&phase=1", 0, 3000, ExpectQuiet: true,  RequireArrowGate: true),
                new("chapter=10283&scenario=S1&phase=2", 0, 4600, ExpectQuiet: false, RequireArrowGate: true),
            ], minHits: 1, maxHits: 1));

        outcomes.Add(await EvalScenarioAsync("S2", "大世界噪音免疫", script, loader, ocr, edgeExe, baseUrl, shotDir,
            [
                new("chapter=10283&scenario=S2", 0, 1500, ExpectQuiet: true,  RequireArrowGate: true),
            ], minHits: 0, maxHits: 0));

        outcomes.Add(await EvalScenarioAsync("S3", "中途热接盘(#112→#260)", script, loader, ocr, edgeExe, baseUrl, shotDir,
            [
                new("chapter=10283&idx=111",     0, 800,  ExpectQuiet: false, RequireArrowGate: true),
                new("chapter=10283&idx=259",     0, 3500, ExpectQuiet: false, RequireArrowGate: true),
            ], minHits: 2, maxHits: 2));

        outcomes.Add(await EvalScenarioAsync("S4", "短句防抖", script, loader, ocr, edgeExe, baseUrl, shotDir,
            [
                new("chapter=10283&scenario=S4", 0, 1200, ExpectQuiet: false, RequireArrowGate: true),
            ], minHits: 1, maxHits: 1));

        outcomes.Add(await EvalScenarioAsync("S5", "打字机渐显不重播", script, loader, ocr, edgeExe, baseUrl, shotDir,
            [
                new("chapter=10283&scenario=S5&phase=0", 0, 500,  ExpectQuiet: false, RequireArrowGate: true),
                new("chapter=10283&scenario=S5&phase=1", 0, 2600, ExpectQuiet: false, RequireArrowGate: true),
            ], minHits: 1, maxHits: 1, expectNoReplay: true));

        outcomes.Add(await EvalScenarioAsync("S6", "狂点快进切句", script, loader, ocr, edgeExe, baseUrl, shotDir,
            [
                new("chapter=10283&scenario=S6&phase=3", 0, 1800, ExpectQuiet: false, RequireArrowGate: true),
            ], minHits: 1, maxHits: 1));

        outcomes.Add(await EvalScenarioAsync("S7", "分支选项遮罩", script, loader, ocr, edgeExe, baseUrl, shotDir,
            [
                new("chapter=10283&scenario=S7&phase=0", 0, 1000, ExpectQuiet: true,  RequireArrowGate: true),
                new("chapter=10283&scenario=S7&phase=1", 0, 3200, ExpectQuiet: false, RequireArrowGate: true),
            ], minHits: 1, maxHits: 1));

        outcomes.Add(await EvalScenarioAsync("S8", "黑白屏过场免疫", script, loader, ocr, edgeExe, baseUrl, shotDir,
            [
                new("chapter=10283&scenario=S8&phase=0", 0, 800,  ExpectQuiet: true,  RequireArrowGate: true),
                new("chapter=10283&scenario=S8&phase=1", 0, 2200, ExpectQuiet: true,  RequireArrowGate: true),
                new("chapter=10283&scenario=S8&phase=2", 0, 3600, ExpectQuiet: false, RequireArrowGate: true),
            ], minHits: 1, maxHits: 1));

        outcomes.Add(await EvalScenarioAsync("S9", "至冬亮雪地", script, loader, ocr, edgeExe, baseUrl, shotDir,
            [
                new("chapter=10283&scenario=S9", 0, 1200, ExpectQuiet: false, RequireArrowGate: true),
            ], minHits: 1, maxHits: 1));

        outcomes.Add(await EvalScenarioAsync("S10", "云原神极限画质", script, loader, ocr, edgeExe, baseUrl, shotDir,
            [
                new("chapter=10283&scenario=S10", 0, 1200, ExpectQuiet: false, RequireArrowGate: false),
            ], minHits: 1, maxHits: 1));

        outcomes.Add(EvalPlaybackSpeedScenario(script, loader));
        outcomes.Add(EvalSingleCharInterjectionScenario(script, loader));
        outcomes.Add(await EvalLookaheadPrefetchScenarioAsync(script, loader));
        outcomes.Add(EvalCrossGameEngineScenario(root));

        try { Directory.Delete(shotDir, recursive: true); } catch { }

        string reportPath = Path.Combine(root, "workspace", "logs", "regression_report.md");
        WriteMarkdownReport(reportPath, vpackPath, outcomes);
        int passCount = outcomes.Count(o => o.Passed);
        Console.WriteLine($"[Summary] {passCount}/{outcomes.Count} PASS | Report: {reportPath}");
        return passCount == outcomes.Count ? 0 : 1;
    }

    private static async Task<ScenarioOutcome> EvalScenarioAsync(
        string code,
        string name,
        QuestScript script,
        VPackLoader loader,
        WindowsOcrService ocr,
        string edgeExe,
        string baseUrl,
        string shotDir,
        FrameStep[] steps,
        int minHits,
        int maxHits,
        bool expectNoReplay = false)
    {
        var matcher = new DialogueMatcher(script);
        var sm = new DialogueStateMachine(matcher, new MatchingConfig { SkipDebounceMs = 150, FadeOutMs = 20 }, pureNpcMode: true, uiHideDebounceMs: 150);

        double[] dlgRect = [0.16, 0.82, 0.68, 0.13];
        double[] spkRect = [0.35, 0.77, 0.30, 0.045];
        double[] arrowRect = [0.492, 0.962, 0.016, 0.019];
        int[] hsvLow = [0, 222, 173];
        int[] hsvHigh = [33, 255, 255];

        int falsePositives = 0;
        int audioErrors = 0;
        var hitIds = new List<string>();
        var details = new List<string>();
        var ocrCosts = new List<long>();
        long triggerConfirmMs = 0;
        string lastDiagDlg = "";

        for (int i = 0; i < steps.Length; i++)
        {
            var st = steps[i];
            string pngPath = Path.Combine(shotDir, $"{code}_{i}.png");
            if (!CaptureHeadlessPng(edgeExe, $"{baseUrl}?{st.Query}", st.VirtualTimeMs, pngPath))
                return new ScenarioOutcome(code, name, false, falsePositives, hitIds.Count, 0, 0, $"渲染帧 {i} 失败");

            var frame = LoadPngAsCapturedFrame(pngPath);
            double arrowRatio = WindowCaptureService.ComputeHsvMatchRatio(frame, arrowRect, hsvLow, hsvHigh);
            bool arrowHit = arrowRatio >= 0.008;
            bool uiVisible = !st.RequireArrowGate || arrowHit;

            if (!uiVisible)
            {
                sm.OnFrame(false, null, null, st.SimTimeMs);
                sm.OnFrame(false, null, null, st.SimTimeMs + 160);
                continue;
            }

            var sw = Stopwatch.StartNew();
            string dlgText = await ocr.RecognizeRoiAsync(frame, dlgRect, OcrPreprocessMode.WhiteSubtitle, CancellationToken.None);
            string spkText = string.IsNullOrWhiteSpace(dlgText)
                ? ""
                : await ocr.RecognizeRoiAsync(frame, spkRect, OcrPreprocessMode.GoldSpeaker, CancellationToken.None);

            if (string.IsNullOrWhiteSpace(dlgText) || matcher.Match(dlgText, spkText) is null)
            {
                var rawDlg = await ocr.RecognizeRoiAsync(frame, dlgRect, OcrPreprocessMode.Raw, CancellationToken.None);
                if (!string.IsNullOrWhiteSpace(rawDlg))
                {
                    var rawSpk = await ocr.RecognizeRoiAsync(frame, spkRect, OcrPreprocessMode.Raw, CancellationToken.None);
                    if (matcher.Match(rawDlg, rawSpk) is not null)
                    {
                        dlgText = rawDlg;
                        spkText = rawSpk;
                    }
                }
            }
            sw.Stop();
            ocrCosts.Add(sw.ElapsedMilliseconds);
            lastDiagDlg = $"{dlgText}|arr={arrowRatio:F3}";

            if (string.IsNullOrWhiteSpace(dlgText)) continue;

            // 模拟 50ms 自适应轮询：t+0ms 首帧 -> t+55ms（测快速通道）-> t+160ms（测常规防抖）
            long[] offsets = [0, 55, 160];
            foreach (long off in offsets)
            {
                var cmd = sm.OnFrame(true, dlgText, spkText, st.SimTimeMs + off);
                if (cmd.Kind == PlaybackCommandKind.PlayLine && cmd.Line is not null)
                {
                    bool audioOk = false;
                    if (!string.IsNullOrWhiteSpace(cmd.Line.Audio))
                    {
                        using var s = loader.OpenAudioStream(cmd.Line.Audio);
                        audioOk = s is not null && s.Length > 512;
                    }
                    if (!audioOk) audioErrors++;

                    if (st.ExpectQuiet)
                    {
                        falsePositives++;
                        details.Add($"[FP]{cmd.Line.Speaker}({cmd.Line.Id})");
                    }
                    else
                    {
                        hitIds.Add(cmd.Line.Id);
                        if (triggerConfirmMs == 0) triggerConfirmMs = off;
                        string mode = off <= 55 ? "50ms快通" : "150ms防抖";
                        details.Add($"{cmd.Line.Speaker}({cmd.Line.Id}, {mode}, 音频{(audioOk ? "OK" : "缺失")})");
                    }
                }
            }
        }

        bool noDup = !expectNoReplay || hitIds.Count == hitIds.Distinct().Count();
        bool passed = falsePositives == 0
                      && audioErrors == 0
                      && hitIds.Count >= minHits
                      && hitIds.Count <= maxHits
                      && noDup;

        long avgOcr = ocrCosts.Count > 0 ? (long)ocrCosts.Average() : 0;
        string summary = details.Count > 0
            ? string.Join(" → ", details)
            : (maxHits == 0 ? "全程静默 0 误触" : $"未命中目标台词(lastDlg='{lastDiagDlg}')");

        return new ScenarioOutcome(code, name, passed, falsePositives, hitIds.Count, triggerConfirmMs, avgOcr, summary);
    }

    private static bool CaptureHeadlessPng(string edgeExe, string url, int virtualTimeMs, string outPng)
    {
        if (File.Exists(outPng) && new FileInfo(outPng).Length > 1024)
            return true;
        using var proc = Process.Start(new ProcessStartInfo
        {
            FileName = edgeExe,
            Arguments = $"--headless --disable-gpu --window-size=1280,720 --screenshot={outPng} \"{url}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
        });
        proc?.WaitForExit(15000);
        return File.Exists(outPng) && new FileInfo(outPng).Length > 1024;
    }

    private static CapturedFrame LoadPngAsCapturedFrame(string pngPath)
    {
        using var bmp = new Bitmap(pngPath);
        int w = bmp.Width, h = bmp.Height;
        var rect = new Rectangle(0, 0, w, h);
        var data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            byte[] pixels = new byte[w * h * 4];
            if (data.Stride == w * 4)
            {
                Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
            }
            else
            {
                for (int y = 0; y < h; y++)
                    Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * w * 4, w * 4);
            }
            return new CapturedFrame(w, h, pixels);
        }
        finally
        {
            bmp.UnlockBits(data);
        }
    }

    private static ScenarioOutcome EvalPlaybackSpeedScenario(QuestScript script, VPackLoader loader)
    {
        // 选取一条长度 >= 20 字的真实 Opus 台词，校验 9 档倍速（0.5x~3.0x）的时长比、能量、无 NaN、不变调与配置持久化
        var line = script.Lines.FirstOrDefault(l => !l.Skip && !string.IsNullOrWhiteSpace(l.Audio) && l.Text.Length >= 20)
                   ?? script.Lines.FirstOrDefault(l => !l.Skip && !string.IsNullOrWhiteSpace(l.Audio));
        if (line is null)
            return new ScenarioOutcome("S11", "倍速播放(0.5x~3.0x)", false, 0, 0, 0, 0, "找不到可用音频台词");

        using var ms = new MemoryStream();
        using (var s = loader.OpenAudioStream(line.Audio!))
        {
            if (s is null)
                return new ScenarioOutcome("S11", "倍速播放(0.5x~3.0x)", false, 0, 0, 0, 0, $"音频流打开失败: {line.Id}");
            s.CopyTo(ms);
        }

        float[] baseStereo = AudioPlayerService.DecodeOpusToStereo48k(ms.ToArray());
        if (baseStereo.Length < 48000)
            return new ScenarioOutcome("S11", "倍速播放(0.5x~3.0x)", false, 0, 0, 0, 0, $"解码长度过短: {baseStereo.Length}");

        double baseSec = baseStereo.Length / 2.0 / 48000.0;
        double baseZcr = ComputeZeroCrossingRate(baseStereo);
        double baseRms = ComputeRms(baseStereo);

        float[] presets = [0.50f, 0.75f, 1.00f, 1.15f, 1.25f, 1.50f, 2.00f, 2.50f, 3.00f];
        var failures = new List<string>();
        var samples = new List<string>();
        long totalMs = 0;

        using var player = new AudioPlayerService();
        foreach (float spd in presets)
        {
            player.PlaybackSpeed = spd;
            if (Math.Abs(player.PlaybackSpeed - spd) > 0.001f)
                failures.Add($"属性未生效({spd}x)");

            var sw = Stopwatch.StartNew();
            float[] stretched = AudioTimeStretcher.StretchStereo(baseStereo, spd);
            sw.Stop();
            totalMs += sw.ElapsedMilliseconds;

            double outSec = stretched.Length / 2.0 / 48000.0;
            double expectedSec = baseSec / spd;
            double durErr = Math.Abs(outSec - expectedSec) / Math.Max(0.1, expectedSec);
            double outRms = ComputeRms(stretched);
            double outZcr = ComputeZeroCrossingRate(stretched);
            double zcrRatio = baseZcr > 1e-6 ? outZcr / baseZcr : 1.0;

            bool hasBad = false;
            for (int i = 0; i < stretched.Length; i++)
            {
                if (float.IsNaN(stretched[i]) || float.IsInfinity(stretched[i]) || Math.Abs(stretched[i]) > 1.001f)
                {
                    hasBad = true;
                    break;
                }
            }

            if (hasBad) failures.Add($"{spd:0.##}x含异常采样");
            if (durErr > 0.08) failures.Add($"{spd:0.##}x时长偏差{durErr:P1}({outSec:F2}s vs {expectedSec:F2}s)");
            if (outRms < baseRms * 0.45) failures.Add($"{spd:0.##}x音量异常衰减");
            // 变速不变调校验：若朴素重采样，2x/3x 的过零率会暴涨 200%/300%；WSOLA 应保持在 0.75~1.30 附近
            if (zcrRatio < 0.70 || zcrRatio > 1.35) failures.Add($"{spd:0.##}x音调偏移(ZCR比={zcrRatio:F2})");

            // 同时校验生产单声道路径 StretchMono 与立体声路径长度一致
            float[] baseMono = new float[baseStereo.Length / 2];
            for (int i = 0; i < baseMono.Length; i++) baseMono[i] = baseStereo[i * 2];
            float[] stretchedMono = AudioTimeStretcher.StretchMono(baseMono, spd);
            if (stretchedMono.Length * 2 != stretched.Length)
                failures.Add($"{spd:0.##}x单声道生产路径长度不一致");

            if (spd is 0.50f or 1.00f or 1.15f or 2.00f or 3.00f)
                samples.Add($"{spd:0.##}x→{outSec:F2}s({sw.ElapsedMilliseconds}ms)");
        }

        // 校验 AppConfig 持久化 round-trip
        var cfg = new AppConfig { PlaybackSpeed = 1.25 };
        string cfgJson = System.Text.Json.JsonSerializer.Serialize(cfg);
        var restored = System.Text.Json.JsonSerializer.Deserialize<AppConfig>(cfgJson);
        if (restored is null || Math.Abs(restored.PlaybackSpeed - 1.25) > 0.001)
            failures.Add("AppConfig倍速序列化失败");

        bool passed = failures.Count == 0;
        long avgMs = totalMs / presets.Length;
        string detail = passed
            ? $"原长{baseSec:F2}s | 9档全过 | {string.Join(" / ", samples)} | 音调稳(WSOLA) | 配置持久化OK"
            : string.Join("; ", failures);
        return new ScenarioOutcome("S11", "倍速播放(0.5x~3.0x)", passed, 0, passed ? presets.Length : 0, avgMs, 0, detail);
    }

    private static double ComputeRms(float[] stereo)
    {
        double sum = 0;
        int n = stereo.Length / 2;
        for (int i = 0; i < stereo.Length; i += 2)
            sum += (double)stereo[i] * stereo[i];
        return Math.Sqrt(sum / Math.Max(1, n));
    }

    private static double ComputeZeroCrossingRate(float[] stereo)
    {
        int crossings = 0;
        int n = stereo.Length / 2;
        for (int i = 2; i < stereo.Length; i += 2)
        {
            if ((stereo[i - 2] >= 0 && stereo[i] < 0) || (stereo[i - 2] < 0 && stereo[i] >= 0))
                crossings++;
        }
        return (double)crossings / Math.Max(1, n);
    }

    private static ScenarioOutcome EvalSingleCharInterjectionScenario(QuestScript script, VPackLoader loader)
    {
        var failures = new List<string>();
        int falsePositives = 0;
        int validHits = 0;

        // 1. 大世界冷启动（游标=-1）单字语气词必须 0 误触
        var coldMatcher = new DialogueMatcher(script);
        string[] probeChars = ["嗯", "呃", "啊", "呜", "唉", "噗", "嗯…", "呃…"];
        foreach (var ch in probeChars)
        {
            if (coldMatcher.Match(ch, "") is not null || coldMatcher.Match(ch, "马尔法") is not null)
            {
                falsePositives++;
                failures.Add($"大世界误触单字({ch})");
            }
        }

        // 2. 真实 10283 语音包中的非 skip 单字 NPC 语气词（有音频）：验证严格说话人一致 + 全量防抖 150ms
        var singleCharIndices = new List<int>();
        for (int i = 1; i < script.Lines.Count; i++)
        {
            var l = script.Lines[i];
            if (l.Skip || string.IsNullOrWhiteSpace(l.Audio)) continue;
            string core = DialogueMatcher.NormalizeQuery(l.Text);
            if (core.Length == 1)
                singleCharIndices.Add(i);
        }

        if (singleCharIndices.Count == 0)
            failures.Add("脚本中未找到单字 NPC 语气词样本");

        foreach (int idx in singleCharIndices)
        {
            var targetLine = script.Lines[idx];

            var m = new DialogueMatcher(script);
            var sm = new DialogueStateMachine(m, new MatchingConfig { SkipDebounceMs = 150, FadeOutMs = 20 }, pureNpcMode: true);

            // 建立精确的前导对话游标（idx - 1），避免前导句本身短句或全章重名句干扰前置条件
            m.CommitCursor(idx - 1);

            // 说话人不匹配时必须拒绝单字通道
            if (m.Match(targetLine.Text, "无关路人甲") is not null)
            {
                falsePositives++;
                failures.Add($"说话人不一致却误触({targetLine.Id})");
                continue;
            }

            // 说话人严格匹配时，通过单字安全通道命中
            var hit = m.Match(targetLine.Text, targetLine.Speaker);
            if (hit is null || hit.Line.Id != targetLine.Id || !hit.IsSingleCharMatch || !hit.IsExpectedNext)
            {
                failures.Add($"单字通道未命中({targetLine.Id}:{targetLine.Speaker}「{targetLine.Text}」)");
                continue;
            }

            // 状态机校验：单字匹配必须走满 150ms 防抖，不得在 55ms 快通误放
            var cmd0 = sm.OnFrame(true, targetLine.Text, targetLine.Speaker, 1000, hit);
            var cmd55 = sm.OnFrame(true, targetLine.Text, targetLine.Speaker, 1055, hit);
            var cmd160 = sm.OnFrame(true, targetLine.Text, targetLine.Speaker, 1160, hit);
            if (cmd0.Kind != PlaybackCommandKind.None || cmd55.Kind != PlaybackCommandKind.None)
            {
                failures.Add($"单字未走满150ms防抖({targetLine.Id})");
                continue;
            }
            if (cmd160.Kind != PlaybackCommandKind.PlayLine || cmd160.Line?.Id != targetLine.Id)
            {
                failures.Add($"单字160ms确认未触发播放({targetLine.Id})");
                continue;
            }

            using var audioStream = loader.OpenAudioStream(targetLine.Audio!);
            if (audioStream is null || audioStream.Length <= 512)
            {
                failures.Add($"单字音频缺失({targetLine.Id})");
                continue;
            }

            validHits++;
        }

        // 3. 5 秒无对话会话租约：超时后自动 ResetCursor()，单字通道重新关闭
        {
            var leaseMatcher = new DialogueMatcher(script);
            var leaseSm = new DialogueStateMachine(leaseMatcher, new MatchingConfig { SkipDebounceMs = 150, FadeOutMs = 20 }, pureNpcMode: true, sessionLeaseMs: 5000);
            int anchorIdx = singleCharIndices.Count > 0 ? singleCharIndices[0] - 1 : 0;
            var anchor = script.Lines[anchorIdx];
            leaseSm.OnFrame(true, anchor.Text, anchor.Speaker, 1000);
            leaseSm.OnFrame(true, anchor.Text, anchor.Speaker, 1160);
            if (leaseMatcher.CursorIndex < 0)
                failures.Add("租约测试前导句未建立游标");

            leaseSm.OnFrame(false, null, null, 2000);
            leaseSm.OnFrame(false, null, null, 2200);
            leaseSm.OnFrame(false, null, null, 7500); // 空闲超过 5000ms
            if (leaseMatcher.CursorIndex != -1)
                failures.Add($"空闲超时未归零游标(cursor={leaseMatcher.CursorIndex})");
            if (singleCharIndices.Count > 0)
            {
                var sc = script.Lines[singleCharIndices[0]];
                if (leaseMatcher.Match(sc.Text, sc.Speaker) is not null)
                {
                    falsePositives++;
                    failures.Add("租约过期后单字通道未关闭");
                }
            }

            // 3b. 无箭头门控游戏（星铁/方舟）：uiVisible=true 但持续出现大世界 HUD 杂讯（match=null）超过 5s 同样必须归零游标
            leaseSm.OnFrame(true, anchor.Text, anchor.Speaker, 10000);
            leaseSm.OnFrame(true, anchor.Text, anchor.Speaker, 10160);
            if (leaseMatcher.CursorIndex < 0)
                failures.Add("无门控租约测试未建立游标");
            leaseSm.OnFrame(true, "无关大世界HUD杂讯文本", "", 11000);
            leaseSm.OnFrame(true, "无关大世界HUD杂讯文本", "", 16500);
            if (leaseMatcher.CursorIndex != -1)
                failures.Add($"无门控HUD杂讯超时未归零游标(cursor={leaseMatcher.CursorIndex})");
        }

        bool passed = failures.Count == 0 && falsePositives == 0 && validHits == singleCharIndices.Count;
        string detail = passed
            ? $"大世界0误触 | 真实单字NPC全中({validHits}/{singleCharIndices.Count}) | 严格说话人+150ms防抖 | 5s租约自动归零OK"
            : string.Join("; ", failures);
        return new ScenarioOutcome("S12", "单字语气词与会话租约", passed, falsePositives, validHits, 150, 0, detail);
    }

    private static async Task<ScenarioOutcome> EvalLookaheadPrefetchScenarioAsync(QuestScript script, VPackLoader loader)
    {
        var failures = new List<string>();
        var voiced = script.Lines
            .Where(l => !l.Skip && !string.IsNullOrWhiteSpace(l.Audio))
            .Take(6)
            .ToList();

        if (voiced.Count < 5)
            return new ScenarioOutcome("S13", "前瞻预热与非FIFO隔离", false, 0, 0, 0, 0, "可用音频台词不足5条");

        const string packId = "test_10283";
        var cache = new AudioPrefetchCache(maxEntries: 12);
        cache.OnSpeedChanged(1.25f);

        (byte[] Bytes, string Ext)? ReadLine(DialogueLine l)
        {
            using var s = loader.OpenAudioStream(l.Audio!);
            if (s is null) return null;
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return (ms.ToArray(), l.Audio!);
        }

        // 1. 后台预热第 1~4 句（1.25x 倍速），校验 L1+L2 同时就绪与零延迟命中
        var prefetchCandidates = voiced.Skip(1).Take(4).ToList();
        await cache.PrefetchAsync(packId, prefetchCandidates, ReadLine, 1.25f, CancellationToken.None);

        var swHit = Stopwatch.StartNew();
        foreach (var l in prefetchCandidates)
        {
            if (!cache.TryGetReadyMono48k(new AudioCacheKey(packId, l.Id), 1.25f, out float[] ready) || ready.Length < 1000)
                failures.Add($"预热未命中({l.Id})");
        }
        swHit.Stop();

        if (cache.ReadyHits != 4 || cache.Misses != 0)
            failures.Add($"命中计数异常(hits={cache.ReadyHits},misses={cache.Misses})");

        // 2. 非 FIFO 跳句隔离校验：直接从第 0 句跳到第 3 句，必须取到第 3 句的精确音频长度，绝不串播第 1 句
        var raw3 = ReadLine(voiced[3]);
        var raw1 = ReadLine(voiced[1]);
        if (raw3 is not null && raw1 is not null)
        {
            float[] expected3 = AudioTimeStretcher.StretchMono(AudioPlayerService.DecodeToMono48k(raw3.Value.Bytes, raw3.Value.Ext), 1.25f);
            if (!cache.TryGetReadyMono48k(new AudioCacheKey(packId, voiced[3].Id), 1.25f, out float[] got3) ||
                got3.Length != expected3.Length)
            {
                failures.Add("跳句缓存长度不匹配(疑似串播)");
            }
        }

        // 3. 分支 NextIds 前瞻候选校验
        var branchScript = new QuestScript
        {
            Lines =
            [
                new DialogueLine { Id = "n0", Speaker = "A", Text = "请选择你的路线吧", NextIds = ["b1", "b2"] },
                new DialogueLine { Id = "b1", Speaker = "A", Text = "分支一回复内容" },
                new DialogueLine { Id = "b2", Speaker = "B", Text = "分支二回复内容" },
                new DialogueLine { Id = "n3", Speaker = "A", Text = "后续收尾台词" },
            ]
        };
        var bm = new DialogueMatcher(branchScript);
        bm.CommitCursor(0);
        var candIdx = bm.GetPrefetchCandidateIndices(4);
        if (!candIdx.Contains(1) || !candIdx.Contains(2))
            failures.Add("NextIds分支未被纳入前瞻预热列表");

        // 4. 切倍速校验：仅清空 L2，保留 L1 原始解码缓冲
        cache.OnSpeedChanged(2.0f);
        if (cache.L2Count != 0 || cache.L1Count != 4)
            failures.Add($"切倍速缓存状态异常(L1={cache.L1Count},L2={cache.L2Count})");
        if (cache.TryGetReadyMono48k(new AudioCacheKey(packId, voiced[1].Id), 2.0f, out _))
            failures.Add("切倍速后旧L2未被失效");
        if (!cache.TryGetRawMono48k(new AudioCacheKey(packId, voiced[1].Id), out float[] l1) || l1.Length < 1000)
            failures.Add("切倍速后L1被误清");

        bool passed = failures.Count == 0;
        string detail = passed
            ? $"4句前瞻全中(耗时{swHit.ElapsedMilliseconds}ms) | 非FIFO跳句隔离OK | NextIds分支预热OK | 切倍速清L2保L1(L1={cache.L1Count})"
            : string.Join("; ", failures);
        return new ScenarioOutcome("S13", "前瞻预热与非FIFO隔离", passed, 0, passed ? 4 : 0, swHit.ElapsedMilliseconds, 0, detail);
    }

    private static ScenarioOutcome EvalCrossGameEngineScenario(string repoRoot)
    {
        var failures = new List<string>();
        string profilesDir = Path.Combine(repoRoot, "profiles");
        var reg = ProfileRegistry.LoadFromDirectory(profilesDir);

        // 1. 多游戏 Profile 动态加载与进程名聚合
        string[] expectedGames = ["hoyoverse.genshin_impact", "hoyoverse.star_rail", "hypergryph.arknights"];
        foreach (var gid in expectedGames)
        {
            if (!reg.Profiles.ContainsKey(gid))
                failures.Add($"缺少游戏配置({gid})");
        }
        var procs = reg.GetAllProcessNames();
        if (!procs.Contains("YuanShen") || !procs.Contains("StarRail") || !procs.Contains("MuMuPlayer"))
            failures.Add($"进程名聚合不完整({string.Join(",", procs)})");

        var sr = reg.Resolve("hoyoverse.star_rail");
        var fallback = reg.Resolve("unknown.rpg.game");
        if (!string.Equals(sr.GameId, "hoyoverse.star_rail", StringComparison.OrdinalIgnoreCase))
            failures.Add("StarRail Profile 路由失败");
        if (!string.Equals(fallback.GameId, "hoyoverse.genshin_impact", StringComparison.OrdinalIgnoreCase))
            failures.Add("未知游戏未正确回退默认Profile");

        // 2. 配置驱动预处理模式映射 + 暗底白字/浅底黑字像素阈值校验
        if (OcrPreprocessModeParser.Parse("white_on_dark", OcrPreprocessMode.Raw) != OcrPreprocessMode.WhiteOnDark)
            failures.Add("white_on_dark解析失败");
        if (OcrPreprocessModeParser.Parse("dark_on_light", OcrPreprocessMode.Raw) != OcrPreprocessMode.DarkOnLight)
            failures.Add("dark_on_light解析失败");
        if (OcrPreprocessModeParser.Parse("stroke_halo_white", OcrPreprocessMode.Raw) != OcrPreprocessMode.WhiteSubtitle)
            failures.Add("stroke_halo_white解析失败");

        if (WindowsOcrService.BinarizePixelSimple(235, 235, 235, OcrPreprocessMode.WhiteOnDark) != 0 ||
            WindowsOcrService.BinarizePixelSimple(40, 40, 40, OcrPreprocessMode.WhiteOnDark) != 255)
            failures.Add("WhiteOnDark二值化阈值异常");
        if (WindowsOcrService.BinarizePixelSimple(35, 35, 35, OcrPreprocessMode.DarkOnLight) != 0 ||
            WindowsOcrService.BinarizePixelSimple(235, 235, 235, OcrPreprocessMode.DarkOnLight) != 255)
            failures.Add("DarkOnLight二值化阈值异常");

        // 3. 无说话人 ROI（纯旁白/明日方舟旁白框）匹配校验
        var narratorScript = new QuestScript
        {
            Lines =
            [
                new DialogueLine { Id = "ak_001", Speaker = "", Text = "切尔诺伯格的雨夜里，远方传来低沉的警报声。" }
            ]
        };
        var nm = new DialogueMatcher(narratorScript);
        var nHit = nm.Match("切尔诺伯格的雨夜里，远方传来低沉的警报声。", "");
        if (nHit is null || nHit.Line.Id != "ak_001" || nHit.Score < 0.90)
            failures.Add("无说话人旁白模式匹配失败");

        bool passed = failures.Count == 0;
        string detail = passed
            ? $"已加载{reg.Profiles.Count}套游戏Profile(原神/星铁/方舟) | 聚合{procs.Count}进程 | WhiteOnDark/DarkOnLight阈值OK | 纯旁白模式OK"
            : string.Join("; ", failures);
        return new ScenarioOutcome("S14", "跨游戏Profile与预处理通用性", passed, 0, passed ? reg.Profiles.Count : 0, 0, 0, detail);
    }

    private static void WriteMarkdownReport(string path, string vpackPath, List<ScenarioOutcome> outcomes)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# VoxQuest v0.4.0 全自动端到端回归测试报告（S1–S14）");
        sb.AppendLine();
        sb.AppendLine($"- **测试时间**：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"- **测试语音包**：`{Path.GetFileName(vpackPath)}`");
        sb.AppendLine($"- **渲染引擎**：Headless Chromium 1280×720（实渲 `live_test.html`）+ 真实 `Windows.Media.Ocr` + 真实 `DialogueMatcher/StateMachine` + 真实 `.vpack` Opus 音频流校验");
        sb.AppendLine($"- **总通过率**：**{outcomes.Count(o => o.Passed)} / {outcomes.Count}**");
        sb.AppendLine();
        sb.AppendLine("| 场景 | 名称 | 结果 | 静默误触 | 有效命中 | 状态机确认耗时 | OCR 均耗 | 实测详情 |");
        sb.AppendLine("| :--- | :--- | :---: | :---: | :---: | :---: | :---: | :--- |");
        foreach (var o in outcomes)
        {
            string conf = o.ValidHits > 0 ? $"{o.TriggerConfirmMs} ms" : "—";
            string ocrMs = o.AvgOcrMs > 0 ? $"{o.AvgOcrMs} ms" : "—";
            sb.AppendLine($"| `{o.Code}` | {o.Name} | {(o.Passed ? "✅ PASS" : "❌ FAIL")} | {o.FalsePositives} | {o.ValidHits} | {conf} | {ocrMs} | {o.Detail} |");
        }
        File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
    }

    private static string? FindBrowserExe()
    {
        string[] cands =
        [
            @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
            @"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
            @"C:\Program Files\Google\Chrome\Application\chrome.exe",
        ];
        return cands.FirstOrDefault(File.Exists);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "workspace")) &&
                Directory.Exists(Path.Combine(dir.FullName, "client")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return Environment.CurrentDirectory;
    }
}
