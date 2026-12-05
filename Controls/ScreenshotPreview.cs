using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace FgoAuto.Controls;

public sealed class SelectionRegionEventArgs(int left, int top, int width, int height) : EventArgs
{
    public int Left { get; } = left;
    public int Top { get; } = top;
    public int Width { get; } = width;
    public int Height { get; } = height;
}

public sealed record PreviewSwipeVector(int X1, int Y1, int X2, int Y2, string Label);

public sealed record PreviewMatchOverlay(int Left, int Top, int Width, int Height, string Label, bool IsPrimary,
    bool IsAmbiguous = false, PreviewSwipeVector? SwipeVector = null);

public sealed class ScreenshotPreview : Control
{
    private static readonly IBrush DimOverlayBrush = new SolidColorBrush(Color.FromArgb(115, 0, 0, 0));
    private static readonly IBrush SelectionFillBrush = new SolidColorBrush(Color.FromArgb(24, 10, 132, 255));
    private static readonly IPen SelectionOuterPen = new Pen(new SolidColorBrush(Color.FromRgb(10, 132, 255)), 2);
    private static readonly IPen SelectionInnerPen = new Pen(new SolidColorBrush(Color.FromArgb(210, 255, 255, 255)), 1);
    private static readonly IBrush HandleFillBrush = Brushes.White;
    private static readonly IPen HandleBorderPen = new Pen(new SolidColorBrush(Color.FromRgb(10, 132, 255)), 1.5);
    private static readonly IBrush BadgeBackgroundBrush = new SolidColorBrush(Color.FromArgb(220, 24, 24, 28));
    private static readonly IPen BadgeBorderPen = new Pen(new SolidColorBrush(Color.FromArgb(80, 255, 255, 255)), 1);
    private static readonly Typeface BadgeTypeface = new("Inter, Microsoft YaHei UI, Segoe UI, sans-serif", FontStyle.Normal, FontWeight.SemiBold);

    private static readonly IBrush PrimaryHitFill = new SolidColorBrush(Color.FromArgb(44, 48, 209, 88));
    private static readonly IPen PrimaryHitPen = new Pen(new SolidColorBrush(Color.FromRgb(48, 209, 88)), 2.5);
    private static readonly IBrush PrimaryCenterBrush = new SolidColorBrush(Color.FromRgb(48, 209, 88));
    private static readonly IPen PrimaryBadgePen = new Pen(new SolidColorBrush(Color.FromRgb(48, 209, 88)), 1.2);

    private static readonly IBrush SecondaryHitFill = new SolidColorBrush(Color.FromArgb(34, 10, 132, 255));
    private static readonly IPen SecondaryHitPen = new Pen(new SolidColorBrush(Color.FromRgb(10, 132, 255)), 2);
    private static readonly IPen SecondaryBadgePen = new Pen(new SolidColorBrush(Color.FromRgb(10, 132, 255)), 1);

    private static readonly IBrush AmbiguousHitFill = new SolidColorBrush(Color.FromArgb(40, 255, 159, 10));
    private static readonly IPen AmbiguousHitPen = new Pen(new SolidColorBrush(Color.FromRgb(255, 159, 10)), 2);
    private static readonly IPen AmbiguousBadgePen = new Pen(new SolidColorBrush(Color.FromRgb(255, 159, 10)), 1.2);

    private static readonly IBrush SwipeColorBrush = new SolidColorBrush(Color.FromRgb(50, 173, 230));
    private static readonly IPen SwipeGlowPen = new Pen(new SolidColorBrush(Color.FromArgb(95, 50, 173, 230)), 7, lineCap: PenLineCap.Round);
    private static readonly IPen SwipeLinePen = new Pen(new SolidColorBrush(Color.FromRgb(50, 173, 230)), 3, lineCap: PenLineCap.Round);
    private static readonly IPen SwipeBadgePen = new Pen(new SolidColorBrush(Color.FromRgb(50, 173, 230)), 1.2);

    public static readonly StyledProperty<Bitmap?> SourceProperty =
        AvaloniaProperty.Register<ScreenshotPreview, Bitmap?>(nameof(Source));

    public static readonly StyledProperty<bool> IsSelectingProperty =
        AvaloniaProperty.Register<ScreenshotPreview, bool>(nameof(IsSelecting));

    public static readonly StyledProperty<bool> KeepSelectionVisibleProperty =
        AvaloniaProperty.Register<ScreenshotPreview, bool>(nameof(KeepSelectionVisible));

    public static readonly StyledProperty<IReadOnlyList<PreviewMatchOverlay>?> MatchOverlaysProperty =
        AvaloniaProperty.Register<ScreenshotPreview, IReadOnlyList<PreviewMatchOverlay>?>(nameof(MatchOverlays));

    public static readonly StyledProperty<long> FrameNumberProperty =
        AvaloniaProperty.Register<ScreenshotPreview, long>(nameof(FrameNumber));

    private PixelPoint? _dragStart;
    private PixelRegion? _selection;
    private long _lastRenderedFrame = -1;

    public long FrameNumber { get => GetValue(FrameNumberProperty); set => SetValue(FrameNumberProperty, value); }
    public long RenderedFrameCount { get; private set; }

    public Bitmap? Source
    {
        get => GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public bool IsSelecting
    {
        get => GetValue(IsSelectingProperty);
        set => SetValue(IsSelectingProperty, value);
    }

    public bool KeepSelectionVisible
    {
        get => GetValue(KeepSelectionVisibleProperty);
        set => SetValue(KeepSelectionVisibleProperty, value);
    }

    public IReadOnlyList<PreviewMatchOverlay>? MatchOverlays
    {
        get => GetValue(MatchOverlaysProperty);
        set => SetValue(MatchOverlaysProperty, value);
    }

    public event EventHandler<SelectionRegionEventArgs>? SelectionUpdated;
    public event EventHandler<SelectionRegionEventArgs>? SelectionCompleted;
    public event EventHandler? OverlayDismissed;

    static ScreenshotPreview()
    {
        AffectsRender<ScreenshotPreview>(SourceProperty, IsSelectingProperty, KeepSelectionVisibleProperty, MatchOverlaysProperty, FrameNumberProperty);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsSelectingProperty)
        {
            Cursor = IsSelecting ? new Cursor(StandardCursorType.Cross) : Cursor.Default;
            if (IsSelecting)
                _selection = null;
            else if (!KeepSelectionVisible && _dragStart is null)
                _selection = null;
        }
        else if (change.Property == KeepSelectionVisibleProperty)
        {
            if (!KeepSelectionVisible && !IsSelecting && _dragStart is null)
            {
                _selection = null;
                InvalidateVisual();
            }
        }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var bitmap = Source;
        if (bitmap is null)
            return;

        var destination = GetDestinationRect(bitmap);
        if (destination.Width <= 0 || destination.Height <= 0)
            return;

        var source = new Rect(0, 0, bitmap.PixelSize.Width, bitmap.PixelSize.Height);
        context.DrawImage(bitmap, source, destination);
        var hasOverlays = MatchOverlays is { Count: > 0 };
        if (!IsSelecting && !KeepSelectionVisible && !hasOverlays && FrameNumber > 0 && _lastRenderedFrame != FrameNumber)
        {
            _lastRenderedFrame = FrameNumber;
            RenderedFrameCount++;
        }

        var scaleX = destination.Width / bitmap.PixelSize.Width;
        var scaleY = destination.Height / bitmap.PixelSize.Height;

        if (_selection is { } selection)
        {
            var selectionRect = new Rect(
                destination.X + selection.Left * scaleX,
                destination.Y + selection.Top * scaleY,
                selection.Width * scaleX,
                selection.Height * scaleY);

            DrawDimmedSurrounding(context, destination, selectionRect);
            context.DrawRectangle(SelectionFillBrush, SelectionOuterPen, selectionRect, 2, 2);
            if (selectionRect.Width > 6 && selectionRect.Height > 6)
                context.DrawRectangle(null, SelectionInnerPen, selectionRect.Deflate(1.5), 1, 1);

            DrawCornerHandles(context, selectionRect);
            DrawLabelBadge(context, destination, selectionRect, $"{selection.Width} × {selection.Height}", BadgeBorderPen);
            return;
        }

        if (MatchOverlays is { Count: > 0 } overlays)
        {
            foreach (var overlay in overlays)
            {
                var hitRect = new Rect(
                    destination.X + overlay.Left * scaleX,
                    destination.Y + overlay.Top * scaleY,
                    Math.Max(4, overlay.Width * scaleX),
                    Math.Max(4, overlay.Height * scaleY));

                var (fill, pen, badgePen) = overlay.IsAmbiguous
                    ? (AmbiguousHitFill, AmbiguousHitPen, AmbiguousBadgePen)
                    : overlay.IsPrimary
                        ? (PrimaryHitFill, PrimaryHitPen, PrimaryBadgePen)
                        : (SecondaryHitFill, SecondaryHitPen, SecondaryBadgePen);

                context.DrawRectangle(fill, pen, hitRect, 3, 3);
                if (overlay.IsPrimary && !overlay.IsAmbiguous)
                {
                    var center = hitRect.Center;
                    context.DrawEllipse(Brushes.White, PrimaryHitPen, center, 4.5, 4.5);
                    context.DrawEllipse(PrimaryCenterBrush, null, center, 2, 2);
                }
                if (!string.IsNullOrWhiteSpace(overlay.Label))
                    DrawLabelBadge(context, destination, hitRect, overlay.Label, badgePen);

                if (overlay.SwipeVector is { } swipe)
                    DrawSwipeArrow(context, destination, swipe, scaleX, scaleY);
            }
        }
    }

    private static void DrawSwipeArrow(DrawingContext context, Rect bounds, PreviewSwipeVector swipe, double scaleX, double scaleY)
    {
        var start = new Point(bounds.X + swipe.X1 * scaleX, bounds.Y + swipe.Y1 * scaleY);
        var end = new Point(bounds.X + swipe.X2 * scaleX, bounds.Y + swipe.Y2 * scaleY);
        context.DrawLine(SwipeGlowPen, start, end);
        context.DrawLine(SwipeLinePen, start, end);
        context.DrawEllipse(Brushes.White, SwipeLinePen, start, 5, 5);

        var dx = end.X - start.X;
        var dy = end.Y - start.Y;
        var len = Math.Sqrt(dx * dx + dy * dy);
        if (len > 2)
        {
            var ux = dx / len;
            var uy = dy / len;
            const double headLen = 13;
            const double headWidth = 7;
            var tip = end;
            var left = new Point(end.X - ux * headLen - uy * headWidth, end.Y - uy * headLen + ux * headWidth);
            var right = new Point(end.X - ux * headLen + uy * headWidth, end.Y - uy * headLen - ux * headWidth);
            var arrow = new StreamGeometry();
            using (var g = arrow.Open())
            {
                g.BeginFigure(tip, true);
                g.LineTo(left);
                g.LineTo(right);
                g.EndFigure(true);
            }
            context.DrawGeometry(SwipeColorBrush, null, arrow);
        }

        if (!string.IsNullOrWhiteSpace(swipe.Label))
        {
            var anchorRect = new Rect(
                Math.Min(start.X, end.X),
                Math.Min(start.Y, end.Y),
                Math.Max(1, Math.Abs(end.X - start.X)),
                Math.Max(1, Math.Abs(end.Y - start.Y)));
            DrawLabelBadge(context, bounds, anchorRect, swipe.Label, SwipeBadgePen);
        }
    }

    private static void DrawDimmedSurrounding(DrawingContext context, Rect bounds, Rect cutout)
    {
        if (cutout.Top > bounds.Top)
            context.FillRectangle(DimOverlayBrush, new Rect(bounds.Left, bounds.Top, bounds.Width, cutout.Top - bounds.Top));
        if (cutout.Bottom < bounds.Bottom)
            context.FillRectangle(DimOverlayBrush, new Rect(bounds.Left, cutout.Bottom, bounds.Width, bounds.Bottom - cutout.Bottom));
        if (cutout.Left > bounds.Left)
            context.FillRectangle(DimOverlayBrush, new Rect(bounds.Left, cutout.Top, cutout.Left - bounds.Left, cutout.Height));
        if (cutout.Right < bounds.Right)
            context.FillRectangle(DimOverlayBrush, new Rect(cutout.Right, cutout.Top, bounds.Right - cutout.Right, cutout.Height));
    }

    private static void DrawCornerHandles(DrawingContext context, Rect rect)
    {
        const double radius = 3.5;
        context.DrawEllipse(HandleFillBrush, HandleBorderPen, rect.TopLeft, radius, radius);
        context.DrawEllipse(HandleFillBrush, HandleBorderPen, rect.TopRight, radius, radius);
        context.DrawEllipse(HandleFillBrush, HandleBorderPen, rect.BottomLeft, radius, radius);
        context.DrawEllipse(HandleFillBrush, HandleBorderPen, rect.BottomRight, radius, radius);
    }

    private static void DrawLabelBadge(DrawingContext context, Rect bounds, Rect rect, string label, IPen borderPen)
    {
        var text = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, BadgeTypeface, 11, Brushes.White);
        const double padX = 8;
        const double padY = 3;
        var badgeWidth = text.Width + padX * 2;
        var badgeHeight = text.Height + padY * 2;
        var x = Math.Clamp(rect.Left, bounds.Left + 6, Math.Max(bounds.Left + 6, bounds.Right - badgeWidth - 6));
        var y = rect.Top - badgeHeight - 6;
        if (y < bounds.Top + 6)
            y = Math.Min(bounds.Bottom - badgeHeight - 6, rect.Bottom + 6);
        var badgeRect = new Rect(x, y, badgeWidth, badgeHeight);
        context.DrawRectangle(BadgeBackgroundBrush, borderPen, badgeRect, 6, 6);
        context.DrawText(text, new Point(badgeRect.X + padX, badgeRect.Y + padY));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || Source is not { } bitmap)
            return;

        if (!IsSelecting)
        {
            if (MatchOverlays is { Count: > 0 })
            {
                OverlayDismissed?.Invoke(this, EventArgs.Empty);
                e.Handled = true;
            }
            return;
        }

        var position = e.GetPosition(this);
        if (!TryMapToSource(bitmap, position, clamp: false, out var point))
            return;

        _dragStart = point;
        _selection = new PixelRegion(point.X, point.Y, 1, 1);
        e.Pointer.Capture(this);
        RaiseSelectionUpdated(_selection.Value);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragStart is not { } start || Source is not { } bitmap ||
            !TryMapToSource(bitmap, e.GetPosition(this), clamp: true, out var point))
            return;

        _selection = PixelRegion.FromPoints(start, point);
        RaiseSelectionUpdated(_selection.Value);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragStart is not { } start || Source is not { } bitmap)
            return;

        var hasEnd = TryMapToSource(bitmap, e.GetPosition(this), clamp: true, out var end);
        e.Pointer.Capture(null);
        _dragStart = null;
        var region = hasEnd ? PixelRegion.FromPoints(start, end) : _selection;
        _selection = region;

        if (region is { } completed)
            SelectionCompleted?.Invoke(this, new SelectionRegionEventArgs(completed.Left, completed.Top, completed.Width, completed.Height));

        if (!KeepSelectionVisible && !IsSelecting)
            _selection = null;
        InvalidateVisual();
        e.Handled = true;
    }

    private void RaiseSelectionUpdated(PixelRegion region) =>
        SelectionUpdated?.Invoke(this, new SelectionRegionEventArgs(region.Left, region.Top, region.Width, region.Height));

    private Rect GetDestinationRect(Bitmap bitmap)
    {
        var available = Bounds.Size;
        if (available.Width <= 0 || available.Height <= 0 || bitmap.PixelSize.Width <= 0 || bitmap.PixelSize.Height <= 0)
            return new Rect(0, 0, 0, 0);

        var scale = Math.Min(available.Width / bitmap.PixelSize.Width, available.Height / bitmap.PixelSize.Height);
        var width = bitmap.PixelSize.Width * scale;
        var height = bitmap.PixelSize.Height * scale;
        return new Rect((available.Width - width) / 2, (available.Height - height) / 2, width, height);
    }

    private bool TryMapToSource(Bitmap bitmap, Point position, bool clamp, out PixelPoint pixel)
    {
        pixel = default;
        var destination = GetDestinationRect(bitmap);
        if (destination.Width <= 0 || destination.Height <= 0)
            return false;

        if (!clamp && !destination.Contains(position))
            return false;

        var x = (position.X - destination.X) * bitmap.PixelSize.Width / destination.Width;
        var y = (position.Y - destination.Y) * bitmap.PixelSize.Height / destination.Height;
        pixel = new PixelPoint(
            Math.Clamp((int)Math.Floor(x), 0, bitmap.PixelSize.Width - 1),
            Math.Clamp((int)Math.Floor(y), 0, bitmap.PixelSize.Height - 1));
        return true;
    }

    private readonly record struct PixelPoint(int X, int Y);

    private readonly record struct PixelRegion(int Left, int Top, int Width, int Height)
    {
        public static PixelRegion FromPoints(PixelPoint first, PixelPoint second)
        {
            var left = Math.Min(first.X, second.X);
            var top = Math.Min(first.Y, second.Y);
            return new PixelRegion(left, top, Math.Abs(second.X - first.X) + 1, Math.Abs(second.Y - first.Y) + 1);
        }
    }
}
