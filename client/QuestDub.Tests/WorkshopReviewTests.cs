using System.Text;
using System.Text.Json;
using QuestDub.Core.Models;
using QuestDub.Core.Workshop;
using Xunit;

namespace QuestDub.Tests;

public sealed class WorkshopReviewTests : IDisposable
{
    private readonly string _tempDir;

    public WorkshopReviewTests()
    {
        _tempDir = Path.Combine(AppContext.BaseDirectory, "_test_tmp", $"voxquest_ws_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private static QuestScript BuildSampleScript() => new()
    {
        GameId = "hypergryph.arknights",
        ChapterId = "1501",
        Title = "15-1 过去与现在的终点",
        Speakers = new Dictionary<string, SpeakerInfo>
        {
            ["坚强的感染者"] = new()
            {
                LineCount = 2,
                Skip = false,
                VoiceDesignPrompt = "清澈温柔而坚定的年轻女性声音"
            },
            ["疲惫的伤员"] = new()
            {
                LineCount = 1,
                Skip = false,
                VoiceDesignPrompt = "低沉沙哑的中年男性声音"
            }
        },
        Lines = new List<DialogueLine>
        {
            new()
            {
                Id = "ak_1501_0001",
                Speaker = "疲惫的伤员",
                QuestTitle = "15-1 过去与现在的终点",
                Text = "源石……这些该死的源石。",
                TtsText = "源石……这些该死的源石。",
                ActingPrompt = "疲惫、压抑"
            },
            new()
            {
                Id = "ak_1501_0002",
                Speaker = "坚强的感染者",
                QuestTitle = "15-1 过去与现在的终点",
                Text = "请不要叫我“孩子”，我已成年！",
                TtsText = "请不要叫我孩子，我已成年！",
                ActingPrompt = "倔强、认真"
            },
            new()
            {
                Id = "ak_1501_0003",
                Speaker = "坚强的感染者",
                QuestTitle = "15-1 过去与现在的终点",
                Text = "救赎从来不是毫无代价的。",
                TtsText = "救赎从来不是毫无代价的。",
                ActingPrompt = ""
            }
        }
    };

    [Fact]
    public void ReviewState_PersistsAndIsolatesByPack()
    {
        var statusA = new Dictionary<string, string>
        {
            ["ak_1501_0001"] = "pass",
            ["ak_1501_0002"] = "rework",
            ["ak_1501_0003"] = "pending" // 应被过滤
        };
        var notesA = new Dictionary<string, string>
        {
            ["ak_1501_0002"] = "尾音偏平，重音应落在「成年」上",
            ["ak_1501_0003"] = "   " // 空白备注应被过滤
        };

        WorkshopReviewService.SaveState(_tempDir, "hypergryph.arknights.ep15_1", statusA, notesA);
        WorkshopReviewService.SaveState(
            _tempDir,
            "hoyoverse.genshin_impact.ch10283",
            new Dictionary<string, string> { ["771420101"] = "rework" },
            new Dictionary<string, string> { ["771420101"] = "语速偏快" });

        var loadedA = WorkshopReviewService.LoadState(_tempDir, "hypergryph.arknights.ep15_1");
        Assert.Equal("pass", loadedA.StatusByLine["ak_1501_0001"]);
        Assert.Equal("rework", loadedA.StatusByLine["ak_1501_0002"]);
        Assert.False(loadedA.StatusByLine.ContainsKey("ak_1501_0003"));
        Assert.Equal("尾音偏平，重音应落在「成年」上", loadedA.NotesByLine["ak_1501_0002"]);
        Assert.False(loadedA.NotesByLine.ContainsKey("ak_1501_0003"));

        var loadedB = WorkshopReviewService.LoadState(_tempDir, "hoyoverse.genshin_impact.ch10283");
        Assert.Single(loadedB.StatusByLine);
        Assert.Equal("rework", loadedB.StatusByLine["771420101"]);

        // 确认磁盘文件中文未被转义为 \uXXXX
        string rawDisk = File.ReadAllText(
            WorkshopReviewService.GetReviewStatePath(_tempDir, "hypergryph.arknights.ep15_1"),
            Encoding.UTF8);
        Assert.Contains("尾音偏平", rawDisk);
        Assert.DoesNotContain("\\u5c3e", rawDisk);
    }

    [Fact]
    public void ExportReworkPackage_WritesReadableUtf8JsonAndExcelBomCsv()
    {
        var script = BuildSampleScript();
        var statuses = new Dictionary<string, string>
        {
            ["ak_1501_0001"] = "pass",
            ["ak_1501_0002"] = "rework"
        };
        var notes = new Dictionary<string, string>
        {
            ["ak_1501_0002"] = "含逗号,和\"双引号\"\n第二行说明"
        };

        var res = WorkshopReviewService.ExportReworkPackage(
            baseExportDir: _tempDir,
            packId: "hypergryph.arknights.ep15_1.zh-cn.qwen3",
            gameId: "hypergryph.arknights",
            packTitle: "明日方舟 15-1 过去与现在的终点",
            vpackPath: @"D:\Packs\arknights_15_1_v1.vpack",
            script: script,
            statusByLine: statuses,
            notesByLine: notes,
            utcNow: new DateTime(2026, 12, 22, 13, 30, 0, DateTimeKind.Utc));

        Assert.Equal(1, res.TotalRework);
        Assert.True(File.Exists(res.JsonPath));
        Assert.True(File.Exists(res.CsvPath));

        // 1. JSON 可读中文、schema v2.0、完整携带 vpack_path 与字段
        string rawJson = File.ReadAllText(res.JsonPath, Encoding.UTF8);
        Assert.Contains("坚强的感染者", rawJson);
        Assert.DoesNotContain("\\u575a", rawJson);

        using var doc = JsonDocument.Parse(rawJson);
        var root = doc.RootElement;
        Assert.Equal("2.0", root.GetProperty("schema_version").GetString());
        Assert.Equal(@"D:\Packs\arknights_15_1_v1.vpack", root.GetProperty("vpack_path").GetString());
        Assert.Equal(1, root.GetProperty("total_rework").GetInt32());
        var item = root.GetProperty("items")[0];
        Assert.Equal("ak_1501_0002", item.GetProperty("line_id").GetString());
        Assert.Equal("清澈温柔而坚定的年轻女性声音", item.GetProperty("voice_design_prompt").GetString());
        Assert.Equal("含逗号,和\"双引号\"\n第二行说明", item.GetProperty("note").GetString());

        // 2. CSV 必须带 UTF-8 BOM（Excel 打开中文不乱码），且正确 RFC4180 转义
        byte[] csvBytes = File.ReadAllBytes(res.CsvPath);
        Assert.True(csvBytes.Length >= 3);
        Assert.Equal(0xEF, csvBytes[0]);
        Assert.Equal(0xBB, csvBytes[1]);
        Assert.Equal(0xBF, csvBytes[2]);

        string csvText = Encoding.UTF8.GetString(csvBytes, 3, csvBytes.Length - 3);
        Assert.StartsWith("line_id,speaker,quest_title,text,tts_text,current_acting_prompt,review_note,new_tts_text,new_acting_prompt", csvText);
        Assert.Contains("ak_1501_0002,坚强的感染者", csvText);
        Assert.Contains("\"含逗号,和\"\"双引号\"\"\n第二行说明\"", csvText);
    }

    [Fact]
    public void ResolveDefaultExportRoot_PrefersRepoWorkspaceInDevMode()
    {
        string dev = WorkshopReviewService.ResolveDefaultExportRoot(@"D:\Workspace\genshin-quest-dub", @"C:\AppData\VoxQuest");
        Assert.Equal(Path.Combine(@"D:\Workspace\genshin-quest-dub", "workspace", "rework_exports"), dev);

        string prod = WorkshopReviewService.ResolveDefaultExportRoot(null, @"C:\AppData\VoxQuest");
        Assert.Equal(Path.Combine(@"C:\AppData\VoxQuest", "rework_exports"), prod);
    }
}
