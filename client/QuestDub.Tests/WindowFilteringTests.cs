using System.Text.Json;
using QuestDub.Core.Capture;
using QuestDub.Core.Models;
using Xunit;

namespace QuestDub.Tests;

public class WindowFilteringTests
{
    [Fact]
    public void ShouldIncludeWindow_LiveMuMuAndMaaSnapshot_KeepsOnlyRealGameViewport()
    {
        const int selfPid = 4440;
        var maa = new RawWindowCandidate(0x90D54, 35568, "MAA", "MAA - MuMu 模拟器 (16384)", true, false, 0x40108, 0, 160, 28, 160, 28);
        var mumuOverlay = new RawWindowCandidate(0x90576, 58024, "MuMuNxDevice", "MuMuNxDevice", true, false, 0x800A0, 0, 1090, 613, 1090, 613);
        var mumuReal = new RawWindowCandidate(0x4720CB2, 58024, "MuMuNxDevice", "MuMu安卓设备", true, false, 0x100, 0, 1090, 653, 1090, 653);
        var mumuMainShadow = new RawWindowCandidate(0xB50C8C, 25436, "MuMuNxMain", "MuMu模拟器", true, false, 0x800A0, 0, 860, 580, 860, 580);
        var mumuMainTiny = new RawWindowCandidate(0x2650216, 25436, "MuMuNxMain", "MuMu模拟器", true, false, 0x100, 0, 152, 24, 152, 24);
        var selfWin = new RawWindowCandidate(0x551296, selfPid, "VoxQuest", "VoxQuest 声途", true, false, 0x100, 0, 1080, 650, 1080, 650);

        Assert.False(WindowFiltering.ShouldIncludeWindow(maa, selfPid));
        Assert.False(WindowFiltering.ShouldIncludeWindow(mumuOverlay, selfPid));
        Assert.True(WindowFiltering.ShouldIncludeWindow(mumuReal, selfPid));
        Assert.False(WindowFiltering.ShouldIncludeWindow(mumuMainShadow, selfPid));
        Assert.False(WindowFiltering.ShouldIncludeWindow(mumuMainTiny, selfPid));
        Assert.False(WindowFiltering.ShouldIncludeWindow(selfWin, selfPid));
    }

    [Fact]
    public void ShouldIncludeWindow_IndividualFlagsAndBounds()
    {
        var baseWin = new RawWindowCandidate(1, 100, "GenshinImpact", "原神", true, false, 0x100, 0, 1280, 720, 1280, 720);
        Assert.True(WindowFiltering.ShouldIncludeWindow(baseWin, 999));

        // WS_EX_LAYERED alone (0x80000) must NOT be excluded (Qt/Electron/Chromium compatibility)
        Assert.True(WindowFiltering.ShouldIncludeWindow(baseWin with { ExStyle = 0x80000 }, 999));

        // Individual excluded ExStyles
        Assert.False(WindowFiltering.ShouldIncludeWindow(baseWin with { ExStyle = WindowFiltering.WS_EX_TOOLWINDOW }, 999));
        Assert.False(WindowFiltering.ShouldIncludeWindow(baseWin with { ExStyle = WindowFiltering.WS_EX_TRANSPARENT }, 999));
        Assert.False(WindowFiltering.ShouldIncludeWindow(baseWin with { ExStyle = WindowFiltering.WS_EX_NOACTIVATE }, 999));

        // DWM cloaked
        Assert.False(WindowFiltering.ShouldIncludeWindow(baseWin with { DwmCloaked = 1 }, 999));
        Assert.False(WindowFiltering.ShouldIncludeWindow(baseWin with { DwmCloaked = 2 }, 999));

        // Size boundary
        Assert.False(WindowFiltering.ShouldIncludeWindow(baseWin with { ClientWidth = 199, ClientHeight = 150 }, 999));
        Assert.False(WindowFiltering.ShouldIncludeWindow(baseWin with { ClientWidth = 200, ClientHeight = 149 }, 999));
        Assert.True(WindowFiltering.ShouldIncludeWindow(baseWin with { ClientWidth = 200, ClientHeight = 150 }, 999));

        // Iconic window uses normal size
        Assert.True(WindowFiltering.ShouldIncludeWindow(baseWin with { IsIconic = true, ClientWidth = 0, ClientHeight = 0, NormalWidth = 1090, NormalHeight = 653 }, 999));
        Assert.False(WindowFiltering.ShouldIncludeWindow(baseWin with { IsIconic = true, ClientWidth = 0, ClientHeight = 0, NormalWidth = 160, NormalHeight = 28 }, 999));
    }

    [Fact]
    public void ComputeRankTier_ActiveProfileBeatsTitleSimulatorAndOtherProfiles()
    {
        var active = WindowFiltering.BuildNormalizedProcessSet(["MuMuNxDevice.exe", "Arknights.exe"]);
        var all = WindowFiltering.BuildNormalizedProcessSet(["MuMuNxDevice.exe", "YuanShen.exe", "StarRail.exe"]);

        int tierMumu = WindowFiltering.ComputeRankTier("MuMuNxDevice", "MuMu安卓设备", active, all);
        int tierOther = WindowFiltering.ComputeRankTier("StarRail", "崩坏：星穹铁道", active, all);
        int tierLauncher = WindowFiltering.ComputeRankTier("MuMuNxMain", "MuMu模拟器", active, all);
        int tierMaa = WindowFiltering.ComputeRankTier("MAA", "MAA - MuMu 模拟器", active, all);

        Assert.Equal(2, tierMumu);
        Assert.Equal(1, tierOther);
        Assert.Equal(0, tierLauncher);
        Assert.Equal(0, tierMaa);
    }

    [Fact]
    public void AnalyzeFrameLuma_DetectsBlackVsNormalFrames()
    {
        int w = 64, h = 64;
        byte[] black = new byte[w * h * 4];
        var blackStats = WindowFiltering.AnalyzeFrameLuma(black, w, h, step: 4);
        Assert.True(blackStats.IsNearBlack);
        Assert.Equal(0, blackStats.MeanLuma);

        byte[] bright = new byte[w * h * 4];
        for (int i = 0; i < bright.Length; i += 4)
        {
            bright[i] = 120;
            bright[i + 1] = 120;
            bright[i + 2] = 120;
            bright[i + 3] = 255;
        }
        var brightStats = WindowFiltering.AnalyzeFrameLuma(bright, w, h, step: 4);
        Assert.False(brightStats.IsNearBlack);
        Assert.True(brightStats.MeanLuma > 100);
    }

    [Fact]
    public void ArknightsProfile_ContainsMuMuNxDeviceAndCalibratedRois()
    {
        string? dir = AppContext.BaseDirectory;
        string? profilePath = null;
        while (dir is not null)
        {
            string candidate = Path.Combine(dir, "profiles", "hypergryph.arknights.json");
            if (File.Exists(candidate))
            {
                profilePath = candidate;
                break;
            }
            dir = Directory.GetParent(dir)?.FullName;
        }
        Assert.NotNull(profilePath);

        var profile = JsonSerializer.Deserialize<GameProfile>(File.ReadAllText(profilePath!));
        Assert.NotNull(profile);
        Assert.Contains("MuMuNxDevice.exe", profile!.ProcessNames);
        Assert.DoesNotContain("MuMuNxMain.exe", profile.ProcessNames);

        var spk = profile.Regions["speaker"].Rect;
        var dlg = profile.Regions["dialogue"].Rect;

        // Speaker must cover live windowed (0.145..0.258, 0.872..0.907) and fullscreen (0.864..0.901)
        Assert.True(spk[0] <= 0.145 && spk[0] + spk[2] >= 0.258);
        Assert.True(spk[1] <= 0.864 && spk[1] + spk[3] >= 0.907);

        // Dialogue must cover 2-line (0.301..0.856, 0.877..0.947) and 3-line (~0.975) + fullscreen (0.869..0.973)
        Assert.True(dlg[0] <= 0.301 && dlg[0] + dlg[2] >= 0.856);
        Assert.True(dlg[1] <= 0.869 && dlg[1] + dlg[3] >= 0.975);

        // No horizontal overlap between speaker and dialogue
        Assert.True(spk[0] + spk[2] <= dlg[0]);
    }
}
