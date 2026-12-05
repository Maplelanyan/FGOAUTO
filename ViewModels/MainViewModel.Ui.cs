using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FgoAuto.Controls;
using FgoAuto.Models;
using FgoAuto.Services;

namespace FgoAuto.ViewModels;

public partial class MainViewModel
{
    private bool _syncingRuleEditor;
    private bool _loadingUiSettings;
    private bool _refreshingFilteredLists;
    private CancellationTokenSource? _autoSaveCts;
    private ObservableCollection<ImageClickRule>? _observedRuleCollection;
    private (int Left, int Top, int Width, int Height)? _pendingSelection;

    public ObservableCollection<ImageClickRule> FilteredClickRules { get; } = [];
    public ObservableCollection<ImageMatchTarget> FilteredImageTargets { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRulesTabActive), nameof(IsTargetsTabActive), nameof(IsLogsTabActive))]
    public partial int ActiveSidebarTab { get; set; }

    [ObservableProperty]
    public partial bool IsSidebarVisible { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ThemeTooltip))]
    public partial bool IsDarkTheme { get; set; }

    [ObservableProperty]
    public partial bool ShowSplashAnimation { get; set; } = true;

    public event Action? ReplaySplashRequested;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SaveButtonText))]
    public partial bool HasUnsavedChanges { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SaveButtonText))]
    public partial bool IsAutoSaving { get; set; }

    [ObservableProperty]
    public partial double SelectedRuleThresholdValue { get; set; } = DefaultMatchThreshold;

    [ObservableProperty]
    public partial bool SelectedRuleIsEnabled { get; set; } = true;

    [ObservableProperty]
    public partial string SelectedRuleTargetName { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayedPreviewImage), nameof(PreviewStatusText), nameof(IsPreviewFrozen), nameof(HasPreviewImage))]
    public partial bool HasPendingSelection { get; set; }

    [ObservableProperty]
    public partial string PendingTargetName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string PendingSelectionSummary { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMatchOverlay), nameof(DisplayedPreviewImage), nameof(PreviewStatusText), nameof(IsPreviewFrozen), nameof(HasPreviewImage))]
    public partial IReadOnlyList<PreviewMatchOverlay>? PreviewMatchOverlays { get; set; }

    [ObservableProperty]
    public partial string MatchOverlaySummary { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsRenamingRuleSet { get; set; }

    [ObservableProperty]
    public partial bool IsConfirmingDeleteRuleSet { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRunAdbAction))]
    public partial bool IsAdbBusy { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRuleValidationError))]
    public partial string RuleValidationError { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRuleSearchText))]
    public partial string RuleSearchText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTargetSearchText))]
    public partial string TargetSearchText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSwipeUp), nameof(IsSwipeDown), nameof(IsSwipeLeft), nameof(IsSwipeRight))]
    public partial SwipeDirection SelectedSwipeDirection { get; set; } = SwipeDirection.Up;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SwipeDistancePreviewText))]
    public partial string SelectedSwipeSpeed { get; set; } = ImageClickRule.DefaultSwipeSpeedPxPerSec.ToString(CultureInfo.InvariantCulture);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SwipeDistancePreviewText))]
    public partial string SelectedSwipeDurationMs { get; set; } = ImageClickRule.DefaultSwipeDurationMs.ToString(CultureInfo.InvariantCulture);

    [ObservableProperty]
    public partial int SelectedSwipeOriginIndex { get; set; }

    public IReadOnlyList<string> SwipeOriginNames { get; } = ["屏幕中心（推荐）", "命中目标中心"];

    public bool IsSwipeRuleModeSelected => SelectedRuleModeIndex == SwipeRuleModeIndex;
    public bool IsSwipeUp => SelectedSwipeDirection == SwipeDirection.Up;
    public bool IsSwipeDown => SelectedSwipeDirection == SwipeDirection.Down;
    public bool IsSwipeLeft => SelectedSwipeDirection == SwipeDirection.Left;
    public bool IsSwipeRight => SelectedSwipeDirection == SwipeDirection.Right;
    public string SwipeDistancePreviewText =>
        TryParseSwipeSpeed(SelectedSwipeSpeed, out var speed) && TryParseSwipeDuration(SelectedSwipeDurationMs, out var duration)
            ? $"预计单次滑动约 {Math.Max(10, (int)Math.Round(speed * (duration / 1000.0)))} px（安全边距内自动限幅）"
            : "速度范围 100–6000 px/s，时长范围 50–3000 ms";

    public event Action? RenameRuleSetFocusRequested;
    public event Action<bool>? SidebarVisibilityChanged;

    public bool HasRuleSearchText => !string.IsNullOrWhiteSpace(RuleSearchText);
    public bool HasTargetSearchText => !string.IsNullOrWhiteSpace(TargetSearchText);

    public bool IsRulesTabActive => ActiveSidebarTab == 0;
    public bool IsTargetsTabActive => ActiveSidebarTab == 1;
    public bool IsLogsTabActive => ActiveSidebarTab == 2;
    public bool HasMatchOverlay => PreviewMatchOverlays is { Count: > 0 };
    public bool IsPreviewFrozen => IsSelectingTemplate || HasPendingSelection || HasMatchOverlay;
    public bool HasPreviewImage => DisplayedPreviewImage is not null;
    public bool HasSelectedClickRule => SelectedClickRule is not null;
    public bool HasSelectedImageTarget => SelectedImageTarget is not null;
    public bool IsDeviceReady => SelectedDevice is { IsReady: true };
    public bool CanRunAdbAction => !IsRunning && !IsAdbBusy;
    public bool HasRuleValidationError => !string.IsNullOrEmpty(RuleValidationError);
    public bool HasClickRules => ClickRules.Count > 0;
    public bool HasImageTargets => ImageTargets.Count > 0;
    public bool HasLogs => Logs.Count > 0;
    public string SaveButtonText => IsAutoSaving ? "保存中…" : HasUnsavedChanges ? "保存更改" : "已保存";
    public string ThemeTooltip => IsDarkTheme ? "切换浅色外观" : "切换深色外观";
    public string ActiveRuleSetSummary => SelectedRuleSet is { } set ? $"{set.Name} · {set.Rules.Count} 条规则" : "未选择套装";
    public string DeleteRuleSetConfirmText => SelectedRuleSet is { } set ? $"确定删除套装“{set.Name}”？" : "确定删除当前套装？";
    public string AppVersionText { get; } = FormatAppVersion();

    private static string FormatAppVersion()
    {
        var version = typeof(MainViewModel).Assembly.GetName().Version;
        return version is null ? "v2.0.0" : $"v{version.Major}.{version.Minor}.{version.Build}";
    }

    private string UiSettingsPath => Path.Combine(_localDirectory, "ui-settings.json");

    private void LoadUiSettings()
    {
        _loadingUiSettings = true;
        try
        {
            var settings = UiSettingsStorage.Load(UiSettingsPath);
            IsDarkTheme = settings.IsDarkTheme;
            IsSidebarVisible = settings.IsSidebarVisible;
            ActiveSidebarTab = settings.ActiveSidebarTab;
            ShowSplashAnimation = !settings.DisableSplashAnimation;
        }
        finally
        {
            _loadingUiSettings = false;
        }
    }

    private void SaveUiSettings()
    {
        if (_loadingUiSettings)
            return;
        UiSettingsStorage.Save(UiSettingsPath, new UiSettings(IsDarkTheme, IsSidebarVisible, ActiveSidebarTab, !ShowSplashAnimation));
    }

    partial void OnActiveSidebarTabChanged(int value) => SaveUiSettings();
    partial void OnIsSidebarVisibleChanged(bool value)
    {
        SaveUiSettings();
        SidebarVisibilityChanged?.Invoke(value);
    }
    partial void OnIsDarkThemeChanged(bool value) => SaveUiSettings();
    partial void OnShowSplashAnimationChanged(bool value) => SaveUiSettings();
    partial void OnRuleSearchTextChanged(string value) => RefreshFilteredClickRules();
    partial void OnTargetSearchTextChanged(string value) => RefreshFilteredImageTargets();

    [RelayCommand]
    private void ClearRuleSearch() => RuleSearchText = string.Empty;

    [RelayCommand]
    private void ClearTargetSearch() => TargetSearchText = string.Empty;

    private void AttachRuleCollection(ObservableCollection<ImageClickRule>? collection)
    {
        if (ReferenceEquals(_observedRuleCollection, collection))
            return;
        if (_observedRuleCollection is not null)
            _observedRuleCollection.CollectionChanged -= OnObservedRuleCollectionChanged;
        _observedRuleCollection = collection;
        if (_observedRuleCollection is not null)
            _observedRuleCollection.CollectionChanged += OnObservedRuleCollectionChanged;
        RefreshFilteredClickRules();
    }

    private void OnObservedRuleCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RefreshFilteredClickRules();
    }

    private void RefreshFilteredClickRules()
    {
        if (_refreshingFilteredLists)
            return;
        _refreshingFilteredLists = true;
        try
        {
            var previousSelected = SelectedClickRule;
            var query = RuleSearchText.Trim();
            FilteredClickRules.Clear();
            foreach (var rule in ClickRules)
            {
                if (query.Length == 0
                    || rule.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || rule.ModeBadgeText.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || (query.Contains("停用", StringComparison.OrdinalIgnoreCase) && !rule.IsEnabled)
                    || (query.Contains("启用", StringComparison.OrdinalIgnoreCase) && rule.IsEnabled))
                {
                    FilteredClickRules.Add(rule);
                }
            }
            if (previousSelected is not null && FilteredClickRules.Contains(previousSelected))
                SelectedClickRule = previousSelected;
        }
        finally
        {
            _refreshingFilteredLists = false;
        }
    }

    private void RefreshFilteredImageTargets()
    {
        if (_refreshingFilteredLists)
            return;
        _refreshingFilteredLists = true;
        try
        {
            var previousSelected = SelectedImageTarget;
            var query = TargetSearchText.Trim();
            FilteredImageTargets.Clear();
            foreach (var target in ImageTargets)
            {
                if (query.Length == 0
                    || target.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || target.Id.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || (query.Contains("套装", StringComparison.OrdinalIgnoreCase) && target.IsInCurrentRuleSet))
                {
                    FilteredImageTargets.Add(target);
                }
            }
            if (previousSelected is not null && FilteredImageTargets.Contains(previousSelected))
                SelectedImageTarget = previousSelected;
        }
        finally
        {
            _refreshingFilteredLists = false;
        }
    }

    [RelayCommand]
    private void ReplaySplash() => ReplaySplashRequested?.Invoke();

    [RelayCommand]
    private void SelectSidebarTab(string? tabIndex)
    {
        if (int.TryParse(tabIndex, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index) && index is >= 0 and <= 2)
        {
            ActiveSidebarTab = index;
            if (!IsSidebarVisible)
                IsSidebarVisible = true;
        }
    }

    [RelayCommand]
    private void ToggleSidebar() => IsSidebarVisible = !IsSidebarVisible;

    [RelayCommand]
    private void ToggleTheme()
    {
        IsDarkTheme = !IsDarkTheme;
        if (Application.Current is { } app)
            app.RequestedThemeVariant = IsDarkTheme ? ThemeVariant.Dark : ThemeVariant.Light;
    }

    [RelayCommand]
    private void BeginRenameRuleSet()
    {
        if (IsRunning || SelectedRuleSet is null)
            return;
        IsConfirmingDeleteRuleSet = false;
        SelectedRuleSetName = SelectedRuleSet.Name;
        IsRenamingRuleSet = true;
        RenameRuleSetFocusRequested?.Invoke();
    }

    [RelayCommand]
    private void CancelRenameRuleSet()
    {
        IsRenamingRuleSet = false;
        if (SelectedRuleSet is not null)
            SelectedRuleSetName = SelectedRuleSet.Name;
    }

    [RelayCommand]
    private void BeginDeleteRuleSet()
    {
        if (IsRunning || SelectedRuleSet is null)
            return;
        if (RuleSets.Count <= 1)
        {
            StatusText = "至少保留一套规则；可以先新建套装，再删除这一套。";
            return;
        }
        IsRenamingRuleSet = false;
        OnPropertyChanged(nameof(DeleteRuleSetConfirmText));
        IsConfirmingDeleteRuleSet = true;
    }

    [RelayCommand]
    private void CancelDeleteRuleSet()
    {
        IsConfirmingDeleteRuleSet = false;
    }

    [RelayCommand]
    private void ConfirmDeleteRuleSet()
    {
        IsConfirmingDeleteRuleSet = false;
        DeleteRuleSet();
    }

    [RelayCommand]
    private void SelectSwipeDirection(string? directionIndex)
    {
        if (IsRunning || !int.TryParse(directionIndex, NumberStyles.Integer, CultureInfo.InvariantCulture, out var idx)
            || idx is < 0 or > 3)
            return;
        SelectedSwipeDirection = (SwipeDirection)idx;
    }

    [RelayCommand]
    private void ClearSelectedRuleTriggerLimit()
    {
        if (IsRunning || SelectedClickRule is null)
            return;
        SelectedRuleTriggerLimit = string.Empty;
    }

    [RelayCommand]
    private void RenameSelectedRuleTarget()
    {
        if (IsRunning || SelectedClickRule is not { } rule)
            return;
        RenameImageTargetCore(rule.Target, SelectedRuleTargetName);
    }

    [RelayCommand]
    private void ToggleRuleEnabled(ImageClickRule? rule)
    {
        if (IsRunning || rule is null)
            return;
        rule.SetEnabled(!rule.IsEnabled);
        if (ReferenceEquals(rule, SelectedClickRule))
        {
            _syncingRuleEditor = true;
            try { SelectedRuleIsEnabled = rule.IsEnabled; }
            finally { _syncingRuleEditor = false; }
        }
        MarkUnsavedChanges();
        StatusText = rule.IsEnabled
            ? $"已启用规则“{rule.Target.Name}”。"
            : $"已停用规则“{rule.Target.Name}”（执行时跳过）。";
    }

    [RelayCommand]
    private async Task TestSelectedClickRuleMatchAsync()
    {
        if (SelectedClickRule is not { } rule)
            return;
        await TestImageTargetMatchCoreAsync(rule.Target, rule);
    }

    [RelayCommand]
    private void ClearMatchOverlay()
    {
        if (PreviewMatchOverlays is null && string.IsNullOrEmpty(MatchOverlaySummary))
            return;
        PreviewMatchOverlays = null;
        MatchOverlaySummary = string.Empty;
        _previewFpsClock.Restart();
        _previewFramesInPeriod = 0;
    }

    [RelayCommand]
    private void ConfirmPendingSelectionAddRule() => CommitPendingSelection(addToRuleSet: true, asNoblePhantasm: false);

    [RelayCommand]
    private void ConfirmPendingSelectionAddNoble() => CommitPendingSelection(addToRuleSet: true, asNoblePhantasm: true);

    [RelayCommand]
    private void ConfirmPendingSelectionLibraryOnly() => CommitPendingSelection(addToRuleSet: false, asNoblePhantasm: false);

    [RelayCommand]
    private void CancelPendingSelection()
    {
        _pendingSelection = null;
        HasPendingSelection = false;
        PendingTargetName = string.Empty;
        PendingSelectionSummary = string.Empty;
        IsSelectingTemplate = false;
        TemplateSelectionHint = "点“框选目标”后，在预览画面上拖出按钮或图标。";
        StatusText = "已取消框选，恢复实时预览。";
    }

    [RelayCommand]
    private void ReselectPendingSelection()
    {
        if (IsRunning || _latestScreenshot is null)
            return;
        ClearMatchOverlay();
        _pendingSelection = null;
        HasPendingSelection = false;
        PendingTargetName = string.Empty;
        PendingSelectionSummary = string.Empty;
        IsSelectingTemplate = true;
        TemplateSelectionHint = "在预览图上按住鼠标拖出目标区域。";
        StatusText = "请重新框选图片目标。";
    }

    private void CommitPendingSelection(bool addToRuleSet, bool asNoblePhantasm)
    {
        if (_pendingSelection is not { } region || _latestScreenshot is null)
        {
            CancelPendingSelection();
            return;
        }

        var customName = PendingTargetName.Trim();
        if (customName.Length > 40)
        {
            StatusText = "目标名称不能超过 40 个字符。";
            return;
        }

        try
        {
            var nextIndex = ImageTargets
                .Select(target => int.TryParse(target.Id.AsSpan("target_".Length), out var index) ? index : 0)
                .DefaultIfEmpty(0)
                .Max() + 1;
            var id = $"target_{nextIndex:D3}";
            var path = Path.Combine(_templateDirectory, $"{id}.png");
            _imageMatcher.SaveTemplate(_latestScreenshot, region.Left, region.Top, region.Width, region.Height, path);
            var target = new ImageMatchTarget(id, path, region.Width, region.Height, new Bitmap(path),
                string.IsNullOrEmpty(customName) ? null : customName);
            File.WriteAllText(GetTargetNamePath(path), target.Name);
            ImageTargets.Add(target);
            SelectedImageTarget = target;

            _pendingSelection = null;
            HasPendingSelection = false;
            PendingTargetName = string.Empty;
            PendingSelectionSummary = string.Empty;

            if (addToRuleSet)
            {
                var rule = new ImageClickRule(target, DefaultMatchThreshold,
                    isNoblePhantasm: asNoblePhantasm ? true : null);
                ClickRules.Add(rule);
                SelectedClickRule = rule;
                ActiveSidebarTab = 0;
                MarkUnsavedChanges();
                StatusText = asNoblePhantasm
                    ? $"已创建“{target.Name}”并作为宝具卡加入当前套装。"
                    : $"已创建“{target.Name}”并加入套装“{SelectedRuleSet?.Name}”。";
            }
            else
            {
                ActiveSidebarTab = 1;
                StatusText = $"已保存到图片目标库：{target.Display}";
            }

            TemplateSelectionHint = $"已保存 {target.Display}。";
            AddLog(StatusText);
            NotifyCollectionEmptyStates();
        }
        catch (Exception exception)
        {
            StatusText = exception.Message;
            TemplateSelectionHint = StatusText;
            AddLog(exception.Message);
        }
    }

    [RelayCommand]
    private void ClearLogs()
    {
        Logs.Clear();
        OnPropertyChanged(nameof(HasLogs));
        StatusText = "已清空当前界面日志显示（磁盘日志文件保留）。";
    }

    [RelayCommand]
    private void OpenLogsFolder()
    {
        var logsDir = Path.Combine(_localDirectory, "logs");
        OpenDirectoryInExplorer(logsDir);
    }

    [RelayCommand]
    private void OpenConfigFolder() => OpenDirectoryInExplorer(_localDirectory);

    private void OpenDirectoryInExplorer(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true
            });
        }
        catch (Exception exception)
        {
            StatusText = $"无法打开目录：{exception.Message}";
            AddLog(StatusText);
        }
    }

    private void MarkUnsavedChanges()
    {
        HasUnsavedChanges = true;
        OnPropertyChanged(nameof(ActiveRuleSetSummary));
        OnPropertyChanged(nameof(HasClickRules));
        ScheduleAutoSave();
    }

    private void ScheduleAutoSave()
    {
        if (SelectedRuleSet is null || RuleSets.Count == 0)
            return;
        _autoSaveCts?.Cancel();
        _autoSaveCts?.Dispose();
        var cts = new CancellationTokenSource();
        _autoSaveCts = cts;
        _ = AutoSaveAfterDelayAsync(cts.Token);
    }

    private async Task AutoSaveAfterDelayAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(600, token);
            if (SelectedRuleSet is null || RuleSets.Count == 0)
                return;
            IsAutoSaving = true;
            var snapshot = RuleSetStorage.Snapshot(RuleSets, SelectedRuleSet.Id);
            await Task.Run(() => RuleSetStorage.Save(_rulesPath, snapshot), token);
            if (!token.IsCancellationRequested)
                HasUnsavedChanges = false;
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            AddLog($"自动保存套装失败：{exception.Message}");
        }
        finally
        {
            IsAutoSaving = false;
        }
    }

    private void FlushPendingSave()
    {
        _autoSaveCts?.Cancel();
        if (!HasUnsavedChanges || SelectedRuleSet is null || RuleSets.Count == 0)
            return;
        try
        {
            var snapshot = RuleSetStorage.Snapshot(RuleSets, SelectedRuleSet.Id);
            RuleSetStorage.Save(_rulesPath, snapshot);
            HasUnsavedChanges = false;
        }
        catch (Exception exception)
        {
            AddLog($"保存套装失败：{exception.Message}");
        }
    }

    private void NotifyCollectionEmptyStates()
    {
        OnPropertyChanged(nameof(HasClickRules));
        OnPropertyChanged(nameof(HasImageTargets));
        OnPropertyChanged(nameof(HasLogs));
        OnPropertyChanged(nameof(ActiveRuleSetSummary));
        SyncTargetInRuleSetFlags();
    }

    private void SyncTargetInRuleSetFlags()
    {
        var idsInSet = ClickRules
            .Select(rule => rule.Target.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var target in ImageTargets)
            target.SetInCurrentRuleSet(idsInSet.Contains(target.Id));
    }

    partial void OnSelectedRuleIsEnabledChanged(bool value)
    {
        if (_syncingRuleEditor || IsRunning || SelectedClickRule is not { } rule)
            return;
        if (rule.IsEnabled == value)
            return;
        rule.SetEnabled(value);
        MarkUnsavedChanges();
        StatusText = value
            ? $"已启用规则“{rule.Target.Name}”。"
            : $"已停用规则“{rule.Target.Name}”（执行时跳过）。";
    }

    partial void OnSelectedRuleThresholdValueChanged(double value)
    {
        if (_syncingRuleEditor)
            return;
        var rounded = Math.Clamp(Math.Round(value, 2), 0.50, 0.99);
        _syncingRuleEditor = true;
        try
        {
            SelectedRuleThreshold = rounded.ToString("0.00", CultureInfo.InvariantCulture);
        }
        finally
        {
            _syncingRuleEditor = false;
        }
        TryAutoApplySelectedRuleSettings();
    }

    partial void OnSelectedRuleThresholdChanged(string value)
    {
        if (_syncingRuleEditor)
            return;
        if (TryParseThreshold(value, out var parsed))
        {
            _syncingRuleEditor = true;
            try
            {
                SelectedRuleThresholdValue = parsed;
            }
            finally
            {
                _syncingRuleEditor = false;
            }
        }
        TryAutoApplySelectedRuleSettings();
    }

    partial void OnSelectedRuleTriggerLimitChanged(string value)
    {
        if (_syncingRuleEditor)
            return;
        TryAutoApplySelectedRuleSettings();
    }

    partial void OnSelectedRuleModeIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsSwipeRuleModeSelected));
        if (_syncingRuleEditor)
            return;
        TryAutoApplySelectedRuleSettings();
    }

    partial void OnSelectedSwipeDirectionChanged(SwipeDirection value)
    {
        if (_syncingRuleEditor)
            return;
        TryAutoApplySelectedRuleSettings();
    }

    partial void OnSelectedSwipeSpeedChanged(string value)
    {
        if (_syncingRuleEditor)
            return;
        TryAutoApplySelectedRuleSettings();
    }

    partial void OnSelectedSwipeDurationMsChanged(string value)
    {
        if (_syncingRuleEditor)
            return;
        TryAutoApplySelectedRuleSettings();
    }

    partial void OnSelectedSwipeOriginIndexChanged(int value)
    {
        if (_syncingRuleEditor)
            return;
        TryAutoApplySelectedRuleSettings();
    }

    private static bool TryParseSwipeSpeed(string value, out int speed) =>
        int.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out speed)
        && speed is >= ImageClickRule.MinSwipeSpeedPxPerSec and <= ImageClickRule.MaxSwipeSpeedPxPerSec;

    private static bool TryParseSwipeDuration(string value, out int durationMs) =>
        int.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out durationMs)
        && durationMs is >= ImageClickRule.MinSwipeDurationMs and <= ImageClickRule.MaxSwipeDurationMs;

    private void TryAutoApplySelectedRuleSettings()
    {
        if (IsRunning || SelectedClickRule is not { } rule)
        {
            RuleValidationError = string.Empty;
            return;
        }
        if (!TryParseThreshold(SelectedRuleThreshold, out var threshold))
        {
            RuleValidationError = "匹配阈值需在 0.50 到 0.99 之间，当前修改尚未生效。";
            return;
        }
        if (!ClickRuleStorage.TryParseTriggerLimit(SelectedRuleTriggerLimit, out var triggerLimit))
        {
            RuleValidationError = "次数上限需为正整数（或留空表示无限次），当前修改尚未生效。";
            return;
        }
        if (SelectedRuleModeIndex < 0 || SelectedRuleModeIndex >= RuleModeNames.Count)
            return;

        var isSwipe = SelectedRuleModeIndex == SwipeRuleModeIndex;
        var swipeSpeed = rule.SwipeSpeedPxPerSec;
        var swipeDuration = rule.SwipeDurationMs;
        if (isSwipe)
        {
            if (!TryParseSwipeSpeed(SelectedSwipeSpeed, out swipeSpeed))
            {
                RuleValidationError = $"拖动速度需在 {ImageClickRule.MinSwipeSpeedPxPerSec} 到 {ImageClickRule.MaxSwipeSpeedPxPerSec} px/s 之间，当前修改尚未生效。";
                return;
            }
            if (!TryParseSwipeDuration(SelectedSwipeDurationMs, out swipeDuration))
            {
                RuleValidationError = $"拖动时长需在 {ImageClickRule.MinSwipeDurationMs} 到 {ImageClickRule.MaxSwipeDurationMs} ms 之间，当前修改尚未生效。";
                return;
            }
        }
        RuleValidationError = string.Empty;

        var isCommandCard = SelectedRuleModeIndex == 2;
        var preferTopmost = SelectedRuleModeIndex == 1;
        var isNoble = SelectedRuleModeIndex == 3;
        var delayTrigger = SelectedRuleModeIndex == DelayedRuleModeIndex;
        var swipeDirection = SelectedSwipeDirection;
        var swipeFromTarget = SelectedSwipeOriginIndex == 1;

        if (Math.Abs(rule.Threshold - threshold) < 0.0001
            && rule.MaxTriggerCount == triggerLimit
            && rule.IsCommandCard == isCommandCard
            && rule.PreferTopmostMatch == preferTopmost
            && rule.IsNoblePhantasm == isNoble
            && rule.DelayTrigger == delayTrigger
            && rule.IsSwipe == isSwipe
            && (!isSwipe || (rule.SwipeDirection == swipeDirection
                && rule.SwipeSpeedPxPerSec == swipeSpeed
                && rule.SwipeDurationMs == swipeDuration
                && rule.SwipeFromTargetCenter == swipeFromTarget)))
            return;

        rule.UpdateSettings(threshold, triggerLimit, isCommandCard, preferTopmost, isNoble, delayTrigger,
            isSwipe, swipeDirection, swipeSpeed, swipeDuration, swipeFromTarget);
        MarkUnsavedChanges();
    }
}
