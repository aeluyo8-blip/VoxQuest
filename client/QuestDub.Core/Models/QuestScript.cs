using System.Text.Json;
using System.Text.Json.Serialization;

namespace QuestDub.Core.Models;

/// <summary>
/// 兼容 JSON 整数与字符串的逻辑 ID 转换器（如原神 10283 与跨游戏 "act3_side_01"）。
/// </summary>
public sealed class FlexibleIdConverter : JsonConverter<string>
{
    public override string Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        return reader.TokenType switch
        {
            JsonTokenType.String => reader.GetString() ?? "",
            JsonTokenType.Number => reader.TryGetInt64(out long l) ? l.ToString() : reader.GetDouble().ToString(),
            JsonTokenType.Null => "",
            _ => throw new JsonException($"无法将 {reader.TokenType} 解析为逻辑 ID")
        };
    }

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value ?? "");
    }
}

public sealed class QuestScript
{
    [JsonPropertyName("schema_version")] public string SchemaVersion { get; set; } = "1.1";
    [JsonPropertyName("game_id")] public string GameId { get; set; } = "";
    [JsonPropertyName("chapter_id"), JsonConverter(typeof(FlexibleIdConverter))] public string ChapterId { get; set; } = "";
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("language")] public string Language { get; set; } = "zh-CN";
    [JsonPropertyName("speakers")] public Dictionary<string, SpeakerInfo> Speakers { get; set; } = new();
    [JsonPropertyName("lines")] public List<DialogueLine> Lines { get; set; } = new();
}

public sealed class SpeakerInfo
{
    [JsonPropertyName("line_count")] public int LineCount { get; set; }
    [JsonPropertyName("skip")] public bool Skip { get; set; }
    [JsonPropertyName("voice_design_prompt")] public string VoiceDesignPrompt { get; set; } = "";
    [JsonPropertyName("seed_text")] public string SeedText { get; set; } = "";
}

public sealed class DialogueLine
{
    [JsonPropertyName("id"), JsonConverter(typeof(FlexibleIdConverter))] public string Id { get; set; } = "";
    [JsonPropertyName("quest_id"), JsonConverter(typeof(FlexibleIdConverter))] public string QuestId { get; set; } = "";
    [JsonPropertyName("quest_title")] public string QuestTitle { get; set; } = "";
    [JsonPropertyName("speaker")] public string Speaker { get; set; } = "";
    [JsonPropertyName("text")] public string Text { get; set; } = "";
    [JsonPropertyName("tts_text")] public string? TtsText { get; set; }
    [JsonPropertyName("match_key")] public string MatchKey { get; set; } = "";
    [JsonPropertyName("next_ids")] public List<string> NextIds { get; set; } = new();
    [JsonPropertyName("acting_prompt")] public string? ActingPrompt { get; set; }
    [JsonPropertyName("skip")] public bool Skip { get; set; }
    [JsonPropertyName("audio")] public string? Audio { get; set; }
}
