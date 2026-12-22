namespace QuestDub.App.Services;

public enum OcrPreprocessMode
{
    Raw,
    WhiteSubtitle,
    GoldSpeaker
}

public interface IOcrEngine
{
    bool IsAvailable { get; }
    string EngineName { get; }
    Task<string> RecognizeRoiAsync(CapturedFrame frame, double[] normRect, OcrPreprocessMode mode, CancellationToken ct = default);
}
