using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace TaskWall;

/// <summary>
/// The board's small rewards and motions: a task that gets done settles into its done look (the mark springs, the words are
/// crossed out from left to right), the day's counter counts up, a day that reaches 100 % glows once, a dragged task is
/// lifted and the place it will land opens; plus the quiet progress numbers (done this week, days in a row).
/// All of it is instant with animations off.
/// </summary>
public partial class BoardWindow
{
    // ---------- what the rows and days showed last time (a change since then animates) ----------

    /// <summary>Task id → done when its row was last built (undo, a sync or a click that changes it animates the row).</summary>
    readonly Dictionary<string, bool> _shownDone = new();
    /// <summary>Layer|day → the done count its header showed last.</summary>
    readonly Dictionary<string, int> _shownDoneCount = new();
    /// <summary>The subtask just ticked: its box springs and its tick is drawn.</summary>
    (string Task, int Index)? _justChecked;
    /// <summary>A task just dropped: its row settles into place.</summary>
    string? _justDropped;

    /// <summary>Planned hours as written ("14–16", "9:30"); null without.</summary>
    public static string? TimeRange(TaskItem t) => t.Time == null ? null : t.End != null ? $"{t.Time}–{t.End}" : t.Time;

    /// <summary>
    /// Where a task's planned hours go: a meeting keeps them in front of its name (the time is what it is about); any other
    /// task carries them on its second line, which unfolds under the mouse.
    /// </summary>
    public static bool TimeInFirstLine(TaskItem t) => t.Time != null && t.IsMeeting;

    /// <summary>Review and tests: the task waits for other people, not for its owner.</summary>
    public static bool WaitsOnOthers(TaskItem t) => !t.Done && !t.IsHold && (t.IsReview || t.IsTesting);

    /// <summary>The days something was finished on: a done task's day (archived ones too) and the days its history says "done".</summary>
    public static HashSet<string> DoneDays(IEnumerable<TaskItem> tasks)
    {
        var days = new HashSet<string>(StringComparer.Ordinal);
        foreach (var t in tasks)
        {
            if (t.Done && t.Day != null) days.Add(t.Day);
            if (t.DayStates != null) foreach (var (k, s) in t.DayStates) if (s == "done") days.Add(k);
        }
        return days;
    }

    /// <summary>
    /// Days in a row with something done, up to today: today counts once something is done on it (until then the streak
    /// still stands from yesterday); a weekend or a day off without anything done doesn't break it.
    /// </summary>
    public static int DoneStreak(ISet<string> doneDays, DateTime today, Func<DateTime, bool> workday)
    {
        var d = today.Date;
        if (!doneDays.Contains(Days.Key(d))) d = d.AddDays(-1);
        int n = 0;
        for (int guard = 0; guard < 800; guard++, d = d.AddDays(-1))
        {
            if (doneDays.Contains(Days.Key(d))) n++;
            else if (workday(d)) break;
        }
        return n;
    }

    /// <summary>Tasks done in the week of <paramref name="today"/> (Monday up to today), archived ones too.</summary>
    public static int DoneInWeek(IEnumerable<TaskItem> tasks, DateTime today)
    {
        string from = Days.Key(Monday(today)), to = Days.Key(today);
        return tasks.Count(t => t.Done && t.Day != null && string.CompareOrdinal(t.Day, from) >= 0 && string.CompareOrdinal(t.Day, to) <= 0);
    }

    /// <summary>
    /// Today's quiet progress line in the header: "12 w tyg. · 4 dni z rzędu". Always there, blank while there is nothing
    /// to say yet: the headers of a week share their height, so the first task ticked done mustn't make them all grow.
    /// </summary>
    FrameworkElement ProgressLine(DateTime today)
    {
        var all = Store.Data.Tasks;
        int week = DoneInWeek(all, today);
        int streak = DoneStreak(DoneDays(all), today, Store.IsWorkday);
        var tb = new TextBlock { FontSize = 9.5, HorizontalAlignment = HorizontalAlignment.Right, TextWrapping = TextWrapping.NoWrap, Foreground = Res("FgFaint"), Margin = new Thickness(0, 1, 0, 0) };
        if (week == 0 && streak < 2) { tb.Text = " "; return tb; } // the line's height, reserved
        if (week > 0) tb.Inlines.Add(new Run(L.F("{0} w tyg.", week)));
        if (streak >= 2)
        {
            if (week > 0) tb.Inlines.Add(new Run("  ·  "));
            tb.Inlines.Add(new Run(L.F("{0} dni z rzędu", streak)) { Foreground = Res("FgDim") });
        }
        tb.ToolTip = L.F("Zrobione w tym tygodniu: {0}", week) + "\n" + L.F("Dni z rzędu z czymś zrobionym: {0}", streak);
        return tb;
    }

    /// <summary>
    /// Today without tasks: "Nic na dziś" and what can be typed; today with everything done: "Wszystko zrobione – dobra
    /// robota". Null otherwise.
    /// </summary>
    FrameworkElement? EmptyState(bool empty, bool allDone, bool compact)
    {
        if (!empty && !allDone) return null;
        double fs = Math.Max(9.5, S.FontSize - (compact ? 2 : 1.5));
        var box = new StackPanel { Margin = new Thickness(2, compact ? 1 : 4, 0, compact ? 1 : 4), IsHitTestVisible = false };
        var head = new TextBlock { FontSize = fs, TextWrapping = TextWrapping.Wrap, Foreground = Res("FgDim") };
        if (allDone)
        {
            head.Inlines.Add(new Run("✓  ") { FontWeight = FontWeights.Bold, Foreground = Tx(TaskMarks.DoneGreen) });
            head.Inlines.Add(new Run(L.T("Wszystko zrobione – dobra robota")));
        }
        else head.Text = L.T("Nic na dziś");
        box.Children.Add(head);
        if (empty && !compact)
            box.Children.Add(new TextBlock
            {
                Text = L.T("Wpisz np. „Raport 2h #art !!” albo przeciągnij zadanie z backlogu."), TextWrapping = TextWrapping.Wrap,
                FontSize = Math.Max(9, fs - 1), Foreground = Res("FgFaint"), Opacity = 0.85, Margin = new Thickness(0, 2, 0, 0),
            });
        return box;
    }

    /// <summary>"⧗ czeka na innych": review, tests or hold – muted, not an alarm.</summary>
    FrameworkElement WaitingLabel(string text, double mfs, string tip, string glyph = "⧗")
    {
        var tb = new TextBlock { FontSize = mfs + 0.5, Foreground = Res("FgFaint"), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = tip };
        tb.Inlines.Add(new Run(glyph + " ") { FontFamily = new FontFamily("Segoe UI Symbol") });
        tb.Inlines.Add(new Run(text));
        return tb;
    }

    // ---------- done: the row settles into its done look ----------

    /// <summary>
    /// A row whose task became done (or not done again: an undo) since it was last shown: the mark springs (the tick drawn as
    /// a stroke), the words are crossed out from left to right (or the line is taken back from right to left), the text and
    /// the card fade to their new look.
    /// </summary>
    static void AnimateDone(FrameworkElement mark, TextBlock text, Run main, Border card, Color cardFrom, Color cardTo, bool done)
    {
        if (!Anim.On) return;
        if (done) TaskMarks.SpringDone(mark); else Anim.FillUp(mark);
        double to = done ? 0.45 : 1, from = done ? 1 : 0.45;
        var fadeText = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(320)) { BeginTime = TimeSpan.FromMilliseconds(done ? 140 : 0), EasingFunction = new CubicEase() };
        fadeText.Completed += (_, _) => { text.BeginAnimation(UIElement.OpacityProperty, null); text.Opacity = to; };
        text.Opacity = from;
        text.BeginAnimation(UIElement.OpacityProperty, fadeText);
        StrikeSweep(text, main, done, 300, done ? 110 : 0);
        if (card.Background is SolidColorBrush { IsFrozen: false } brush)
        {
            var fade = new ColorAnimation(cardFrom, cardTo, TimeSpan.FromMilliseconds(360)) { EasingFunction = new CubicEase() };
            fade.Completed += (_, _) => { if (!card.IsMouseOver) { brush.BeginAnimation(SolidColorBrush.ColorProperty, null); brush.Color = cardTo; } };
            brush.BeginAnimation(SolidColorBrush.ColorProperty, fade);
        }
    }

    /// <summary>
    /// The strike-through drawn over the words from left to right (<paramref name="on"/>) or taken back from right to left:
    /// the run is split in two – a crossed-out head and a plain tail – and the split moves along the text.
    /// </summary>
    static void StrikeSweep(TextBlock text, Run main, bool on, int ms, int delayMs = 0)
    {
        var s = main.Text;
        if (!Anim.On || s.Length == 0 || main.Parent != text) { main.TextDecorations = on ? TextDecorations.Strikethrough : null; return; }
        var tail = new Run("") { FontWeight = main.FontWeight };
        text.Inlines.InsertAfter(main, tail);
        main.TextDecorations = TextDecorations.Strikethrough;
        void Split(double p)
        {
            int k = (int)Math.Round(Math.Clamp(p, 0, 1) * s.Length);
            main.Text = s[..k];
            tail.Text = s[k..];
        }
        Split(on ? 0 : 1);
        var start = DateTime.UtcNow.AddMilliseconds(delayMs);
        var timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
        void End()
        {
            timer.Stop();
            main.Text = s;
            if (tail.Parent == text) text.Inlines.Remove(tail);
            main.TextDecorations = on ? TextDecorations.Strikethrough : null;
        }
        timer.Tick += (_, _) =>
        {
            if (PresentationSource.FromVisual(text) == null && text.IsLoaded == false && (DateTime.UtcNow - start).TotalMilliseconds > 200) { End(); return; } // the row was replaced
            double x = (DateTime.UtcNow - start).TotalMilliseconds / ms;
            if (x < 0) return;
            if (x >= 1) { End(); return; }
            double eased = 1 - Math.Pow(1 - x, 3);
            Split(on ? eased : 1 - eased);
        };
        timer.Start();
    }

    /// <summary>The header's "3/5": counts up (or down) from what it showed, with a small lift of the number.</summary>
    static void CountUp(TextBlock tb, int from, int to, int total)
    {
        tb.Text = $"{to}/{total}";
        if (!Anim.On || from == to) return;
        tb.Text = $"{from}/{total}";
        var start = DateTime.UtcNow;
        const double ms = 380;
        var timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(30) };
        timer.Tick += (_, _) =>
        {
            double x = Math.Min(1, (DateTime.UtcNow - start).TotalMilliseconds / ms);
            tb.Text = $"{(int)Math.Round(from + (to - from) * (1 - Math.Pow(1 - x, 2)))}/{total}";
            if (x >= 1) timer.Stop();
        };
        timer.Start();
        var s = new ScaleTransform(1, 1);
        tb.RenderTransformOrigin = new Point(1, 0.5);
        tb.RenderTransform = s;
        var bump = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(420) };
        bump.KeyFrames.Add(new EasingDoubleKeyFrame(1.18, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(140)), new CubicEase()));
        bump.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(420)), new CubicEase()));
        s.BeginAnimation(ScaleTransform.ScaleXProperty, bump);
        s.BeginAnimation(ScaleTransform.ScaleYProperty, bump);
    }

    /// <summary>A day that just reached 100 %: once the bar has filled, a soft glow in the accent runs over it and the day's frame.</summary>
    static void CompletePulse(Grid track, Border day, int delayMs)
    {
        if (!Anim.On) return;
        var accent = ((SolidColorBrush)Res("AccentBrush")).Color;
        var glow = new Border
        {
            CornerRadius = new CornerRadius(1.5), Background = new SolidColorBrush(accent), Opacity = 0, IsHitTestVisible = false,
            Effect = new DropShadowEffect { Color = accent, BlurRadius = 12, ShadowDepth = 0, Opacity = 0.9 },
        };
        track.Children.Add(glow);
        var pulse = new DoubleAnimationUsingKeyFrames { BeginTime = TimeSpan.FromMilliseconds(delayMs), Duration = TimeSpan.FromMilliseconds(1100) };
        pulse.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(220)), new CubicEase()));
        pulse.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1100)), new CubicEase { EasingMode = EasingMode.EaseIn }));
        pulse.Completed += (_, _) => track.Children.Remove(glow);
        glow.BeginAnimation(UIElement.OpacityProperty, pulse);
        // the day's card: an accent tint that breathes in and out once, back to its own background
        var normal = day.Background;
        var baseColor = normal is SolidColorBrush sb ? sb.Color : Colors.Transparent;
        var tint = new SolidColorBrush(baseColor.A == 0 ? A(accent, 0) : baseColor);
        day.Background = tint;
        var breathe = new ColorAnimationUsingKeyFrames { BeginTime = TimeSpan.FromMilliseconds(delayMs), Duration = TimeSpan.FromMilliseconds(1200) };
        breathe.KeyFrames.Add(new EasingColorKeyFrame(A(accent, Th.Light ? (byte)0x22 : (byte)0x2A), KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(260)), new CubicEase()));
        breathe.KeyFrames.Add(new EasingColorKeyFrame(baseColor.A == 0 ? A(accent, 0) : baseColor, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1200)), new CubicEase { EasingMode = EasingMode.EaseIn }));
        breathe.Completed += (_, _) => { if (ReferenceEquals(day.Background, tint)) day.Background = normal; };
        tint.BeginAnimation(SolidColorBrush.ColorProperty, breathe);
    }

    /// <summary>The tick of a subtask's box, drawn as a stroke when it was just ticked.</summary>
    static FrameworkElement CheckTick(bool draw)
    {
        var tick = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M1.6,4.3 L3.4,6.1 L6.9,2.4"), Stroke = Brushes.White, StrokeThickness = 1.4,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false,
        };
        if (draw && Anim.On) TaskMarks.DrawStroke(tick, 100, 220);
        return tick;
    }

    /// <summary>A box (or mark) that just changed: a short spring of its size.</summary>
    static void Spring(FrameworkElement el, double from = 0.55, int ms = 420)
    {
        if (!Anim.On) return;
        var s = new ScaleTransform(from, from);
        el.RenderTransformOrigin = new Point(0.5, 0.5);
        el.RenderTransform = s;
        var a = new DoubleAnimation(from, 1, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new ElasticEase { Oscillations = 1, Springiness = 5, EasingMode = EasingMode.EaseOut } };
        s.BeginAnimation(ScaleTransform.ScaleXProperty, a);
        s.BeginAnimation(ScaleTransform.ScaleYProperty, a);
    }

    /// <summary>A dropped row: it comes down from its lifted look (a touch bigger, see-through) into its place.</summary>
    static void Settle(FrameworkElement row)
    {
        if (!Anim.On) return;
        var s = new ScaleTransform(1.03, 1.03);
        row.RenderTransformOrigin = new Point(0.5, 0.5);
        row.RenderTransform = s;
        var a = new DoubleAnimation(1.03, 1, TimeSpan.FromMilliseconds(260)) { EasingFunction = new BackEase { Amplitude = 0.4, EasingMode = EasingMode.EaseOut } };
        s.BeginAnimation(ScaleTransform.ScaleXProperty, a);
        s.BeginAnimation(ScaleTransform.ScaleYProperty, a);
        double target = row.Opacity;
        var fade = new DoubleAnimation(0.8, target, TimeSpan.FromMilliseconds(220));
        fade.Completed += (_, _) => { row.BeginAnimation(UIElement.OpacityProperty, null); row.Opacity = target; };
        row.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    // ---------- drag: the task lifted under the mouse, a gap where it will land ----------

    Popup? _ghost;
    Point _ghostGrab;
    double _dragHeight;

    /// <summary>
    /// The dragged row as a lifted card that follows the mouse: a picture of it, a touch bigger, a soft shadow, a little
    /// see-through. Click-through (the drop goes to what is under it).
    /// </summary>
    void LiftGhost(FrameworkElement source)
    {
        _dragHeight = source.ActualHeight;
        if (!Anim.On || source.ActualWidth < 1 || source.ActualHeight < 1) return;
        try
        {
            var dpi = VisualTreeHelper.GetDpi(source);
            var bmp = new RenderTargetBitmap((int)Math.Ceiling(source.ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(source.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                // the card under the row: the row's own card is faint (made for the board's glass) – the lifted one is solid
                dc.DrawRoundedRectangle(Res("MenuBg") ?? new SolidColorBrush(Th.Light ? Colors.White : Color.FromRgb(0x24, 0x27, 0x30)), null, new Rect(0, 0, source.ActualWidth, source.ActualHeight), 6, 6);
                dc.DrawRectangle(new VisualBrush(source), null, new Rect(0, 0, source.ActualWidth, source.ActualHeight));
            }
            bmp.Render(dv);
            var img = new System.Windows.Controls.Image { Source = bmp, Width = source.ActualWidth, Height = source.ActualHeight };
            var card = new Border
            {
                Child = img, CornerRadius = new CornerRadius(6), Opacity = 0.9, Margin = new Thickness(14),
                Effect = new DropShadowEffect { BlurRadius = 16, ShadowDepth = 4, Direction = 270, Opacity = Th.Light ? 0.25 : 0.45, Color = Colors.Black },
            };
            var s = new ScaleTransform(1, 1);
            card.RenderTransformOrigin = new Point(0.5, 0.5);
            card.RenderTransform = s;
            var lift = new DoubleAnimation(1, 1.03, TimeSpan.FromMilliseconds(140)) { EasingFunction = new CubicEase() };
            s.BeginAnimation(ScaleTransform.ScaleXProperty, lift);
            s.BeginAnimation(ScaleTransform.ScaleYProperty, lift);
            _ghostGrab = Mouse.GetPosition(source);
            _ghost = new Popup { AllowsTransparency = true, Child = card, Placement = PlacementMode.Relative, PlacementTarget = this, IsHitTestVisible = false, Focusable = false };
            MoveGhost();
            _ghost.Opened += (_, _) =>
            {
                // click-through: the drop target under the mouse is the board, never the picture
                if (PresentationSource.FromVisual(card) is HwndSource hs)
                {
                    int ex = Native.GetWindowLong(hs.Handle, Native.GWL_EXSTYLE);
                    Native.SetWindowLong(hs.Handle, Native.GWL_EXSTYLE, ex | 0x20 /* transparent */ | 0x80000 /* layered */ | 0x08000000 /* no activate */);
                }
            };
            _ghost.IsOpen = true;
            source.QueryContinueDrag += GhostFollow;
            source.GiveFeedback += GhostFeedback;
        }
        catch { DropGhost(source); } // no picture (a row not rendered yet): the plain drag
    }

    void GhostFollow(object? sender, QueryContinueDragEventArgs e) => MoveGhost();
    void GhostFeedback(object? sender, GiveFeedbackEventArgs e) => MoveGhost();

    void MoveGhost()
    {
        if (_ghost == null || !GetCursorPos(out var c) || PresentationSource.FromVisual(this) == null) return;
        var p = PointFromScreen(new Point(c.X, c.Y));
        _ghost.HorizontalOffset = p.X - _ghostGrab.X - 14; // the card's margin keeps room for its shadow
        _ghost.VerticalOffset = p.Y - _ghostGrab.Y - 14;
    }

    void DropGhost(FrameworkElement source)
    {
        source.QueryContinueDrag -= GhostFollow;
        source.GiveFeedback -= GhostFeedback;
        if (_ghost != null) { _ghost.IsOpen = false; _ghost = null; }
    }

    /// <summary>The gap's place: the panel and the row it opens before (the same one again: nothing to do).</summary>
    (StackPanel Panel, int Row)? _gapAt;

    /// <summary>The gap that opens where a dragged task will land: as tall as the task, an outline in the accent.</summary>
    Border NewGap()
    {
        var accent = ((SolidColorBrush)Res("AccentBrush")).Color;
        double h = Math.Clamp(_dragHeight > 0 ? _dragHeight : 20, 14, 64);
        return new Border
        {
            Tag = "gap", IsHitTestVisible = false, Height = h, Margin = new Thickness(-4, 0, 4, 2), ClipToBounds = true,
            Child = new Border { CornerRadius = new CornerRadius(6), Background = B(A(accent, 0x18)), BorderBrush = B(A(accent, 0x90)), BorderThickness = new Thickness(1.2) },
        };
    }

    /// <summary>A gap that is no longer the target: it closes (the rows under it slide back up) and goes away.</summary>
    static void CloseGap(Border gap)
    {
        if (gap.Parent is not Panel p) return;
        if (!Anim.On || !gap.IsLoaded) { p.Children.Remove(gap); return; }
        gap.Tag = "closing";
        var a = new DoubleAnimation(gap.ActualHeight, 0, TimeSpan.FromMilliseconds(140)) { EasingFunction = new CubicEase() };
        a.Completed += (_, _) => (gap.Parent as Panel)?.Children.Remove(gap);
        gap.BeginAnimation(HeightProperty, a);
        gap.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(120)));
    }

    /// <summary>A new gap opens: from nothing to its height, the rows under it sliding down.</summary>
    static void OpenGap(Border gap)
    {
        if (!Anim.On) return;
        double h = gap.Height;
        var a = new DoubleAnimation(0, h, TimeSpan.FromMilliseconds(160)) { EasingFunction = new CubicEase() };
        a.Completed += (_, _) => { gap.BeginAnimation(HeightProperty, null); gap.Height = h; };
        gap.BeginAnimation(HeightProperty, a);
    }
}
