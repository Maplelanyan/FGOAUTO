using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FgoAuto.Controls;
using FgoAuto.Models;
using FgoAuto.Services;

namespace FgoAuto.ViewModels;

public partial class MainViewModel : ViewModelBase, IDisposable
{
    private const double DefaultMatchThreshold = ImageClickRule.DefaultThreshold;
    private const int DelayedRuleModeIndex = 4;
    private const int SwipeRuleModeIndex = 5;
    private const int MaxButtonClickAttempts = 3;
    private const int MaxCaptureReconnects = 2;
    private static readonly TimeSpan RuleTriggerDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ButtonResponseWait = TimeSpan.FromSeconds(2);
    private readonly AdbService _adb = new();
    private readonly ImageMatchService _imageMatcher = new();
    private readonly string _localDirectory;
    private readonly string _templateDirectory;
    private readonly string _rulesPath;
    private readonly string _legacyRulesPath;
    private readonly RunLogWriter _runLog;
    private readonly Dictionary<string, DateTime> _runObservations = [];
    private CancellationTokenSource? _runCancellation;
    private byte[]? _latestScreenshot;
    private int _disposed;

    [ObservableProperty]
    public partial string AdbPath { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string StatusText { get; set; } = "正在检测 ADB…";

    [ObservableProperty]
    public partial string ScreenSizeText { get; set; } = "未读取屏幕";

    [ObservableProperty]
    public partial string TemplateSelectionHint { get; set; } = "读取截图后，框选按钮、图标或其周围的独特边缘。";

    [ObservableProperty]
    public partial AdbDevice? SelectedDevice { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayedPreviewImage), nameof(HasPreviewImage))]
    public partial Bitmap? PreviewImage { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedImageTarget))]
    public partial ImageMatchTarget? SelectedImageTarget { get; set; }

    [ObservableProperty]
    public partial string SelectedImageTargetName { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedClickRule))]
    public partial ImageClickRule? SelectedClickRule { get; set; }

    [ObservableProperty]
    public partial string SelectedRuleThreshold { get; set; } = DefaultMatchThreshold.ToString("0.00", CultureInfo.InvariantCulture);

    [ObservableProperty]
    public partial string SelectedRuleTriggerLimit { get; set; } = string.Empty;

    [ObservableProperty]
    public partial int SelectedRuleModeIndex { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayedPreviewImage), nameof(PreviewStatusText), nameof(IsPreviewFrozen), nameof(HasPreviewImage))]
    public partial bool IsSelectingTemplate { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AutomationStateText), nameof(StartRunButtonText), nameof(CanRunAdbAction))]
    public partial bool IsRunning { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AutomationStateText))]
    public partial string RunStageText { get; set; } = "准备开始";

    public string AutomationStateText => IsRunning
        ? $"{SelectedRuleSet?.Name} · {RunStageText}"
        : IsDeviceReady
            ? $"就绪 · {SelectedRuleSet?.Name ?? "默认套装"}"
            : "等待连接设备";
    public string StartRunButtonText => IsRunning ? "停止执行" : "开始执行";
    public string RunLogPath => _runLog.FilePath;

    public ObservableCollection<AdbDevice> Devices { get; } = [];
    public ObservableCollection<ImageMatchTarget> ImageTargets { get; } = [];
    public ObservableCollection<string> Logs { get; } = [];
    public IReadOnlyList<string> RuleModeNames { get; } =
        ["普通单点（唯一匹配）", "列表目标（选最上方）", "普通指令卡（随机补齐）", "宝具卡（优先选择）", "2 秒后触发", "拖动屏幕（上 / 下 / 左 / 右）"];
    public string RulesPath => _rulesPath;

    public MainViewModel() : this(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FgoAuto")) { }

    public MainViewModel(string localDirectory, bool detectDevices = true)
    {
        _localDirectory = Path.GetFullPath(localDirectory);
        _templateDirectory = Path.Combine(_localDirectory, "templates");
        _rulesPath = Path.Combine(_localDirectory, "rule-sets.json");
        _legacyRulesPath = Path.Combine(_localDirectory, "click-rules.txt");
        _runLog = new RunLogWriter(_localDirectory);
        AdbPath = AdbService.FindAdbPath() ?? string.Empty;
        LoadUiSettings();
        ImageTargets.CollectionChanged += (_, _) => RefreshFilteredImageTargets();
        LoadImageTargets();
        LoadRuleSetsFromDisk();
        RefreshFilteredImageTargets();
        RefreshFilteredClickRules();
        AddLog(AdbPath.Length == 0
            ? "没找到 adb.exe。请安装 Android Platform Tools，然后填写 adb.exe 路径。"
            : $"已找到 ADB：{AdbPath}");
        _livePreviewEnabled = detectDevices;
        if (detectDevices)
            _ = RefreshDevicesAsync();
    }

    [RelayCommand]
    private void FindAdb()
    {
        var found = AdbService.FindAdbPath();
        if (found is null)
        {
            StatusText = "没在常见 Android SDK 目录或 PATH 中找到 adb.exe。请安装 Platform Tools 后填写完整路径。";
            AddLog(StatusText);
            return;
        }

        AdbPath = found;
        StatusText = $"已定位 adb.exe：{found}";
        AddLog(StatusText);
    }

    [RelayCommand]
    private async Task RefreshDevicesAsync()
    {
        if (IsRunning || IsAdbBusy)
            return;
        IsAdbBusy = true;
        try
        {
            StatusText = "正在扫描设备并自动连接本机模拟器…";
            await _adb.ResetCaptureConnectionAsync();
            var autoConnected = await _adb.AutoConnectLocalDevicesAsync(AdbPath);
            var found = await _adb.ListDevicesAsync(AdbPath);
            Devices.Clear();
            foreach (var device in found)
                Devices.Add(device);

            if (autoConnected.Count > 0)
                AddLog($"已自动连接本机 ADB 设备：{string.Join("、", autoConnected)}");

            if (SelectedDevice is null || !Devices.Any(device => device.Serial == SelectedDevice.Serial))
                SelectedDevice = Devices.FirstOrDefault(device => device.IsReady) ?? Devices.FirstOrDefault();

            var readyCount = Devices.Count(device => device.IsReady);
            StatusText = readyCount > 0
                ? $"已识别 {readyCount} 台可用设备"
                : Devices.Any()
                    ? "检测到设备，但尚未授权 ADB；请在设备上允许 USB 调试后重试。"
                    : "未检测到 ADB 设备；请连接 USB 设备或启动已开启 ADB 的模拟器。";
            AddLog(StatusText);
        }
        catch (Exception exception)
        {
            StatusText = exception.Message;
            AddLog(exception.Message);
        }
        finally
        {
            IsAdbBusy = false;
        }
    }

    [RelayCommand]
    private async Task CaptureScreenshotAsync()
    {
        if (IsRunning)
        {
            StatusText = "自动执行进行中，请先停止后再手动截图。";
            return;
        }
        if (IsAdbBusy)
            return;
        if (!TryGetReadyDevice(out var device))
            return;

        IsAdbBusy = true;
        try
        {
            StatusText = "正在读取屏幕截图…";
            var bytes = await _adb.CaptureScreenshotAsync(AdbPath, device.Serial);
            UpdatePreview(bytes);
            StatusText = "截图已更新。可以框选图片目标。";
            AddLog($"已读取 {device.Serial} 的屏幕截图（{ScreenSizeText}，{_adb.CaptureMode}）。");
            if (_adb.FastCaptureFailure is { } failure)
                AddLog($"快速截图不可用，已自动切换兼容模式：{failure}");
        }
        catch (Exception exception)
        {
            StatusText = exception.Message;
            AddLog(exception.Message);
        }
        finally
        {
            IsAdbBusy = false;
        }
    }

    [RelayCommand]
    private async Task SelectTemplateAsync()
    {
        if (IsRunning)
        {
            StatusText = "请先停止自动执行，再框选图片目标。";
            return;
        }
        if (IsAdbBusy)
            return;
        if (!TryGetReadyDevice(out var device))
            return;

        IsAdbBusy = true;
        try
        {
            StatusText = "正在截取原始分辨率画面…";
            ClearMatchOverlay();
            _pendingSelection = null;
            HasPendingSelection = false;
            var bytes = await _adb.CaptureScreenshotAsync(AdbPath, device.Serial);
            UpdatePreview(bytes);
            IsSelectingTemplate = true;
            TemplateSelectionHint = "在预览图上按住鼠标拖出目标区域，松开后可直接命名并加入套装。";
            StatusText = "请在预览画面中拖动框选图片目标（按 Esc 可取消）。";
        }
        catch (Exception exception)
        {
            StatusText = exception.Message;
            AddLog(exception.Message);
        }
        finally
        {
            IsAdbBusy = false;
        }
    }

    [RelayCommand]
    private void CancelTemplateSelection()
    {
        _pendingSelection = null;
        HasPendingSelection = false;
        PendingTargetName = string.Empty;
        PendingSelectionSummary = string.Empty;
        IsSelectingTemplate = false;
        TemplateSelectionHint = "点“框选目标”后，在预览画面上拖出按钮或图标。";
        StatusText = "已取消框选。";
    }

    public void UpdateTemplateSelectionHint(int left, int top, int width, int height)
    {
        TemplateSelectionHint = $"选区：({left}, {top}) · {width} × {height} px";
    }

    public void CreateTemplateFromSelection(int left, int top, int width, int height)
    {
        if (!IsSelectingTemplate || _latestScreenshot is null)
            return;

        if (width < 12 || height < 12)
        {
            IsSelectingTemplate = false;
            StatusText = "选区太小，请重新框选至少 12 × 12 像素的区域。";
            TemplateSelectionHint = StatusText;
            return;
        }

        _pendingSelection = (left, top, width, height);
        IsSelectingTemplate = false;
        HasPendingSelection = true;
        PendingTargetName = string.Empty;
        PendingSelectionSummary = $"({left}, {top}) · {width} × {height} px";
        TemplateSelectionHint = $"已框选 {width} × {height} px，请命名并选择保存方式。";
        StatusText = "已框选区域：输入名称后可一键加入当前套装，或仅存入目标库。";
    }

    [RelayCommand]
    private void RenameSelectedImageTarget()
    {
        if (IsRunning)
        {
            StatusText = "请先停止自动执行，再修改图片目标。";
            return;
        }
        if (SelectedImageTarget is not { } target)
        {
            StatusText = "先选择一个图片目标。";
            return;
        }
        RenameImageTargetCore(target, SelectedImageTargetName);
    }

    private void RenameImageTargetCore(ImageMatchTarget target, string rawName)
    {
        var name = rawName.Trim();
        if (name.Length is < 1 or > 40)
        {
            StatusText = "名称长度需为 1 到 40 个字符。";
            return;
        }
        if (string.Equals(target.Name, name, StringComparison.Ordinal))
            return;

        try
        {
            File.WriteAllText(GetTargetNamePath(target.ImagePath), name);
            var replacement = new ImageMatchTarget(target.Id, target.ImagePath, target.Width, target.Height, target.Thumbnail, name);
            var index = ImageTargets.IndexOf(target);
            if (index >= 0)
                ImageTargets[index] = replacement;
            if (ReferenceEquals(SelectedImageTarget, target))
                SelectedImageTarget = replacement;
            ReplaceRuleTarget(replacement);
            if (SelectedClickRule?.Target.Id.Equals(replacement.Id, StringComparison.OrdinalIgnoreCase) == true)
                SelectedRuleTargetName = replacement.Name;
            SyncTargetInRuleSetFlags();
            StatusText = $"图片目标已改名为“{name}”。";
        }
        catch (Exception exception)
        {
            StatusText = exception.Message;
            AddLog(exception.Message);
        }
    }

    [RelayCommand]
    private void DeleteSelectedImageTarget()
    {
        if (IsRunning)
        {
            StatusText = "请先停止自动执行，再删除图片目标。";
            return;
        }
        if (SelectedImageTarget is not { } target)
        {
            StatusText = "先选择一个图片目标。";
            return;
        }

        try
        {
            _imageMatcher.InvalidateTemplate(target.ImagePath);
            File.Delete(target.ImagePath);
            File.Delete(GetTargetNamePath(target.ImagePath));
            foreach (var set in RuleSets)
                foreach (var rule in set.Rules.Where(rule => rule.Target.Id.Equals(target.Id, StringComparison.OrdinalIgnoreCase)).ToArray())
                    set.Rules.Remove(rule);
            ImageTargets.Remove(target);
            target.Thumbnail.Dispose();
            SelectedImageTarget = ImageTargets.FirstOrDefault();
            SelectedClickRule = ClickRules.FirstOrDefault();
            MarkUnsavedChanges();
            NotifyCollectionEmptyStates();
            StatusText = $"已删除图片目标“{target.Name}”及全部套装中引用它的规则。";
            AddLog(StatusText);
        }
        catch (Exception exception)
        {
            StatusText = exception.Message;
            AddLog(exception.Message);
        }
    }

    [RelayCommand]
    private async Task TestSelectedImageMatchAsync()
    {
        if (!TryGetSelectedImageTarget(out var target))
            return;
        await TestImageTargetMatchCoreAsync(target);
    }

    private async Task TestImageTargetMatchCoreAsync(ImageMatchTarget target, ImageClickRule? ruleOverride = null)
    {
        if (IsRunning)
        {
            StatusText = "自动执行进行中，请先停止后再测试匹配。";
            return;
        }
        if (IsAdbBusy)
            return;
        if (!TryGetReadyDevice(out var device))
            return;

        IsAdbBusy = true;
        try
        {
            StatusText = $"正在抓取画面并测试匹配“{target.Name}”…";
            var bytes = await _adb.CaptureScreenshotAsync(AdbPath, device.Serial);
            UpdatePreview(bytes);
            var rule = ruleOverride ?? ClickRules.FirstOrDefault(item => item.Target.Id.Equals(target.Id, StringComparison.OrdinalIgnoreCase));
            var threshold = rule?.Threshold ?? DefaultMatchThreshold;
            var isSwipe = rule?.IsSwipe ?? false;
            var isNoblePhantasm = !isSwipe && (rule?.IsNoblePhantasm ?? ImageClickRule.IsNoblePhantasmName(target.Name));
            var isCard = !isSwipe && (isNoblePhantasm || (rule?.IsCommandCard ?? ImageClickRule.IsCommandCardName(target.Name)));
            var preferTopmost = !isSwipe && !isCard && (rule?.PreferTopmostMatch ?? ImageClickRule.IsSupportName(target.Name));
            var (evaluation, frameWidth, frameHeight) = await Task.Run(() =>
            {
                var evals = _imageMatcher.FindAll(bytes,
                    [new ImageMatchQuery(target.Id, target.ImagePath, threshold, isCard, preferTopmost, isNoblePhantasm)],
                    out var width, out var height);
                return (evals[0], width, height);
            });
            var overlays = new List<PreviewMatchOverlay>();
            if (isSwipe)
            {
                if (evaluation.IsAmbiguous)
                    StatusText = $"“{target.Name}”匹配到多个相似位置（最高 {evaluation.BestScore:P1}），拖动触发要求目标唯一。";
                else if (evaluation.Hit is { } hit && rule is not null)
                {
                    var (x1, y1, x2, y2) = rule.ComputeSwipeCoordinates(hit, frameWidth, frameHeight);
                    var dirLabel = ImageClickRule.GetSwipeDirectionLabel(rule.SwipeDirection);
                    var dist = (int)Math.Round(double.Hypot(x2 - x1, y2 - y1));
                    var swipeVec = new PreviewSwipeVector(x1, y1, x2, y2, $"{dirLabel}拖动 · {dist}px · {rule.SwipeDurationMs}ms");
                    overlays.Add(new PreviewMatchOverlay(hit.Left, hit.Top, hit.Width, hit.Height,
                        $"{target.Name} · {hit.Score:P1}", true, false, swipeVec));
                    StatusText = $"匹配成功（{hit.Score:P1}）：将从 ({x1}, {y1}) {dirLabel}拖动至 ({x2}, {y2})（约 {dist}px，{rule.SwipeSpeedPxPerSec}px/s，{rule.SwipeDurationMs}ms）。测试不会滑动。";
                }
                else
                    StatusText = $"当前画面没有匹配“{target.Name}”（最高 {evaluation.BestScore:P1}，阈值 {threshold:P0}）。";
            }
            else if (isCard)
            {
                var hits = evaluation.MultipleHits ?? [];
                for (var i = 0; i < hits.Count; i++)
                {
                    var h = hits[i];
                    var prefix = isNoblePhantasm ? $"宝具#{i + 1}" : $"卡#{i + 1}";
                    overlays.Add(new PreviewMatchOverlay(h.Left, h.Top, h.Width, h.Height, $"{prefix} · {h.Score:P1}", i == 0));
                }
                StatusText = $"{(isNoblePhantasm ? "宝具" : "普通指令卡")}“{target.Name}”匹配到 {hits.Count} 个位置（阈值 {threshold:P0}）；优先选宝具，普通卡补齐三张。测试不会点击。";
            }
            else if (preferTopmost && evaluation.Hit is { } listHit)
            {
                var hits = evaluation.MultipleHits ?? [listHit];
                for (var i = 0; i < hits.Count; i++)
                {
                    var h = hits[i];
                    var isTop = i == 0;
                    overlays.Add(new PreviewMatchOverlay(h.Left, h.Top, h.Width, h.Height,
                        isTop ? $"点击首项 · {h.Score:P1}" : $"#{i + 1} · {h.Score:P1}", isTop));
                }
                StatusText = $"“{target.Name}”匹配到 {hits.Count} 处，将点击最上方匹配项 ({listHit.CenterX}, {listHit.CenterY})，匹配度 {listHit.Score:P1}。测试不会点击。";
            }
            else if (evaluation.IsAmbiguous)
            {
                StatusText = $"“{target.Name}”匹配到多个相似位置（最高 {evaluation.BestScore:P1}）；列表目标可启用“多处命中选最上方”，指令卡请启用指令卡模式。";
            }
            else if (evaluation.Hit is { } hit)
            {
                overlays.Add(new PreviewMatchOverlay(hit.Left, hit.Top, hit.Width, hit.Height,
                    $"{target.Name} · {hit.Score:P1}", true));
                StatusText = $"匹配成功：{hit.Score:P1}，中心点 ({hit.CenterX}, {hit.CenterY})。测试不会点击。";
            }
            else
            {
                StatusText = $"当前画面没有匹配“{target.Name}”（最高 {evaluation.BestScore:P1}，阈值 {threshold:P0}）。";
            }

            if (overlays.Count > 0)
            {
                PreviewMatchOverlays = overlays;
                MatchOverlaySummary = StatusText;
            }
            else
            {
                ClearMatchOverlay();
            }
            AddLog(StatusText);
        }
        catch (Exception exception)
        {
            StatusText = exception.Message;
            AddLog(exception.Message);
        }
        finally
        {
            IsAdbBusy = false;
        }
    }

    [RelayCommand]
    private void AddSelectedImageRule() => AddSelectedImageRuleCore(false);

    [RelayCommand]
    private void AddSelectedNoblePhantasmRule() => AddSelectedImageRuleCore(true);

    private void AddSelectedImageRuleCore(bool asNoblePhantasm)
    {
        if (IsRunning)
        {
            StatusText = "请先停止自动执行，再添加规则。";
            return;
        }
        if (!TryGetSelectedImageTarget(out var target))
            return;
        var existing = ClickRules.FirstOrDefault(rule => rule.Target.Id.Equals(target.Id, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            if (asNoblePhantasm)
            {
                existing.UpdateSettings(existing.Threshold, existing.MaxTriggerCount, false, false, true, delayTrigger: false);
                SelectedClickRule = existing;
                OnSelectedClickRuleChanged(existing, existing);
                MarkUnsavedChanges();
                StatusText = $"“{target.Name}”已设为宝具卡，选卡时优先点击。";
                return;
            }
            StatusText = $"“{target.Name}”已经在当前套装中。";
            return;
        }

        var rule = new ImageClickRule(target, DefaultMatchThreshold, isNoblePhantasm: asNoblePhantasm ? true : null);
        ClickRules.Add(rule);
        SelectedClickRule = rule;
        MarkUnsavedChanges();
        SyncTargetInRuleSetFlags();
        ActiveSidebarTab = 0;
        StatusText = $"已将“{target.Name}”添加到套装“{SelectedRuleSet?.Name}”。";
    }

    [RelayCommand]
    private void DeleteSelectedClickRule()
    {
        if (IsRunning)
        {
            StatusText = "请先停止自动执行，再移除规则。";
            return;
        }
        if (SelectedClickRule is not { } rule)
            return;
        ClickRules.Remove(rule);
        SelectedClickRule = ClickRules.FirstOrDefault();
        MarkUnsavedChanges();
        SyncTargetInRuleSetFlags();
        StatusText = $"已移除“{rule.Target.Name}”自动点击规则。";
    }

    [RelayCommand]
    private void ApplySelectedRuleSettings()
    {
        if (IsRunning)
        {
            StatusText = "请先停止自动执行，再修改规则设置。";
            return;
        }
        if (SelectedClickRule is not { } rule)
        {
            StatusText = "先选择一条自动点击规则。";
            return;
        }
        if (!TryParseThreshold(SelectedRuleThreshold, out var threshold))
        {
            StatusText = "匹配阈值需在 0.50 到 0.99 之间，例如 0.82。";
            return;
        }
        if (!ClickRuleStorage.TryParseTriggerLimit(SelectedRuleTriggerLimit, out var triggerLimit))
        {
            StatusText = "触发次数上限需为正整数，例如 10；留空表示无限次。";
            return;
        }
        if (SelectedRuleModeIndex < 0 || SelectedRuleModeIndex >= RuleModeNames.Count)
        {
            StatusText = "请选择有效的规则执行方式。";
            return;
        }

        rule.UpdateSettings(threshold, triggerLimit,
            isCommandCard: SelectedRuleModeIndex == 2,
            preferTopmostMatch: SelectedRuleModeIndex == 1,
            isNoblePhantasm: SelectedRuleModeIndex == 3,
            delayTrigger: SelectedRuleModeIndex == DelayedRuleModeIndex);
        MarkUnsavedChanges();
        StatusText = triggerLimit is { } limit
            ? $"已更新“{rule.Target.Name}”：阈值 {threshold:P0}，触发 {limit} 次后停止整个流程。"
            : $"已更新“{rule.Target.Name}”：阈值 {threshold:P0}，触发次数无限。";
        if (rule.IsNoblePhantasm)
            StatusText += " 宝具模式：优先点击上方宝具，普通卡补齐三张。";
        else if (rule.IsCommandCard)
            StatusText += " 普通指令卡模式：优先选宝具后，随机补齐三张。";
        else if (rule.PreferTopmostMatch)
            StatusText += " 多处匹配时只点击最上方一处。";
        else if (rule.DelayTrigger)
            StatusText += " 目标持续唯一匹配满 2 秒后复核并点击。";
    }

    [RelayCommand]
    private async Task SaveRulesAsync()
    {
        if (SelectedRuleSet is null)
            return;
        try
        {
            var snapshot = RuleSetStorage.Snapshot(RuleSets, SelectedRuleSet.Id);
            await Task.Run(() => RuleSetStorage.Save(_rulesPath, snapshot));
            HasUnsavedChanges = false;
            StatusText = $"已保存全部 {snapshot.RuleSets.Count} 套规则。";
            AddLog(StatusText);
        }
        catch (Exception exception)
        {
            StatusText = exception.Message;
            AddLog(exception.Message);
        }
    }

    [RelayCommand]
    private async Task LoadRulesAsync()
    {
        if (IsRunning)
        {
            StatusText = "请先停止自动执行，再重新载入套装。";
            return;
        }
        try
        {
            if (!File.Exists(_rulesPath) && !File.Exists(_legacyRulesPath))
            {
                StatusText = "还没有保存的套装。配置完成后点“保存全部套装”。";
                return;
            }

            var library = await Task.Run(() => RuleSetStorage.Load(_rulesPath, _legacyRulesPath));
            if (IsRunning)
                return;
            ApplyRuleSetLibrary(library);
            StatusText = $"已载入 {RuleSets.Count} 套规则，当前为“{SelectedRuleSet?.Name}”。";
            AddLog(StatusText);
        }
        catch (Exception exception)
        {
            StatusText = exception.Message;
            AddLog(exception.Message);
        }
    }

    [RelayCommand]
    private async Task StartRunAsync()
    {
        if (IsRunning)
            return;
        if (!TryGetReadyDevice(out var device))
            return;
        if (SelectedRuleSet is not { } runSet || runSet.Rules.Count == 0)
        {
            StatusText = "先添加至少一条自动点击规则。";
            return;
        }
        var activeRulesCount = runSet.Rules.Count(rule => rule.IsEnabled);
        if (activeRulesCount == 0)
        {
            StatusText = "当前套装所有规则都已停用，请先启用至少一条规则。";
            return;
        }
        ClearMatchOverlay();
        if (IsPreviewFrozen)
            CancelPendingSelection();
        IsRenamingRuleSet = false;
        IsConfirmingDeleteRuleSet = false;
        FlushPendingSave();

        _runCancellation = new CancellationTokenSource();
        foreach (var rule in runSet.Rules)
            rule.ResetForRun();
        RunStageText = $"监控中（{activeRulesCount} 条规则）";
        IsRunning = true;
        StatusText = $"执行套装“{runSet.Name}”（{activeRulesCount}/{runSet.Rules.Count} 条规则已启用）；从 0 开始计数，任一规则达限或按“停止”时结束。";
        AddLog(StatusText);
        AddLog($"执行设备：{device.Serial}；ADB：{AdbPath}；日志：{RunLogPath}");
        try
        {
            await RunAutomaticClickLoopAsync(device, runSet, _runCancellation.Token);
        }
        catch (OperationCanceledException)
        {
            StatusText = "已停止自动执行。";
            AddLog(StatusText);
        }
        catch (Exception exception)
        {
            StatusText = exception.Message;
            AddLog(exception.Message);
        }
        finally
        {
            await _adb.ResetCaptureConnectionAsync();
            IsRunning = false;
            _runCancellation.Dispose();
            _runCancellation = null;
        }
    }

    [RelayCommand]
    private void StopRun()
    {
        _runCancellation?.Cancel();
    }

    private async Task RunAutomaticClickLoopAsync(AdbDevice device, RuleSet runSet, CancellationToken cancellationToken)
    {
        var ambiguityReported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rules = runSet.Rules.Where(rule => rule.IsEnabled).ToArray();
        var commandCards = new CommandCardSession();
        var delayStartedAt = new Dictionary<ImageClickRule, long>();
        var pendingClicks = new Dictionary<ImageClickRule, PendingButtonClick>();
        ImageClickRule? reachedButtonLimit = null;
        var stageHoldUntil = 0L;
        var monitoringStage = $"监控中（{rules.Length} 条规则）";
        void SetActionStage(string stage)
        {
            RunStageText = stage;
            stageHoldUntil = Stopwatch.GetTimestamp() + (long)(Stopwatch.Frequency * 0.9);
        }
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var cycleTimer = Stopwatch.StartNew();
            if (rules.Length == 0)
                throw new OperationCanceledException(cancellationToken);

            var captureTimer = Stopwatch.StartNew();
            if (RunStageText != monitoringStage && Stopwatch.GetTimestamp() >= stageHoldUntil)
                RunStageText = monitoringStage;
            var frame = await CaptureAutomationFrameAsync(device.Serial, cancellationToken);
            var bytes = frame.Image;
            captureTimer.Stop();
            if (LivePreviewImage is null) UpdatePreview(bytes);
            else _latestScreenshot = bytes;
            var queries = rules
                .Select(rule => new ImageMatchQuery(rule.Target.Id, rule.Target.ImagePath, rule.Threshold, rule.IsCardRule, rule.PreferTopmostMatch, rule.IsNoblePhantasm))
                .ToArray();
            var matchTimer = Stopwatch.StartNew();
            var (evaluations, frameWidth, frameHeight) = await Task.Run(() =>
            {
                var matches = _imageMatcher.FindAll(bytes, queries, out var width, out var height);
                return (matches, width, height);
            }, cancellationToken);
            matchTimer.Stop();
            ScreenSizeText = $"{frameWidth} × {frameHeight}";
            if (frame.Age > TimeSpan.FromMilliseconds(900))
            {
                StatusText = "本次识别画面已过期，已放弃旧坐标并重新截图。";
                ReportRunObservation(StatusText);
                continue;
            }
            var evaluationById = evaluations.ToDictionary(result => result.Id, StringComparer.OrdinalIgnoreCase);
            var observedAt = Stopwatch.GetTimestamp();
            var visibleButtons = new List<(ImageClickRule Rule, ImageMatchHit Hit, bool CanRetry)>();
            var visibleSwipes = new List<(ImageClickRule Rule, ImageMatchHit Hit)>();
            ImageClickRule? waitingRule = null;
            ImageClickRule? waitingForResponse = null;
            // Keep ordinary-button visibility up to date even when this frame is handled by the card batch.
            foreach (var rule in rules.Where(rule => !rule.IsCardRule && !rule.IsSwipe))
            {
                evaluationById.TryGetValue(rule.Target.Id, out var evaluation);
                if (evaluation is { IsAmbiguous: true })
                {
                    if (ambiguityReported.Add(rule.Target.Id))
                        AddLog($"“{rule.Target.Name}”命中多个相似位置（最高 {evaluation.BestScore:P1}），当前要求唯一，因此未点击；列表目标可启用“多处命中选最上方”。");
                }
                else
                    ambiguityReported.Remove(rule.Target.Id);

                if (evaluation is not { IsAmbiguous: false, Hit: { } hit })
                {
                    rule.WasVisible = false;
                    delayStartedAt.Remove(rule);
                    pendingClicks.Remove(rule);
                    continue;
                }

                var canRetry = false;
                if (pendingClicks.TryGetValue(rule, out var pending))
                {
                    if (!pending.IsSameTarget(hit, frameWidth, frameHeight))
                    {
                        pendingClicks.Remove(rule);
                    }
                    else if (Stopwatch.GetElapsedTime(pending.LastAttemptAt, observedAt) < ButtonResponseWait)
                    {
                        waitingForResponse ??= rule;
                    }
                    else if (pending.Attempts < MaxButtonClickAttempts)
                    {
                        canRetry = true;
                    }
                    else
                    {
                        pendingClicks.Remove(rule);
                        AddLog($"“{rule.Target.Name}”重试结束，目标仍在原处，等待目标再次出现。");
                    }
                }

                if (rule.DelayTrigger && !canRetry)
                {
                    if (rule.WasVisible)
                        continue;
                    delayStartedAt.TryAdd(rule, observedAt);
                    if (Stopwatch.GetElapsedTime(delayStartedAt[rule], observedAt) < RuleTriggerDelay)
                    {
                        waitingRule ??= rule;
                        continue;
                    }
                }
                visibleButtons.Add((rule, hit, canRetry));
            }
            foreach (var rule in rules.Where(rule => rule.IsSwipe))
            {
                evaluationById.TryGetValue(rule.Target.Id, out var evaluation);
                if (evaluation is { IsAmbiguous: true })
                {
                    if (ambiguityReported.Add(rule.Target.Id))
                        AddLog($"拖动规则“{rule.Target.Name}”命中多个相似位置（最高 {evaluation.BestScore:P1}），当前要求唯一，因此未滑动。");
                }
                else
                    ambiguityReported.Remove(rule.Target.Id);

                if (evaluation is { IsAmbiguous: false, Hit: { } swipeHit })
                    visibleSwipes.Add((rule, swipeHit));
                else
                    rule.WasVisible = false;
            }
            if (reachedButtonLimit is not null && !pendingClicks.ContainsKey(reachedButtonLimit))
            {
                StopAtTriggerLimit(reachedButtonLimit);
                return;
            }
            var cardMatches = new List<(ImageClickRule Rule, ImageMatchHit Hit)>();
            foreach (var rule in rules.Where(rule => rule.IsCardRule))
            {
                if (evaluationById.TryGetValue(rule.Target.Id, out var evaluation) && evaluation.MultipleHits is { } hits)
                    cardMatches.AddRange(hits.Select(hit => (rule, hit)));
            }
            var cardPlan = commandCards.Plan(cardMatches, frameWidth, frameHeight, DateTime.UtcNow,
                waitForNoblePhantasms: rules.Any(rule => rule.IsNoblePhantasm));
            // Skill icons and the Attack button fan can resemble card labels. Reliable button matches
            // must remain actionable when a card hand has not been established.
            var useOrdinaryButtons = visibleButtons.Any(button => button.CanRetry || button.Hit.Score >= 0.95)
                || (commandCards.VisibleNormalCardCount < 5 && visibleButtons.Count > 0);
            if (useOrdinaryButtons || reachedButtonLimit is not null) cardPlan = [];
            if (cardPlan.Count > 0)
            {
                SetActionStage("选择指令卡");
                var clickFrame = frame;
                var firstCard = true;
                var skippedReason = string.Empty;
                var result = await commandCards.ExecuteVerifiedAsync(cardPlan,
                    async (candidate, token) =>
                    {
                        if (firstCard) { firstCard = false; return candidate; }
                        clickFrame = await CaptureAutomationFrameAsync(device.Serial, token);
                        if (!FrameGuard.IsSameScene(frame.Image, clickFrame.Image))
                        {
                            skippedReason = "选卡画面已经切换";
                            return null;
                        }
                        var hit = await Task.Run(() => _imageMatcher.FindNear(clickFrame.Image,
                            candidate.Rule.Target.ImagePath, candidate.Rule.Threshold, candidate.Hit), token);
                        if (hit is null) skippedReason = "下一张卡已移动或消失";
                        return hit is null ? null : candidate with { Hit = hit };
                    },
                    async (candidate, token) =>
                    {
                        var click = await _adb.TryTapFrameAsync(AdbPath, device.Serial, clickFrame, candidate.Hit, token);
                        if (!click.Clicked) skippedReason = click.Reason;
                        return click.Clicked;
                    },
                    candidate => AddLog($"选卡：已点击{candidate.PositionDescription}“{candidate.Rule.Target.Name}”，{candidate.Rule.TriggerCountDisplay}；坐标 ({candidate.Hit.CenterX}, {candidate.Hit.CenterY})。"),
                    cancellationToken);
                if (result.LimitRule is { } limitRule)
                {
                    StopAtTriggerLimit(limitRule);
                    return;
                }
                if (result.ScreenChanged)
                {
                    StatusText = $"已取消剩余选卡并重新识别：{skippedReason}。";
                    AddLog(StatusText);
                    continue;
                }
                cycleTimer.Stop();
                var nobleCount = cardPlan.Count(candidate => candidate.Rule.IsNoblePhantasm);
                StatusText = $"已选三张不同卡片（宝具 {nobleCount} 张、普通卡 {cardPlan.Count - nobleCount} 张），每张一次；等待进入战斗。本轮 {cycleTimer.Elapsed.TotalSeconds:F2}s。";
                AddLog(StatusText);
                continue;
            }
            string? incompleteCardStatus = null;
            if (reachedButtonLimit is null && commandCards.VisibleCardCount > 0 && !useOrdinaryButtons)
            {
                StatusText = commandCards.IsComplete
                    ? "本轮三张卡已选完，等待选卡界面结束，不重复点击。"
                    : commandCards.WaitingForSettle
                        ? $"已识别宝具 {commandCards.VisibleNoblePhantasmCount} 张、普通卡 {commandCards.VisibleNormalCardCount} 张，等待画面稳定后优先选宝具。"
                        : $"已识别宝具 {commandCards.VisibleNoblePhantasmCount} 张、普通卡 {commandCards.VisibleNormalCardCount} 张，需要合计至少三张；继续等待完整画面。";
                ReportRunObservation(StatusText);
                // A partial/spurious card match must not block visible ordinary buttons.
                // Once a hand has been selected, keep its existing duplicate-click protection.
                if (commandCards.HasSelectedCards && !useOrdinaryButtons)
                    continue;
                incompleteCardStatus = StatusText;
            }

            var now = DateTime.UtcNow;
            var newlyVisible = visibleButtons
                .Where(button => reachedButtonLimit is null || button.Rule == reachedButtonLimit)
                .Where(button => button.CanRetry
                    || (!button.Rule.WasVisible && (now - button.Rule.LastTriggeredUtc).TotalMilliseconds >= 900))
                .ToArray();

            var clickTimer = Stopwatch.StartNew();
            if (newlyVisible.Length > 0)
            {
                var match = newlyVisible.OrderByDescending(candidate => candidate.Hit.Score).First();
                var pending = match.CanRetry ? pendingClicks[match.Rule] : null;
                if (pending is not null && !await Task.Run(() => FrameGuard.IsSameScene(pending.ReferenceImage, bytes), cancellationToken))
                {
                    pendingClicks.Remove(match.Rule);
                    AddLog($"当前场景已切换，取消重试“{match.Rule.Target.Name}”。");
                    continue;
                }

                delayStartedAt.Remove(match.Rule);
                SetActionStage($"点击“{match.Rule.Target.Name}”");
                GuardedClickResult? guardedClick = null;
                try
                {
                    guardedClick = await _adb.TryTapFrameAsync(AdbPath, device.Serial, frame, match.Hit, cancellationToken);
                }
                catch (Exception exception) when (IsCaptureConnectionFailure(exception))
                {
                    StatusText = $"“{match.Rule.Target.Name}”的点击未收到确认，将用新截图复核。{exception.Message}";
                    AddLog(StatusText);
                }
                clickTimer.Stop();
                if (guardedClick is { Clicked: false })
                {
                    StatusText = $"画面已变化或识别已过期，已取消“{match.Rule.Target.Name}”点击并重新识别（{guardedClick.Reason}）。";
                    ReportRunObservation(StatusText);
                    if (pending is null)
                        continue;
                }

                var isRetry = pending is not null;
                pending ??= new PendingButtonClick(match.Hit, bytes, frameWidth, frameHeight, 0, 0, false);
                pending = pending with { Attempts = pending.Attempts + 1, LastAttemptAt = Stopwatch.GetTimestamp() };
                pendingClicks[match.Rule] = pending;
                match.Rule.WasVisible = true;
                if (guardedClick is not { Clicked: true })
                    continue;

                if (!pending.Counted)
                {
                    if (match.Rule.RegisterSuccessfulTrigger())
                        reachedButtonLimit = match.Rule;
                    pendingClicks[match.Rule] = pending with { Counted = true };
                }
                else
                {
                    match.Rule.LastTriggeredUtc = DateTime.UtcNow;
                }
                cycleTimer.Stop();
                var action = match.Rule.PreferTopmostMatch ? "已点击最上方匹配项" : "已点击中心";
                StatusText = isRetry
                    ? $"“{match.Rule.Target.Name}”仍在原处，已执行第 {pending.Attempts - 1} 次重试。"
                    : newlyVisible.Length > 1
                        ? $"同时命中多条规则，已点击匹配度最高的“{match.Rule.Target.Name}”（{match.Hit.Score:P1}）；本轮 {cycleTimer.Elapsed.TotalSeconds:F1} 秒。"
                        : $"命中“{match.Rule.Target.Name}”（{match.Hit.Score:P1}），{action}；本轮 {cycleTimer.Elapsed.TotalSeconds:F1} 秒。";
                AddLog($"{StatusText} {match.Rule.TriggerCountDisplay}；{_adb.CaptureMode} {captureTimer.Elapsed.TotalSeconds:F2}s，匹配 {matchTimer.Elapsed.TotalSeconds:F2}s，点击 {clickTimer.Elapsed.TotalSeconds:F2}s；坐标 ({match.Hit.CenterX}, {match.Hit.CenterY})。");
            }
            else if (reachedButtonLimit is null && visibleSwipes.Count > 0)
            {
                var readySwipes = visibleSwipes
                    .Where(candidate => (now - candidate.Rule.LastTriggeredUtc).TotalMilliseconds >= 900)
                    .OrderByDescending(candidate => candidate.Hit.Score)
                    .ToArray();
                if (readySwipes.Length > 0)
                {
                    var swipeMatch = readySwipes[0];
                    var dirLabel = ImageClickRule.GetSwipeDirectionLabel(swipeMatch.Rule.SwipeDirection);
                    SetActionStage($"{dirLabel}拖动“{swipeMatch.Rule.Target.Name}”");
                    GuardedClickResult? check = null;
                    try
                    {
                        check = await _adb.TryTapFrameAsync(AdbPath, device.Serial, frame, swipeMatch.Hit, cancellationToken, checkOnly: true);
                    }
                    catch (Exception exception) when (IsCaptureConnectionFailure(exception))
                    {
                        StatusText = $"拖动前画面复核中断，将重新识别。{exception.Message}";
                        AddLog(StatusText);
                        continue;
                    }
                    if (check is not { Clicked: true })
                    {
                        StatusText = $"画面已变化，已取消“{swipeMatch.Rule.Target.Name}”拖动并重新识别（{check?.Reason}）。";
                        ReportRunObservation(StatusText);
                        continue;
                    }
                    var (x1, y1, x2, y2) = swipeMatch.Rule.ComputeSwipeCoordinates(swipeMatch.Hit, frameWidth, frameHeight);
                    try
                    {
                        await _adb.SwipeAsync(AdbPath, device.Serial, x1, y1, x2, y2, swipeMatch.Rule.SwipeDurationMs, cancellationToken);
                    }
                    catch (Exception exception) when (IsCaptureConnectionFailure(exception))
                    {
                        StatusText = $"拖动命令执行失败，将重试识别。{exception.Message}";
                        AddLog(StatusText);
                        continue;
                    }
                    clickTimer.Stop();
                    var reachedSwipeLimit = swipeMatch.Rule.RegisterSuccessfulTrigger();
                    cycleTimer.Stop();
                    StatusText = $"命中“{swipeMatch.Rule.Target.Name}”（{swipeMatch.Hit.Score:P1}），已{dirLabel}拖动 ({x1},{y1})→({x2},{y2})；本轮 {cycleTimer.Elapsed.TotalSeconds:F1} 秒。";
                    AddLog($"{StatusText} {swipeMatch.Rule.TriggerCountDisplay}；速度 {swipeMatch.Rule.SwipeSpeedPxPerSec}px/s，时长 {swipeMatch.Rule.SwipeDurationMs}ms。");
                    if (reachedSwipeLimit)
                    {
                        StopAtTriggerLimit(swipeMatch.Rule);
                        return;
                    }
                }
                else
                {
                    cycleTimer.Stop();
                    StatusText = $"已命中拖动规则“{visibleSwipes[0].Rule.Target.Name}”，等待滑动冷却结束。";
                    ReportRunObservation(StatusText);
                }
            }
            else
            {
                cycleTimer.Stop();
                var ambiguousNames = rules.Where(rule => ambiguityReported.Contains(rule.Target.Id)).Select(rule => rule.Target.Name).Take(3).ToArray();
                StatusText = ambiguousNames.Length > 0
                    ? $"“{string.Join("、", ambiguousNames)}”命中多处，当前要求唯一而未点击；列表目标可启用“多处命中选最上方”。"
                    : $"持续监控中：本轮 {cycleTimer.Elapsed.TotalSeconds:F2}s（{_adb.CaptureMode} {captureTimer.Elapsed.TotalSeconds:F2}s，匹配 {matchTimer.Elapsed.TotalSeconds:F2}s）。";
                var visible = rules.Where(rule => !rule.IsCardRule && evaluationById.TryGetValue(rule.Target.Id, out var e) && e.Hit is not null).Select(rule => rule.Target.Name).Take(3).ToArray();
                var waitingClick = reachedButtonLimit ?? waitingForResponse;
                if (waitingClick is not null)
                {
                    StatusText = $"正在复核“{waitingClick.Target.Name}”的点击结果。";
                    ReportRunObservation(StatusText);
                }
                else if (waitingRule is not null)
                {
                    StatusText = $"“{waitingRule.Target.Name}”已命中，等满 2 秒后复核并点击。";
                    ReportRunObservation(StatusText);
                }
                else if (visible.Length == 0 && incompleteCardStatus is not null)
                {
                    StatusText = incompleteCardStatus;
                    ReportRunObservation(StatusText);
                }
                else if (ambiguousNames.Length > 0)
                    ReportRunObservation(StatusText);
                else if (visible.Length > 0)
                {
                    StatusText = $"已识别“{string.Join("、", visible)}”，当前等待目标消失后重新触发或点击冷却结束。";
                    ReportRunObservation(StatusText);
                }
                else
                {
                    var best = evaluations.MaxBy(e => e.BestScore);
                    var bestRule = best is null ? null : rules.FirstOrDefault(rule => rule.Target.Id == best.Id);
                    StatusText = bestRule is null ? "当前画面未命中规则。"
                        : $"当前画面未命中可执行规则；最高“{bestRule.Target.Name}”{best!.BestScore:P1}，阈值 {bestRule.Threshold:P0}。";
                    ReportRunObservation(StatusText);
                }
            }
        }
    }

    private async Task<AdbCapturedFrame> CaptureAutomationFrameAsync(string serial, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var frame = await _adb.CaptureFrameAsync(AdbPath, serial, cancellationToken);
                if (frame.DeviceFrameId is not null)
                    return frame;
                throw new IOException($"快速截图组件不可用。{_adb.FastCaptureFailure}");
            }
            catch (Exception exception) when (IsCaptureConnectionFailure(exception))
            {
                if (attempt >= MaxCaptureReconnects)
                    throw new IOException($"ADB 截图连接未能恢复，自动执行已停止。{exception.Message}", exception);

                RunStageText = "重新连接 ADB";
                StatusText = $"ADB 截图中断，正在进行第 {attempt + 1} 次重连。{exception.Message}";
                AddLog(StatusText);
                await _adb.ResetCaptureConnectionAsync();
                await Task.Delay(TimeSpan.FromMilliseconds(500 * (attempt + 1)), cancellationToken);
            }
        }
    }

    private static bool IsCaptureConnectionFailure(Exception exception) =>
        exception is IOException or InvalidOperationException or TimeoutException;

    private sealed record PendingButtonClick(ImageMatchHit Hit, byte[] ReferenceImage, int FrameWidth, int FrameHeight,
        int Attempts, long LastAttemptAt, bool Counted)
    {
        public bool IsSameTarget(ImageMatchHit hit, int frameWidth, int frameHeight) =>
            frameWidth == FrameWidth && frameHeight == FrameHeight
            && Math.Abs(hit.CenterX - Hit.CenterX) <= Math.Max(4, Hit.Width / 4)
            && Math.Abs(hit.CenterY - Hit.CenterY) <= Math.Max(4, Hit.Height / 4);
    }

    private void StopAtTriggerLimit(ImageClickRule rule)
    {
        StatusText = $"规则“{rule.Target.Name}”已触发 {rule.TriggerCount} / {rule.MaxTriggerCount} 次，达到上限，整个流程已停止。";
        AddLog(StatusText);
    }

    private void LoadImageTargets()
    {
        if (!Directory.Exists(_templateDirectory))
            return;

        foreach (var path in Directory.GetFiles(_templateDirectory, "target_*.png").OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var (width, height) = _imageMatcher.GetImageSize(path);
                var namePath = GetTargetNamePath(path);
                var name = File.Exists(namePath) ? File.ReadAllText(namePath).Trim() : null;
                ImageTargets.Add(new ImageMatchTarget(Path.GetFileNameWithoutExtension(path), path, width, height, new Bitmap(path), name));
            }
            catch (Exception exception)
            {
                AddLog($"忽略无法载入的图片模板：{Path.GetFileName(path)}（{exception.Message}）");
            }
        }
        SelectedImageTarget = ImageTargets.FirstOrDefault();
    }

    private void ReplaceRuleTarget(ImageMatchTarget target)
    {
        foreach (var set in RuleSets)
        {
            for (var index = 0; index < set.Rules.Count; index++)
            {
                var rule = set.Rules[index];
                if (!rule.Target.Id.Equals(target.Id, StringComparison.OrdinalIgnoreCase))
                    continue;
                var replacement = rule.WithTarget(target);
                set.Rules[index] = replacement;
                if (ReferenceEquals(SelectedClickRule, rule))
                    SelectedClickRule = replacement;
                break;
            }
        }
    }

    private bool TryGetSelectedImageTarget(out ImageMatchTarget target)
    {
        if (SelectedImageTarget is { } selected)
        {
            target = selected;
            return true;
        }
        target = null!;
        StatusText = "先读取截图并框选一个图片目标。";
        return false;
    }

    private bool TryGetReadyDevice(out AdbDevice device)
    {
        if (SelectedDevice is { IsReady: true } selected)
        {
            device = selected;
            return true;
        }

        device = null!;
        StatusText = SelectedDevice is null
            ? "请先刷新并选择一台设备。"
            : "所选设备未授权或不可用；请在平板上允许 USB 调试，然后刷新设备。";
        return false;
    }

    private void UpdatePreview(byte[] bytes)
    {
        _latestScreenshot = bytes;
        using var stream = new MemoryStream(bytes);
        var bitmap = new Bitmap(stream);
        var previous = PreviewImage;
        PreviewImage = bitmap;
        previous?.Dispose();
        ScreenSizeText = $"{bitmap.PixelSize.Width} × {bitmap.PixelSize.Height}";
    }

    private void AddLog(string message)
    {
        var line = $"{DateTime.Now:HH:mm:ss.fff}  {message}";
        _runLog.Write(line);
        Logs.Insert(0, line);
        while (Logs.Count > 100)
            Logs.RemoveAt(Logs.Count - 1);
        OnPropertyChanged(nameof(HasLogs));
    }

    private void ReportRunObservation(string message)
    {
        var now = DateTime.UtcNow;
        if (_runObservations.TryGetValue(message, out var previous) && now - previous < TimeSpan.FromSeconds(3)) return;
        if (_runObservations.Count >= 64) _runObservations.Clear();
        _runObservations[message] = now;
        AddLog(message);
    }

    private static bool TryParseThreshold(string value, out double threshold) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out threshold)
        && threshold is >= 0.5 and <= 0.99;

    private static string GetTargetNamePath(string imagePath) => Path.ChangeExtension(imagePath, ".name");

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _runCancellation?.Cancel();
        FlushPendingSave();
        SaveUiSettings();
        _autoSaveCts?.Cancel();
        _autoSaveCts?.Dispose();
        DisposePreview();
        _adb.Dispose();
        _imageMatcher.Dispose();
        _runLog.Dispose();
    }

    partial void OnSelectedImageTargetChanged(ImageMatchTarget? oldValue, ImageMatchTarget? newValue)
    {
        SelectedImageTargetName = newValue?.Name ?? string.Empty;
    }

    partial void OnSelectedClickRuleChanged(ImageClickRule? oldValue, ImageClickRule? newValue)
    {
        _syncingRuleEditor = true;
        try
        {
            RuleValidationError = string.Empty;
            var threshold = newValue?.Threshold ?? DefaultMatchThreshold;
            SelectedRuleThresholdValue = threshold;
            SelectedRuleThreshold = threshold.ToString("0.00", CultureInfo.InvariantCulture);
            SelectedRuleTriggerLimit = newValue?.MaxTriggerCount?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            SelectedRuleIsEnabled = newValue?.IsEnabled ?? true;
            SelectedRuleTargetName = newValue?.Target.Name ?? string.Empty;
            SelectedSwipeDirection = newValue?.SwipeDirection ?? SwipeDirection.Up;
            SelectedSwipeSpeed = (newValue?.SwipeSpeedPxPerSec ?? ImageClickRule.DefaultSwipeSpeedPxPerSec).ToString(CultureInfo.InvariantCulture);
            SelectedSwipeDurationMs = (newValue?.SwipeDurationMs ?? ImageClickRule.DefaultSwipeDurationMs).ToString(CultureInfo.InvariantCulture);
            SelectedSwipeOriginIndex = newValue?.SwipeFromTargetCenter == true ? 1 : 0;
            SelectedRuleModeIndex = newValue switch
            {
                { IsSwipe: true } => SwipeRuleModeIndex,
                { DelayTrigger: true } => DelayedRuleModeIndex,
                { IsNoblePhantasm: true } => 3,
                { IsCommandCard: true } => 2,
                { PreferTopmostMatch: true } => 1,
                _ => 0
            };
        }
        finally
        {
            _syncingRuleEditor = false;
        }
    }
}
