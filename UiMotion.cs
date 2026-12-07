using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace WherePath;

internal static class UiMotion
{
    public static readonly TimeSpan TreeDuration = TimeSpan.FromMilliseconds(245);
    public static readonly TimeSpan SurfaceDuration = TimeSpan.FromMilliseconds(200);
    private static readonly KeySpline Curve = new(.22, 1, .36, 1);

    public static bool Enabled(string preference) => preference != "Reduzir" &&
        (preference == "Ativar" || SystemParameters.ClientAreaAnimation);

    public static double Ease(double progress) => Curve.GetSplineProgress(Math.Clamp(progress, 0, 1));

    public static DoubleAnimationUsingKeyFrames To(double target, TimeSpan duration, double? start = null)
    {
        var animation = new DoubleAnimationUsingKeyFrames { Duration = new Duration(duration) };
        if (start is double value) animation.KeyFrames.Add(new DiscreteDoubleKeyFrame(value, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        animation.KeyFrames.Add(new SplineDoubleKeyFrame(target, KeyTime.FromTimeSpan(duration), new KeySpline(.22, 1, .36, 1)));
        return animation;
    }

    public static ColorAnimationUsingKeyFrames To(Color target, TimeSpan duration, Color start)
    {
        var animation = new ColorAnimationUsingKeyFrames { Duration = new Duration(duration) };
        animation.KeyFrames.Add(new DiscreteColorKeyFrame(start, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        animation.KeyFrames.Add(new SplineColorKeyFrame(target, KeyTime.FromTimeSpan(duration), new KeySpline(.22, 1, .36, 1)));
        return animation;
    }

    public static void Reveal(FrameworkElement element, double offset, TimeSpan duration) =>
        Reveal(element, new Vector(0, offset), duration);

    public static void Reveal(FrameworkElement element, Vector offset, TimeSpan duration, bool resume = false)
    {
        if (resume)
        {
            var current = element.RenderTransform.Value;
            offset = new Vector(current.OffsetX, current.OffsetY);
        }
        Slide(element, offset, new Vector(), duration);
        Fade(element, resume ? element.Opacity : 0, 1, duration);
    }

    public static void Dismiss(FrameworkElement element, Vector destination, TimeSpan duration, Action complete)
    {
        var current = element.RenderTransform.Value;
        if (destination.LengthSquared > 0 || current.OffsetX != 0 || current.OffsetY != 0)
            Slide(element, new Vector(current.OffsetX, current.OffsetY), destination, duration);
        Fade(element, element.Opacity, 0, duration, complete);
    }

    public static void Slide(FrameworkElement element, Vector start, Vector end, TimeSpan duration)
    {
        var translate = new TranslateTransform(end.X, end.Y);
        element.RenderTransform = translate;
        Animate(translate, TranslateTransform.XProperty, start.X, end.X, duration);
        Animate(translate, TranslateTransform.YProperty, start.Y, end.Y, duration);
    }

    public static void Reflow(FrameworkElement element, Point destination, Rect from, TimeSpan duration)
    {
        if (element.ActualWidth <= 0 || element.ActualHeight <= 0) return;
        var scale = new ScaleTransform();
        var shift = new TranslateTransform();
        element.RenderTransform = new TransformGroup { Children = { scale, shift } };
        Animate(scale, ScaleTransform.ScaleXProperty, from.Width / element.ActualWidth, 1, duration);
        Animate(scale, ScaleTransform.ScaleYProperty, from.Height / element.ActualHeight, 1, duration);
        Animate(shift, TranslateTransform.XProperty, from.X - destination.X, 0, duration);
        Animate(shift, TranslateTransform.YProperty, from.Y - destination.Y, 0, duration);
    }

    public static void Animate(Animatable target, DependencyProperty property, double start, double end, TimeSpan duration)
    {
        if (Math.Abs(start - end) < .001) return;
        var animation = To(end, duration, start);
        animation.FillBehavior = FillBehavior.Stop;
        target.BeginAnimation(property, animation);
    }

    public static void Fade(UIElement element, double start, double end, TimeSpan duration, Action? complete = null)
    {
        var fade = To(end, duration, start);
        fade.FillBehavior = end == 1 ? FillBehavior.Stop : FillBehavior.HoldEnd;
        if (complete is not null) fade.Completed += (_, _) => complete();
        element.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    public static void AnimateWindow(Window window, Func<bool> canMove)
    {
        bool closing = false, closed = false, finishClosing = false;
        window.ContentRendered += (_, _) =>
        {
            if (canMove() && !closing) Fade(window, 0, 1, SurfaceDuration);
        };
        window.PreviewKeyDown += (_, e) => { if (closing) e.Handled = true; };
        window.Closing += (_, e) =>
        {
            if (finishClosing || e.Cancel || !window.IsVisible || !canMove()) return;
            e.Cancel = true;
            if (closing) return;
            closing = true;
            window.IsHitTestVisible = false;
            bool? result = window.DialogResult;
            Fade(window, window.Opacity, 0, SurfaceDuration, () =>
            {
                if (closed) return;
                finishClosing = true;
                if (result is bool saved && window.DialogResult != saved) window.DialogResult = saved;
                else window.Close();
            });
        };
        window.Closed += (_, _) => closed = true;
    }
}

internal struct MotionSpring(double value)
{
    // Unit mass, stiffness 300, damping 25. Solve the damped oscillator directly for each frame.
    private const double Decay = 12.5;
    private static readonly double Frequency = Math.Sqrt(300 - Decay * Decay);
    public double Value { get; private set; } = value;
    public double Velocity { get; private set; }

    public void Reset(double target, double velocity = 0) { Value = target; Velocity = velocity; }

    public bool Step(double target, double elapsed, double tolerance = .002)
    {
        double offset = Value - target;
        if (Math.Abs(offset) <= tolerance && Math.Abs(Velocity) <= tolerance * 12)
        {
            Reset(target);
            return false;
        }
        if (elapsed <= 0) return true;
        double angle = Frequency * elapsed;
        double sine = Math.Sin(angle);
        double cosine = Math.Cos(angle);
        double amplitude = (Velocity + Decay * offset) / Frequency;
        double decay = Math.Exp(-Decay * elapsed);
        double displacement = decay * (offset * cosine + amplitude * sine);
        Value = target + displacement;
        Velocity = decay * Frequency * (amplitude * cosine - offset * sine) - Decay * displacement;
        return true;
    }
}

internal sealed class RenderMotion
{
    private Func<double, bool>? update;
    private long lastFrame;
    private TimeSpan? renderingTime;
    public bool IsRunning => update is not null;

    public void Start(Func<double, bool> step)
    {
        if (!IsRunning)
        {
            lastFrame = Stopwatch.GetTimestamp();
            CompositionTarget.Rendering += OnRendering;
        }
        update = step;
    }

    public void Stop()
    {
        if (!IsRunning) return;
        CompositionTarget.Rendering -= OnRendering;
        update = null;
        renderingTime = null;
    }

    private void OnRendering(object? sender, EventArgs args)
    {
        if (args is RenderingEventArgs frame)
        {
            if (renderingTime == frame.RenderingTime) return;
            renderingTime = frame.RenderingTime;
        }
        long now = Stopwatch.GetTimestamp();
        double elapsed = Math.Min(.05, Stopwatch.GetElapsedTime(lastFrame, now).TotalSeconds);
        lastFrame = now;
        if (update?.Invoke(elapsed) != true) Stop();
    }
}
