namespace QuestDub.Core.Capture;

/// <summary>
/// 纯数据 Win32 窗口候选快照，用于在无 Win32 依赖的单元测试中验证窗口过滤与排序规则。
/// </summary>
public readonly record struct RawWindowCandidate(
    nint Handle,
    int ProcessId,
    string ProcessName,
    string Title,
    bool IsVisible,
    bool IsIconic,
    long ExStyle,
    int DwmCloaked,
    int ClientWidth,
    int ClientHeight,
    int NormalWidth,
    int NormalHeight);

public readonly record struct FrameLumaStats(
    double MeanLuma,
    double NearBlackRatio,
    bool IsNearBlack);

/// <summary>
/// 窗口过滤、优先级排序与截屏亮度诊断纯逻辑（无 Win32/UI 依赖）。
/// </summary>
public static class WindowFiltering
{
    public const long WS_EX_TRANSPARENT = 0x00000020L;
    public const long WS_EX_TOOLWINDOW = 0x00000080L;
    public const long WS_EX_NOACTIVATE = 0x08000000L;
    public const long ExcludedExStyleMask = WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE;

    public const int MinClientWidth = 200;
    public const int MinClientHeight = 150;

    /// <summary>
    /// 过滤掉不可见窗口、空标题、自身进程、透明/工具浮层（如 MuMu Qt5156QWindowToolSaveBits）、
    /// DWM 隐藏/跨虚拟桌面窗口以及过小的托盘/辅助条窗口。
    /// 注意：不单独排除 WS_EX_LAYERED，避免误杀正常的 Qt/Electron/Chromium 窗口。
    /// </summary>
    public static bool ShouldIncludeWindow(RawWindowCandidate c, int currentProcessId)
    {
        if (!c.IsVisible) return false;
        if (string.IsNullOrWhiteSpace(c.Title)) return false;
        if (currentProcessId > 0 && c.ProcessId == currentProcessId) return false;
        if ((c.ExStyle & ExcludedExStyleMask) != 0) return false;
        if (c.DwmCloaked != 0) return false;

        if (c.IsIconic)
        {
            return c.NormalWidth >= MinClientWidth && c.NormalHeight >= MinClientHeight;
        }

        return c.ClientWidth >= MinClientWidth && c.ClientHeight >= MinClientHeight;
    }

    public static string NormalizeProcessName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        string trimmed = name.Trim();
        if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[..^4];
        return trimmed;
    }

    public static HashSet<string> BuildNormalizedProcessSet(IEnumerable<string>? names)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (names is null) return set;
        foreach (var n in names)
        {
            string norm = NormalizeProcessName(n);
            if (!string.IsNullOrEmpty(norm))
                set.Add(norm);
        }
        return set;
    }

    /// <summary>
    /// 计算窗口匹配层级：
    /// Tier 2 = 匹配当前已勾选语音包对应游戏的进程名；
    /// Tier 1 = 匹配其他已加载游戏 Profile 的进程名或内置测试页；
    /// Tier 0 = 普通窗口。
    /// 不再对标题包含「模拟器」加权，避免启动器或 MAA 挤掉真正的游戏画布窗口。
    /// </summary>
    public static int ComputeRankTier(
        string processName,
        string title,
        IReadOnlySet<string>? activeProcessNames,
        IReadOnlySet<string>? allProfileProcessNames)
    {
        string norm = NormalizeProcessName(processName);
        if (activeProcessNames is not null && activeProcessNames.Contains(norm))
            return 2;
        if (allProfileProcessNames is not null && allProfileProcessNames.Contains(norm))
            return 1;
        if (title.Contains("VoxQuest 实时识别测试页", StringComparison.OrdinalIgnoreCase) ||
            title.Contains("QuestDub", StringComparison.OrdinalIgnoreCase))
            return 1;
        return 0;
    }

    /// <summary>
    /// 采样计算 BGRA 帧平均亮度与近黑像素占比，用于预览检验时提示黑屏/独占全屏异常。
    /// </summary>
    public static FrameLumaStats AnalyzeFrameLuma(ReadOnlySpan<byte> bgra, int width, int height, int step = 16)
    {
        if (width <= 0 || height <= 0 || bgra.Length < width * height * 4)
            return new FrameLumaStats(0, 1.0, true);

        int s = Math.Max(1, step);
        int stride = width * 4;
        double sumLuma = 0;
        int nearBlack = 0;
        int count = 0;

        for (int y = 0; y < height; y += s)
        {
            int row = y * stride;
            for (int x = 0; x < width; x += s)
            {
                int idx = row + x * 4;
                double luma = 0.0722 * bgra[idx] + 0.7152 * bgra[idx + 1] + 0.2126 * bgra[idx + 2];
                sumLuma += luma;
                if (luma < 10.0) nearBlack++;
                count++;
            }
        }

        if (count == 0) return new FrameLumaStats(0, 1.0, true);
        double mean = sumLuma / count;
        double ratio = (double)nearBlack / count;
        return new FrameLumaStats(mean, ratio, mean < 8.0 || ratio > 0.96);
    }
}
