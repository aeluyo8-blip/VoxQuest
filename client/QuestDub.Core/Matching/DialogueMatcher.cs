using System.Text;
using System.Text.RegularExpressions;
using QuestDub.Core.Models;

namespace QuestDub.Core.Matching;

public sealed record MatchResult(DialogueLine Line, int LineIndex, double Score, bool IsLocalWindow, double Margin = 1.0, int QueryLength = 0);

public sealed partial class DialogueMatcher
{
    private const char NickSentinel = '\uE000';
    private readonly List<DialogueLine> _lines;
    private readonly string[] _normTargets;
    private readonly string[] _normSpeakers;
    private readonly Dictionary<string, int> _idToIndex;
    private readonly MatchingConfig _cfg;
    private int _cursorIndex = -1;

    [GeneratedRegex(@"<[^>]+>|#")]
    private static partial Regex HtmlTagRegex();

    [GeneratedRegex(@"\{[^}]+\}")]
    private static partial Regex PlaceholderRegex();

    public DialogueMatcher(QuestScript script, MatchingConfig? config = null)
    {
        _lines = script.Lines;
        _cfg = config ?? new MatchingConfig();
        _normTargets = new string[_lines.Count];
        _normSpeakers = new string[_lines.Count];
        _idToIndex = new Dictionary<string, int>(_lines.Count, StringComparer.Ordinal);
        for (int i = 0; i < _lines.Count; i++)
        {
            _idToIndex.TryAdd(_lines[i].Id, i);
            _normTargets[i] = NormalizeTargetWithSentinel(_lines[i].Text);
            _normSpeakers[i] = NormalizeQuery(_lines[i].Speaker);
        }
    }

    public int CursorIndex => _cursorIndex;
    public void ResetCursor() => _cursorIndex = -1;
    public void CommitCursor(int lineIndex)
    {
        if (lineIndex >= 0 && lineIndex < _lines.Count) _cursorIndex = lineIndex;
    }

    public static string NormalizeQuery(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var stripped = PlaceholderRegex().Replace(HtmlTagRegex().Replace(raw, string.Empty), string.Empty);
        var sb = new StringBuilder(stripped.Length);
        foreach (char c in stripped)
            if (char.IsLetterOrDigit(c)) sb.Append(FoldOcrConfusable(char.ToLowerInvariant(c)));
        return sb.ToString();
    }

    public static string NormalizeTargetWithSentinel(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var s = HtmlTagRegex().Replace(raw, string.Empty).Replace("{NICKNAME}", "\uE000", StringComparison.Ordinal);
        s = PlaceholderRegex().Replace(s, string.Empty);
        var sb = new StringBuilder(s.Length);
        foreach (char c in s)
            if (c == NickSentinel || char.IsLetterOrDigit(c))
                sb.Append(c == NickSentinel ? c : FoldOcrConfusable(char.ToLowerInvariant(c)));
        return sb.ToString();
    }

    /// <summary>
    /// 折叠 Windows.Media.Ocr (zh-Hans-CN) 在云游戏 H.264 压缩下高频混淆的形近字。
    /// </summary>
    private static char FoldOcrConfusable(char c) => c switch
    {
        '己' or '巳' => '已',
        '末' => '未',
        '曰' => '日',
        '囗' or '〇' => '口',
        '入' => '人',
        '士' => '土',
        '千' or '于' => '干',
        '太' => '大',
        '卖' => '买',
        _ => c
    };

    public MatchResult? Match(string ocrDialogue, string? ocrSpeaker = null)
    {
        var query = NormalizeQuery(ocrDialogue);
        if (query.Length < 2) return null;
        var normSpk = NormalizeQuery(ocrSpeaker ?? string.Empty);

        // Tier 1：局部邻近窗口（当前句 + 图结构 next_ids + 前向 lookahead_window）
        var bestLocal = FindBest(BuildLocalCandidates(), query, normSpk, isLocal: true);
        if (bestLocal is not null)
        {
            double req = query.Length < _cfg.MinPrefixChars ? 0.99 : _cfg.MinPrefixRatio;
            if (bestLocal.Score >= req) return bestLocal;
        }

        if (query.Length < _cfg.MinPrefixChars) return null;

        // Tier 2：狂点大跳前向窗口（仅在上一正确游标之后向后扫 80 句，避免全局误撞重句）
        if (_cursorIndex >= 0)
        {
            var bestForward = FindBest(BuildForwardJumpCandidates(80), query, normSpk, isLocal: true);
            double forwardThreshold = Math.Min(0.92, Math.Max(_cfg.MinPrefixRatio + 0.03, 0.84));
            if (bestForward is not null && bestForward.Score >= forwardThreshold)
                return bestForward;
        }

        // Tier 3：全局兜底（读档、中途接盘或跨任务切换时触发；角色名匹配时允许轻微云游戏 OCR 误差）
        var bestGlobal = FindBest(Enumerable.Range(0, _lines.Count), query, normSpk, isLocal: false);
        double globalThreshold = !string.IsNullOrEmpty(normSpk) ? 0.82 : 0.85;
        return bestGlobal is not null && bestGlobal.Score >= globalThreshold ? bestGlobal : null;
    }

    private IEnumerable<int> BuildForwardJumpCandidates(int jumpWindow)
    {
        int start = Math.Min(_lines.Count, _cursorIndex + _cfg.LookaheadWindow + 1);
        int end = Math.Min(_lines.Count, start + jumpWindow);
        for (int i = start; i < end; i++) yield return i;
    }
    private IEnumerable<int> BuildLocalCandidates()
    {
        var visited = new HashSet<int>();
        if (_cursorIndex >= 0 && _cursorIndex < _lines.Count)
        {
            if (visited.Add(_cursorIndex)) yield return _cursorIndex;
            foreach (var nextId in _lines[_cursorIndex].NextIds)
                if (_idToIndex.TryGetValue(nextId, out int idx) && visited.Add(idx)) yield return idx;
        }
        int start = Math.Max(0, _cursorIndex);
        int end = Math.Min(_lines.Count, start + _cfg.LookaheadWindow + 1);
        for (int i = start; i < end; i++)
            if (visited.Add(i)) yield return i;
    }

    private MatchResult? FindBest(IEnumerable<int> indices, string query, string normSpk, bool isLocal)
    {
        MatchResult? best = null;
        double secondScore = 0.0;
        int bestDist = int.MaxValue;
        foreach (int i in indices)
        {
            var target = _normTargets[i];
            if (target.Length == 0) continue;
            if (query.Length < _cfg.MinPrefixChars && target.Replace("\uE000", "").Length >= _cfg.MinPrefixChars)
                continue;

            double score = ComputeSimilarity(query.AsSpan(), target.AsSpan());
            if (!string.IsNullOrEmpty(normSpk) && !string.IsNullOrEmpty(_normSpeakers[i]))
            {
                if (_normSpeakers[i] == normSpk)
                    score = Math.Min(1.0, score + 0.05);
                else if (normSpk.Length >= 2 && PrefixSimilarity(normSpk.AsSpan(), _normSpeakers[i].AsSpan()) >= 0.66)
                    score = Math.Min(1.0, score + 0.03);
            }

            int dist = i >= _cursorIndex ? (i - _cursorIndex) : (100000 + Math.Abs(i - _cursorIndex));
            if (best is null || score > best.Score + 1e-6 || (Math.Abs(score - best.Score) <= 1e-6 && dist < bestDist))
            {
                if (best is not null && best.Line.Id != _lines[i].Id)
                    secondScore = Math.Max(secondScore, best.Score);
                best = new MatchResult(_lines[i], i, score, isLocal, 1.0, query.Length);
                bestDist = dist;
            }
            else if (best is not null && _lines[i].Id != best.Line.Id)
            {
                secondScore = Math.Max(secondScore, score);
            }
        }
        return best is null ? null : best with { Margin = Math.Max(0.0, best.Score - secondScore) };
    }

    private static double ComputeSimilarity(ReadOnlySpan<char> query, ReadOnlySpan<char> target)
    {
        int nickPos = target.IndexOf(NickSentinel);
        if (nickPos < 0) return PrefixSimilarity(query, target);

        var pre = target[..nickPos];
        var post = target[(nickPos + 1)..];
        if (pre.Length == 0 && post.Length == 0) return 0;

        if (pre.Length == 0)
        {
            double best = 0;
            int maxSkip = Math.Min(14, Math.Max(0, query.Length - 2));
            for (int skip = 1; skip <= maxSkip; skip++)
                best = Math.Max(best, PrefixSimilarity(query[skip..], post));
            return best;
        }
        if (query.Length <= pre.Length) return PrefixSimilarity(query, pre);

        double preScore = PrefixSimilarity(query[..pre.Length], pre);
        if (post.Length == 0) return preScore;
        if (preScore < 0.70) return preScore * 0.5;

        var rest = query[pre.Length..];
        double bestPost = 0;
        int maxNick = Math.Min(14, Math.Max(0, rest.Length - 1));
        for (int nickLen = 1; nickLen <= maxNick; nickLen++)
        {
            var rem = rest[nickLen..];
            if (rem.Length > 0) bestPost = Math.Max(bestPost, PrefixSimilarity(rem, post));
        }
        int postW = Math.Min(post.Length, rest.Length);
        return (preScore * pre.Length + bestPost * postW) / (pre.Length + postW);
    }

    private static double PrefixSimilarity(ReadOnlySpan<char> query, ReadOnlySpan<char> target)
    {
        int n = query.Length;
        int m = target.Length;
        if (n == 0 || m == 0) return 0;

        // 半全局前缀编辑距离：允许 OCR 漏字/多字导致前缀对齐偏移 ±4 字符，避免单字漏识被双重扣分
        int maxPrefix = Math.Min(m, n + 4);
        int minPrefix = Math.Max(1, Math.Min(m, n - 3));
        int bestDist = PrefixLevenshteinMin(query, target[..maxPrefix], minPrefix, maxPrefix, out int bestLen);
        int denom = Math.Max(n, bestLen);
        return denom == 0 ? 0 : Math.Max(0.0, 1.0 - (double)bestDist / denom);
    }

    private static int PrefixLevenshteinMin(ReadOnlySpan<char> a, ReadOnlySpan<char> b, int minJ, int maxJ, out int bestJ)
    {
        int n = a.Length, m = b.Length;
        Span<int> prev = m < 256 ? stackalloc int[m + 1] : new int[m + 1];
        Span<int> curr = m < 256 ? stackalloc int[m + 1] : new int[m + 1];
        for (int j = 0; j <= m; j++) prev[j] = j;
        for (int i = 1; i <= n; i++)
        {
            curr[0] = i;
            for (int j = 1; j <= m; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                curr[j] = Math.Min(Math.Min(prev[j] + 1, curr[j - 1] + 1), prev[j - 1] + cost);
            }
            curr.CopyTo(prev);
        }

        int lo = Math.Clamp(minJ, 1, m);
        int hi = Math.Clamp(maxJ, lo, m);
        int best = int.MaxValue;
        bestJ = lo;
        for (int j = lo; j <= hi; j++)
        {
            if (prev[j] < best)
            {
                best = prev[j];
                bestJ = j;
            }
        }
        return best;
    }
}
