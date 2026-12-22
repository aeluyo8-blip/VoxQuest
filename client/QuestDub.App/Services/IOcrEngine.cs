namespace QuestDub.App.Services;

public enum OcrPreprocessMode
{
    Raw,
    WhiteSubtitle,
    GoldSpeaker,
    WhiteOnDark,
    DarkOnLight
}

public static class OcrPreprocessModeParser
{
    public static OcrPreprocessMode Parse(string? name, OcrPreprocessMode fallback)
    {
        if (string.IsNullOrWhiteSpace(name)) return fallback;
        return name.Trim().ToLowerInvariant() switch
        {
            "raw" or "none" => OcrPreprocessMode.Raw,
            "stroke_halo_white" or "white_text_with_dark_stroke_mask" or "whitesubtitle" => OcrPreprocessMode.WhiteSubtitle,
            "gold_or_white_halo" or "gold_or_white_text_mask" or "goldspeaker" => OcrPreprocessMode.GoldSpeaker,
            "white_on_dark" or "whiteondark" => OcrPreprocessMode.WhiteOnDark,
            "dark_on_light" or "darkonlight" => OcrPreprocessMode.DarkOnLight,
            _ => fallback
        };
    }
}

public interface IOcrEngine
{
    bool IsAvailable { get; }
    string EngineName { get; }
    Task<string> RecognizeRoiAsync(CapturedFrame frame, double[] normRect, OcrPreprocessMode mode, CancellationToken ct = default);
}
