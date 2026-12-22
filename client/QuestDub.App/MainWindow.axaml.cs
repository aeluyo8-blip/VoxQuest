using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using QuestDub.App.Services;
using QuestDub.Core.Engine;
using QuestDub.Core.Matching;
using QuestDub.Core.Models;
using QuestDub.Core.Profiles;

namespace QuestDub.App;

public sealed record WsLineItem(int Index, DialogueLine Line, bool HasAudio, string ReviewStatus)
{
    public override string ToString()
    {
        string mark = ReviewStatus switch
        {
            "pass" => "✓",
            "rework" => "✕",
            _ => HasAudio ? "●" : "○"
        };
        string preview = Line.Text.Length > 30 ? Line.Text[..30] + "…" : Line.Text;
        return $"{mark} #{Index + 1:D3} {Line.Speaker}：{preview}";
    }
}

public sealed record WsSourceOption(bool IsLocal, string? PackId, string Label)
{
    public override string ToString() => Label;
}

public sealed record WsSpeakerItem(string Name, int Voiced, int Total, int Rework)
{
    public override string ToString()
    {
        if (Name == "全部角色") return $"全部角色 ({Voiced}/{Total})";
        string rw = Rework > 0 ? $" [重配{Rework}]" : "";
        return $"{Name}  {Voiced}/{Total}{rw}";
    }
}

public sealed record SpeedPresetOption(float Speed, string Label)
{
    public override string ToString() => Label;
}

public partial class MainWindow : Window
{
    private readonly PackLibraryService _library = new();
    private readonly VPackLoader _devLoader = new();
    private readonly AudioPlayerService _audio = new();
    private readonly WindowCaptureService _capture = new();
    private readonly IOcrEngine _ocr = new WindowsOcrService();
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private static readonly SpeedPresetOption[] SpeedPresets =
    [
        new(0.50f, "0.5x 慢速"),
        new(0.75f, "0.75x 稍慢"),
        new(1.00f, "1.0x 原速"),
        new(1.15f, "1.15x 自动推荐"),
        new(1.25f, "1.25x 稍快"),
        new(1.50f, "1.5x 快速"),
        new(2.00f, "2.0x 二倍速"),
        new(2.50f, "2.5x 极速"),
        new(3.00f, "3.0x 三倍速"),
    ];
    private bool _suppressSpeedSelection;

    private ProfileRegistry _profiles = new();
    private GameProfile _profile = new();
    private string? _selectedPackId;
    private string _activeTab = "player";
    private bool _diagOpen;
    private bool _isClosed;
    private long _playSeq;
    private CancellationTokenSource? _prefetchCts;

    // 自动检测游戏窗口
    private WindowTarget? _detectedWindow;
    private WindowTarget? _manualWindow;
    private CancellationTokenSource? _detectorCts;
    private CancellationTokenSource? _captureCts;
    private volatile bool _autoOcrEnabled = true;
    private volatile bool _requireArrowGate = false;
    private volatile bool _autoMuteOnBlur = true;
    private volatile bool _pureNpc = true;
    private bool _isMutedByBlur;
    private int _blurMissStreak;

    // 多包上下文粘性
    private string? _stickyPackId;
    private long _stickyUntilMs;

    // 创作者试音工坊状态
    private bool _wsUseLocal = true;
    private string? _wsSelectedPackId;
    private string _wsFilter = "all";
    private string _wsSelectedSpeaker = "全部角色";
    private bool _wsSuppressSelection;
    private List<WsSourceOption> _wsSources = new();
    private List<WsLineItem> _wsAllLines = new();
    private List<WsLineItem> _wsFilteredLines = new();
    private readonly Dictionary<string, string> _reviewStatus = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _reviewNotes = new(StringComparer.Ordinal);
    private DialogueMatcher? _devMatcher;
    private DialogueStateMachine? _devStateMachine;
    private int _simCursor;

    public MainWindow()
    {
        InitializeComponent();
        LoadGameProfile();
        ApplySavedConfig();
        TxtPacksDir.Text = _library.PacksDir;
        ToolTip.SetTip(TxtPacksDir, _library.PacksDir);
        TxtDiagEngine.Text = $"OCR 引擎：{_ocr.EngineName}";

        WireEvents();
        ScanPacksAndRefresh();
        LoadDevWorkspace();
        StartGameDetectorLoop();
    }

    private void LoadGameProfile()
    {
        try
        {
            string localProfilesDir = Path.Combine(AppContext.BaseDirectory, "profiles");
            if (Directory.Exists(localProfilesDir))
            {
                var reg = ProfileRegistry.LoadFromDirectory(localProfilesDir);
                if (reg.Profiles.Count > 0)
                {
                    _profiles = reg;
                    _profile = _profiles.Resolve(null);
                    return;
                }
            }
            string? repo = FindRepoRoot();
            if (repo is not null)
            {
                string repoProfilesDir = Path.Combine(repo, "profiles");
                var reg = ProfileRegistry.LoadFromDirectory(repoProfilesDir);
                if (reg.Profiles.Count > 0)
                {
                    _profiles = reg;
                    _profile = _profiles.Resolve(null);
                    return;
                }
            }
        }
        catch { }
        _profile = _profiles.Resolve(null);
    }

    private void SyncActiveProfileFromEnabledPacks()
    {
        string? gameId = _library.Packs.FirstOrDefault(p => p.Enabled)?.Manifest.GameId
                         ?? _library.Packs.FirstOrDefault(p => p.Manifest.PackId == _selectedPackId)?.Manifest.GameId
                         ?? _library.Packs.FirstOrDefault()?.Manifest.GameId;
        var next = _profiles.Resolve(gameId);
        if (!string.Equals(_profile.GameId, next.GameId, StringComparison.OrdinalIgnoreCase))
        {
            bool wasRunning = _captureCts is not null;
            _profile = next;
            string display = next.DisplayName.TryGetValue("zh-CN", out var zh) ? zh : next.GameId;
            AddLiveLog($"已自动切换游戏识别配置：《{display}》（{next.GameId}）。", "highlight");
            if (wasRunning)
            {
                StopDubbing();
                AddLiveLog("游戏识别配置已变更，已自动暂停配音，请重新点击「开始配音」以生效新配置。", "warn");
            }
        }
    }

    private void InitPlaybackSpeedUi(float savedSpeed)
    {
        _suppressSpeedSelection = true;
        try
        {
            CmbPlaybackSpeed.ItemsSource = SpeedPresets;
            int bestIdx = 2; // 默认 1.0x
            float bestDiff = float.MaxValue;
            for (int i = 0; i < SpeedPresets.Length; i++)
            {
                float d = Math.Abs(SpeedPresets[i].Speed - savedSpeed);
                if (d < bestDiff)
                {
                    bestDiff = d;
                    bestIdx = i;
                }
            }
            CmbPlaybackSpeed.SelectedIndex = bestIdx;
            _audio.PlaybackSpeed = SpeedPresets[bestIdx].Speed;
        }
        finally
        {
            _suppressSpeedSelection = false;
        }
    }

    private void ApplyPlaybackSpeed(float speed, bool logChange)
    {
        float clamped = Math.Clamp(speed, 0.25f, 3.0f);
        _audio.PlaybackSpeed = clamped;
        _library.Config.PlaybackSpeed = clamped;
        _library.SaveConfig();
        if (logChange)
            AddLiveLog($"播放倍速已调整为 {clamped:0.##}x（变速不变调）", "highlight");
    }

    private void ApplySavedConfig()
    {
        var cfg = _library.Config;
        _pureNpc = cfg.PureNpc;
        _autoMuteOnBlur = cfg.AutoMuteOnBlur;
        _audio.Volume = (float)Math.Clamp(cfg.Volume, 0.0, 1.0);
        _audio.PlaybackSpeed = (float)Math.Clamp(cfg.PlaybackSpeed <= 0 ? 1.0 : cfg.PlaybackSpeed, 0.25, 3.0);

        SldVolume.Value = _audio.Volume;
        TxtVolumePct.Text = $"{Math.Round(_audio.Volume * 100):F0}%";
        InitPlaybackSpeedUi(_audio.PlaybackSpeed);
        SwPureNpc.IsChecked = _pureNpc;
        SwAutoMute.IsChecked = _autoMuteOnBlur;
        SwCreatorMode.IsChecked = cfg.CreatorMode;
        ApplyTheme(cfg.Theme);
        ApplyCreatorModeUi(cfg.CreatorMode);
    }

    private void WireEvents()
    {
        // 顶部导航
        NavPlayer.Click += (_, _) => SwitchTab("player");
        NavLibrary.Click += (_, _) => SwitchTab("library");
        NavWorkshop.Click += (_, _) => SwitchTab("workshop");
        NavSettings.Click += (_, _) => SwitchTab("settings");

        // 创作者模式 & 诊断抽屉
        SwCreatorMode.IsCheckedChanged += (_, _) =>
        {
            bool on = SwCreatorMode.IsChecked == true;
            _library.Config.CreatorMode = on;
            _library.SaveConfig();
            ApplyCreatorModeUi(on);
        };
        BtnDiagToggle.Click += (_, _) => ToggleDiagDrawer();
        BtnCloseDiag.Click += (_, _) => { _diagOpen = false; DiagDrawer.IsVisible = false; };

        // 拖拽导入 (.vpack / .zip)
        RootDropHost.AddHandler(DragDrop.DragOverEvent, OnDragOver);
        RootDropHost.AddHandler(DragDrop.DragLeaveEvent, OnDragLeave);
        RootDropHost.AddHandler(DragDrop.DropEvent, OnDrop);

        // 玩家主页控件
        BtnEmptyImport.Click += async (_, _) => await PickAndImportFilesAsync();
        BtnImportPack.Click += async (_, _) => await PickAndImportFilesAsync();
        BtnLibImport.Click += async (_, _) => await PickAndImportFilesAsync();

        ChkSelectAllPacks.IsCheckedChanged += (_, _) =>
        {
            if (ChkSelectAllPacks.IsChecked is not bool check) return;
            foreach (var p in _library.Packs) p.Enabled = check;
            if (!check && _captureCts is not null) StopDubbing();
            _library.SaveConfig();
            RenderPlayerView();
            RenderLibraryView();
        };

        BtnMainCta.Click += (_, _) => ToggleDubbing();

        BtnManualWindow.Click += (_, _) =>
        {
            PanelManualWindow.IsVisible = !PanelManualWindow.IsVisible;
            if (PanelManualWindow.IsVisible) RefreshManualWindowList();
        };
        BtnRefreshWin.Click += (_, _) => RefreshManualWindowList();
        BtnClearManualWin.Click += (_, _) =>
        {
            _manualWindow = null;
            PanelManualWindow.IsVisible = false;
            UpdateGameConnectionUi();
            AddLiveLog("已恢复自动检测游戏窗口。");
        };
        CmbManualWindows.SelectionChanged += (_, _) =>
        {
            if (CmbManualWindows.SelectedItem is WindowTarget wt)
            {
                _manualWindow = wt;
                UpdateGameConnectionUi();
                AddLiveLog($"已手动锁定窗口：{wt.Title}", "highlight");
            }
        };

        SldVolume.PropertyChanged += (_, e) =>
        {
            if (e.Property != Slider.ValueProperty) return;
            _audio.Volume = (float)SldVolume.Value;
            TxtVolumePct.Text = $"{Math.Round(_audio.Volume * 100):F0}%";
            _library.Config.Volume = _audio.Volume;
            _library.SaveConfig();
        };
        BtnTestTone.Click += (_, _) => _audio.PlayTestTone();

        CmbPlaybackSpeed.SelectionChanged += (_, _) =>
        {
            if (_suppressSpeedSelection) return;
            if (CmbPlaybackSpeed.SelectedItem is SpeedPresetOption opt)
                ApplyPlaybackSpeed(opt.Speed, logChange: true);
        };
        BtnSpeedCycle.Click += (_, _) =>
        {
            int idx = CmbPlaybackSpeed.SelectedIndex;
            int nextIdx = (idx + 1) % SpeedPresets.Length;
            CmbPlaybackSpeed.SelectedIndex = nextIdx;
        };

        SwPureNpc.IsCheckedChanged += (_, _) =>
        {
            _pureNpc = SwPureNpc.IsChecked == true;
            _library.Config.PureNpc = _pureNpc;
            _library.SaveConfig();
            foreach (var p in _library.Packs)
                if (p.StateMachine is not null) p.StateMachine.PureNpcMode = _pureNpc;
            if (_devStateMachine is not null) _devStateMachine.PureNpcMode = _pureNpc;
        };

        SwAutoMute.IsCheckedChanged += (_, _) =>
        {
            _autoMuteOnBlur = SwAutoMute.IsChecked == true;
            _library.Config.AutoMuteOnBlur = _autoMuteOnBlur;
            _library.SaveConfig();
        };

        BtnClearLiveLog.Click += (_, _) => LiveLogPanel.Children.Clear();

        // 创作者试音工坊
        CmbWsPack.SelectionChanged += (_, _) =>
        {
            if (_wsSuppressSelection) return;
            if (CmbWsPack.SelectedItem is WsSourceOption opt)
            {
                _wsUseLocal = opt.IsLocal;
                _wsSelectedPackId = opt.PackId;
                _wsSelectedSpeaker = "全部角色";
                RefreshWorkshopSourceUi();
            }
        };
        BtnWsImport.Click += async (_, _) => await PickAndImportFilesAsync();
        BtnWsRefresh.Click += (_, _) => { LoadDevWorkspace(); RefreshWorkshopSourceUi(); };
        BtnWsFilterAll.Click += (_, _) => { _wsFilter = "all"; UpdateWsFilterChips(); RenderWorkshopLines(); };
        BtnWsFilterAudio.Click += (_, _) => { _wsFilter = "audio"; UpdateWsFilterChips(); RenderWorkshopLines(); };
        BtnWsFilterRework.Click += (_, _) => { _wsFilter = "rework"; UpdateWsFilterChips(); RenderWorkshopLines(); };
        TxtWsSearch.TextChanged += (_, _) => RenderWorkshopLines();

        LstWsSpeakers.SelectionChanged += (_, _) =>
        {
            if (_wsSuppressSelection) return;
            if (LstWsSpeakers.SelectedItem is WsSpeakerItem sp)
            {
                _wsSelectedSpeaker = sp.Name;
                RenderWorkshopLines();
            }
        };
        LstWsLines.SelectionChanged += (_, _) =>
        {
            if (_wsSuppressSelection) return;
            OnWorkshopLineSelected(autoPlay: true);
        };
        BtnWsPlay.Click += (_, _) => OnWorkshopLineSelected(autoPlay: true);
        BtnWsStop.Click += (_, _) => _audio.FadeOutAndStop(_profile.Matching.FadeOutMs);
        BtnWsNext.Click += (_, _) => StepWorkshopNext();
        BtnWsMarkPass.Click += (_, _) => MarkCurrentWorkshopLine("pass");
        BtnWsMarkRework.Click += (_, _) => MarkCurrentWorkshopLine("rework");
        BtnWsMarkUndo.Click += (_, _) => MarkCurrentWorkshopLine("pending");
        TxtWsNote.TextChanged += (_, _) =>
        {
            if (LstWsLines.SelectedItem is WsLineItem item)
                _reviewNotes[item.Line.Id] = TxtWsNote.Text ?? "";
        };
        BtnExportRework.Click += (_, _) => ExportReworkList();

        // 诊断抽屉控件
        ChkRequireArrowGate.IsCheckedChanged += (_, _) => _requireArrowGate = ChkRequireArrowGate.IsChecked == true;
        BtnInjectOcr.Click += (_, _) => InjectSimulatedOcr(TxtSimOcr.Text ?? "", null);
        BtnSimStep.Click += (_, _) => StepSimulatedDialogue();
        BtnSimRapid.Click += (_, _) => RunRapidClickTest();
        BtnSimHideUi.Click += (_, _) => RunHideUiTest();

        // 设置页
        BtnThemeLight.Click += (_, _) => { ApplyTheme("Light"); _library.Config.Theme = "Light"; _library.SaveConfig(); };
        BtnThemeDark.Click += (_, _) => { ApplyTheme("Dark"); _library.Config.Theme = "Dark"; _library.SaveConfig(); };
        BtnOpenPacksDir.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe", _library.PacksDir) { UseShellExecute = true }); }
            catch { }
        };

        // 快捷键（使用 Tunnel 路由，确保按钮/列表聚焦时 Ctrl+Shift+D 与 F12 始终生效）
        AddHandler(KeyDownEvent, OnWindowKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);

        Closed += (_, _) =>
        {
            _isClosed = true;
            StopDubbing();
            try { _detectorCts?.Cancel(); _detectorCts?.Dispose(); } catch { }
            _capture.Dispose();
            _audio.Dispose();
            _devLoader.Dispose();
        };
    }

    // ==================== 导航、主题与快捷键 ====================

    private void SwitchTab(string tab)
    {
        _activeTab = tab;
        ViewPlayer.IsVisible = tab == "player";
        ViewLibrary.IsVisible = tab == "library";
        ViewWorkshop.IsVisible = tab == "workshop";
        ViewSettings.IsVisible = tab == "settings";

        NavPlayer.Classes.Set("active", tab == "player");
        NavLibrary.Classes.Set("active", tab == "library");
        NavWorkshop.Classes.Set("active", tab == "workshop");
        NavSettings.Classes.Set("active", tab == "settings");

        if (tab == "library") RenderLibraryView();
        if (tab == "workshop") RefreshWorkshopSourceUi();
    }

    private void ApplyCreatorModeUi(bool on)
    {
        NavWorkshop.IsVisible = on;
        BtnDiagToggle.IsVisible = on;
        if (!on)
        {
            _diagOpen = false;
            DiagDrawer.IsVisible = false;
            if (_activeTab == "workshop") SwitchTab("player");
        }
    }

    private void ToggleDiagDrawer()
    {
        if (SwCreatorMode.IsChecked != true) return;
        _diagOpen = !_diagOpen;
        DiagDrawer.IsVisible = _diagOpen;
    }

    private void ApplyTheme(string theme)
    {
        bool isDark = string.Equals(theme, "Dark", StringComparison.OrdinalIgnoreCase);
        var variant = isDark ? ThemeVariant.Dark : ThemeVariant.Light;
        if (Application.Current is not null)
            Application.Current.RequestedThemeVariant = variant;
        RequestedThemeVariant = variant;

        BtnThemeLight.Classes.Set("active", !isDark);
        BtnThemeDark.Classes.Set("active", isDark);
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.KeyModifiers.HasFlag(KeyModifiers.Shift) && e.Key == Key.D)
        {
            SwCreatorMode.IsChecked = !(SwCreatorMode.IsChecked == true);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.F12 && SwCreatorMode.IsChecked == true)
        {
            ToggleDiagDrawer();
            e.Handled = true;
            return;
        }

        if (_activeTab == "workshop" && TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not TextBox)
        {
            if (e.Key == Key.Space) { OnWorkshopLineSelected(autoPlay: true); e.Handled = true; }
            else if (e.Key == Key.J || e.Key == Key.Down) { StepWorkshopNext(); e.Handled = true; }
            else if (e.Key == Key.P) { MarkCurrentWorkshopLine("pass"); e.Handled = true; }
            else if (e.Key == Key.R) { MarkCurrentWorkshopLine("rework"); e.Handled = true; }
            else if (e.Key == Key.Z || e.Key == Key.Back) { MarkCurrentWorkshopLine("pending"); e.Handled = true; }
        }
    }

    // ==================== 拖拽与文件选择器导入 (.vpack / .zip) ====================

    private void OnDragOver(object? sender, DragEventArgs e)
    {
#pragma warning disable CS0618
        bool ok = e.Data.Contains(DataFormats.Files) &&
                  (e.Data.GetFiles()?.Any(f =>
                      f.Name.EndsWith(".vpack", StringComparison.OrdinalIgnoreCase) ||
                      f.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) ?? false);
#pragma warning restore CS0618
        e.DragEffects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        DragOverlay.IsVisible = ok;
    }

    private void OnDragLeave(object? sender, DragEventArgs e) => DragOverlay.IsVisible = false;

    private void OnDrop(object? sender, DragEventArgs e)
    {
        DragOverlay.IsVisible = false;
#pragma warning disable CS0618
        var files = e.Data.GetFiles();
#pragma warning restore CS0618
        if (files is null) return;

        var paths = files
            .Select(f => f.TryGetLocalPath())
            .Where(p => !string.IsNullOrEmpty(p) &&
                        (p.EndsWith(".vpack", StringComparison.OrdinalIgnoreCase) ||
                         p.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)))
            .Cast<string>()
            .ToList();

        ImportPackPaths(paths);
    }

    private async Task PickAndImportFilesAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择支线语音包 (.vpack / .zip)",
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType("VoxQuest 语音包") { Patterns = ["*.vpack", "*.zip"] }
            ]
        });
        var paths = files.Select(f => f.TryGetLocalPath()).Where(p => !string.IsNullOrEmpty(p)).Cast<string>().ToList();
        ImportPackPaths(paths);
    }

    private void ImportPackPaths(List<string> paths)
    {
        if (paths.Count == 0) return;
        string? lastImportedId = null;
        foreach (string path in paths)
        {
            try
            {
                var pack = _library.ImportArchive(path, _profile.Matching, _pureNpc);
                _selectedPackId = pack.Manifest.PackId;
                lastImportedId = pack.Manifest.PackId;
                AddLiveLog($"已导入支线语音包《{pack.Manifest.Title}》（{pack.Manifest.VoicedLines} 句配音），已自动勾选就绪。", "highlight");
            }
            catch (Exception ex)
            {
                AddLiveLog($"导入失败（{Path.GetFileName(path)}）：{ex.Message}", "warn");
            }
        }
        RenderPlayerView();
        RenderLibraryView();
        SyncActiveProfileFromEnabledPacks();
        if (_activeTab == "workshop" && lastImportedId is not null)
        {
            _wsUseLocal = false;
            _wsSelectedPackId = lastImportedId;
            _wsSelectedSpeaker = "全部角色";
            RefreshWorkshopSourceUi();
        }
    }

    private void ScanPacksAndRefresh()
    {
        _library.ScanInstalledPacks(_profile.Matching, _pureNpc);
        if (_library.Packs.Count > 0)
        {
            _selectedPackId = _library.Packs[0].Manifest.PackId;
            int enabledCount = _library.Packs.Count(p => p.Enabled);
            int totalVoiced = _library.Packs.Where(p => p.Enabled).Sum(p => p.Manifest.VoicedLines);
            AddLiveLog($"已载入 {enabledCount} 个支线语音包（共 {totalVoiced} 句配音），随时可以出发。");
        }
        RenderPlayerView();
        RenderLibraryView();
        SyncActiveProfileFromEnabledPacks();
    }

    // ==================== 玩家首页 & 语音包库渲染 ====================

    private void RenderPlayerView()
    {
        bool empty = _library.Packs.Count == 0;
        EmptyOnboarding.IsVisible = empty;
        PlayerThreeCol.IsVisible = !empty;
        if (empty) return;

        if (_selectedPackId is null || !_library.Packs.Any(p => p.Manifest.PackId == _selectedPackId))
            _selectedPackId = _library.Packs[0].Manifest.PackId;

        PackListPanel.Children.Clear();
        foreach (var pack in _library.Packs)
        {
            bool isSelected = pack.Manifest.PackId == _selectedPackId;
            var card = new Border
            {
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 9),
                Cursor = new Cursor(StandardCursorType.Hand),
                [!Border.BackgroundProperty] = this.GetResourceObservable(isSelected ? "SuccessBg" : "SurfaceCard").ToBinding(),
                [!Border.BorderBrushProperty] = this.GetResourceObservable(isSelected ? "SuccessBorder" : "BorderSubtle").ToBinding()
            };

            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
            var chk = new CheckBox
            {
                IsChecked = pack.Enabled,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 1, 8, 0)
            };
            chk.IsCheckedChanged += (_, _) =>
            {
                pack.Enabled = chk.IsChecked == true;
                if (!pack.Enabled && _library.Packs.All(x => !x.Enabled) && _captureCts is not null)
                    StopDubbing();
                _library.SaveConfig();
                SyncActiveProfileFromEnabledPacks();
                UpdateMainCtaState();
            };

            var info = new StackPanel { Spacing = 2 };
            info.Children.Add(new TextBlock
            {
                Text = pack.Manifest.Title,
                FontWeight = FontWeight.SemiBold,
                FontSize = 13,
                TextTrimming = TextTrimming.CharacterEllipsis,
                [!TextBlock.ForegroundProperty] = this.GetResourceObservable("TextPrimary").ToBinding()
            });

            var metaRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            metaRow.Children.Add(new TextBlock
            {
                Text = $"{pack.Manifest.GameDisplayName} · {pack.Manifest.VoicedLines} 句",
                FontSize = 11.5,
                [!TextBlock.ForegroundProperty] = this.GetResourceObservable("TextSecondary").ToBinding()
            });
            var badge = new Border
            {
                CornerRadius = new CornerRadius(999),
                Padding = new Thickness(6, 1),
                [!Border.BackgroundProperty] = this.GetResourceObservable("SuccessBg").ToBinding(),
                Child = new TextBlock
                {
                    Text = pack.StatusBadge,
                    FontSize = 10.5,
                    FontWeight = FontWeight.Medium,
                    [!TextBlock.ForegroundProperty] = this.GetResourceObservable("SuccessFg").ToBinding()
                }
            };
            Grid.SetColumn(badge, 1);
            metaRow.Children.Add(badge);
            info.Children.Add(metaRow);

            Grid.SetColumn(chk, 0);
            Grid.SetColumn(info, 1);
            row.Children.Add(chk);
            row.Children.Add(info);
            card.Child = row;

            card.PointerPressed += (_, _) =>
            {
                _selectedPackId = pack.Manifest.PackId;
                RenderPlayerView();
            };
            PackListPanel.Children.Add(card);
        }

        // 中栏选中包简介
        var sel = _library.Packs.First(p => p.Manifest.PackId == _selectedPackId);
        TxtSummaryTitle.Text = sel.Manifest.Title;
        TxtSummaryMeta.Text = $"{sel.Manifest.SpeakerCount} 位角色 · {sel.SizeDisplay}";
        string engineTag = string.IsNullOrWhiteSpace(sel.Manifest.TtsEngine) ? "" : $"（{sel.Manifest.TtsEngine}）";
        TxtSummaryDesc.Text = string.IsNullOrWhiteSpace(sel.Manifest.Description)
            ? $"包含 {sel.Manifest.VoicedLines} 句离线 NPC 配音{engineTag}，支持切句 20ms 平滑淡出。"
            : sel.Manifest.Description;

        UpdatePureNpcSettingUi();
        UpdateMainCtaState();
    }

    private void UpdatePureNpcSettingUi()
    {
        var active = _library.Packs.Where(p => p.Enabled).ToList();
        if (active.Count == 0 && _selectedPackId is not null)
        {
            var sel = _library.Packs.FirstOrDefault(p => p.Manifest.PackId == _selectedPackId);
            if (sel is not null) active.Add(sel);
        }

        var skipSpeakers = new HashSet<string>(StringComparer.Ordinal);
        bool anySkipHasAudio = false;
        foreach (var p in active)
        {
            foreach (var kv in p.Script.Speakers)
                if (kv.Value.Skip) skipSpeakers.Add(kv.Key);
            foreach (var line in p.Script.Lines)
            {
                if (!line.Skip) continue;
                if (!string.IsNullOrWhiteSpace(line.Speaker)) skipSpeakers.Add(line.Speaker);
                if (!anySkipHasAudio && PackLibraryService.ResolveAudioRelativePath(p, line) is not null)
                    anySkipHasAudio = true;
            }
        }

        // 只有当前语音包实际收录了 skip 角色的音频时，才显示这个开关；否则无音频本就会自然静音跳过，无需打扰用户
        RowPureNpc.IsVisible = anySkipHasAudio;
        if (anySkipHasAudio)
        {
            string names = string.Join("、", skipSpeakers.Take(3)) + (skipSpeakers.Count > 3 ? " 等" : "");
            TxtPureNpcTitle.Text = $"跳过 {names} 配音";
            TxtPureNpcSub.Text = "当前语音包收录了上述角色音频，开启后静音跳过";
            SwPureNpc.IsEnabled = true;
        }
    }

    private void RenderLibraryView()
    {
        LibraryCardsPanel.Children.Clear();
        if (_library.Packs.Count == 0)
        {
            LibraryCardsPanel.Children.Add(new TextBlock
            {
                Text = "尚未导入任何语音包，点击右上角导入或直接将 .vpack / .zip 拖入窗口即可。",
                FontSize = 13,
                [!TextBlock.ForegroundProperty] = this.GetResourceObservable("TextMuted").ToBinding()
            });
            return;
        }

        foreach (var pack in _library.Packs)
        {
            var card = new Border
            {
                Width = 320,
                Margin = new Thickness(0, 0, 12, 12),
                Padding = new Thickness(14),
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                [!Border.BackgroundProperty] = this.GetResourceObservable("SurfaceCard").ToBinding(),
                [!Border.BorderBrushProperty] = this.GetResourceObservable("BorderSubtle").ToBinding()
            };

            var stack = new StackPanel { Spacing = 8 };
            stack.Children.Add(new TextBlock
            {
                Text = pack.Manifest.Title,
                FontSize = 14.5,
                FontWeight = FontWeight.Bold,
                [!TextBlock.ForegroundProperty] = this.GetResourceObservable("TextPrimary").ToBinding()
            });
            stack.Children.Add(new TextBlock
            {
                Text = $"{pack.Manifest.GameDisplayName} · {pack.Manifest.VoicedLines} 句 · {pack.Manifest.SpeakerCount} 角色 · {pack.SizeDisplay}",
                FontSize = 12,
                [!TextBlock.ForegroundProperty] = this.GetResourceObservable("TextSecondary").ToBinding()
            });
            stack.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(pack.Manifest.Description) ? $"包 ID：{pack.Manifest.PackId}" : pack.Manifest.Description,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                [!TextBlock.ForegroundProperty] = this.GetResourceObservable("TextMuted").ToBinding()
            });

            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
            var btnToggle = new Button { Content = pack.Enabled ? "停用" : "启用" };
            btnToggle.Classes.Add("subtle");
            btnToggle.Click += (_, _) =>
            {
                pack.Enabled = !pack.Enabled;
                _library.SaveConfig();
                RenderPlayerView();
                RenderLibraryView();
            };

            var btnDel = new Button { Content = "卸载" };
            btnDel.Classes.Add("subtle");
            btnDel.Click += (_, _) =>
            {
                if (_captureCts is not null && pack.Enabled) StopDubbing();
                var oldPrefetch = Interlocked.Exchange(ref _prefetchCts, null);
                try { oldPrefetch?.Cancel(); } catch { }
                _audio.Cache.InvalidatePack(pack.Manifest.PackId);
                _library.UninstallPack(pack.Manifest.PackId);
                AddLiveLog($"已卸载语音包《{pack.Manifest.Title}》。", "warn");
                RenderPlayerView();
                RenderLibraryView();
                SyncActiveProfileFromEnabledPacks();
            };

            actions.Children.Add(btnToggle);
            actions.Children.Add(btnDel);
            stack.Children.Add(actions);
            card.Child = stack;
            LibraryCardsPanel.Children.Add(card);
        }
    }

    private void UpdateMainCtaState()
    {
        int enabledCount = _library.Packs.Count(p => p.Enabled);
        var target = _manualWindow ?? _detectedWindow;

        BtnMainCta.Classes.Remove("running");
        BtnMainCta.Classes.Remove("waiting");
        BtnMainCta.Classes.Remove("empty");

        if (enabledCount == 0)
        {
            BtnMainCta.Classes.Add("empty");
            BtnMainCta.Content = "请先勾选语音包";
        }
        else if (_captureCts is not null)
        {
            BtnMainCta.Classes.Add("running");
            BtnMainCta.Content = "配音中 · 点击暂停";
        }
        else if (target is null)
        {
            BtnMainCta.Classes.Add("waiting");
            BtnMainCta.Content = "等待游戏启动…";
        }
        else
        {
            BtnMainCta.Content = "开始配音";
        }
    }

    // ==================== 后台自动检测游戏窗口 & 自动跟读配音 ====================

    private void StartGameDetectorLoop()
    {
        var cts = new CancellationTokenSource();
        _detectorCts = cts;
        var token = cts.Token;

        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested && !_isClosed)
            {
                try
                {
                    var profileProcs = _profiles.GetAllProcessNames();
                    var wins = _capture.EnumerateVisibleWindows(profileProcs);

                    WindowTarget? found = wins.FirstOrDefault(w =>
                        !w.ProcessName.Equals("VoxQuest", StringComparison.OrdinalIgnoreCase) &&
                        (profileProcs.Contains(w.ProcessName) ||
                         w.ProcessName.Equals("YuanShen", StringComparison.OrdinalIgnoreCase) ||
                         w.ProcessName.Equals("GenshinImpact", StringComparison.OrdinalIgnoreCase) ||
                         w.ProcessName.Equals("Genshin Impact Cloud Game", StringComparison.OrdinalIgnoreCase) ||
                         w.ProcessName.Contains("CloudGame", StringComparison.OrdinalIgnoreCase) ||
                         w.Title.Contains("云·原神", StringComparison.OrdinalIgnoreCase) ||
                         w.Title.Contains("云原神", StringComparison.OrdinalIgnoreCase) ||
                         w.Title.Equals("原神", StringComparison.OrdinalIgnoreCase) ||
                         w.Title.Equals("Genshin Impact", StringComparison.OrdinalIgnoreCase) ||
                         w.Title.Contains("原神对话模拟器", StringComparison.OrdinalIgnoreCase) ||
                         w.Title.Contains("模拟原神", StringComparison.OrdinalIgnoreCase) ||
                         w.Title.Contains("VoxQuest 实时识别测试页", StringComparison.OrdinalIgnoreCase)));

                    bool changed = found?.Hwnd != _detectedWindow?.Hwnd;
                    _detectedWindow = found;

                    if (changed && !_isClosed)
                    {
                        await Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            if (_isClosed) return;
                            UpdateGameConnectionUi();
                            if (found is not null && _manualWindow is null)
                                AddLiveLog($"发现《{found.Title}》正在运行，已自动连上游戏画面。", "highlight");
                        });
                    }
                }
                catch { }

                try { await Task.Delay(2000, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }, token);
    }

    private void UpdateGameConnectionUi()
    {
        var target = _manualWindow ?? _detectedWindow;
        if (target is not null)
        {
            TxtGameTitle.Text = $"已连接：{Truncate(target.Title, 24)}";
            TxtGameSub.Text = _manualWindow is not null
                ? $"手动锁定 ({target.ProcessName}) · 自动跟读已就绪"
                : $"自动识别 ({target.ProcessName}) · 自动跟读已就绪";
            TxtGameStatusPill.Text = "已连接";
            PillGameStatus.Classes.Set("success", true);
            PillGameStatus.Classes.Set("warning", false);
            CardGameStatus[!Border.BackgroundProperty] = this.GetResourceObservable("SuccessBg").ToBinding();
            CardGameStatus[!Border.BorderBrushProperty] = this.GetResourceObservable("SuccessBorder").ToBinding();
        }
        else
        {
            TxtGameTitle.Text = "未检测到游戏窗口";
            TxtGameSub.Text = "打开《原神》或 16:9 模拟器后会自动连接";
            TxtGameStatusPill.Text = "等待游戏";
            PillGameStatus.Classes.Set("success", false);
            PillGameStatus.Classes.Set("warning", true);
            CardGameStatus[!Border.BackgroundProperty] = this.GetResourceObservable("WindowBg").ToBinding();
            CardGameStatus[!Border.BorderBrushProperty] = this.GetResourceObservable("BorderSubtle").ToBinding();
        }
        UpdateMainCtaState();
    }

    private void RefreshManualWindowList()
    {
        var wins = _capture.EnumerateVisibleWindows(_profiles.GetAllProcessNames());
        CmbManualWindows.ItemsSource = wins;
    }

    private void ToggleDubbing()
    {
        if (_captureCts is not null)
        {
            StopDubbing();
            return;
        }

        var enabledPacks = _library.Packs.Where(p => p.Enabled).ToList();
        if (enabledPacks.Count == 0)
        {
            AddLiveLog("请先在左侧勾选至少一个支线语音包。", "warn");
            return;
        }

        var target = _manualWindow ?? _detectedWindow;
        if (target is null)
        {
            AddLiveLog("尚未检测到游戏窗口，请先打开《原神》或点击「手动指定」。", "warn");
            return;
        }

        var cts = new CancellationTokenSource();
        var token = cts.Token;
        _captureCts = cts;
        _isMutedByBlur = false;
        _blurMissStreak = 0;

        SyncActiveProfileFromEnabledPacks();
        UpdateMainCtaState();
        AddLiveLog($"开始自动配音：已激活 {enabledPacks.Count} 个支线语音包，正在等待对话…", "highlight");

        int intervalMs = Math.Clamp(_profile.Capture.PollIntervalMs, 50, 500);
        bool hasDlgRegion = _profile.Regions.TryGetValue("dialogue", out var dr) && dr.Enabled && dr.Rect.Length >= 4;
        double[] dlgRect = hasDlgRegion ? dr!.Rect : [0.16, 0.82, 0.68, 0.13];
        OcrPreprocessMode dlgMode = OcrPreprocessModeParser.Parse(dr?.Preprocess, OcrPreprocessMode.WhiteSubtitle);

        bool hasSpeakerRegion = _profile.Regions.TryGetValue("speaker", out var sr) && sr.Enabled && sr.Rect.Length >= 4;
        double[] spkRect = hasSpeakerRegion ? sr!.Rect : Array.Empty<double>();
        OcrPreprocessMode spkMode = OcrPreprocessModeParser.Parse(sr?.Preprocess, OcrPreprocessMode.GoldSpeaker);

        bool hasArrowGate = _profile.Gates.TryGetValue("bottom_arrow_hsv", out var ag) && ag.Rect.Length >= 4;
        double[] arrowRect = hasArrowGate ? ag!.Rect : Array.Empty<double>();
        int[] hsvLow = ag?.HsvLower?.ToArray() ?? [0, 222, 173];
        int[] hsvHigh = ag?.HsvUpper?.ToArray() ?? [33, 255, 255];

        _ = Task.Run(async () =>
        {
            CapturedFrame? prevFrame = null;
            long lastOcrAtMs = -1000;
            string lastOcrDlg = "";
            string lastOcrSpk = "";
            long lastOcrCostMs = 0;

            try
            {
                while (!token.IsCancellationRequested && !_isClosed)
                {
                    // 前台窗口自动静默（防切出看网页误读；同进程子窗口/云游戏浮层不触发静默）
                    if (_autoMuteOnBlur)
                    {
                        bool isTargetFg = WindowCaptureService.IsSameAppForeground(target);
                        if (!isTargetFg)
                        {
                            _blurMissStreak++;
                            if (_blurMissStreak >= 5 && !_isMutedByBlur)
                            {
                                _isMutedByBlur = true;
                                _audio.FadeOutAndStop(_profile.Matching.FadeOutMs);
                                await Dispatcher.UIThread.InvokeAsync(() =>
                                    AddLiveLog("你切换到了其他窗口，配音已自动进入静默，回到游戏会立刻恢复。", "warn"));
                            }
                            await Task.Delay(150, token).ConfigureAwait(false);
                            continue;
                        }
                        if (_isMutedByBlur)
                        {
                            _isMutedByBlur = false;
                            _blurMissStreak = 0;
                            await Dispatcher.UIThread.InvokeAsync(() =>
                                AddLiveLog("已切回游戏窗口，自动配音恢复。", "highlight"));
                        }
                        _blurMissStreak = 0;
                    }

                    var frame = _capture.CaptureClientArea(target.Hwnd);
                    if (token.IsCancellationRequested || _isClosed) break;

                    int pollDelay = intervalMs;
                    if (frame is not null)
                    {
                        long nowMs = _clock.ElapsedMilliseconds;
                        double mad = WindowCaptureService.ComputeRoiMad(prevFrame, frame, dlgRect);
                        double arrowRatio = hasArrowGate
                            ? WindowCaptureService.ComputeHsvMatchRatio(frame, arrowRect, hsvLow, hsvHigh)
                            : 0.0;
                        prevFrame = frame;
                        // 冷启动待机（尚无有效字幕）或画面正在变化时加速至 50ms 轮询，静止画面保持 100ms 省电
                        pollDelay = (mad >= 1.2 || string.IsNullOrWhiteSpace(lastOcrDlg))
                            ? Math.Min(50, intervalMs)
                            : intervalMs;

                        bool arrowHit = !hasArrowGate || arrowRatio >= 0.008;
                        bool uiVisible = !_requireArrowGate || arrowHit;
                        (LoadedPack? Pack, PlaybackCommand Cmd) decision = (null, new PlaybackCommand(PlaybackCommandKind.None));

                        if (_autoOcrEnabled && _ocr.IsAvailable)
                        {
                            if (!uiVisible)
                            {
                                decision = RouteFrameAcrossPacks(false, null, null, nowMs);
                            }
                            else if (mad >= 1.2 || nowMs - lastOcrAtMs >= 350)
                            {
                                var sw = Stopwatch.StartNew();
                                var dlgTask = _ocr.RecognizeRoiAsync(frame, dlgRect, dlgMode, token);
                                Task<string>? spkTask = hasSpeakerRegion
                                    ? _ocr.RecognizeRoiAsync(frame, spkRect, spkMode, token)
                                    : null;
                                string dlgText = await dlgTask.ConfigureAwait(false);
                                string spkText = spkTask is not null
                                    ? await spkTask.ConfigureAwait(false)
                                    : "";

                                if ((string.IsNullOrWhiteSpace(dlgText) || !AnyPackMatches(dlgText, spkText)) &&
                                    dlgMode != OcrPreprocessMode.Raw)
                                {
                                    var rawDlgTask = _ocr.RecognizeRoiAsync(frame, dlgRect, OcrPreprocessMode.Raw, token);
                                    Task<string>? rawSpkTask = hasSpeakerRegion
                                        ? _ocr.RecognizeRoiAsync(frame, spkRect, OcrPreprocessMode.Raw, token)
                                        : null;
                                    var rawDlg = await rawDlgTask.ConfigureAwait(false);
                                    var rawSpk = rawSpkTask is not null
                                        ? await rawSpkTask.ConfigureAwait(false)
                                        : "";
                                    if (!string.IsNullOrWhiteSpace(rawDlg) && AnyPackMatches(rawDlg, rawSpk))
                                    {
                                        dlgText = rawDlg;
                                        spkText = rawSpk;
                                    }
                                }
                                sw.Stop();
                                lastOcrAtMs = nowMs;
                                lastOcrCostMs = sw.ElapsedMilliseconds;
                                lastOcrDlg = dlgText;
                                lastOcrSpk = spkText;

                                if (!string.IsNullOrWhiteSpace(dlgText))
                                    decision = RouteFrameAcrossPacks(true, dlgText, spkText, _clock.ElapsedMilliseconds);
                                else
                                    decision = RouteFrameAcrossPacks(false, null, null, _clock.ElapsedMilliseconds);
                            }
                            else if (!string.IsNullOrWhiteSpace(lastOcrDlg))
                            {
                                decision = RouteFrameAcrossPacks(true, lastOcrDlg, lastOcrSpk, nowMs);
                            }
                        }

                        var capDecision = decision;
                        string showSpk = lastOcrSpk;
                        string showDlg = lastOcrDlg;
                        long showCost = lastOcrCostMs;

                        await Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            if (token.IsCancellationRequested || _isClosed) return;
                            TxtDiagFrame.Text = $"抓屏：{_capture.ActiveBackend} | 分辨率：{frame.Width}x{frame.Height} | MAD：{mad:F2}";
                            TxtDiagGate.Text = hasArrowGate
                                ? $"底部琥珀箭头门控 (#ffb703)：{(arrowHit ? "PASS" : "未命中")} ({arrowRatio * 100:F2}%)"
                                : "底部箭头门控：当前游戏配置未启用（自动跳过）";
                            TxtDiagOcr.Text = string.IsNullOrWhiteSpace(showDlg)
                                ? $"实时识别 ({showCost}ms)：（无有效字幕）"
                                : $"实时识别 ({showCost}ms)：[{showSpk}] {Truncate(showDlg, 42)}";

                            if (capDecision.Cmd.Kind == PlaybackCommandKind.PlayLine && capDecision.Pack is not null && capDecision.Cmd.Line is not null)
                            {
                                PlayLineFromPack(capDecision.Pack, capDecision.Cmd.Line, capDecision.Cmd.FadeOutMs);
                            }
                            else if (capDecision.Cmd.Kind == PlaybackCommandKind.FadeOutAndStop)
                            {
                                Interlocked.Increment(ref _playSeq);
                                _audio.FadeOutAndStop(capDecision.Cmd.FadeOutMs);
                            }
                        });
                    }

                    await Task.Delay(pollDelay, token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!_isClosed)
                {
                    await Dispatcher.UIThread.InvokeAsync(() => AddLiveLog($"自动跟读出现异常：{ex.Message}", "warn"));
                }
            }
        }, token);
    }

    private void StopDubbing()
    {
        Interlocked.Increment(ref _playSeq);
        var oldPrefetch = Interlocked.Exchange(ref _prefetchCts, null);
        try { oldPrefetch?.Cancel(); } catch { }

        var cts = _captureCts;
        if (cts is null) return;
        _captureCts = null;
        try { cts.Cancel(); } catch { }
        try { cts.Dispose(); } catch { }
        _capture.StopSession();
        _audio.FadeOutAndStop(_profile.Matching.FadeOutMs);
        _audio.Cache.Clear();
        if (!_isClosed)
        {
            UpdateMainCtaState();
            AddLiveLog("已暂停自动配音。", "warn");
        }
    }

    private bool AnyPackMatches(string dlg, string spk)
    {
        foreach (var p in _library.Packs)
        {
            if (p.Enabled && p.Matcher is not null && p.Matcher.Match(dlg, spk) is not null)
                return true;
        }
        return false;
    }

    /// <summary>
    /// 多语音包隔离游标仲裁器：支持 15 秒上下文粘性，防止短句在不同支线包之间串台。
    /// </summary>
    private (LoadedPack? Pack, PlaybackCommand Cmd) RouteFrameAcrossPacks(bool uiVisible, string? dlg, string? spk, long nowMs)
    {
        var activePacks = _library.Packs.Where(p => p.Enabled && p.Matcher is not null && p.StateMachine is not null).ToList();
        if (activePacks.Count == 0)
            return (null, new PlaybackCommand(PlaybackCommandKind.None));

        if (!uiVisible)
        {
            // 推进全部活跃包的空闲态（确保所有包的 5 秒会话租约都能按时归零游标）
            (LoadedPack? Pack, PlaybackCommand Cmd) stopCmd = (null, new PlaybackCommand(PlaybackCommandKind.None));
            foreach (var p in activePacks)
            {
                var c = p.StateMachine!.OnFrame(false, null, null, nowMs);
                if (c.Kind == PlaybackCommandKind.FadeOutAndStop && stopCmd.Cmd.Kind == PlaybackCommandKind.None)
                    stopCmd = (p, c);
            }
            return stopCmd;
        }

        LoadedPack? bestPack = null;
        MatchResult? bestMatch = null;
        double bestScore = -1;
        bool stickyActive = _stickyPackId is not null && nowMs <= _stickyUntilMs;

        foreach (var p in activePacks)
        {
            var m = p.Matcher!.Match(dlg ?? "", spk);
            if (m is null) continue;
            double score = m.Score + (stickyActive && p.Manifest.PackId == _stickyPackId ? 0.15 : 0.0);
            if (score > bestScore)
            {
                bestScore = score;
                bestPack = p;
                bestMatch = m;
            }
        }

        if (bestPack is null || bestMatch is null)
        {
            foreach (var p in activePacks)
                p.StateMachine!.OnFrame(true, dlg, spk, nowMs, null);
            return (null, new PlaybackCommand(PlaybackCommandKind.None));
        }

        // 非胜出活跃包推进未命中帧，清空其残余 pending 并推进 5 秒租约
        foreach (var p in activePacks)
        {
            if (!ReferenceEquals(p, bestPack))
                p.StateMachine!.OnFrame(true, dlg, spk, nowMs, null);
        }

        var cmd = bestPack.StateMachine!.OnFrame(true, dlg, spk, nowMs, bestMatch);
        if (cmd.Kind == PlaybackCommandKind.PlayLine)
        {
            _stickyPackId = bestPack.Manifest.PackId;
            _stickyUntilMs = nowMs + 15_000;
        }
        return (bestPack, cmd);
    }

    private void PlayLineFromPack(LoadedPack pack, DialogueLine line, int fadeOutMs)
    {
        long seq = Interlocked.Increment(ref _playSeq);
        float speed = _audio.PlaybackSpeed;
        var key = new AudioCacheKey(pack.Manifest.PackId, line.Id);

        // 快路径：命中 L1/L2 前瞻预热缓存，UI 线程零解码、零 WSOLA 瞬间发声
        if (_audio.Cache.TryGetReadyMono48k(key, speed, out float[] readyMono))
        {
            _audio.PlayMono48k(readyMono, fadeOutMs);
            AddLiveLog($"正在播放「{pack.Manifest.Title}」：{line.Speaker}「{Truncate(line.Text, 24)}」", "highlight");
            TriggerLookaheadPrefetch(pack, speed, seq);
            return;
        }

        // 慢路径：脱离 UI 线程异步解码与变速，附带单调序号防乱序覆盖
        _ = Task.Run(() =>
        {
            try
            {
                if (seq != Volatile.Read(ref _playSeq) || _isClosed) return;

                if (!_audio.Cache.TryGetRawMono48k(key, out float[] rawMono))
                {
                    byte[]? bytes = _library.ReadAudioBytes(pack, line);
                    if (bytes is null || bytes.Length < 16)
                    {
                        if (!line.Skip && !_isClosed && seq == Volatile.Read(ref _playSeq))
                        {
                            Dispatcher.UIThread.Post(() =>
                            {
                                if (!_isClosed && seq == Volatile.Read(ref _playSeq))
                                    AddLiveLog($"已匹配 {line.Speaker}（该句暂无音频文件）", "warn");
                            });
                        }
                        return;
                    }
                    string ext = PackLibraryService.ResolveAudioRelativePath(pack, line) ?? ".opus";
                    rawMono = AudioPlayerService.DecodeToMono48k(bytes, ext);
                    if (rawMono.Length == 0) return;
                    _audio.Cache.PutL1(key, rawMono);
                }

                if (seq != Volatile.Read(ref _playSeq) || _isClosed) return;

                float[] playMono = rawMono;
                if (Math.Abs(speed - 1.0f) >= 0.01f)
                {
                    playMono = AudioTimeStretcher.StretchMono(rawMono, speed);
                    _audio.Cache.PutL2(key, speed, playMono);
                }

                if (seq != Volatile.Read(ref _playSeq) || _isClosed) return;

                _audio.PlayMono48k(playMono, fadeOutMs);
                TriggerLookaheadPrefetch(pack, speed, seq);

                Dispatcher.UIThread.Post(() =>
                {
                    if (!_isClosed && seq == Volatile.Read(ref _playSeq))
                        AddLiveLog($"正在播放「{pack.Manifest.Title}」：{line.Speaker}「{Truncate(line.Text, 24)}」", "highlight");
                });
            }
            catch { }
        });
    }

    private void TriggerLookaheadPrefetch(LoadedPack pack, float speed, long expectedSeq)
    {
        if (_isClosed || _captureCts is null || expectedSeq != Volatile.Read(ref _playSeq))
            return;

        var matcher = pack.Matcher;
        if (matcher is null) return;

        var indices = matcher.GetPrefetchCandidateIndices(4);
        if (indices.Count == 0) return;

        var candidates = new List<DialogueLine>(indices.Count);
        foreach (int idx in indices)
        {
            var l = matcher.GetLineAt(idx);
            if (l is not null && !l.Skip && !string.IsNullOrWhiteSpace(l.Audio))
                candidates.Add(l);
        }
        if (candidates.Count == 0) return;

        var newCts = new CancellationTokenSource();
        var oldCts = Interlocked.Exchange(ref _prefetchCts, newCts);
        try { oldCts?.Cancel(); } catch { }

        if (_isClosed || _captureCts is null || expectedSeq != Volatile.Read(ref _playSeq))
        {
            if (ReferenceEquals(Interlocked.CompareExchange(ref _prefetchCts, null, newCts), newCts))
                newCts.Cancel();
            newCts.Dispose();
            return;
        }

        _ = _audio.Cache.PrefetchAsync(
            pack.Manifest.PackId,
            candidates,
            l =>
            {
                var b = _library.ReadAudioBytes(pack, l);
                if (b is null) return null;
                string ext = PackLibraryService.ResolveAudioRelativePath(pack, l) ?? ".opus";
                return (b, ext);
            },
            speed,
            newCts.Token).ContinueWith(_ =>
            {
                try { newCts.Dispose(); } catch { }
            }, TaskScheduler.Default);
    }

    private void AddLiveLog(string message, string kind = "normal")
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(7),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 7),
            [!Border.BackgroundProperty] = this.GetResourceObservable(kind switch
            {
                "highlight" => "SuccessBg",
                "warn" => "WarningBg",
                _ => "WindowBg"
            }).ToBinding(),
            [!Border.BorderBrushProperty] = this.GetResourceObservable(kind == "highlight" ? "SuccessBorder" : "BorderSubtle").ToBinding()
        };

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        var timeTxt = new TextBlock
        {
            Text = $"[{DateTime.Now:HH:mm:ss}]",
            FontFamily = new FontFamily("Consolas, Menlo, monospace"),
            FontSize = 11.5,
            Margin = new Thickness(0, 1, 8, 0),
            [!TextBlock.ForegroundProperty] = this.GetResourceObservable("TextMuted").ToBinding()
        };
        var bodyTxt = new TextBlock
        {
            Text = message,
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            [!TextBlock.ForegroundProperty] = this.GetResourceObservable("TextPrimary").ToBinding()
        };
        Grid.SetColumn(timeTxt, 0);
        Grid.SetColumn(bodyTxt, 1);
        grid.Children.Add(timeTxt);
        grid.Children.Add(bodyTxt);
        border.Child = grid;

        LiveLogPanel.Children.Insert(0, border);
        while (LiveLogPanel.Children.Count > 40)
            LiveLogPanel.Children.RemoveAt(LiveLogPanel.Children.Count - 1);
    }

    // ==================== 创作者试音工坊 & 诊断注入 ====================

    private void LoadDevWorkspace()
    {
        try
        {
            string? repo = FindRepoRoot();
            if (repo is null) return;
            string scriptPath = Path.Combine(repo, "workspace", "chapter_10283_full_script.json");
            if (!File.Exists(scriptPath)) return;
            _devLoader.LoadFromScriptJson(scriptPath);
            if (_devLoader.Script is not null)
            {
                _devMatcher = new DialogueMatcher(_devLoader.Script, _profile.Matching);
                _devStateMachine = new DialogueStateMachine(_devMatcher, _profile.Matching, _pureNpc);
            }
        }
        catch { }
    }

    private void RefreshWorkshopSourceUi()
    {
        // 构建数据源下拉列表：先列语音包库中的所有已导入包，再列本地构建目录（如存在）
        _wsSources = new List<WsSourceOption>();
        foreach (var p in _library.Packs)
            _wsSources.Add(new WsSourceOption(false, p.Manifest.PackId, $"{p.Manifest.Title}（{p.Manifest.VoicedLines} 句）"));

        if (_devLoader.Script is not null)
        {
            int voiced = _devLoader.Script.Lines.Count(l => !l.Skip && _devLoader.AuditionMap.ContainsKey(l.Id));
            int npc = _devLoader.Script.Lines.Count(l => !l.Skip);
            _wsSources.Add(new WsSourceOption(true, null, $"[本地构建] {_devLoader.Script.Title}（{voiced}/{npc} 句）"));
        }

        // 若当前选中源失效，自动回退到可用项
        WsSourceOption? currentOpt = null;
        if (_wsUseLocal && _devLoader.Script is not null)
            currentOpt = _wsSources.FirstOrDefault(s => s.IsLocal);
        else if (!_wsUseLocal && _wsSelectedPackId is not null)
            currentOpt = _wsSources.FirstOrDefault(s => !s.IsLocal && s.PackId == _wsSelectedPackId);

        if (currentOpt is null && _wsSources.Count > 0)
        {
            currentOpt = _wsSources[0];
            _wsUseLocal = currentOpt.IsLocal;
            _wsSelectedPackId = currentOpt.PackId;
        }

        _wsSuppressSelection = true;
        try
        {
            CmbWsPack.ItemsSource = _wsSources;
            CmbWsPack.SelectedItem = currentOpt;
        }
        finally { _wsSuppressSelection = false; }

        QuestScript? script = null;
        LoadedPack? vpack = null;

        if (_wsUseLocal && _devLoader.Script is not null)
        {
            script = _devLoader.Script;
            int voiced = script.Lines.Count(l => !l.Skip && _devLoader.AuditionMap.ContainsKey(l.Id));
            int npc = script.Lines.Count(l => !l.Skip);
            TxtWsStatus.Text = $"实时构建进度：{voiced}/{npc} 句";
        }
        else
        {
            vpack = _library.Packs.FirstOrDefault(p => p.Manifest.PackId == _wsSelectedPackId) ?? _library.Packs.FirstOrDefault();
            script = vpack?.Script;
            TxtWsStatus.Text = vpack is not null
                ? $"{vpack.Manifest.GameDisplayName} · {vpack.Manifest.VoicedLines} 句 · {vpack.SizeDisplay}"
                : "暂无语音包，请点击「+ 导入」";
        }

        _wsAllLines = new List<WsLineItem>();
        if (script is not null)
        {
            for (int i = 0; i < script.Lines.Count; i++)
            {
                var line = script.Lines[i];
                bool hasAudio = _wsUseLocal
                    ? _devLoader.AuditionMap.ContainsKey(line.Id)
                    : (vpack is not null && PackLibraryService.ResolveAudioRelativePath(vpack, line) is not null);
                string rev = _reviewStatus.TryGetValue(line.Id, out var r) ? r : "pending";
                _wsAllLines.Add(new WsLineItem(i, line, hasAudio, rev));
            }
        }

        // 角色聚合列表
        var spList = new List<WsSpeakerItem>
        {
            new("全部角色", _wsAllLines.Count(x => x.HasAudio), _wsAllLines.Count, _wsAllLines.Count(x => x.ReviewStatus == "rework"))
        };
        foreach (var grp in _wsAllLines.Where(x => !x.Line.Skip).GroupBy(x => x.Line.Speaker).OrderByDescending(g => g.Count()))
        {
            spList.Add(new WsSpeakerItem(
                grp.Key,
                grp.Count(x => x.HasAudio),
                grp.Count(),
                grp.Count(x => x.ReviewStatus == "rework")));
        }

        _wsSuppressSelection = true;
        try
        {
            TxtWsSpeakerHeader.Text = $"角色列表 ({Math.Max(0, spList.Count - 1)})";
            LstWsSpeakers.ItemsSource = spList;
            int idx = spList.FindIndex(x => x.Name == _wsSelectedSpeaker);
            LstWsSpeakers.SelectedIndex = idx >= 0 ? idx : 0;
        }
        finally { _wsSuppressSelection = false; }

        UpdateReworkCounter();
        RenderWorkshopLines();
    }

    private void UpdateWsFilterChips()
    {
        BtnWsFilterAll.Classes.Set("active", _wsFilter == "all");
        BtnWsFilterAudio.Classes.Set("active", _wsFilter == "audio");
        BtnWsFilterRework.Classes.Set("active", _wsFilter == "rework");
    }

    private void RenderWorkshopLines()
    {
        string kw = (TxtWsSearch.Text ?? "").Trim();
        _wsFilteredLines = _wsAllLines.Where(item =>
        {
            if (_wsSelectedSpeaker != "全部角色" && item.Line.Speaker != _wsSelectedSpeaker) return false;
            if (_wsFilter == "audio" && !item.HasAudio) return false;
            if (_wsFilter == "rework" && item.ReviewStatus != "rework") return false;
            if (!string.IsNullOrEmpty(kw) &&
                !item.Line.Text.Contains(kw, StringComparison.OrdinalIgnoreCase) &&
                !item.Line.Speaker.Contains(kw, StringComparison.OrdinalIgnoreCase))
                return false;
            return true;
        }).ToList();

        TxtWsLineHeader.Text = $"{_wsSelectedSpeaker}（{_wsFilteredLines.Count} 句）";
        _wsSuppressSelection = true;
        try
        {
            LstWsLines.ItemsSource = _wsFilteredLines;
            if (_wsFilteredLines.Count > 0) LstWsLines.SelectedIndex = 0;
        }
        finally { _wsSuppressSelection = false; }

        OnWorkshopLineSelected(autoPlay: false);
    }

    private void OnWorkshopLineSelected(bool autoPlay)
    {
        if (LstWsLines.SelectedItem is not WsLineItem item) return;
        var line = item.Line;

        TxtWsSpeaker.Text = line.Speaker;
        TxtWsMeta.Text = $"ID: {line.Id} · 任务: {line.QuestTitle}";
        TxtWsBody.Text = line.Text;
        TxtWsActing.Text = string.IsNullOrWhiteSpace(line.ActingPrompt) ? "（常规语境）" : line.ActingPrompt;

        var script = _wsUseLocal
            ? _devLoader.Script
            : (_library.Packs.FirstOrDefault(p => p.Manifest.PackId == _wsSelectedPackId) ?? _library.Packs.FirstOrDefault())?.Script;
        if (script is not null && script.Speakers.TryGetValue(line.Speaker, out var sp) && !string.IsNullOrWhiteSpace(sp.VoiceDesignPrompt))
            TxtWsVoice.Text = sp.VoiceDesignPrompt;
        else
            TxtWsVoice.Text = "（跳过角色或暂无音色设定）";

        TxtWsNote.Text = _reviewNotes.TryGetValue(line.Id, out var note) ? note : "";
        UpdateWorkshopReviewButtons(item.ReviewStatus);

        if (!autoPlay) return;

        if (_wsUseLocal)
        {
            if (_devLoader.AuditionMap.TryGetValue(line.Id, out var list) && list.Count > 0 && File.Exists(list[0].File))
                _audio.PlayWavFile(list[0].File, _profile.Matching.FadeOutMs);
            else
                _audio.FadeOutAndStop(_profile.Matching.FadeOutMs);
        }
        else
        {
            var pack = _library.Packs.FirstOrDefault(p => p.Manifest.PackId == _wsSelectedPackId) ?? _library.Packs.FirstOrDefault();
            if (pack is not null)
            {
                var bytes = _library.ReadAudioBytes(pack, line);
                if (bytes is not null)
                    _audio.PlayAudioBytes(bytes, PackLibraryService.ResolveAudioRelativePath(pack, line) ?? ".opus", _profile.Matching.FadeOutMs);
                else
                    _audio.FadeOutAndStop(_profile.Matching.FadeOutMs);
            }
        }
    }

    private void UpdateWorkshopReviewButtons(string status)
    {
        TxtWsReviewStatus.Text = status switch { "pass" => "已通过", "rework" => "需重配", _ => "待审核" };
        PillWsReview.Classes.Set("success", status == "pass");
        PillWsReview.Classes.Set("warning", status == "rework");

        BtnWsMarkPass.Content = status == "pass" ? "✓ 已通过" : "✓ 通过";
        BtnWsMarkRework.Content = status == "rework" ? "✕ 已标重配" : "✕ 重配";
        BtnWsMarkUndo.IsEnabled = status != "pending";
    }

    private void StepWorkshopNext()
    {
        if (_wsFilteredLines.Count == 0) return;
        int next = (LstWsLines.SelectedIndex + 1) % _wsFilteredLines.Count;
        LstWsLines.SelectedIndex = next;
    }

    private void MarkCurrentWorkshopLine(string status)
    {
        if (LstWsLines.SelectedItem is not WsLineItem item) return;

        // 再次点击同一状态自动撤销回 pending；显式传 pending 直接撤销
        string current = _reviewStatus.TryGetValue(item.Line.Id, out var cur) ? cur : "pending";
        string nextStatus = (status == "pending" || current == status) ? "pending" : status;

        if (nextStatus == "pending")
            _reviewStatus.Remove(item.Line.Id);
        else
            _reviewStatus[item.Line.Id] = nextStatus;

        int prevIdx = LstWsLines.SelectedIndex;
        RefreshWorkshopSourceUi();
        if (_wsFilteredLines.Count > 0)
        {
            // 仅在首次标记「通过」时自动跳下一句；撤销或标记重配停留在当前句方便复核
            LstWsLines.SelectedIndex = nextStatus == "pass"
                ? Math.Min(_wsFilteredLines.Count - 1, prevIdx + 1)
                : Math.Min(_wsFilteredLines.Count - 1, Math.Max(0, prevIdx));
        }
    }

    private void UpdateReworkCounter()
    {
        int cnt = _reviewStatus.Count(kv => kv.Value == "rework");
        BtnExportRework.Content = $"导出待重配清单 ({cnt})";
    }

    private void ExportReworkList()
    {
        var items = _wsAllLines
            .Where(x => _reviewStatus.TryGetValue(x.Line.Id, out var st) && st == "rework")
            .Select(x => new
            {
                line_id = x.Line.Id,
                speaker = x.Line.Speaker,
                text = x.Line.Text,
                note = _reviewNotes.TryGetValue(x.Line.Id, out var n) ? n : ""
            })
            .ToList();

        string outDir = FindRepoRoot() is string r
            ? Path.Combine(r, "workspace", "audition")
            : _library.AppDataDir;
        Directory.CreateDirectory(outDir);
        string outPath = Path.Combine(outDir, "rework_list.json");
        var payload = new
        {
            schema_version = "1.0",
            generated_at = DateTime.UtcNow.ToString("O"),
            total_rework = items.Count,
            items
        };
        File.WriteAllText(outPath, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        AddLiveLog($"已导出待重配清单（共 {items.Count} 句）：{outPath}", "highlight");
    }

    private void InjectSimulatedOcr(string text, string? speaker)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        long now = _clock.ElapsedMilliseconds;
        var sm = _library.Packs.FirstOrDefault(p => p.Enabled)?.StateMachine ?? _devStateMachine;
        if (sm is null) return;

        var c1 = sm.OnFrame(true, text, speaker, now);
        var c2 = sm.OnFrame(true, text, speaker, now + _profile.Matching.SkipDebounceMs + 10);
        var eff = c2.Kind != PlaybackCommandKind.None ? c2 : c1;
        TxtDiagOcr.Text = $"诊断注入：{Truncate(text, 30)} -> {eff.Kind}";
        if (eff.Kind == PlaybackCommandKind.PlayLine && eff.Line is not null)
        {
            var activePack = _library.Packs.FirstOrDefault(p => p.Enabled);
            if (activePack is not null) PlayLineFromPack(activePack, eff.Line, eff.FadeOutMs);
            else if (_devLoader.AuditionMap.TryGetValue(eff.Line.Id, out var l) && l.Count > 0)
                _audio.PlayWavFile(l[0].File, eff.FadeOutMs);
        }
    }

    private void StepSimulatedDialogue()
    {
        var script = _library.Packs.FirstOrDefault(p => p.Enabled)?.Script ?? _devLoader.Script;
        if (script is null || script.Lines.Count == 0) return;
        if (_simCursor >= script.Lines.Count) _simCursor = 0;
        var line = script.Lines[_simCursor++];
        TxtSimOcr.Text = line.Text.Length > 14 ? line.Text[..14] : line.Text;
        InjectSimulatedOcr(TxtSimOcr.Text, line.Speaker);
    }

    private void RunRapidClickTest()
    {
        var script = _library.Packs.FirstOrDefault(p => p.Enabled)?.Script ?? _devLoader.Script;
        var sm = _library.Packs.FirstOrDefault(p => p.Enabled)?.StateMachine ?? _devStateMachine;
        if (script is null || sm is null || script.Lines.Count < 6) return;

        long t0 = _clock.ElapsedMilliseconds;
        for (int i = 0; i < 5; i++)
        {
            var line = script.Lines[(_simCursor + i) % script.Lines.Count];
            sm.OnFrame(true, line.Text, line.Speaker, t0 + i * 40);
        }
        var finalLine = script.Lines[(_simCursor + 4) % script.Lines.Count];
        var settle = sm.OnFrame(true, finalLine.Text, finalLine.Speaker, t0 + 4 * 40 + _profile.Matching.SkipDebounceMs + 20);
        _simCursor = (_simCursor + 5) % script.Lines.Count;
        TxtDiagOcr.Text = $"5连击狂点压测落点：[{finalLine.Speaker}] -> {settle.Kind}";
        if (settle.Kind == PlaybackCommandKind.PlayLine && settle.Line is not null && _devLoader.AuditionMap.TryGetValue(settle.Line.Id, out var l) && l.Count > 0)
            _audio.PlayWavFile(l[0].File, settle.FadeOutMs);
    }

    private void RunHideUiTest()
    {
        var sm = _library.Packs.FirstOrDefault(p => p.Enabled)?.StateMachine ?? _devStateMachine;
        if (sm is null) return;
        long now = _clock.ElapsedMilliseconds;
        sm.OnFrame(false, null, null, now);
        var c2 = sm.OnFrame(false, null, null, now + 180);
        if (c2.Kind == PlaybackCommandKind.FadeOutAndStop)
            _audio.FadeOutAndStop(c2.FadeOutMs);
        TxtDiagOcr.Text = $"模拟隐藏 UI -> {c2.Kind} ({c2.FadeOutMs}ms)";
    }

    private static string Truncate(string s, int n) => s.Length <= n ? s : s[..n] + "…";

    private static string? FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && dir is not null; i++)
        {
            if (File.Exists(Path.Combine(dir.FullName, "workspace", "chapter_10283_full_script.json")))
                return dir.FullName;
            dir = dir.Parent;
        }
#if DEBUG
        if (File.Exists(@"D:\Workspace\genshin-quest-dub\workspace\chapter_10283_full_script.json"))
            return @"D:\Workspace\genshin-quest-dub";
#endif
        return null;
    }
}
