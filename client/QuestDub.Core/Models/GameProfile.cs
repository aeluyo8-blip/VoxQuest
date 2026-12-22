using System.Text.Json.Serialization;

namespace QuestDub.Core.Models;

public sealed class GameProfile
{
    [JsonPropertyName("schema_version")] public string SchemaVersion { get; set; } = "1.0";
    [JsonPropertyName("game_id")] public string GameId { get; set; } = "";
    [JsonPropertyName("display_name")] public Dictionary<string, string> DisplayName { get; set; } = new();
    [JsonPropertyName("process_names")] public List<string> ProcessNames { get; set; } = new();
    [JsonPropertyName("reference_resolution")] public int[] ReferenceResolution { get; set; } = [1920, 1080];
    [JsonPropertyName("capture")] public CaptureConfig Capture { get; set; } = new();
    [JsonPropertyName("gates")] public Dictionary<string, GateConfig> Gates { get; set; } = new();
    [JsonPropertyName("regions")] public Dictionary<string, RegionConfig> Regions { get; set; } = new();
    [JsonPropertyName("matching")] public MatchingConfig Matching { get; set; } = new();
}

public sealed class CaptureConfig
{
    [JsonPropertyName("preferred_backend")] public string PreferredBackend { get; set; } = "dxgi";
    [JsonPropertyName("fallback_backend")] public string FallbackBackend { get; set; } = "wgc";
    [JsonPropertyName("poll_interval_ms")] public int PollIntervalMs { get; set; } = 100;
}

public sealed class GateConfig
{
    [JsonPropertyName("rect")] public double[] Rect { get; set; } = [0, 0, 0, 0];
    [JsonPropertyName("type")] public string? Type { get; set; }
    [JsonPropertyName("expected_keywords")] public List<string>? ExpectedKeywords { get; set; }
    [JsonPropertyName("hsv_lower")] public int[]? HsvLower { get; set; }
    [JsonPropertyName("hsv_upper")] public int[]? HsvUpper { get; set; }
}

public sealed class RegionConfig
{
    [JsonPropertyName("enabled")] public bool Enabled { get; set; } = true;
    [JsonPropertyName("rect")] public double[] Rect { get; set; } = [0, 0, 0, 0];
    [JsonPropertyName("preprocess")] public string? Preprocess { get; set; }
    [JsonPropertyName("diff_mad_threshold")] public double DiffMadThreshold { get; set; } = 2.5;
}

public sealed class MatchingConfig
{
    [JsonPropertyName("min_prefix_chars")] public int MinPrefixChars { get; set; } = 5;
    [JsonPropertyName("min_prefix_ratio")] public double MinPrefixRatio { get; set; } = 0.80;
    [JsonPropertyName("lookahead_window")] public int LookaheadWindow { get; set; } = 12;
    [JsonPropertyName("skip_debounce_ms")] public int SkipDebounceMs { get; set; } = 150;
    [JsonPropertyName("fade_out_ms")] public int FadeOutMs { get; set; } = 20;
}
