using System.IO.Compression;
using System.Text.Json;
using QuestDub.Core.Models;

namespace QuestDub.App.Services;

public sealed record AuditionEntry(string Kind, string Model, string Speaker, string LineId, string Text, string File, double DurationSec);

public sealed class VPackLoader : IDisposable
{
    private ZipArchive? _zip;
    public QuestScript? Script { get; private set; }
    public string SourcePath { get; private set; } = "";
    public Dictionary<string, List<AuditionEntry>> AuditionMap { get; } = new(StringComparer.Ordinal);

    public void LoadFromScriptJson(string scriptPath)
    {
        var parsed = JsonSerializer.Deserialize<QuestScript>(File.ReadAllText(scriptPath))
                     ?? throw new InvalidDataException("脚本 JSON 解析结果为空");
        var audition = LoadAuditionManifestIfPresent(scriptPath);
        MergeLiveBuildWavs(scriptPath, parsed, audition);

        Dispose();
        SourcePath = scriptPath;
        Script = parsed;
        AuditionMap.Clear();
        foreach (var kv in audition)
            AuditionMap[kv.Key] = kv.Value;
    }

    public void LoadFromVPack(string vpackPath)
    {
        ZipArchive? zip = null;
        try
        {
            zip = ZipFile.OpenRead(vpackPath);
            var entry = zip.GetEntry("script.json") ?? throw new InvalidDataException("vpack 缺少 script.json");
            using var s = entry.Open();
            var parsed = JsonSerializer.Deserialize<QuestScript>(s)
                         ?? throw new InvalidDataException("vpack 内 script.json 解析结果为空");

            Dispose();
            _zip = zip;
            zip = null;
            SourcePath = vpackPath;
            Script = parsed;
            AuditionMap.Clear();
        }
        finally
        {
            zip?.Dispose();
        }
    }

    public Stream? OpenAudioStream(string relativeOrFullPath)
    {
        if (_zip is not null)
        {
            var e = _zip.GetEntry(relativeOrFullPath.Replace('\\', '/'));
            if (e is null) return null;
            var ms = new MemoryStream();
            using var es = e.Open();
            es.CopyTo(ms);
            ms.Position = 0;
            return ms;
        }
        return File.Exists(relativeOrFullPath) ? File.OpenRead(relativeOrFullPath) : null;
    }

    private static Dictionary<string, List<AuditionEntry>> LoadAuditionManifestIfPresent(string scriptPath)
    {
        var map = new Dictionary<string, List<AuditionEntry>>(StringComparer.Ordinal);
        var dir = Path.GetDirectoryName(scriptPath) ?? ".";
        var manifestPath = Path.Combine(dir, "audition", "manifest.json");
        if (!File.Exists(manifestPath)) return map;

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
            if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
                return map;

            var repoRoot = Path.GetFullPath(Path.Combine(dir, ".."));
            foreach (var el in items.EnumerateArray())
            {
                if (el.ValueKind != JsonValueKind.Object) continue;
                var lineId = GetStringProp(el, "line_id");
                var rel = GetStringProp(el, "file");
                if (string.IsNullOrWhiteSpace(lineId) || string.IsNullOrWhiteSpace(rel)) continue;
                if (Path.IsPathRooted(rel) || rel.Contains("..", StringComparison.Ordinal)) continue;

                var normalizedRel = rel.Replace('/', Path.DirectorySeparatorChar);
                var candidateRepo = Path.GetFullPath(Path.Combine(repoRoot, normalizedRel));
                var candidateDir = Path.GetFullPath(Path.Combine(dir, normalizedRel));
                var resolved = candidateRepo;
                if (!candidateRepo.StartsWith(repoRoot, StringComparison.OrdinalIgnoreCase)) continue;
                if (!File.Exists(resolved) && candidateDir.StartsWith(dir, StringComparison.OrdinalIgnoreCase) && File.Exists(candidateDir))
                    resolved = candidateDir;

                double dur = el.TryGetProperty("duration_sec", out var d) && d.ValueKind == JsonValueKind.Number
                    ? d.GetDouble()
                    : 0;

                var entry = new AuditionEntry(
                    GetStringProp(el, "kind"),
                    GetStringProp(el, "model"),
                    GetStringProp(el, "speaker"),
                    lineId,
                    GetStringProp(el, "text"),
                    resolved,
                    dur);

                if (!map.TryGetValue(lineId, out var list))
                    map[lineId] = list = new List<AuditionEntry>();
                list.Add(entry);
            }
        }
        catch
        {
            // 试听清单损坏时忽略，不阻断主脚本加载
        }
        return map;
    }

    private static void MergeLiveBuildWavs(
        string scriptPath,
        QuestScript script,
        Dictionary<string, List<AuditionEntry>> map)
    {
        try
        {
            var dir = Path.GetDirectoryName(scriptPath) ?? ".";
            string chapterId = script.ChapterId?.Trim() ?? "";
            var candidateDirs = new List<string>();
            if (!string.IsNullOrEmpty(chapterId))
                candidateDirs.Add(Path.Combine(dir, $"build_{chapterId}", "wav"));
            foreach (var sub in Directory.EnumerateDirectories(dir, "build_*"))
            {
                string wavDir = Path.Combine(sub, "wav");
                if (!candidateDirs.Contains(wavDir, StringComparer.OrdinalIgnoreCase))
                    candidateDirs.Add(wavDir);
            }

            foreach (var wavDir in candidateDirs)
            {
                if (!Directory.Exists(wavDir)) continue;
                foreach (var line in script.Lines)
                {
                    if (line.Skip || string.IsNullOrWhiteSpace(line.Id)) continue;
                    string wavPath = Path.Combine(wavDir, $"{line.Id}.wav");
                    if (!File.Exists(wavPath)) continue;
                    var fi = new FileInfo(wavPath);
                    if (fi.Length < 1000) continue;

                    var entry = new AuditionEntry("build", "Qwen3-TTS", line.Speaker, line.Id, line.Text, wavPath, 0);
                    // 构建目录最新生成的 WAV 优先放在第 0 位
                    if (!map.TryGetValue(line.Id, out var list))
                        map[line.Id] = [entry];
                    else if (!list.Any(x => string.Equals(x.File, wavPath, StringComparison.OrdinalIgnoreCase)))
                        list.Insert(0, entry);
                }
            }
        }
        catch { }
    }

    private static string GetStringProp(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? (p.GetString() ?? "") : "";

    public void Dispose()
    {
        _zip?.Dispose();
        _zip = null;
    }
}
