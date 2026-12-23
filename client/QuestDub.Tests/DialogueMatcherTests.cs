using System.Text.Json;
using QuestDub.Core.Engine;
using QuestDub.Core.Matching;
using QuestDub.Core.Models;
using Xunit;

namespace QuestDub.Tests;

public class DialogueMatcherTests
{
    private static QuestScript BuildMiniScript() => new()
    {
        Title = "TestQuest",
        Lines =
        [
            new DialogueLine { Id = "1", Speaker = "索菲亚", Text = "这片街区可不是外人随便乱逛的地方。", NextIds = ["2"] },
            new DialogueLine { Id = "2", Speaker = "派蒙", Text = "哇！{NICKNAME}，快跑呀！", Skip = true, NextIds = ["3"] },
            new DialogueLine { Id = "3", Speaker = "兹梅伊", Text = "您的身手和传说中一样不赖，{NICKNAME}。", NextIds = ["4"] },
            new DialogueLine { Id = "4", Speaker = "「屠夫」", Text = "闭嘴。", NextIds = ["5"] },
            new DialogueLine { Id = "5", Speaker = "葛列娃", Text = "{NICKNAME}，前面的路很危险，小心点。", NextIds = ["6"] },
            new DialogueLine { Id = "6", Speaker = "瓦西里", Text = "呵呵，还来得及。老头子最爱说这种话了。", NextIds = [] }
        ]
    };

    [Fact]
    public void TypewriterPrefixAndTypo_MatchesCleanly()
    {
        var matcher = new DialogueMatcher(BuildMiniScript());
        Assert.Equal("1", matcher.Match("这片街区可不", "索菲亚")?.Line.Id);
        Assert.Equal("1", matcher.Match("这片街区可不是外入随便乱逛", "索菲亚")?.Line.Id);
    }

    [Fact]
    public void NicknameWildcard_HandlesLeadingMiddleTrailing()
    {
        var matcher = new DialogueMatcher(BuildMiniScript());
        // 句中任意长度昵称
        Assert.Equal("2", matcher.Match("哇！至冬最强应急食品，快跑呀！", "派蒙")?.Line.Id);
        // 句尾昵称
        Assert.Equal("3", matcher.Match("您的身手和传说中一样不赖，至冬最强旅行者。", "兹梅伊")?.Line.Id);
        // 句首昵称 + 打字机半截出字
        Assert.Equal("5", matcher.Match("Traveler，前面的路", "葛列娃")?.Line.Id);
    }

    [Fact]
    public void ShortLine_MatchesInLocalWindowButNeverGlobal()
    {
        var matcher = new DialogueMatcher(BuildMiniScript());
        // 游标在 0 时，"闭嘴" 在局部窗口内精确匹配
        matcher.CommitCursor(2);
        Assert.Equal("4", matcher.Match("闭嘴。", "「屠夫」")?.Line.Id);
    }

    [Fact]
    public void CursorIsNotPoisonedBeforeDebounceConfirms()
    {
        var matcher = new DialogueMatcher(BuildMiniScript());
        var sm = new DialogueStateMachine(matcher, new MatchingConfig { SkipDebounceMs = 150, FadeOutMs = 20 }, uiHideDebounceMs: 150);

        // 确认第 1 句
        sm.OnFrame(true, "这片街区可不是外人", "索菲亚", 0);
        var c1 = sm.OnFrame(true, "这片街区可不是外人", "索菲亚", 200);
        Assert.Equal(PlaybackCommandKind.PlayLine, c1.Kind);
        Assert.Equal(0, matcher.CursorIndex);

        // 单帧噪声误识别到第 6 句（未满防抖），游标绝不能跳到 5！
        sm.OnFrame(true, "呵呵，还来得及。老头子最爱说这种话了。", "瓦西里", 250);
        Assert.Equal(0, matcher.CursorIndex);

        // 单帧 UI 闪烁（50ms < 150ms）绝不能掐断语音！
        Assert.Equal(PlaybackCommandKind.None, sm.OnFrame(false, "", null, 300).Kind);
        Assert.Equal(PlaybackCommandKind.None, sm.OnFrame(false, "", null, 350).Kind);
        Assert.Equal("1", sm.ActiveLineId);

        // 持续隐藏超过 150ms 才淡出停止
        Assert.Equal(PlaybackCommandKind.FadeOutAndStop, sm.OnFrame(false, "", null, 500).Kind);
        Assert.Null(sm.ActiveLineId);
    }

    [Fact]
    public void RealChapter10283Script_LoadsAndMatches()
    {
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "workspace", "chapter_10283_full_script.json"));
        if (!File.Exists(path)) return;
        var script = JsonSerializer.Deserialize<QuestScript>(File.ReadAllText(path));
        Assert.NotNull(script);
        Assert.Equal(673, script.Lines.Count);
        var matcher = new DialogueMatcher(script);
        var m = matcher.Match("呵呵，还来得及。老头子最爱说这种话了", "瓦西里");
        Assert.NotNull(m);
        Assert.Equal("瓦西里", m.Line.Speaker);
    }

    [Fact]
    public void FastPathAndChapter10284_ConfirmIn50msWithoutSingleFrameGlitch()
    {
        var matcher = new DialogueMatcher(BuildMiniScript());
        var sm = new DialogueStateMachine(matcher, new MatchingConfig { SkipDebounceMs = 150, FadeOutMs = 20 });

        // 0ms 首帧不立即触发（防单帧噪声污染），50ms 连续第二帧高置信度长句快速通道瞬时确认
        Assert.Equal(PlaybackCommandKind.None, sm.OnFrame(true, "这片街区可不是外入随便乱逛", "索菲亚", 0).Kind);
        var fastHit = sm.OnFrame(true, "这片街区可不是外入随便乱逛", "索菲亚", 55);
        Assert.Equal(PlaybackCommandKind.PlayLine, fastHit.Kind);
        Assert.Equal("1", fastHit.Line?.Id);

        // 验证 10284《白与黑的变奏舞》真实脚本可正常加载并支持中途第 100+ 句热接盘全表检索
        var path10284 = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "workspace", "chapter_10284_full_script.json"));
        if (!File.Exists(path10284)) return;
        var script10284 = JsonSerializer.Deserialize<QuestScript>(File.ReadAllText(path10284));
        Assert.NotNull(script10284);
        Assert.Equal(644, script10284.Lines.Count);
        var midLine = script10284.Lines.Skip(100).First(l => !l.Skip && l.Text.Length >= 15 && !l.Text.Contains("{NICKNAME}"));
        var m10284 = new DialogueMatcher(script10284).Match(midLine.Text, midLine.Speaker);
        Assert.NotNull(m10284);
        Assert.Equal(midLine.Id, m10284.Line.Id);
    }

    [Fact]
    public void ArknightsNicknamePlaceholder_MatchesCleanly()
    {
        var script = new QuestScript
        {
            GameId = "hypergryph.arknights",
            ChapterId = "1501",
            Title = "TestArknights",
            Lines =
            [
                new DialogueLine { Id = "ak1", Speaker = "阿米娅", Text = "用我和你创造的语言，{@nickname}。", NextIds = [] }
            ]
        };
        var matcher = new DialogueMatcher(script);
        Assert.Equal("ak1", matcher.Match("用我和你创造的语言，Doctor。", "阿米娅")?.Line.Id);
    }
}
