using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using QuestDub.Core.Models;

namespace QuestDub.Core.Workshop;

public sealed class WorkshopReviewState
{
    [JsonPropertyName("schema_version")]
    public string SchemaVersion { get; set; } = "1.0";

    [JsonPropertyName("pack_id")]
    public string PackId { get; set; } = "";

    [JsonPropertyName("updated_at")]
    public string UpdatedAt { get; set; } = "";

    [JsonPropertyName("status_by_line")]
    public Dictionary<string, string> StatusByLine { get; set; } = new(StringComparer.Ordinal);

    [JsonPropertyName("notes_by_line")]
    public Dictionary<string, string> NotesByLine { get; set; } = new(StringComparer.Ordinal);
}

public sealed record ReworkLineRecord(
    [property: JsonPropertyName("line_id")] string LineId,
    [property: JsonPropertyName("speaker")] string Speaker,
    [property: JsonPropertyName("quest_title")] string QuestTitle,
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("tts_text")] string TtsText,
    [property: JsonPropertyName("current_acting_prompt")] string CurrentActingPrompt,
    [property: JsonPropertyName("voice_design_prompt")] string VoiceDesignPrompt,
    [property: JsonPropertyName("note")] string Note,
    [property: JsonPropertyName("new_tts_text")] string NewTtsText,
    [property: JsonPropertyName("new_acting_prompt")] string NewActingPrompt);

public sealed record ReworkExportPayload(
    [property: JsonPropertyName("schema_version")] string SchemaVersion,
    [property: JsonPropertyName("pack_id")] string PackId,
    [property: JsonPropertyName("game_id")] string GameId,
    [property: JsonPropertyName("pack_title")] string PackTitle,
    [property: JsonPropertyName("vpack_path")] string VPackPath,
    [property: JsonPropertyName("generated_at")] string GeneratedAt,
    [property: JsonPropertyName("total_rework")] int TotalRework,
    [property: JsonPropertyName("items")] List<ReworkLineRecord> Items);

public sealed record ReworkExportResult(
    string ExportDirectory,
    string JsonPath,
    string CsvPath,
    int TotalRework);

/// <summary>
/// 创作者试音工坊的审核进度持久化与待重配清单（UTF-8 JSON + Excel 兼容 UTF-8 BOM CSV）导出服务。
/// </summary>
public static class WorkshopReviewService
{
    public static readonly JsonSerializerOptions ReadableJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static string SanitizeFileToken(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "default";
        var sb = new StringBuilder(raw.Length);
        foreach (char c in raw.Trim())
        {
            if (char.IsLetterOrDigit(c) || c is '_' or '-' or '.')
                sb.Append(c);
            else
                sb.Append('_');
        }
        string token = sb.ToString().Trim('.');
        return string.IsNullOrWhiteSpace(token) ? "default" : token;
    }

    public static string GetReviewStatePath(string appDataDir, string packKey)
    {
        string dir = Path.Combine(appDataDir, "reviews");
        return Path.Combine(dir, $"{SanitizeFileToken(packKey)}.review.json");
    }

    public static string ResolveDefaultExportRoot(string? repoRoot, string appDataDir)
    {
        if (!string.IsNullOrWhiteSpace(repoRoot))
            return Path.Combine(repoRoot, "workspace", "rework_exports");
        return Path.Combine(appDataDir, "rework_exports");
    }

    public static WorkshopReviewState LoadState(string appDataDir, string packKey)
    {
        string path = GetReviewStatePath(appDataDir, packKey);
        if (!File.Exists(path))
            return new WorkshopReviewState { PackId = packKey };

        try
        {
            string json = File.ReadAllText(path, Encoding.UTF8);
            var state = JsonSerializer.Deserialize<WorkshopReviewState>(json);
            if (state is null)
                return new WorkshopReviewState { PackId = packKey };

            state.PackId = string.IsNullOrWhiteSpace(state.PackId) ? packKey : state.PackId;
            state.StatusByLine = new Dictionary<string, string>(state.StatusByLine ?? new(), StringComparer.Ordinal);
            state.NotesByLine = new Dictionary<string, string>(state.NotesByLine ?? new(), StringComparer.Ordinal);
            return state;
        }
        catch
        {
            return new WorkshopReviewState { PackId = packKey };
        }
    }

    public static void SaveState(
        string appDataDir,
        string packKey,
        IReadOnlyDictionary<string, string> statusByLine,
        IReadOnlyDictionary<string, string> notesByLine)
    {
        string path = GetReviewStatePath(appDataDir, packKey);
        string dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);

        var cleanStatuses = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (k, v) in statusByLine)
        {
            if (v is "pass" or "rework")
                cleanStatuses[k] = v;
        }

        var cleanNotes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (k, v) in notesByLine)
        {
            if (!string.IsNullOrWhiteSpace(v))
                cleanNotes[k] = v;
        }

        var state = new WorkshopReviewState
        {
            SchemaVersion = "1.0",
            PackId = packKey,
            UpdatedAt = DateTime.UtcNow.ToString("O"),
            StatusByLine = cleanStatuses,
            NotesByLine = cleanNotes
        };

        string tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(state, ReadableJsonOptions), new UTF8Encoding(false));
        File.Move(tmp, path, overwrite: true);
    }

    public static ReworkExportResult ExportReworkPackage(
        string baseExportDir,
        string packId,
        string gameId,
        string packTitle,
        string? vpackPath,
        QuestScript script,
        IReadOnlyDictionary<string, string> statusByLine,
        IReadOnlyDictionary<string, string> notesByLine,
        DateTime? utcNow = null)
    {
        DateTime now = utcNow ?? DateTime.UtcNow;
        var items = new List<ReworkLineRecord>();

        foreach (var line in script.Lines)
        {
            if (!statusByLine.TryGetValue(line.Id, out var st) || st != "rework")
                continue;

            string voicePrompt = "";
            if (script.Speakers.TryGetValue(line.Speaker, out var sp) && !string.IsNullOrWhiteSpace(sp.VoiceDesignPrompt))
                voicePrompt = sp.VoiceDesignPrompt;

            string note = notesByLine.TryGetValue(line.Id, out var n) ? n.Trim() : "";
            string ttsText = string.IsNullOrWhiteSpace(line.TtsText) ? line.Text : line.TtsText;

            items.Add(new ReworkLineRecord(
                LineId: line.Id,
                Speaker: line.Speaker,
                QuestTitle: line.QuestTitle ?? "",
                Text: line.Text,
                TtsText: ttsText,
                CurrentActingPrompt: line.ActingPrompt ?? "",
                VoiceDesignPrompt: voicePrompt,
                Note: note,
                NewTtsText: "",
                NewActingPrompt: ""));
        }

        string folderName = $"{SanitizeFileToken(packId)}_rework_{now.ToLocalTime():yyyyMMdd_HHmmss}";
        string exportDir = Path.Combine(baseExportDir, folderName);
        Directory.CreateDirectory(exportDir);

        string jsonPath = Path.Combine(exportDir, "rework_list.json");
        string csvPath = Path.Combine(exportDir, "rework_list.csv");

        var payload = new ReworkExportPayload(
            SchemaVersion: "2.0",
            PackId: packId,
            GameId: gameId,
            PackTitle: packTitle,
            VPackPath: vpackPath ?? "",
            GeneratedAt: now.ToString("O"),
            TotalRework: items.Count,
            Items: items);

        File.WriteAllText(
            jsonPath,
            JsonSerializer.Serialize(payload, ReadableJsonOptions),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var csv = new StringBuilder();
        csv.AppendLine("line_id,speaker,quest_title,text,tts_text,current_acting_prompt,review_note,new_tts_text,new_acting_prompt");
        foreach (var item in items)
        {
            csv.Append(EscapeCsv(item.LineId)).Append(',');
            csv.Append(EscapeCsv(item.Speaker)).Append(',');
            csv.Append(EscapeCsv(item.QuestTitle)).Append(',');
            csv.Append(EscapeCsv(item.Text)).Append(',');
            csv.Append(EscapeCsv(item.TtsText)).Append(',');
            csv.Append(EscapeCsv(item.CurrentActingPrompt)).Append(',');
            csv.Append(EscapeCsv(item.Note)).Append(',');
            csv.Append(EscapeCsv(item.NewTtsText)).Append(',');
            csv.Append(EscapeCsv(item.NewActingPrompt)).AppendLine();
        }

        // UTF-8 with BOM so Excel / WPS opens Chinese text directly without mojibake
        File.WriteAllText(csvPath, csv.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        return new ReworkExportResult(exportDir, jsonPath, csvPath, items.Count);
    }

    public static string EscapeCsv(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        bool needsQuotes = value.IndexOfAny([',', '"', '\r', '\n']) >= 0;
        if (!needsQuotes) return value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }
}
