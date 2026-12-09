using System;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace TaskWall;

/// <summary>
/// Small animation helpers; all of them become instant when animations are off (<see cref="On"/>, Settings → Wygląd).
/// <para>
/// One motion vocabulary for the whole app – new code takes its timing from here instead of its own numbers:
/// <list type="bullet">
/// <item><see cref="Fast"/> (120 ms): hover colours, a press, a small state change.</item>
/// <item><see cref="Base"/> (200 ms): a fade, an element appearing or going away, a view switching.</item>
/// <item><see cref="Slow"/> (320 ms): movement over a distance – a slide, a height unfolding, a bar filling.</item>
/// </list>
/// Easings: <see cref="EaseOut"/> (cubic) for anything entering or settling, <see cref="EaseIn"/> for anything leaving,
/// <see cref="EaseInOut"/> for a move from one resting place to another, <see cref="Spring"/> for a small overshoot (a press
/// coming back, a bar filling). <see cref="To"/> builds an animation from these.
/// </para>
/// </summary>
static class Anim
{
    public static bool On => App.Settings.Animations;

    /// <summary>Hover colours, a press, a small state change.</summary>
    public const int Fast = 120;
    /// <summary>Fades, an element appearing or leaving, a view switching.</summary>
    public const int Base = 200;
    /// <summary>Movement over a distance: slides, heights, a bar filling.</summary>
    public const int Slow = 320;

    /// <summary>Entering / settling: fast at first, gently to rest (cubic).</summary>
    public static readonly IEasingFunction EaseOut = Frozen(new CubicEase { EasingMode = EasingMode.EaseOut });
    /// <summary>Leaving: slow at first, then away (cubic).</summary>
    public static readonly IEasingFunction EaseIn = Frozen(new CubicEase { EasingMode = EasingMode.EaseIn });
    /// <summary>From one resting place to another.</summary>
    public static readonly IEasingFunction EaseInOut = Frozen(new CubicEase { EasingMode = EasingMode.EaseInOut });
    /// <summary>A gentle spring: a little past the target, then back (≈ 0.3 → a few per cent).</summary>
    public static IEasingFunction Spring(double amount = 0.3) => Frozen(new BackEase { Amplitude = amount, EasingMode = EasingMode.EaseOut });

    static IEasingFunction Frozen(EasingFunctionBase e) { e.Freeze(); return e; }

    /// <summary>An animation to <paramref name="to"/> from the current value, in the app's timing (ease-out by default).</summary>
    public static DoubleAnimation To(double to, int ms = Base, IEasingFunction? ease = null) =>
        new(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease ?? EaseOut };

    static TranslateTransform Translate(UIElement el)
    {
        if (el.RenderTransform is TranslateTransform t && !t.IsFrozen) return t;
        var nt = new TranslateTransform();
        el.RenderTransform = nt;
        return nt;
    }

    static DoubleAnimation A(double from, double to, int ms, IEasingFunction? ease = null) =>
        new(from, to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease ?? EaseOut };

    /// <summary>Fade in while sliding from (dx, dy) to the final position.</summary>
    public static void Enter(UIElement el, double dx = 0, double dy = 8, int ms = Base, int delayMs = 0)
    {
        if (!On) return;
        var t = Translate(el);
        // to the element's own opacity (a dimmed done task stays dimmed); afterwards the animation lets go, so later
        // changes (hover, dimming) work again
        double target = el.Opacity;
        var fade = A(0, target, ms);
        fade.BeginTime = TimeSpan.FromMilliseconds(delayMs);
        fade.Completed += (_, _) => { el.BeginAnimation(UIElement.OpacityProperty, null); el.Opacity = target; };
        el.Opacity = 0; // hidden until its turn (a delayed start)
        el.BeginAnimation(UIElement.OpacityProperty, fade);
        if (dx != 0) t.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(dx, 0, TimeSpan.FromMilliseconds(ms)) { EasingFunction = EaseOut, BeginTime = fade.BeginTime });
        if (dy != 0) t.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(dy, 0, TimeSpan.FromMilliseconds(ms)) { EasingFunction = EaseOut, BeginTime = fade.BeginTime });
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<UIElement, System.Runtime.CompilerServices.StrongBox<int>> Swaps = new();

    /// <summary>
    /// A view's content coming in: a fade, and with <paramref name="direction"/> ≠ 0 a short slide too – +1 (the next period)
    /// comes in from the right, −1 (the previous one) from the left. The slide moves in whole screen pixels (the UI scale and
    /// the screen's DPI included) and ends exactly at 0 with the transform taken away and the text drawn as still text all
    /// along: a slide that ended between pixels used to jump by a pixel a moment after it stopped. A newer call takes over.
    /// </summary>
    public static void SwapIn(UIElement el, int direction = 0, double distance = 28, int ms = Slow)
    {
        var gen = Swaps.GetOrCreateValue(el);
        int mine = ++gen.Value;
        void Rest()
        {
            el.BeginAnimation(UIElement.OpacityProperty, null);
            // the view hosts have no designed opacity: a fade of another helper (Enter sets 0 and restores it only when its own
            // fade completes) cut off here must not leave the view blank or dimmed
            el.ClearValue(UIElement.OpacityProperty);
            if (el.RenderTransform is TranslateTransform rt) { rt.BeginAnimation(TranslateTransform.XProperty, null); rt.X = 0; }
            el.RenderTransform = Transform.Identity;
            el.ClearValue(TextOptions.TextHintingModeProperty);
        }
        Rest();
        if (!On) return;
        if (direction == 0)
        {
            var fade = A(0, 1, ms);
            fade.Completed += (_, _) => { if (gen.Value == mine) Rest(); };
            el.BeginAnimation(UIElement.OpacityProperty, fade);
            return;
        }
        // one screen pixel in this element's units: the slide's steps are whole pixels, so its every frame – and its end – sits
        // on the same pixel grid as the still view
        double px = 1;
        try
        {
            if (PresentationSource.FromVisual(el) is { CompositionTarget: { } ct } src && src.RootVisual is Visual root && el.IsDescendantOf(root))
            {
                var m = el.TransformToAncestor(root).Transform(new Point(1, 0)) - el.TransformToAncestor(root).Transform(new Point(0, 0));
                double dev = m.Length * ct.TransformToDevice.M11;
                if (dev > 0.01) px = 1 / dev;
            }
        }
        catch { }
        double from = Math.Round(distance * direction / px) * px;
        var t = new TranslateTransform(from, 0);
        el.RenderTransform = t;
        // still-text rendering during the move: no switch of the glyphs' rendering (and position) once the move stops
        TextOptions.SetTextHintingMode(el, TextHintingMode.Fixed);
        var slide = new DoubleAnimation(from, 0, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new PixelSteps(EaseOut, Math.Abs(from / px)) };
        slide.Completed += (_, _) => { if (gen.Value == mine) Rest(); };
        el.BeginAnimation(UIElement.OpacityProperty, A(0, 1, Math.Min(ms, Base)));
        t.BeginAnimation(TranslateTransform.XProperty, slide);
    }

    /// <summary>An easing whose progress moves in whole steps (whole pixels of a slide of <c>steps</c> pixels).</summary>
    sealed class PixelSteps(IEasingFunction inner, double steps) : IEasingFunction
    {
        public double Ease(double t)
        {
            double v = inner.Ease(t);
            return steps < 1 || t >= 1 ? v : Math.Round(v * steps) / steps;
        }
    }

    /// <summary>A state bar that just changed: its fill grows up from the bottom to its new level.</summary>
    public static void FillUp(FrameworkElement statusBar)
    {
        if (!On) return;
        var fill = Find(statusBar);
        if (fill == null) return;
        var s = new ScaleTransform(1, 0);
        fill.RenderTransformOrigin = new Point(0.5, 1);
        fill.RenderTransform = s;
        s.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(Slow + Fast)) { EasingFunction = Spring(0.35) });

        static FrameworkElement? Find(DependencyObject d)
        {
            if (d is FrameworkElement { Tag: "fill" } f) return f;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) if (Find(VisualTreeHelper.GetChild(d, i)) is { } r) return r;
            if (d is System.Windows.Controls.Panel p) foreach (UIElement c in p.Children) if (Find(c) is { } r2) return r2;
            return null;
        }
    }

    /// <summary>Fade + collapse height, then run <paramref name="done"/>.</summary>
    public static void Leave(FrameworkElement el, Action done)
    {
        if (!On) { done(); return; }
        el.IsHitTestVisible = false;
        var h = el.ActualHeight;
        var fade = A(el.Opacity, 0, Fast + 30, EaseIn);
        var shrink = A(h, 0, Base, EaseInOut);
        shrink.BeginTime = TimeSpan.FromMilliseconds(60);
        shrink.Completed += (_, _) => done();
        el.BeginAnimation(UIElement.OpacityProperty, fade);
        el.BeginAnimation(FrameworkElement.HeightProperty, shrink);
    }

    public static void Slide(UIElement el, double fromX, double toX, int ms = Slow, Action? done = null)
    {
        var t = Translate(el);
        if (!On) { t.BeginAnimation(TranslateTransform.XProperty, null); t.X = toX; done?.Invoke(); return; }
        var a = A(fromX, toX, ms);
        if (done != null) a.Completed += (_, _) => done();
        t.BeginAnimation(TranslateTransform.XProperty, a);
    }

    public static void Height(FrameworkElement el, double to, int ms = Slow, Action? done = null)
    {
        double from = double.IsNaN(el.Height) ? el.ActualHeight : el.Height;
        if (!On) { el.BeginAnimation(FrameworkElement.HeightProperty, null); el.Height = to; done?.Invoke(); return; }
        var a = A(from, to, ms);
        a.Completed += (_, _) =>
        {
            el.BeginAnimation(FrameworkElement.HeightProperty, null);
            el.Height = to;
            done?.Invoke();
        };
        el.BeginAnimation(FrameworkElement.HeightProperty, a);
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, System.Runtime.CompilerServices.StrongBox<int>> Resizes = new();

    /// <summary>
    /// Height from → to, then automatic again (and <paramref name="done"/>). A newer call on the same element takes over:
    /// the end of an older one does nothing then (a row that unfolds again while it is still folding).
    /// </summary>
    public static void Resize(FrameworkElement el, double from, double to, int ms = Base, Action? done = null)
    {
        var gen = Resizes.GetOrCreateValue(el);
        int mine = ++gen.Value;
        void End()
        {
            el.BeginAnimation(FrameworkElement.HeightProperty, null);
            el.Height = double.NaN;
            done?.Invoke();
        }
        if (!On) { End(); return; }
        var a = A(from, to, ms);
        a.Completed += (_, _) => { if (gen.Value == mine) End(); };
        el.BeginAnimation(FrameworkElement.HeightProperty, a);
    }

    /// <summary>Smooth hover background on a Border (uses its own brush instance).</summary>
    public static void HoverBackground(System.Windows.Controls.Border b, Color normal, Color hover)
    {
        var brush = new SolidColorBrush(normal);
        b.Background = brush;
        b.MouseEnter += (_, _) => brush.BeginAnimation(SolidColorBrush.ColorProperty, On ? new ColorAnimation(hover, TimeSpan.FromMilliseconds(Fast)) : null);
        b.MouseLeave += (_, _) => brush.BeginAnimation(SolidColorBrush.ColorProperty, On ? new ColorAnimation(normal, TimeSpan.FromMilliseconds(Base)) : null);
        if (!On)
        {
            b.MouseEnter += (_, _) => brush.Color = hover;
            b.MouseLeave += (_, _) => brush.Color = normal;
        }
    }

    // ---------- the press of a button (Theme.xaml) ----------

    /// <summary>
    /// Set by the button styles of Theme.xaml on the template's root while the button is pressed: the root shrinks a little
    /// around its centre (<see cref="Fast"/>-ish) and comes back with a tiny overshoot when let go. RenderTransform only – the
    /// layout never moves. A root with <see cref="GlowProperty"/> on its button glows briefly in the accent when let go.
    /// </summary>
    public static readonly DependencyProperty PressedProperty = DependencyProperty.RegisterAttached(
        "Pressed", typeof(bool), typeof(Anim), new PropertyMetadata(false, OnPressed));
    public static bool GetPressed(DependencyObject d) => (bool)d.GetValue(PressedProperty);
    public static void SetPressed(DependencyObject d, bool v) => d.SetValue(PressedProperty, v);

    /// <summary>On a button (its style): a brief accent glow when a press ends in a click (PrimaryButton).</summary>
    public static readonly DependencyProperty GlowProperty = DependencyProperty.RegisterAttached(
        "Glow", typeof(bool), typeof(Anim), new PropertyMetadata(false));
    public static bool GetGlow(DependencyObject d) => (bool)d.GetValue(GlowProperty);
    public static void SetGlow(DependencyObject d, bool v) => d.SetValue(GlowProperty, v);

    /// <summary>The scale of a pressed button.</summary>
    const double PressScale = 0.96;
    const int PressMs = 80;

    static void OnPressed(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement el) return;
        bool down = (bool)e.NewValue;
        if (el.RenderTransform is not ScaleTransform s || s.IsFrozen)
        {
            if (!On) return; // nothing to undo, nothing to do
            s = new ScaleTransform(1, 1);
            el.RenderTransform = s;
            el.RenderTransformOrigin = new Point(0.5, 0.5);
        }
        if (!On)
        {
            s.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            s.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            s.ScaleX = s.ScaleY = 1;
            return;
        }
        var a = down ? To(PressScale, PressMs, EaseOut) : To(1, Base + 40, Spring(1.6));
        s.BeginAnimation(ScaleTransform.ScaleXProperty, a);
        s.BeginAnimation(ScaleTransform.ScaleYProperty, a);
        if (!down && el is FrameworkElement { TemplatedParent: ButtonBase b } fe && GetGlow(b) && b.IsMouseOver && !Th.Studio) Glow(fe);
    }

    /// <summary>
    /// A brief soft halo around <paramref name="el"/>: in its own (solid) background's colour – the accent of a PrimaryButton, the
    /// red of a "delete" one – otherwise in the accent.
    /// </summary>
    public static void Glow(FrameworkElement el)
    {
        if (!On) return;
        var color = (el as System.Windows.Controls.Border)?.Background is SolidColorBrush { Color.A: >= 0xC0 } own ? own.Color
            : el.TryFindResource("AccentBrush") is SolidColorBrush ab ? ab.Color : Colors.White;
        var fx = new DropShadowEffect { Color = color, ShadowDepth = 0, BlurRadius = 14, Opacity = 0 };
        el.Effect = fx;
        var a = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(Slow + Base) };
        a.KeyFrames.Add(new EasingDoubleKeyFrame(0.75, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(Fast - 40)), EaseOut));
        a.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(Slow + Base)), EaseIn));
        a.Completed += (_, _) => { if (ReferenceEquals(el.Effect, fx)) el.Effect = null; };
        fx.BeginAnimation(DropShadowEffect.OpacityProperty, a);
    }
}
