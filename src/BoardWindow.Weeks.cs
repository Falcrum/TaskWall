using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace TaskWall;

/// <summary>
/// The top bar's period label (full names, a width that never changes while stepping through periods) and the TYGODNIE
/// view: one button for 1 week / 2 weeks / month, zoomed with Ctrl+wheel over the grid, + / − (Ctrl too) and 2 / 3 / 4.
/// </summary>
public partial class BoardWindow
{
    // ---------- the period label ----------

    const string RangeSep = "   |   ";

    /// <summary>"14 GRUDNIA – 20 GRUDNIA" (the year at the end when it isn't this one, both years across a new year).</summary>
    static string SpanText(DateTime from, DateTime to)
    {
        // "d MMMM": the month in the genitive (14 grudnia), as a date reads
        static string D(DateTime d, bool year) => d.ToString(year ? "d MMMM yyyy" : "d MMMM", Pl);
        var text = from.Year == to.Year
            ? $"{D(from, false)} – {D(to, to.Year != DateTime.Today.Year)}"
            : $"{D(from, true)} – {D(to, true)}";
        return text.ToUpper(Pl);
    }

    /// <summary>"GRUDZIEŃ 2026" (the nominative: a month on its own).</summary>
    static string MonthText(DateTime d) => d.ToString("MMMM yyyy", Pl).ToUpper(Pl);

    /// <summary>The week number(s) alone ("51", "50–51") and the tip that says what they are.</summary>
    static (string Text, string Tip) WeekNos(DateTime from, DateTime to)
    {
        int a = WeekNo(from), b = WeekNo(to);
        return a == b ? (a.ToString(), L.F("Tydzień {0}", a)) : ($"{a}–{b}", L.F("Tygodnie {0}–{1}", a, b));
    }

    static int MonthRowsOf(DateTime first) => (int)((Monday(first.AddMonths(1).AddDays(-1)) - Monday(first)).TotalDays / 7) + 1;

    /// <summary>
    /// The label of the period of view <paramref name="v"/> that starts at <paramref name="a"/>: the bold part, its tip, the
    /// dates. <paramref name="reportMonth"/>: the report's month (else its week).
    /// </summary>
    (string Main, string? Tip, string? Period) RangeLabel(ViewMode v, DateTime a, bool reportMonth = false)
    {
        switch (v)
        {
            case ViewMode.Year: return (a.Year.ToString(), null, null);
            case ViewMode.Timeline: return (L.T("TIMELINE"), null, SpanText(a, a.AddDays(TimelineSpan())));
            case ViewMode.Report:
            {
                var to = reportMonth ? a.AddMonths(1).AddDays(-1) : a.AddDays(6);
                var (w, tip) = WeekNos(a, to);
                return (w, tip, reportMonth ? MonthText(a) : SpanText(a, to));
            }
            case ViewMode.Day:
            {
                var (w, tip) = WeekNos(a, a);
                return (w, tip, AlarmWindow.DayTitle(a));
            }
            case ViewMode.Month:
            {
                var first = Monday(a);
                var (w, tip) = WeekNos(first, first.AddDays(7 * MonthRowsOf(a) - 1));
                return (w, tip, MonthText(a));
            }
            default:
            {
                var last = a.AddDays(7 * (v == ViewMode.Week1 ? 1 : 2) - 1);
                var (w, tip) = WeekNos(a, last);
                return (w, tip, SpanText(a, last));
            }
        }
    }

    int TimelineSpan() => _timeline?.Visible is { } v ? (int)(v.To - v.From).TotalDays : 30;

    /// <summary>Where the period on screen starts (what <see cref="RangeLabel"/> takes); null = nothing to show.</summary>
    DateTime? RangeAnchor() => _view switch
    {
        ViewMode.Year => new DateTime(_year, 1, 1),
        ViewMode.Timeline => _timeline?.Visible.From ?? DateTime.Today,
        ViewMode.Report => _reportView?.From,
        ViewMode.Day => _dayDate,
        ViewMode.Month => _monthFirst,
        _ => FirstMonday,
    };

    /// <summary>Every label the views can show, a year either way (the timeline's: <paramref name="timeline"/>): the widest one sets the width.</summary>
    static IEnumerable<(ViewMode View, DateTime At, bool Month)> RangeCandidates(bool timeline)
    {
        var today = DateTime.Today;
        if (timeline)
        {
            for (int d = -380; d <= 380; d++) yield return (ViewMode.Timeline, today.AddDays(d), false);
            yield break;
        }
        yield return (ViewMode.Year, new DateTime(today.Year, 1, 1), false);
        for (int m = -14; m <= 14; m++)
        {
            var first = new DateTime(today.Year, today.Month, 1).AddMonths(m);
            yield return (ViewMode.Month, first, false);
            yield return (ViewMode.Report, first, true);
        }
        for (int d = -380; d <= 380; d++) yield return (ViewMode.Day, today.AddDays(d), false);
        for (int w = -60; w <= 60; w++)
            foreach (var v in new[] { ViewMode.Week1, ViewMode.Week2, ViewMode.Report })
                yield return (v, Monday(today).AddDays(7 * w), false);
    }

    readonly Dictionary<string, double> _rangeWidths = new();

    /// <summary>
    /// The label's fixed width: the widest label of all the views (in this font, language and size), so the buttons after
    /// it never move – stepping from day to day or week to week, or switching views. The timeline's span changes with its
    /// zoom: its labels widen it only while it is on screen. Measured once (again on another day, font, language, DPI).
    /// </summary>
    double RangeMinWidth()
    {
        double dip = VisualTreeHelper.GetDpi(RangeText).PixelsPerDip;
        var key = $"{L.En}|{RangeText.FontFamily}|{RangeText.FontSize}|{dip}|{DateTime.Today:yyyyMMdd}";
        double Widest(bool timeline)
        {
            var k = key + (timeline ? "|T" + TimelineSpan() : "");
            if (_rangeWidths.TryGetValue(k, out var w)) return w;
            if (_rangeWidths.Count > 20) _rangeWidths.Clear();
            var face = new Typeface(RangeText.FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            var perf = Dev.Has("--perf") ? System.Diagnostics.Stopwatch.StartNew() : null;
            double max = 0;
            foreach (var (v, at, month) in RangeCandidates(timeline))
            {
                var (main, _, period) = RangeLabel(v, at, month);
                var text = main + (period != null ? RangeSep + period : "");
                var ft = new FormattedText(text, Pl, FlowDirection.LeftToRight, face, RangeText.FontSize, Brushes.Black, dip);
                ft.SetFontWeight(FontWeights.Bold, 0, main.Length);
                if (period != null) ft.SetFontWeight(FontWeights.SemiBold, main.Length + RangeSep.Length, period.Length);
                max = Math.Max(max, ft.WidthIncludingTrailingWhitespace);
            }
            if (perf != null) Log.Error($"perf range width{(timeline ? " (timeline)" : "")}: {perf.ElapsedMilliseconds} ms");
            return _rangeWidths[k] = Math.Ceiling(max) + 2;
        }
        return _view == ViewMode.Timeline ? Math.Max(Widest(false), Widest(true)) : Widest(false);
    }

    /// <summary>The label: "51   |   14 GRUDNIA – 20 GRUDNIA" (the week number alone, "Tydzień 51" in its tip).</summary>
    void FillRange()
    {
        RangeText.Inlines.Clear();
        RangeText.ToolTip = null;
        if (RangeAnchor() is not { } a) return;
        var (main, tip, period) = RangeLabel(_view, a, _reportView?.Month == true);
        RangeText.Inlines.Add(new Run(main) { FontWeight = FontWeights.Bold });
        if (period != null)
        {
            RangeText.Inlines.Add(new Run(RangeSep) { Foreground = Res("FgFaint") });
            RangeText.Inlines.Add(new Run(period) { FontWeight = FontWeights.SemiBold, Foreground = Res("FgDim") });
        }
        RangeText.ToolTip = tip;
        RangeText.TextAlignment = TextAlignment.Center;
        RangeText.MinWidth = RangeMinWidth();
    }

    // ---------- TYGODNIE: 1 week ↔ 2 weeks ↔ month ----------

    /// <summary>The zoom levels, closest first.</summary>
    static readonly ViewMode[] WeekZooms = { ViewMode.Week1, ViewMode.Week2, ViewMode.Month };
    public static bool IsWeeksView(ViewMode v) => v is ViewMode.Week1 or ViewMode.Week2 or ViewMode.Month;

    /// <summary>The level TYGODNIE opens on: the last one used (Settings.WeeksZoom), or the start view's.</summary>
    ViewMode _weeksZoom = IsWeeksView(ParseView(StartView)) ? ParseView(StartView) : IsWeeksView(ParseView(App.Settings.WeeksZoom)) ? ParseView(App.Settings.WeeksZoom) : ViewMode.Week2;

    // the wheel: notches add up to a step; after a switch a short pause (a free-spinning wheel doesn't run through all levels)
    const double ZoomStep = 120; // one notch of a normal wheel; a touchpad's small deltas fill it up
    const int ZoomCooldownMs = 450;
    double _zoomSum;
    DateTime _zoomWheelAt, _zoomedAt;

    void InitWeeksZoom()
    {
        if (IsWeeksView(_view)) _weeksZoom = _view;
        WeeksGrid.PreviewMouseWheel += WeeksGrid_Wheel; // tunnels before the days' own scrolling
    }

    /// <summary>Remembers the level (called with every view saved).</summary>
    void NoteWeeksZoom(ViewMode v)
    {
        if (!IsWeeksView(v)) return;
        _weeksZoom = v;
        if (!IsSecond) S.WeeksZoom = ViewKey(v);
    }

    /// <param name="dir">+1 closer (month → 2 weeks → 1 week), −1 further out.</param>
    void ZoomWeeks(int dir)
    {
        if (!IsWeeksView(_view)) return;
        int i = Array.IndexOf(WeekZooms, _view) - dir;
        _zoomSum = 0;
        if (i < 0 || i >= WeekZooms.Length) { ShowZoomPill(0); return; } // already the closest / the widest
        _zoomedAt = DateTime.UtcNow;
        SetView(WeekZooms[i]);
        ShowZoomPill(0);
    }

    void WeeksGrid_Wheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control || !IsWeeksView(_view)) return;
        e.Handled = true;
        var now = DateTime.UtcNow;
        if ((now - _zoomedAt).TotalMilliseconds < ZoomCooldownMs) { _zoomSum = 0; return; }
        // a pause or the other direction starts the count again
        if ((now - _zoomWheelAt).TotalMilliseconds > 800 || Math.Sign(e.Delta) != Math.Sign(_zoomSum)) _zoomSum = 0;
        _zoomWheelAt = now;
        _zoomSum += e.Delta;
        if (Math.Abs(_zoomSum) >= ZoomStep) ZoomWeeks(Math.Sign(_zoomSum)); // wheel up = closer, as in the day view
        else ShowZoomPill(_zoomSum / ZoomStep);
    }

    /// <summary>+ / − (also with Ctrl, and the numeric keypad's): the zoom step, or null for another key.</summary>
    static int? ZoomKey(Key k) => k switch { Key.OemPlus or Key.Add => 1, Key.OemMinus or Key.Subtract => -1, _ => null };

    void Weeks_Click(object sender, RoutedEventArgs e)
    {
        if (IsWeeksView(_view)) ShowZoomPill(0); // already here: show the levels and how to change them
        else SetView(_weeksZoom);
    }

    ViewMode? _weeksIconFor;
    bool? _weeksIconCaption;

    /// <summary>The TYGODNIE button: its icon shows the level, its tip how to change it.</summary>
    void UpdateWeeksButton()
    {
        var z = IsWeeksView(_view) ? _view : _weeksZoom;
        if (_weeksIconFor != z || _weeksIconCaption != S.BarCaptions)
        {
            _weeksIconFor = z;
            _weeksIconCaption = S.BarCaptions;
            var icon = z switch { ViewMode.Week1 => Icons.Week(), ViewMode.Month => Icons.Month(), _ => Icons.TwoWeeks() };
            WeeksButton.Content = Icons.Labeled(icon, L.T("TYGODNIE"), S.BarCaptions);
        }
        WeeksButton.ToolTip = L.F("Tygodnie: {0}", ZoomName(z)) + "\n"
            + L.T("Ctrl+kółko myszy nad dniami albo + / −: 1 tydzień · 2 tygodnie · miesiąc (klawisze 2, 3, 4)");
    }

    static string ZoomName(ViewMode v) => v switch { ViewMode.Week1 => L.T("1 tydzień"), ViewMode.Month => L.T("miesiąc"), _ => L.T("2 tygodnie") };

    // the pill: "1 TYDZIEŃ · 2 TYGODNIE · MIESIĄC", the level on in the accent, the one the wheel is heading for filling up
    Border? _zoomPill;
    Border[] _zoomSegs = Array.Empty<Border>();
    readonly DispatcherTimer _zoomPillHide = new() { Interval = TimeSpan.FromMilliseconds(1200) };

    /// <param name="progress">−1 … 1: how far the wheel is toward the next level (+ closer, − further).</param>
    void ShowZoomPill(double progress)
    {
        if (_zoomPill == null)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            _zoomSegs = WeekZooms.Select(v => new Border
            {
                CornerRadius = new CornerRadius(8), Padding = new Thickness(9, 3, 9, 4), Margin = new Thickness(1, 0, 1, 0),
                Child = new TextBlock { Text = v switch { ViewMode.Week1 => L.T("1 TYDZIEŃ"), ViewMode.Week2 => L.T("2 TYGODNIE"), _ => L.T("MIESIĄC") }, FontSize = 11, FontWeight = FontWeights.SemiBold },
            }).ToArray();
            for (int i = 0; i < _zoomSegs.Length; i++)
            {
                if (i > 0) row.Children.Add(new TextBlock { Text = "·", Foreground = Res("FgFaint"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 2, 0) });
                row.Children.Add(_zoomSegs[i]);
            }
            _zoomPill = new Border
            {
                Child = row, Padding = new Thickness(3), CornerRadius = new CornerRadius(11), BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 8, 0, 0),
                IsHitTestVisible = false, Visibility = Visibility.Collapsed,
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 3, Opacity = 0.35, Color = Colors.Black },
            };
            _zoomPill.SetResourceReference(Border.BackgroundProperty, "MenuBg");
            _zoomPill.SetResourceReference(Border.BorderBrushProperty, "MenuBorder");
            System.Windows.Automation.AutomationProperties.SetAutomationId(_zoomPill, "WeeksZoomPill");
            Panel.SetZIndex(_zoomPill, 50);
            ContentHost.Children.Add(_zoomPill);
            _zoomPillHide.Tick += (_, _) =>
            {
                _zoomPillHide.Stop();
                if (!Anim.On) { _zoomPill.Visibility = Visibility.Collapsed; return; }
                var fade = Anim.To(0, Anim.Base + 80, Anim.EaseIn);
                fade.Completed += (_, _) => { if (_zoomPill.Opacity < 0.01) _zoomPill.Visibility = Visibility.Collapsed; };
                _zoomPill.BeginAnimation(OpacityProperty, fade);
            };
        }
        var accent = ((SolidColorBrush)Res("AccentBrush")).Color;
        int on = Array.IndexOf(WeekZooms, IsWeeksView(_view) ? _view : _weeksZoom);
        int toward = progress > 0 ? on - 1 : progress < 0 ? on + 1 : -1;
        for (int i = 0; i < _zoomSegs.Length; i++)
        {
            byte alpha = i == on ? (byte)0x55 : i == toward ? (byte)(0x55 * Math.Min(1, Math.Abs(progress))) : (byte)0;
            _zoomSegs[i].Background = alpha > 0 ? B(A(accent, alpha)) : Brushes.Transparent;
            ((TextBlock)_zoomSegs[i].Child).Foreground = i == on ? Res("Fg") : i == toward ? Res("FgDim") : Res("FgFaint");
        }
        bool wasHidden = _zoomPill.Visibility != Visibility.Visible || _zoomPill.Opacity < 0.99;
        _zoomPill.Visibility = Visibility.Visible;
        _zoomPill.BeginAnimation(OpacityProperty, null);
        _zoomPill.Opacity = 1;
        if (wasHidden) Anim.Enter(_zoomPill, 0, -6, Anim.Fast + 40);
        _zoomPillHide.Stop();
        _zoomPillHide.Start();
    }
}
