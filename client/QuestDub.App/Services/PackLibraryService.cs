using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using QuestDub.Core.Engine;
using QuestDub.Core.Matching;
using QuestDub.Core.Models;

namespace QuestDub.App.Services;

public sealed class AppConfig
{
    [JsonPropertyName("theme")] public string Theme { get; set; } = "Light";
    [JsonPropertyName("volume")] public double Volume { get; set; } = 0.9;
    [JsonPropertyName("playback_speed")] public double PlaybackSpeed { get; set; } = 1.0;
    [JsonPropertyName("pure_npc")] public bool PureNpc { get; set; } = true;
    [JsonPropertyName("auto_mute")] public bool AutoMuteOnBlur { get; set; } = false;
    [JsonPropertyName("creator_mode")] public bool CreatorMode { get; set; }
    [JsonPropertyName("capture_backend")] public string CaptureBackend { get; set; } = "dwm";
    [JsonPropertyName("enabled_pack_ids")] public List<string> EnabledPackIds { get; set; } = new();
}

public sealed class PackManifest
{
    public string SchemaVersion { get; set; } = "1.0";
    public string PackId { get; set; } = "";
    public string GameId { get; set; } = "unknown.game";
    public string GameDisplayName { get; set; } = "未知游戏";
    public string ChapterId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Language { get; set; } = "zh-CN";
    public string Version { get; set; } = "1.0.0";
    public string Author { get; set; } = "";
    public string Description { get; set; } = "";
    public string TtsEngine { get; set; } = "";
    public string License { get; set; } = "";
    public string VoicePolicy { get; set; } = "";
    public string MinClientVersion { get; set; } = "";
    public string AudioDir { get; set; } = "audio";
    public int TotalLines { get; set; }
    public int VoicedLines { get; set; }
    public int SpeakerCount { get; set; }
    public long FileSizeBytes { get; set; }
}

public sealed class LoadedPack
{
    public PackManifest Manifest { get; init; } = new();
    public QuestScript Script { get; init; } = new();
    public string FilePath { get; init; } = "";
    public string RootPrefix { get; init; } = "";
    public HashSet<string> AudioEntrySet { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public bool Enabled { get; set; }
    public DialogueMatcher? Matcher { get; set; }
    public DialogueStateMachine? StateMachine { get; set; }

    public string SizeDisplay => Manifest.FileSizeBytes >= 1024 * 1024
        ? $"{Manifest.FileSizeBytes / (1024.0 * 1024.0):F1} MB"
        : $"{Math.Max(1, Manifest.FileSizeBytes / 1024.0):F0} KB";

    public string StatusBadge => Manifest.VoicedLines > 0
        ? "已就绪"
        : "无音频";
}

/// <summary>
/// 严格遵循 VPACK_SPEC.md v1.0 的本地语音包库：
/// - 支持 .vpack / .zip 拖入导入，自动过滤 __MACOSX 等垃圾条目并剥离单层嵌套目录
/// - 强制防 Zip Slip 路径穿越与体积上限校验
/// - 零长期文件锁：读取条目后立即关闭句柄，卸载与覆盖更新永不报 IOException
/// </summary>
public sealed partial class PackLibraryService
{
    private const int MaxEntries = 10_000;
    private const long MaxManifestBytes = 1 * 1024 * 1024;
    private const long MaxScriptBytes = 32 * 1024 * 1024;
    private const long MaxAudioBytes = 50 * 1024 * 1024;
    private const long MaxCoverBytes = 10 * 1024 * 1024;
    private const long MaxTotalDecompressedBytes = 2L * 1024 * 1024 * 1024;
    private const double MaxCompressionRatio = 100.0;
    private const long CompressionRatioCheckMinBytes = 1 * 1024 * 1024;

    private static readonly HashSet<string> AllowedAudioExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".opus", ".wav", ".ogg" };
    private static readonly HashSet<string> AllowedCoverNames = new(StringComparer.OrdinalIgnoreCase)
        { "cover.png", "cover.jpg", "cover.jpeg", "cover.webp" };

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        MaxDepth = 32
    };

    public string AppDataDir { get; }
    public string PacksDir { get; }
    public string ConfigPath { get; }
    public AppConfig Config { get; private set; } = new();
    public List<LoadedPack> Packs { get; } = new();

    public PackLibraryService()
    {
        AppDataDir = ResolveWritableDataDir();
        PacksDir = Path.Combine(AppDataDir, "packs");
        ConfigPath = Path.Combine(AppDataDir, "config.json");
        try { Directory.CreateDirectory(PacksDir); } catch { }
        LoadConfig();
    }

    private static string ResolveWritableDataDir()
    {
        // 绿色便携优先（对标 MAA，零 C 盘污染）：优先存放在程序同级 data\ 目录
        string[] candidates =
        [
            Path.Combine(AppContext.BaseDirectory, "data"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VoxQuest"),
            Path.Combine(Path.GetTempPath(), "VoxQuest")
        ];
        foreach (string dir in candidates)
        {
            try
            {
                string packs = Path.Combine(dir, "packs");
                Directory.CreateDirectory(packs);
                string probe = Path.Combine(dir, ".write_test");
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
                return dir;
            }
            catch { }
        }
        return Path.Combine(AppContext.BaseDirectory, "data");
    }

    public void LoadConfig()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                string raw = StripBom(File.ReadAllText(ConfigPath, Encoding.UTF8));
                Config = JsonSerializer.Deserialize<AppConfig>(raw, JsonOpts) ?? new AppConfig();
            }
        }
        catch
        {
            Config = new AppConfig();
        }
    }

    public void SaveConfig()
    {
        try
        {
            Directory.CreateDirectory(AppDataDir);
            Config.EnabledPackIds = Packs.Where(p => p.Enabled).Select(p => p.Manifest.PackId).Distinct().ToList();
            string tmp = ConfigPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Config, JsonOpts), new UTF8Encoding(false));
            File.Move(tmp, ConfigPath, overwrite: true);
        }
        catch { }
    }

    public void ScanInstalledPacks(MatchingConfig matchingCfg, bool pureNpc)
    {
        Packs.Clear();
        if (!Directory.Exists(PacksDir)) return;

        var enabledSet = new HashSet<string>(Config.EnabledPackIds, StringComparer.OrdinalIgnoreCase);
        foreach (string file in Directory.EnumerateFiles(PacksDir, "*.vpack")
                     .Concat(Directory.EnumerateFiles(PacksDir, "*.zip")))
        {
            try
            {
                var loaded = InspectArchive(file, matchingCfg, pureNpc);
                loaded.Enabled = enabledSet.Count == 0 || enabledSet.Contains(loaded.Manifest.PackId);
                Packs.Add(loaded);
            }
            catch
            {
                // 跳过损坏包，不阻断其他包加载
            }
        }
        Packs.Sort((a, b) => string.Compare(a.Manifest.Title, b.Manifest.Title, StringComparison.CurrentCultureIgnoreCase));
    }

    public LoadedPack ImportArchive(string sourcePath, MatchingConfig matchingCfg, bool pureNpc)
    {
        if (!File.Exists(sourcePath))
            throw new FileNotFoundException("找不到指定的语音包文件", sourcePath);

        // 先在原路径执行完整安全校验与解析
        var inspected = InspectArchive(sourcePath, matchingCfg, pureNpc);
        string safeId = SanitizePackId(inspected.Manifest.PackId);
        string destPath = Path.Combine(PacksDir, $"{safeId}.vpack");
        string tmpPath = destPath + ".importing";

        // 若目标已存在且源文件不是目标本身，先原子拷贝到临时文件再覆盖
        if (!string.Equals(Path.GetFullPath(sourcePath), Path.GetFullPath(destPath), StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(sourcePath, tmpPath, overwrite: true);
            File.Move(tmpPath, destPath, overwrite: true);
        }

        var finalPack = InspectArchive(destPath, matchingCfg, pureNpc);
        finalPack.Enabled = true;

        int existingIdx = Packs.FindIndex(p =>
            string.Equals(p.Manifest.PackId, finalPack.Manifest.PackId, StringComparison.OrdinalIgnoreCase));
        if (existingIdx >= 0)
            Packs[existingIdx] = finalPack;
        else
            Packs.Add(finalPack);

        SaveConfig();
        return finalPack;
    }

    public bool UninstallPack(string packId)
    {
        int idx = Packs.FindIndex(p => string.Equals(p.Manifest.PackId, packId, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return false;
        var pack = Packs[idx];
        Packs.RemoveAt(idx);
        try
        {
            if (File.Exists(pack.FilePath))
                File.Delete(pack.FilePath);
        }
        catch { }
        SaveConfig();
        return true;
    }

    /// <summary>
    /// 按需短连接读取单条音频字节到内存，读完立刻关闭文件句柄（绝不产生长期文件锁）。
    /// </summary>
    public byte[]? ReadAudioBytes(LoadedPack pack, DialogueLine line)
    {
        string? rel = ResolveAudioRelativePath(pack, line);
        if (string.IsNullOrEmpty(rel)) return null;

        try
        {
            using var fs = new FileStream(pack.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var zip = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);
            string targetNorm = NormalizeEntryPath(string.IsNullOrEmpty(pack.RootPrefix) ? rel : $"{pack.RootPrefix}/{rel}");

            var entry = zip.Entries.FirstOrDefault(e =>
                string.Equals(NormalizeEntryPath(e.FullName), targetNorm, StringComparison.OrdinalIgnoreCase));
            if (entry is null) return null;

            return ReadEntryBounded(entry, MaxAudioBytes);
        }
        catch
        {
            return null;
        }
    }

    public static string? ResolveAudioRelativePath(LoadedPack pack, DialogueLine line)
    {
        if (!string.IsNullOrWhiteSpace(line.Audio))
        {
            string norm = NormalizeEntryPath(line.Audio);
            if (pack.AudioEntrySet.Contains(norm)) return norm;
            if (!norm.Contains('/'))
            {
                string withDir = $"{pack.Manifest.AudioDir}/{norm}";
                if (pack.AudioEntrySet.Contains(withDir)) return withDir;
            }
        }
        string[] exts = [".opus", ".wav", ".ogg"];
        foreach (string ext in exts)
        {
            string candidate = $"{pack.Manifest.AudioDir}/{line.Id}{ext}";
            if (pack.AudioEntrySet.Contains(candidate)) return candidate;
        }
        return null;
    }

    public static LoadedPack InspectArchive(string archivePath, MatchingConfig matchingCfg, bool pureNpc)
    {
        var fi = new FileInfo(archivePath);
        using var fs = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);

        if (zip.Entries.Count > MaxEntries)
            throw new InvalidDataException($"压缩包条目数超出上限 ({MaxEntries})");

        var validEntries = new List<(string NormPath, ZipArchiveEntry Entry)>();
        foreach (var e in zip.Entries)
        {
            if (string.IsNullOrEmpty(e.Name)) continue; // 目录项
            string norm = NormalizeEntryPath(e.FullName);
            if (IsJunkEntry(norm)) continue;
            ValidateSafePath(norm);
            // 拒绝 Unix symlink
            int unixMode = (e.ExternalAttributes >> 16) & 0xF000;
            if (unixMode == 0xA000)
                throw new InvalidDataException($"安全拦截：压缩包内包含符号链接 ({norm})");
            validEntries.Add((norm, e));
        }

        if (validEntries.Count == 0)
            throw new InvalidDataException("压缩包为空或不含有效文件");

        // 检测并剥离单层嵌套目录
        string rootPrefix = "";
        bool hasRootManifest = validEntries.Any(x => x.NormPath.Equals("manifest.json", StringComparison.OrdinalIgnoreCase));
        if (!hasRootManifest)
        {
            var topDirs = validEntries
                .Select(x => x.NormPath.Contains('/') ? x.NormPath[..x.NormPath.IndexOf('/')] : "")
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (topDirs.Count == 1 && !string.IsNullOrEmpty(topDirs[0]))
            {
                string candidatePrefix = topDirs[0];
                string prefixSlash = candidatePrefix + "/";
                if (validEntries.Any(x => x.NormPath.Equals(prefixSlash + "manifest.json", StringComparison.OrdinalIgnoreCase)))
                    rootPrefix = candidatePrefix;
            }
        }

        string StripPrefix(string p) =>
            !string.IsNullOrEmpty(rootPrefix) && p.StartsWith(rootPrefix + "/", StringComparison.OrdinalIgnoreCase)
                ? p[(rootPrefix.Length + 1)..]
                : p;

        var byRel = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var (norm, entry) in validEntries)
        {
            string rel = StripPrefix(norm);
            if (!byRel.ContainsKey(rel))
                byRel[rel] = entry;
        }

        if (!byRel.TryGetValue("script.json", out var scriptEntry))
            throw new InvalidDataException("压缩包缺少必填文件 script.json");

        long totalUncompressedBytes = 0;
        foreach (var (rel, entry) in byRel)
        {
            ValidateAllowedEntry(rel);
            long singleLimit = GetSingleEntryLimit(rel);
            if (entry.Length > singleLimit)
                throw new InvalidDataException($"安全拦截：文件 {rel} 超过大小上限 ({singleLimit / (1024 * 1024)} MiB)");
            CheckCompressionRatio(entry, rel);
            totalUncompressedBytes += Math.Max(0, entry.Length);
            if (totalUncompressedBytes > MaxTotalDecompressedBytes)
                throw new InvalidDataException("安全拦截：语音包声明解压总体积超过 2 GiB 上限");
        }

        long cumulativeReadBytes = 0;
        string scriptJson = StripBom(Encoding.UTF8.GetString(ReadEntryBounded(scriptEntry, MaxScriptBytes, ref cumulativeReadBytes)));
        var script = JsonSerializer.Deserialize<QuestScript>(scriptJson, JsonOpts)
                     ?? throw new InvalidDataException("script.json 解析结果为空");

        PackManifest manifest;
        if (byRel.TryGetValue("manifest.json", out var manifestEntry))
        {
            string manifestJson = StripBom(Encoding.UTF8.GetString(ReadEntryBounded(manifestEntry, MaxManifestBytes, ref cumulativeReadBytes)));
            manifest = ParseManifestFlexible(manifestJson, script, archivePath);
        }
        else
        {
            manifest = BuildFallbackManifest(script, archivePath);
        }

        manifest.FileSizeBytes = fi.Length;
        manifest.TotalLines = script.Lines.Count;
        manifest.SpeakerCount = script.Lines.Where(l => !l.Skip).Select(l => l.Speaker).Distinct().Count();

        var audioSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string rel in byRel.Keys)
        {
            if (rel.EndsWith(".opus", StringComparison.OrdinalIgnoreCase) ||
                rel.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) ||
                rel.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase))
            {
                audioSet.Add(rel);
            }
        }

        int actualVoiced = script.Lines.Count(l =>
            !l.Skip && (
                (!string.IsNullOrWhiteSpace(l.Audio) && audioSet.Contains(NormalizeEntryPath(l.Audio))) ||
                audioSet.Contains($"{manifest.AudioDir}/{l.Id}.opus") ||
                audioSet.Contains($"{manifest.AudioDir}/{l.Id}.wav")));
        if (actualVoiced > 0)
            manifest.VoicedLines = actualVoiced;

        var matcher = new DialogueMatcher(script, matchingCfg);
        var sm = new DialogueStateMachine(matcher, matchingCfg, pureNpc);

        return new LoadedPack
        {
            Manifest = manifest,
            Script = script,
            FilePath = archivePath,
            RootPrefix = rootPrefix,
            AudioEntrySet = audioSet,
            Matcher = matcher,
            StateMachine = sm
        };
    }

    private static PackManifest ParseManifestFlexible(string json, QuestScript script, string archivePath)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
        var root = doc.RootElement;

        string GetStr(string name, string fallback = "") =>
            root.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String
                ? (p.GetString() ?? fallback)
                : fallback;

        string GetFlexId(string name, string fallback = "")
        {
            if (!root.TryGetProperty(name, out var p)) return fallback;
            return p.ValueKind switch
            {
                JsonValueKind.String => p.GetString() ?? fallback,
                JsonValueKind.Number => p.GetRawText(),
                _ => fallback
            };
        }

        int voiced = 0;
        if (root.TryGetProperty("stats", out var stats) && stats.ValueKind == JsonValueKind.Object &&
            stats.TryGetProperty("voiced_lines", out var sv) && sv.ValueKind == JsonValueKind.Number)
            voiced = sv.GetInt32();
        else if (root.TryGetProperty("voiced_lines", out var rv) && rv.ValueKind == JsonValueKind.Number)
            voiced = rv.GetInt32();

        string packId = GetStr("pack_id");
        if (string.IsNullOrWhiteSpace(packId))
            packId = Path.GetFileNameWithoutExtension(archivePath).ToLowerInvariant();

        string gameId = GetStr("game_id", string.IsNullOrWhiteSpace(script.GameId) ? "unknown.game" : script.GameId);
        string gameDisplay = GetStr("game_display_name", gameId);

        return new PackManifest
        {
            SchemaVersion = GetStr("schema_version", "1.0"),
            PackId = packId,
            GameId = gameId,
            GameDisplayName = gameDisplay,
            ChapterId = GetFlexId("chapter_id", script.ChapterId),
            Title = GetStr("title", string.IsNullOrWhiteSpace(script.Title) ? packId : script.Title),
            Language = GetStr("language", string.IsNullOrWhiteSpace(script.Language) ? "zh-CN" : script.Language),
            Version = GetStr("version", "1.0.0"),
            Author = GetStr("author", "VoxQuest Community"),
            Description = GetStr("description", ""),
            TtsEngine = GetStr("tts_engine", GetStr("model", "")),
            License = GetStr("license", ""),
            VoicePolicy = GetStr("voice_policy", ""),
            MinClientVersion = GetStr("min_client_version", ""),
            AudioDir = NormalizeEntryPath(GetStr("audio_dir", "audio")).Trim('/'),
            VoicedLines = voiced
        };
    }

    private static PackManifest BuildFallbackManifest(QuestScript script, string archivePath) => new()
    {
        PackId = SanitizePackId(Path.GetFileNameWithoutExtension(archivePath)),
        GameId = string.IsNullOrWhiteSpace(script.GameId) ? "unknown.game" : script.GameId,
        GameDisplayName = string.IsNullOrWhiteSpace(script.GameId) ? "未知游戏" : script.GameId,
        ChapterId = script.ChapterId,
        Title = string.IsNullOrWhiteSpace(script.Title) ? Path.GetFileNameWithoutExtension(archivePath) : script.Title,
        Language = string.IsNullOrWhiteSpace(script.Language) ? "zh-CN" : script.Language
    };

    private static byte[] ReadEntryBounded(ZipArchiveEntry entry, long maxBytes)
    {
        long dummy = 0;
        return ReadEntryBounded(entry, maxBytes, ref dummy);
    }

    private static byte[] ReadEntryBounded(ZipArchiveEntry entry, long maxBytes, ref long cumulativeReadBytes)
    {
        using var stream = entry.Open();
        using var ms = new MemoryStream();
        var buf = new byte[16384];
        long total = 0;
        int read;
        while ((read = stream.Read(buf, 0, buf.Length)) > 0)
        {
            total += read;
            cumulativeReadBytes += read;
            if (total > maxBytes)
                throw new InvalidDataException($"安全拦截：文件 {entry.FullName} 超过大小上限 ({maxBytes / (1024 * 1024)} MiB)");
            if (cumulativeReadBytes > MaxTotalDecompressedBytes)
                throw new InvalidDataException("安全拦截：语音包累计读取体积超过 2 GiB 上限");
            if (total > CompressionRatioCheckMinBytes && entry.CompressedLength > 0 &&
                (double)total / entry.CompressedLength > MaxCompressionRatio)
                throw new InvalidDataException($"安全拦截：检测到疑似压缩炸弹 ({entry.FullName})");
            ms.Write(buf, 0, read);
        }
        return ms.ToArray();
    }

    private static void CheckCompressionRatio(ZipArchiveEntry entry, string rel)
    {
        if (entry.Length > CompressionRatioCheckMinBytes && entry.CompressedLength > 0 &&
            (double)entry.Length / entry.CompressedLength > MaxCompressionRatio)
            throw new InvalidDataException($"安全拦截：文件压缩比异常 ({rel})，疑似压缩炸弹");
    }

    private static void ValidateAllowedEntry(string rel)
    {
        if (rel.Equals("manifest.json", StringComparison.OrdinalIgnoreCase) ||
            rel.Equals("script.json", StringComparison.OrdinalIgnoreCase) ||
            AllowedCoverNames.Contains(rel))
            return;

        string ext = Path.GetExtension(rel);
        if (AllowedAudioExtensions.Contains(ext))
            return;

        throw new InvalidDataException($"安全拦截：语音包包含非白名单文件 ({rel})");
    }

    private static long GetSingleEntryLimit(string rel)
    {
        if (rel.Equals("manifest.json", StringComparison.OrdinalIgnoreCase)) return MaxManifestBytes;
        if (rel.Equals("script.json", StringComparison.OrdinalIgnoreCase)) return MaxScriptBytes;
        if (AllowedCoverNames.Contains(rel)) return MaxCoverBytes;
        return MaxAudioBytes;
    }

    private static string NormalizeEntryPath(string path)
    {
        string p = path.Replace('\\', '/').Trim();
        while (p.StartsWith("./", StringComparison.Ordinal)) p = p[2..];
        return p;
    }

    private static bool IsJunkEntry(string norm)
    {
        if (norm.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase)) return true;
        if (norm.StartsWith(".git/", StringComparison.OrdinalIgnoreCase)) return true;
        string name = norm.Contains('/') ? norm[(norm.LastIndexOf('/') + 1)..] : norm;
        return name.Equals(".DS_Store", StringComparison.OrdinalIgnoreCase)
               || name.StartsWith("._", StringComparison.Ordinal)
               || name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase)
               || name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase);
    }

    private static void ValidateSafePath(string norm)
    {
        if (norm.StartsWith('/') || norm.Contains('\0') || norm.Contains(':'))
            throw new InvalidDataException($"安全拦截：非法绝对路径 ({norm})");
        foreach (string seg in norm.Split('/'))
        {
            if (seg == "..")
                throw new InvalidDataException($"安全拦截：路径穿越 ({norm})");
        }
    }

    private static string StripBom(string s) =>
        s.Length > 0 && s[0] == '\uFEFF' ? s[1..] : s;

    private static string SanitizePackId(string raw)
    {
        string cleaned = UnsafePackIdChars().Replace(raw.Trim().ToLowerInvariant(), "_").Trim('.');
        while (cleaned.Contains("..", StringComparison.Ordinal))
            cleaned = cleaned.Replace("..", ".", StringComparison.Ordinal);
        return string.IsNullOrWhiteSpace(cleaned) ? $"pack_{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}" : cleaned;
    }

    [GeneratedRegex(@"[^a-z0-9._-]+")]
    private static partial Regex UnsafePackIdChars();
}
