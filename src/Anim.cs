using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace TaskWall;

/// <summary>Small animation helpers; all of them become instant when animations are off.</summary>
static class Anim
{
    public static bool On => App.Settings.Animations;
    static readonly IEasingFunction Out = new CubicEase { EasingMode = EasingMode.EaseOut };

    static TranslateTransform Translate(UIElement el)
    {
        if (el.RenderTransform is TranslateTransform t && !t.IsFrozen) return t;
        var nt = new TranslateTransform();
        el.RenderTransform = nt;
        return nt;
    }

    static DoubleAnimation A(double from, double to, int ms, IEasingFunction? ease = null) =>
        new(from, to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease ?? Out };

    /// <summary>Fade in while sliding from (dx, dy) to the final position.</summary>
    public static void Enter(UIElement el, double dx = 0, double dy = 8, int ms = 260, int delayMs = 0)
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
        if (dx != 0) t.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(dx, 0, TimeSpan.FromMilliseconds(ms)) { EasingFunction = Out, BeginTime = fade.BeginTime });
        if (dy != 0) t.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(dy, 0, TimeSpan.FromMilliseconds(ms)) { EasingFunction = Out, BeginTime = fade.BeginTime });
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
        s.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(420)) { EasingFunction = new BackEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut } });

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
        var fade = A(el.Opacity, 0, 150);
        var shrink = A(h, 0, 200);
        shrink.BeginTime = TimeSpan.FromMilliseconds(60);
        shrink.Completed += (_, _) => done();
        el.BeginAnimation(UIElement.OpacityProperty, fade);
        el.BeginAnimation(FrameworkElement.HeightProperty, shrink);
    }

    public static void Slide(UIElement el, double fromX, double toX, int ms = 280, Action? done = null)
    {
        var t = Translate(el);
        if (!On) { t.BeginAnimation(TranslateTransform.XProperty, null); t.X = toX; done?.Invoke(); return; }
        var a = A(fromX, toX, ms);
        if (done != null) a.Completed += (_, _) => done();
        t.BeginAnimation(TranslateTransform.XProperty, a);
    }

    public static void Height(FrameworkElement el, double to, int ms = 300, Action? done = null)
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
    public static void Resize(FrameworkElement el, double from, double to, int ms, Action? done = null)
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
        b.MouseEnter += (_, _) => brush.BeginAnimation(SolidColorBrush.ColorProperty, On ? new ColorAnimation(hover, TimeSpan.FromMilliseconds(120)) : null);
        b.MouseLeave += (_, _) => brush.BeginAnimation(SolidColorBrush.ColorProperty, On ? new ColorAnimation(normal, TimeSpan.FromMilliseconds(200)) : null);
        if (!On)
        {
            b.MouseEnter += (_, _) => brush.Color = hover;
            b.MouseLeave += (_, _) => brush.Color = normal;
        }
    }
}
