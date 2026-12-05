using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;

namespace FgoAuto.Controls;

public static class GaLogoPaths
{
    public const double ViewBoxWidth = 297;
    public const double ViewBoxHeight = 150;

    // Exact geometric path reconstructed from the GA logo (starts at bottom-left of G outer arc for smooth clockwise stroke draw-in).
    public const string MainPathData =
        "M 74,144 A 69,69 0 0 1 74,6 L 174,6 L 153,36 L 79,36 " +
        "A 39,39 0 0 0 79,114 L 115,114 L 131,90 L 76,90 L 97,60 L 157,60 L 194,6 " +
        "C 199,4 203,5 207,10 L 291,144 L 250,144 L 197,58 L 133,144 Z";

    public const string AccentPathData =
        "M 182,101 L 218,101 L 187,144 L 151,144 Z";

    public const double MainPathLength = 1315.0;
    public const double AccentPathLength = 179.0;
}

public sealed class SplashOverlay : Control
{
    private const double TotalDurationSeconds = 2.65;
    private const double FadeOutStartSeconds = 2.15;
    private const double SkipFadeDurationSeconds = 0.20;

    private static readonly Geometry MainGeometry = Geometry.Parse(GaLogoPaths.MainPathData);
    private static readonly Geometry AccentGeometry = Geometry.Parse(GaLogoPaths.AccentPathData);
    private static readonly Typeface TitleTypeface = new("Inter, Microsoft YaHei UI, Segoe UI, sans-serif", FontStyle.Normal, FontWeight.SemiBold);
    private static readonly Typeface SubtitleTypeface = new("Inter, Microsoft YaHei UI, Segoe UI, sans-serif", FontStyle.Normal, FontWeight.Normal);

    private readonly Stopwatch _clock = new();
    private bool _running;
    private bool _skipping;
    private double _skipStartSeconds;
    private double _elapsedSeconds;

    public event EventHandler? Finished;

    public SplashOverlay()
    {
        IsVisible = false;
        IsHitTestVisible = false;
        Cursor = new Cursor(StandardCursorType.Hand);
    }

    public void Play()
    {
        _skipping = false;
        _elapsedSeconds = 0;
        _running = true;
        IsVisible = true;
        IsHitTestVisible = true;
        _clock.Restart();
        InvalidateVisual();
        RequestNextFrame();
    }

    public void Skip()
    {
        if (!_running || _skipping)
            return;
        _skipping = true;
        _skipStartSeconds = _elapsedSeconds;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_running)
            RequestNextFrame();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_running)
        {
            Skip();
            e.Handled = true;
        }
    }

    private void RequestNextFrame()
    {
        if (!_running)
            return;
        if (TopLevel.GetTopLevel(this) is { } topLevel)
            topLevel.RequestAnimationFrame(OnAnimationFrame);
    }

    private void OnAnimationFrame(TimeSpan _)
    {
        if (!_running)
            return;

        _elapsedSeconds = _clock.Elapsed.TotalSeconds;
        var finished = _skipping
            ? (_elapsedSeconds - _skipStartSeconds) >= SkipFadeDurationSeconds
            : _elapsedSeconds >= TotalDurationSeconds;

        if (finished)
        {
            _running = false;
            _clock.Stop();
            IsVisible = false;
            IsHitTestVisible = false;
            InvalidateVisual();
            Finished?.Invoke(this, EventArgs.Empty);
            return;
        }

        InvalidateVisual();
        RequestNextFrame();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (!_running || Bounds.Width <= 0 || Bounds.Height <= 0)
            return;

        var t = _elapsedSeconds;
        var isDark = ActualThemeVariant == ThemeVariant.Dark;

        // Global fade-out & subtle Apple zoom-out transition at the end (or on skip).
        double overallOpacity;
        double exitScale = 1.0;
        if (_skipping)
        {
            var p = Math.Clamp((t - _skipStartSeconds) / SkipFadeDurationSeconds, 0, 1);
            overallOpacity = 1.0 - EaseOutCubic(p);
            exitScale = 1.0 + 0.025 * EaseOutCubic(p);
        }
        else if (t >= FadeOutStartSeconds)
        {
            var p = Math.Clamp((t - FadeOutStartSeconds) / (TotalDurationSeconds - FadeOutStartSeconds), 0, 1);
            var eased = EaseInOutCubic(p);
            overallOpacity = 1.0 - eased;
            exitScale = 1.0 + 0.032 * eased;
        }
        else
        {
            overallOpacity = 1.0;
        }

        if (overallOpacity <= 0.002)
            return;

        var bgColor = isDark ? Color.FromRgb(20, 20, 23) : Color.FromRgb(245, 245, 247);
        var mainColor = isDark ? Color.FromRgb(245, 245, 247) : Color.FromRgb(25, 31, 40);
        var accentColor = isDark ? Color.FromRgb(10, 132, 255) : Color.FromRgb(11, 99, 246);
        var titleColor = isDark ? Color.FromRgb(245, 245, 247) : Color.FromRgb(29, 29, 31);
        var subtitleColor = isDark ? Color.FromRgb(142, 142, 147) : Color.FromRgb(110, 110, 115);

        using (context.PushOpacity(overallOpacity))
        {
            // Full backdrop
            context.FillRectangle(new SolidColorBrush(bgColor), new Rect(0, 0, Bounds.Width, Bounds.Height));

            // Soft radial ambient glow behind the logo
            var glowProgress = EaseOutCubic(Math.Clamp(t / 1.40, 0, 1));
            var glowAlpha = (byte)((isDark ? 38 : 26) * glowProgress);
            var glowRadius = Math.Min(Bounds.Width, Bounds.Height) * (0.26 + 0.10 * glowProgress);
            var centerX = Bounds.Width / 2;
            var centerY = Bounds.Height / 2 - 18;
            var radialGlow = new RadialGradientBrush
            {
                Center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
                GradientOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
                RadiusX = new RelativeScalar(0.5, RelativeUnit.Relative),
                RadiusY = new RelativeScalar(0.5, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(Color.FromArgb(glowAlpha, accentColor.R, accentColor.G, accentColor.B), 0),
                    new GradientStop(Color.FromArgb(0, accentColor.R, accentColor.G, accentColor.B), 1)
                ]
            };
            context.DrawEllipse(radialGlow, null, new Point(centerX, centerY), glowRadius, glowRadius);

            // Logo timeline (~2.65s total: calm lead-in -> clear stroke draw -> fill & title -> brief hold -> smooth fade-out)
            var mainStrokeProgress = EaseInOutCubic(Math.Clamp((t - 0.20) / 1.25, 0, 1));
            var accentStrokeProgress = EaseOutCubic(Math.Clamp((t - 0.75) / 0.70, 0, 1));
            var fillProgress = EaseOutCubic(Math.Clamp((t - 1.32) / 0.52, 0, 1));
            var strokeFade = 1.0 - EaseInOutCubic(Math.Clamp((t - 1.45) / 0.42, 0, 1));
            var introScale = 0.94 + 0.06 * EaseOutCubic(Math.Clamp((t - 0.15) / 1.50, 0, 1));
            var totalScale = introScale * exitScale;

            var targetLogoWidth = Math.Clamp(Bounds.Width * 0.22, 170, 250);
            var baseScale = targetLogoWidth / GaLogoPaths.ViewBoxWidth;
            var logoWidth = GaLogoPaths.ViewBoxWidth * baseScale;
            var logoHeight = GaLogoPaths.ViewBoxHeight * baseScale;

            var logoOriginX = centerX - logoWidth / 2;
            var logoOriginY = centerY - logoHeight / 2;

            using (context.PushTransform(
                Matrix.CreateTranslation(-centerX, -centerY) *
                Matrix.CreateScale(totalScale, totalScale) *
                Matrix.CreateTranslation(centerX, centerY)))
            {
                // Draw Vector GA Logo in its native 297x150 coordinate space
                var logoMatrix = Matrix.CreateScale(baseScale, baseScale) * Matrix.CreateTranslation(logoOriginX, logoOriginY);
                using (context.PushTransform(logoMatrix))
                {
                    // 1. Soft filled body fading in smoothly as strokes close
                    if (fillProgress > 0.002)
                    {
                        var mainFillBrush = new SolidColorBrush(Color.FromArgb((byte)(255 * fillProgress), mainColor.R, mainColor.G, mainColor.B));
                        var accentFillBrush = new SolidColorBrush(Color.FromArgb((byte)(255 * fillProgress), accentColor.R, accentColor.G, accentColor.B));
                        context.DrawGeometry(mainFillBrush, null, MainGeometry);
                        context.DrawGeometry(accentFillBrush, null, AccentGeometry);
                    }

                    // 2. Animated Path Stroke (Main GA contour)
                    if (mainStrokeProgress > 0.002 && strokeFade > 0.002)
                    {
                        const double strokeWidth = 3.2;
                        var dashUnits = GaLogoPaths.MainPathLength / strokeWidth;
                        var offsetUnits = dashUnits * (1.0 - mainStrokeProgress);
                        var dashStyle = new DashStyle([dashUnits, dashUnits], offsetUnits);

                        // Subtle glow under-stroke
                        var glowStrokeWidth = 7.5;
                        var glowDashUnits = GaLogoPaths.MainPathLength / glowStrokeWidth;
                        var glowDash = new DashStyle([glowDashUnits, glowDashUnits], glowDashUnits * (1.0 - mainStrokeProgress));
                        var glowPen = new Pen(
                            new SolidColorBrush(Color.FromArgb((byte)(48 * strokeFade), accentColor.R, accentColor.G, accentColor.B)),
                            glowStrokeWidth, glowDash, PenLineCap.Round, PenLineJoin.Round);
                        context.DrawGeometry(null, glowPen, MainGeometry);

                        // Crisp primary path stroke
                        var mainPen = new Pen(
                            new SolidColorBrush(Color.FromArgb((byte)(245 * strokeFade), mainColor.R, mainColor.G, mainColor.B)),
                            strokeWidth, dashStyle, PenLineCap.Round, PenLineJoin.Round);
                        context.DrawGeometry(null, mainPen, MainGeometry);
                    }

                    // 3. Animated Path Stroke (Blue accent parallelogram)
                    if (accentStrokeProgress > 0.002 && strokeFade > 0.002)
                    {
                        const double accentStrokeWidth = 3.4;
                        var dashUnits = GaLogoPaths.AccentPathLength / accentStrokeWidth;
                        var offsetUnits = dashUnits * (1.0 - accentStrokeProgress);
                        var dashStyle = new DashStyle([dashUnits, dashUnits], offsetUnits);

                        var glowStrokeWidth = 8.0;
                        var glowDashUnits = GaLogoPaths.AccentPathLength / glowStrokeWidth;
                        var glowDash = new DashStyle([glowDashUnits, glowDashUnits], glowDashUnits * (1.0 - accentStrokeProgress));
                        var glowPen = new Pen(
                            new SolidColorBrush(Color.FromArgb((byte)(80 * strokeFade), accentColor.R, accentColor.G, accentColor.B)),
                            glowStrokeWidth, glowDash, PenLineCap.Round, PenLineJoin.Round);
                        context.DrawGeometry(null, glowPen, AccentGeometry);

                        var accentPen = new Pen(
                            new SolidColorBrush(Color.FromArgb((byte)(255 * strokeFade), accentColor.R, accentColor.G, accentColor.B)),
                            accentStrokeWidth, dashStyle, PenLineCap.Round, PenLineJoin.Round);
                        context.DrawGeometry(null, accentPen, AccentGeometry);
                    }
                }

                // 4. Typography rising gently beneath the logo
                var textProgress = EaseOutCubic(Math.Clamp((t - 1.38) / 0.48, 0, 1));
                if (textProgress > 0.002)
                {
                    var slideY = (1.0 - textProgress) * 10.0;
                    var titleBrush = new SolidColorBrush(Color.FromArgb((byte)(255 * textProgress), titleColor.R, titleColor.G, titleColor.B));
                    var subBrush = new SolidColorBrush(Color.FromArgb((byte)(210 * textProgress), subtitleColor.R, subtitleColor.G, subtitleColor.B));

                    var titleText = new FormattedText("FGO Auto", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, TitleTypeface, 19, titleBrush);
                    var subText = new FormattedText("视觉识别 · 自动执行", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, SubtitleTypeface, 12, subBrush);

                    var titleTop = logoOriginY + logoHeight + 22 + slideY;
                    context.DrawText(titleText, new Point(centerX - titleText.Width / 2, titleTop));
                    context.DrawText(subText, new Point(centerX - subText.Width / 2, titleTop + titleText.Height + 4));
                }
            }
        }
    }

    private static double EaseOutCubic(double x)
    {
        var inv = 1.0 - x;
        return 1.0 - inv * inv * inv;
    }

    private static double EaseInOutCubic(double x) =>
        x < 0.5 ? 4.0 * x * x * x : 1.0 - Math.Pow(-2.0 * x + 2.0, 3) / 2.0;
}
