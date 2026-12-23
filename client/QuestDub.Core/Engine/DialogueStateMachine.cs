using QuestDub.Core.Matching;
using QuestDub.Core.Models;

namespace QuestDub.Core.Engine;

public enum PlaybackCommandKind { None, PlayLine, FadeOutAndStop }

public sealed record PlaybackCommand(PlaybackCommandKind Kind, DialogueLine? Line = null, int FadeOutMs = 20);

/// <summary>
/// 线程安全、纯内存零垃圾对话状态机：
/// - 150ms UI 隐藏防抖（抗 1 帧闪烁/特效遮挡）
/// - 150ms 切句防抖（抗狂点与瞬时 OCR 误读）
/// - 仅在防抖确认后才 CommitCursor（根治游标污染）
/// - 同文本缓存短路（减少重复 OCR 匹配开销）
/// </summary>
public sealed class DialogueStateMachine
{
    private readonly object _gate = new();
    private readonly DialogueMatcher _matcher;
    private readonly MatchingConfig _cfg;
    private readonly int _uiHideDebounceMs;
    private readonly int _sessionLeaseMs;

    private string? _activeLineId;
    private string? _pendingLineId;
    private int _pendingLineIndex = -1;
    private long _pendingSinceMs;
    private long _uiHiddenSinceMs = -1;
    private long _sessionIdleSinceMs = -1;
    private bool _pureNpcMode = true;

    public DialogueStateMachine(
        DialogueMatcher matcher,
        MatchingConfig? config = null,
        bool pureNpcMode = true,
        int uiHideDebounceMs = 150,
        int sessionLeaseMs = 5000)
    {
        _matcher = matcher;
        _cfg = config ?? new MatchingConfig();
        _pureNpcMode = pureNpcMode;
        _uiHideDebounceMs = uiHideDebounceMs;
        _sessionLeaseMs = Math.Max(0, sessionLeaseMs);
    }

    public string? ActiveLineId { get { lock (_gate) return _activeLineId; } }
    public bool HasPending { get { lock (_gate) return _pendingLineId is not null; } }
    public bool PureNpcMode { get { lock (_gate) return _pureNpcMode; } set { lock (_gate) _pureNpcMode = value; } }

    public PlaybackCommand OnFrame(bool dialogueUiVisible, string? ocrDialogue, string? ocrSpeaker, long nowMs)
        => OnFrameCore(dialogueUiVisible, ocrDialogue, ocrSpeaker, nowMs, precomputedMatch: null, hasPrecomputedMatch: false);

    public PlaybackCommand OnFrame(bool dialogueUiVisible, string? ocrDialogue, string? ocrSpeaker, long nowMs, MatchResult? precomputedMatch)
        => OnFrameCore(dialogueUiVisible, ocrDialogue, ocrSpeaker, nowMs, precomputedMatch, hasPrecomputedMatch: true);

    private PlaybackCommand OnFrameCore(
        bool dialogueUiVisible,
        string? ocrDialogue,
        string? ocrSpeaker,
        long nowMs,
        MatchResult? precomputedMatch,
        bool hasPrecomputedMatch)
    {
        lock (_gate)
        {
            if (!dialogueUiVisible)
            {
                _pendingLineId = null;
                if (_activeLineId is null)
                {
                    if (_matcher.CursorIndex >= 0 && _sessionLeaseMs > 0)
                    {
                        if (_sessionIdleSinceMs < 0) _sessionIdleSinceMs = nowMs;
                        else if (nowMs - _sessionIdleSinceMs >= _sessionLeaseMs)
                        {
                            _matcher.ResetCursor();
                            _sessionIdleSinceMs = -1;
                        }
                    }
                    return new PlaybackCommand(PlaybackCommandKind.None);
                }

                if (_uiHiddenSinceMs < 0)
                {
                    _uiHiddenSinceMs = nowMs;
                    if (_uiHideDebounceMs > 0) return new PlaybackCommand(PlaybackCommandKind.None);
                }
                if (nowMs - _uiHiddenSinceMs < _uiHideDebounceMs)
                    return new PlaybackCommand(PlaybackCommandKind.None);

                _activeLineId = null;
                _uiHiddenSinceMs = -1;
                _sessionIdleSinceMs = nowMs;
                return new PlaybackCommand(PlaybackCommandKind.FadeOutAndStop, null, _cfg.FadeOutMs);
            }

            _uiHiddenSinceMs = -1;

            if (!hasPrecomputedMatch && string.IsNullOrWhiteSpace(ocrDialogue))
            {
                _pendingLineId = null;
                AdvanceIdleLeaseLocked(nowMs);
                return new PlaybackCommand(PlaybackCommandKind.None);
            }

            var match = hasPrecomputedMatch ? precomputedMatch : _matcher.Match(ocrDialogue!, ocrSpeaker);
            if (match is null)
            {
                _pendingLineId = null;
                AdvanceIdleLeaseLocked(nowMs);
                return new PlaybackCommand(PlaybackCommandKind.None);
            }

            _sessionIdleSinceMs = -1;

            var line = match.Line;
            if (line.Id == _activeLineId)
            {
                _pendingLineId = null;
                return new PlaybackCommand(PlaybackCommandKind.None);
            }

            // 自适应防抖：单字语气词强制走完整防抖；紧邻预期下一句的高置信句走 25ms 极速通道；
            // 其余高置信句走 35ms 快通；中等置信前缀走 75ms，兼顾零误触与跟手响应
            int requiredDebounceMs;
            if (match.IsSingleCharMatch)
                requiredDebounceMs = _cfg.SkipDebounceMs;
            else if (match.IsExpectedNext && match.Score >= 0.90 && match.QueryLength >= 4 && match.Margin >= 0.08)
                requiredDebounceMs = Math.Min(25, _cfg.SkipDebounceMs);
            else if (match.Score >= 0.90 && match.QueryLength >= 5 && match.Margin >= 0.08)
                requiredDebounceMs = Math.Min(35, _cfg.SkipDebounceMs);
            else if (match.Score >= 0.85 && match.QueryLength >= 4)
                requiredDebounceMs = Math.Min(75, _cfg.SkipDebounceMs);
            else
                requiredDebounceMs = _cfg.SkipDebounceMs;

            if (_pendingLineId != line.Id)
            {
                _pendingLineId = line.Id;
                _pendingLineIndex = match.LineIndex;
                _pendingSinceMs = nowMs;
                if (requiredDebounceMs > 0)
                    return new PlaybackCommand(PlaybackCommandKind.None);
            }

            if (nowMs - _pendingSinceMs < requiredDebounceMs)
                return new PlaybackCommand(PlaybackCommandKind.None);

            _activeLineId = line.Id;
            _matcher.CommitCursor(_pendingLineIndex);
            _pendingLineId = null;
            _pendingLineIndex = -1;

            if (_pureNpcMode && line.Skip)
                return new PlaybackCommand(PlaybackCommandKind.FadeOutAndStop, line, _cfg.FadeOutMs);

            return new PlaybackCommand(PlaybackCommandKind.PlayLine, line, _cfg.FadeOutMs);
        }
    }

    private void AdvanceIdleLeaseLocked(long nowMs)
    {
        if (_matcher.CursorIndex < 0 || _sessionLeaseMs <= 0) return;
        if (_sessionIdleSinceMs < 0)
        {
            _sessionIdleSinceMs = nowMs;
        }
        else if (nowMs - _sessionIdleSinceMs >= _sessionLeaseMs)
        {
            _matcher.ResetCursor();
            _activeLineId = null;
            _sessionIdleSinceMs = -1;
        }
    }
}
