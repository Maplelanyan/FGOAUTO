using CommunityToolkit.Mvvm.ComponentModel;

namespace FgoAuto.Models;

public enum SwipeDirection
{
    Up = 0,
    Down = 1,
    Left = 2,
    Right = 3
}

public sealed class ImageClickRule : ObservableObject
{
    public const double DefaultThreshold = 0.82;
    public const int DefaultSwipeSpeedPxPerSec = 800;
    public const int MinSwipeSpeedPxPerSec = 100;
    public const int MaxSwipeSpeedPxPerSec = 6000;
    public const int DefaultSwipeDurationMs = 400;
    public const int MinSwipeDurationMs = 50;
    public const int MaxSwipeDurationMs = 3000;

    private long _triggerCount;

    private double _threshold;
    private int? _maxTriggerCount;
    private bool _isCommandCard;
    private bool _isNoblePhantasm;
    private bool _preferTopmostMatch;
    private bool _delayTrigger;
    private bool _isSwipe;
    private SwipeDirection _swipeDirection;
    private int _swipeSpeedPxPerSec;
    private int _swipeDurationMs;
    private bool _swipeFromTargetCenter;
    private bool _isEnabled;

    public ImageMatchTarget Target { get; }
    public double Threshold => _threshold;
    public int? MaxTriggerCount => _maxTriggerCount;
    public bool IsCommandCard => _isCommandCard;
    public bool IsNoblePhantasm => _isNoblePhantasm;
    public bool IsCardRule => IsCommandCard || IsNoblePhantasm;
    public bool PreferTopmostMatch => _preferTopmostMatch;
    public bool DelayTrigger => _delayTrigger;
    public bool IsSwipe => _isSwipe;
    public SwipeDirection SwipeDirection => _swipeDirection;
    public int SwipeSpeedPxPerSec => _swipeSpeedPxPerSec;
    public int SwipeDurationMs => _swipeDurationMs;
    public bool SwipeFromTargetCenter => _swipeFromTargetCenter;
    public bool IsEnabled => _isEnabled;
    public double CardOpacity => _isEnabled ? 1.0 : 0.48;
    public long TriggerCount => _triggerCount;
    public bool HasReachedTriggerLimit => MaxTriggerCount is { } limit && TriggerCount >= limit;
    public string Name => Target.Name;
    public string Display => $"{Target.Name}  ·  {ExecutionDescription}（{Threshold:P0}）";
    public string ThresholdText => $"{Threshold:P0}";
    public string ModeBadgeText => this switch
    {
        { IsSwipe: true } => $"{GetSwipeDirectionLabel(SwipeDirection)}拖动",
        { IsNoblePhantasm: true } => "宝具优先",
        { IsCommandCard: true } => "普通指令卡",
        { PreferTopmostMatch: true } => "列表首项",
        { DelayTrigger: true } => "延迟 2s",
        _ => "普通单点"
    };
    public bool IsStandardMode => !IsSwipe && !IsNoblePhantasm && !IsCommandCard && !PreferTopmostMatch && !DelayTrigger;
    private string ExecutionDescription => this switch
    {
        { IsSwipe: true } => $"{GetSwipeDirectionLabel(SwipeDirection)}拖动（{SwipeSpeedPxPerSec}px/s · {SwipeDurationMs}ms）",
        { IsNoblePhantasm: true } => "宝具优先",
        { IsCommandCard: true } => "普通指令卡补齐三张",
        { PreferTopmostMatch: true } => "多处命中选最上方",
        { DelayTrigger: true } => "2 秒后触发",
        _ => "命中后点击中心"
    };
    public string TriggerCountDisplay => MaxTriggerCount is { } limit
        ? $"已触发 {TriggerCount} / {limit} 次 · 达限停止全部"
        : $"已触发 {TriggerCount} 次 · 无限次";
    public string TriggerShortDisplay => MaxTriggerCount is { } limit
        ? $"{TriggerCount} / {limit}"
        : $"{TriggerCount} 次";
    public Avalonia.Media.Imaging.Bitmap Thumbnail => Target.Thumbnail;

    public bool WasVisible { get; set; }
    public DateTime LastTriggeredUtc { get; set; }

    public ImageClickRule(ImageMatchTarget target, double threshold, int? maxTriggerCount = null,
        bool? isCommandCard = null, bool? preferTopmostMatch = null, bool? isNoblePhantasm = null,
        bool delayTrigger = false, bool isEnabled = true,
        bool isSwipe = false, SwipeDirection swipeDirection = SwipeDirection.Up,
        int swipeSpeedPxPerSec = DefaultSwipeSpeedPxPerSec, int swipeDurationMs = DefaultSwipeDurationMs,
        bool swipeFromTargetCenter = false)
    {
        if (maxTriggerCount is <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxTriggerCount), "触发次数上限必须为正整数。");
        Target = target;
        _threshold = threshold;
        _maxTriggerCount = maxTriggerCount;
        _isEnabled = isEnabled;
        _isSwipe = isSwipe;
        _swipeDirection = swipeDirection;
        _swipeSpeedPxPerSec = NormalizeSwipeSpeed(swipeSpeedPxPerSec);
        _swipeDurationMs = NormalizeSwipeDuration(swipeDurationMs);
        _swipeFromTargetCenter = swipeFromTargetCenter;
        _delayTrigger = !_isSwipe && delayTrigger;
        _isNoblePhantasm = !_isSwipe && !_delayTrigger && (isNoblePhantasm ?? IsNoblePhantasmName(target.Name));
        _isCommandCard = !_isSwipe && !_delayTrigger && !_isNoblePhantasm && (isCommandCard ?? IsCommandCardName(target.Name));
        _preferTopmostMatch = !_isSwipe && !_delayTrigger && !IsCardRule && (preferTopmostMatch ?? IsSupportName(target.Name));
    }

    public static int NormalizeSwipeSpeed(int value) =>
        value <= 0 ? DefaultSwipeSpeedPxPerSec : Math.Clamp(value, MinSwipeSpeedPxPerSec, MaxSwipeSpeedPxPerSec);

    public static int NormalizeSwipeDuration(int value) =>
        value <= 0 ? DefaultSwipeDurationMs : Math.Clamp(value, MinSwipeDurationMs, MaxSwipeDurationMs);

    public static string GetSwipeDirectionLabel(SwipeDirection direction) => direction switch
    {
        SwipeDirection.Up => "向上",
        SwipeDirection.Down => "向下",
        SwipeDirection.Left => "向左",
        SwipeDirection.Right => "向右",
        _ => "向上"
    };

    public (int X1, int Y1, int X2, int Y2) ComputeSwipeCoordinates(ImageMatchHit hit, int frameWidth, int frameHeight)
    {
        var marginX = Math.Clamp(frameWidth / 16, 16, Math.Max(16, frameWidth / 4));
        var marginY = Math.Clamp(frameHeight / 16, 16, Math.Max(16, frameHeight / 4));
        var minX = marginX;
        var maxX = Math.Max(minX, frameWidth - marginX);
        var minY = marginY;
        var maxY = Math.Max(minY, frameHeight - marginY);
        var distance = Math.Max(10, (int)Math.Round(SwipeSpeedPxPerSec * (SwipeDurationMs / 1000.0)));

        if (SwipeFromTargetCenter)
        {
            var x1 = Math.Clamp(hit.CenterX, minX, maxX);
            var y1 = Math.Clamp(hit.CenterY, minY, maxY);
            return SwipeDirection switch
            {
                SwipeDirection.Up => (x1, y1, x1, Math.Clamp(y1 - distance, minY, maxY)),
                SwipeDirection.Down => (x1, y1, x1, Math.Clamp(y1 + distance, minY, maxY)),
                SwipeDirection.Left => (x1, y1, Math.Clamp(x1 - distance, minX, maxX), y1),
                SwipeDirection.Right => (x1, y1, Math.Clamp(x1 + distance, minX, maxX), y1),
                _ => (x1, y1, x1, Math.Clamp(y1 - distance, minY, maxY))
            };
        }

        var centerX = frameWidth / 2;
        var centerY = frameHeight / 2;
        var maxHalfX = Math.Max(0, (maxX - minX) / 2);
        var maxHalfY = Math.Max(0, (maxY - minY) / 2);
        var halfX = Math.Min(distance / 2, maxHalfX);
        var halfY = Math.Min(distance / 2, maxHalfY);

        return SwipeDirection switch
        {
            SwipeDirection.Up => (centerX, Math.Clamp(centerY + halfY, minY, maxY), centerX, Math.Clamp(centerY - halfY, minY, maxY)),
            SwipeDirection.Down => (centerX, Math.Clamp(centerY - halfY, minY, maxY), centerX, Math.Clamp(centerY + halfY, minY, maxY)),
            SwipeDirection.Left => (Math.Clamp(centerX + halfX, minX, maxX), centerY, Math.Clamp(centerX - halfX, minX, maxX), centerY),
            SwipeDirection.Right => (Math.Clamp(centerX - halfX, minX, maxX), centerY, Math.Clamp(centerX + halfX, minX, maxX), centerY),
            _ => (centerX, Math.Clamp(centerY + halfY, minY, maxY), centerX, Math.Clamp(centerY - halfY, minY, maxY))
        };
    }

    public void SetEnabled(bool enabled)
    {
        if (_isEnabled == enabled)
            return;
        _isEnabled = enabled;
        OnPropertyChanged(nameof(IsEnabled));
        OnPropertyChanged(nameof(CardOpacity));
    }

    public void ResetForRun()
    {
        WasVisible = false;
        LastTriggeredUtc = DateTime.MinValue;
        UpdateTriggerCount(0);
    }

    public bool RegisterSuccessfulTrigger()
    {
        WasVisible = true;
        LastTriggeredUtc = DateTime.UtcNow;
        UpdateTriggerCount(TriggerCount + 1);
        return HasReachedTriggerLimit;
    }

    public void UpdateSettings(double threshold, int? maxTriggerCount,
        bool isCommandCard, bool preferTopmostMatch, bool isNoblePhantasm, bool delayTrigger,
        bool isSwipe = false, SwipeDirection? swipeDirection = null,
        int? swipeSpeedPxPerSec = null, int? swipeDurationMs = null, bool? swipeFromTargetCenter = null)
    {
        if (maxTriggerCount is <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxTriggerCount), "触发次数上限必须为正整数。");
        _threshold = threshold;
        _maxTriggerCount = maxTriggerCount;
        _isSwipe = isSwipe;
        if (swipeDirection is { } dir) _swipeDirection = dir;
        if (swipeSpeedPxPerSec is { } speed) _swipeSpeedPxPerSec = NormalizeSwipeSpeed(speed);
        if (swipeDurationMs is { } dur) _swipeDurationMs = NormalizeSwipeDuration(dur);
        if (swipeFromTargetCenter is { } fromTarget) _swipeFromTargetCenter = fromTarget;
        _delayTrigger = !_isSwipe && delayTrigger;
        _isNoblePhantasm = !_isSwipe && !_delayTrigger && isNoblePhantasm;
        _isCommandCard = !_isSwipe && !_delayTrigger && !_isNoblePhantasm && isCommandCard;
        _preferTopmostMatch = !_isSwipe && !_delayTrigger && !IsCardRule && preferTopmostMatch;

        OnPropertyChanged(nameof(Threshold));
        OnPropertyChanged(nameof(ThresholdText));
        OnPropertyChanged(nameof(MaxTriggerCount));
        OnPropertyChanged(nameof(IsCommandCard));
        OnPropertyChanged(nameof(IsNoblePhantasm));
        OnPropertyChanged(nameof(IsCardRule));
        OnPropertyChanged(nameof(PreferTopmostMatch));
        OnPropertyChanged(nameof(DelayTrigger));
        OnPropertyChanged(nameof(IsSwipe));
        OnPropertyChanged(nameof(SwipeDirection));
        OnPropertyChanged(nameof(SwipeSpeedPxPerSec));
        OnPropertyChanged(nameof(SwipeDurationMs));
        OnPropertyChanged(nameof(SwipeFromTargetCenter));
        OnPropertyChanged(nameof(IsStandardMode));
        OnPropertyChanged(nameof(ModeBadgeText));
        OnPropertyChanged(nameof(Display));
        OnPropertyChanged(nameof(TriggerCountDisplay));
        OnPropertyChanged(nameof(TriggerShortDisplay));
        OnPropertyChanged(nameof(HasReachedTriggerLimit));
    }

    public ImageClickRule WithSettings(double threshold, int? maxTriggerCount,
        bool? isCommandCard = null, bool? preferTopmostMatch = null, bool? isNoblePhantasm = null, bool? delayTrigger = null) =>
        Copy(Target, threshold, maxTriggerCount, isCommandCard ?? IsCommandCard, preferTopmostMatch ?? PreferTopmostMatch,
            isNoblePhantasm ?? IsNoblePhantasm, delayTrigger ?? DelayTrigger);

    public ImageClickRule WithTarget(ImageMatchTarget target) =>
        Copy(target, Threshold, MaxTriggerCount, IsCommandCard, PreferTopmostMatch, IsNoblePhantasm, DelayTrigger);

    public static bool IsCommandCardName(string name) => new[] { "红卡", "蓝卡", "绿卡", "Buster", "Arts", "Quick" }
        .Contains(name.Trim(), StringComparer.OrdinalIgnoreCase);

    public static bool IsSupportName(string name)
    {
        var normalized = name.Trim();
        return normalized.EndsWith("助战", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("Support", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsNoblePhantasmName(string name)
    {
        var normalized = name.Trim();
        return new[] { "宝具", "宝具1", "宝具2", "宝具3", "宝具一", "宝具二", "宝具三", "大招", "大招1", "大招2", "大招3" }
            .Any(suffix => normalized.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            || normalized.Equals("NP", StringComparison.OrdinalIgnoreCase);
    }

    private ImageClickRule Copy(ImageMatchTarget target, double threshold, int? maxTriggerCount,
        bool isCommandCard, bool preferTopmostMatch, bool isNoblePhantasm, bool delayTrigger) =>
        new(target, threshold, maxTriggerCount, isCommandCard, preferTopmostMatch, isNoblePhantasm, delayTrigger,
            _isEnabled, _isSwipe, _swipeDirection, _swipeSpeedPxPerSec, _swipeDurationMs, _swipeFromTargetCenter)
    {
        _triggerCount = this._triggerCount,
        WasVisible = this.WasVisible,
        LastTriggeredUtc = this.LastTriggeredUtc,
    };

    private void UpdateTriggerCount(long value)
    {
        if (SetProperty(ref _triggerCount, value, nameof(TriggerCount)))
        {
            OnPropertyChanged(nameof(TriggerCountDisplay));
            OnPropertyChanged(nameof(TriggerShortDisplay));
            OnPropertyChanged(nameof(HasReachedTriggerLimit));
        }
    }
}
