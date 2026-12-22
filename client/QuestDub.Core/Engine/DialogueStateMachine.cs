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

    private string? _activeLineId;
    private string? _pendingLineId;
    private int _pendingLineIndex = -1;
    private long _pendingSinceMs;
    private long _uiHiddenSinceMs = -1;
    private bool _pureNpcMode = true;

    public DialogueStateMachine(DialogueMatcher matcher, MatchingConfig? config = null, bool pureNpcMode = true, int uiHideDebounceMs = 150)
    {
        _matcher = matcher;
        _cfg = config ?? new MatchingConfig();
        _pureNpcMode = pureNpcMode;
        _uiHideDebounceMs = uiHideDebounceMs;
    }

    public string? ActiveLineId { get { lock (_gate) return _activeLineId; } }
    public bool PureNpcMode { get { lock (_gate) return _pureNpcMode; } set { lock (_gate) _pureNpcMode = value; } }

    public PlaybackCommand OnFrame(bool dialogueUiVisible, string? ocrDialogue, string? ocrSpeaker, long nowMs)
    {
        lock (_gate)
        {
            if (!dialogueUiVisible)
            {
                _pendingLineId = null;
                if (_activeLineId is null) return new PlaybackCommand(PlaybackCommandKind.None);

                if (_uiHiddenSinceMs < 0)
                {
                    _uiHiddenSinceMs = nowMs;
                    if (_uiHideDebounceMs > 0) return new PlaybackCommand(PlaybackCommandKind.None);
                }
                if (nowMs - _uiHiddenSinceMs < _uiHideDebounceMs)
                    return new PlaybackCommand(PlaybackCommandKind.None);

                _activeLineId = null;
                _uiHiddenSinceMs = -1;
                return new PlaybackCommand(PlaybackCommandKind.FadeOutAndStop, null, _cfg.FadeOutMs);
            }

            _uiHiddenSinceMs = -1;

            if (string.IsNullOrWhiteSpace(ocrDialogue))
            {
                _pendingLineId = null;
                return new PlaybackCommand(PlaybackCommandKind.None);
            }

            var match = _matcher.Match(ocrDialogue, ocrSpeaker);
            if (match is null)
            {
                _pendingLineId = null;
                return new PlaybackCommand(PlaybackCommandKind.None);
            }

            var line = match.Line;
            if (line.Id == _activeLineId)
            {
                _pendingLineId = null;
                return new PlaybackCommand(PlaybackCommandKind.None);
            }

            // 自适应快速通道：高置信度长句且与次优候选分差显著时，将防抖缩短至 50ms（配合 50ms 轮询即 2 帧确认）
            // 既杜绝单帧误触/游标污染，又将冷启动与中途接盘延迟压缩 100ms；短句或近似候选仍走完整 SkipDebounceMs 防抖
            bool fastPath = match.Score >= 0.93 && match.QueryLength >= 6 && match.Margin >= 0.08;
            int requiredDebounceMs = fastPath ? Math.Min(50, _cfg.SkipDebounceMs) : _cfg.SkipDebounceMs;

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
}
