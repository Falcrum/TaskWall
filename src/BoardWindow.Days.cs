using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace TaskWall;
/// <summary>
/// The week and month views' day cells: the header (date, weather, hours), the progress bar, meetings and alarms, the
/// lanes of multi-day tasks (laid out by <see cref="DayLayout"/>), the day's tasks and the folded done ones.
/// </summary>
public partial class BoardWindow
{
    /// <summary>Week view (1–2 rows) or month view (5–6 compact rows).</summary>
    // multi-day tasks: per week row, each one gets a lane, so it sits in the same line on all its days
    readonly Dictionary<int, Dictionary<string, int>> _lanes = new();

    /// <summary>All days of a multi-day task (earlier days it was worked on + its current day), sorted; null = a one-day task.</summary>
    static List<string>? SpanDays(TaskItem t)
    {
        // asked many times per build (every day cell, every row): worked out once per task and state of it
        var sig = $"{t.Day}|{t.PlanEnd}|{t.Archived}|{t.WorkedDays?.Count}|{t.Modified.Ticks}";
        if (SpanCache.TryGetValue(t, out var hit) && hit.Sig == sig) return hit.Days;
        var days = ComputeSpan(t);
        SpanCache[t] = (sig, days);
        return days;
    }

    static readonly Dictionary<TaskItem, (string Sig, List<string>? Days)> SpanCache = new(ReferenceEqualityComparer.Instance);

    static List<string>? ComputeSpan(TaskItem t)
    {
        // archived: gone from the board on all its days at once
        if (t.Day == null || t.Archived || (t.WorkedDays is not { Count: > 0 } && t.PlanEnd == null)) return null;
        var all = new List<string>(t.WorkedDays ?? new()) { t.Day };
        // planned days ahead: the workdays after its day up to the planned end
        if (t.PlanEnd != null && DateTime.TryParseExact(t.PlanEnd, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end))
            for (var d = ParseKey(t.Day).AddDays(1); d <= end && d < ParseKey(t.Day).AddYears(2); d = d.AddDays(1)) // two years at most, like the timeline
                if (!IsWeekend(d) && DaysOff.Name(d) == null) all.Add(DayKey(d));
        all = all.Distinct().ToList();
        all.Sort(StringComparer.Ordinal);
        return all.Count > 1 ? all : null;
    }

    void AssignLanes(DateTime first, int weeks, int days)
    {
        _lanes.Clear();
        var spans = Store.Data.Tasks.Select(t => (t, days: SpanDays(t))).Where(x => x.days != null).ToList();
        for (int w = 0; w < weeks; w++)
        {
            var keys = Enumerable.Range(0, days).Select(c => DayKey(first.AddDays(w * 7 + c))).ToHashSet();
            _lanes[w] = DayLayout.Lanes(spans.Select(x => new DayLayout.Span(x.t.Id, x.days!.Where(keys.Contains).ToList(), x.t.Order)));
        }
    }

    /// <param name="only">Just these week rows (a change touched only their days); null = the whole grid.</param>
    void BuildGrid(ICollection<int>? only = null)
    {
        bool single = _view == ViewMode.Day;
        int days = single ? 1 : Weekends ? 7 : 5;
        bool month = _view == ViewMode.Month;
        if (only == null)
        {
            WeeksGrid.Children.Clear();
            WeeksGrid.RowDefinitions.Clear();
            WeeksGrid.ColumnDefinitions.Clear();
            for (int c = 0; c < days; c++) WeeksGrid.ColumnDefinitions.Add(new ColumnDefinition());
            for (int w = 0; w < WeekCount; w++) WeeksGrid.RowDefinitions.Add(new RowDefinition());
        }
        else
            foreach (var old in WeeksGrid.Children.OfType<UIElement>().Where(c => only.Contains(Grid.GetRow(c))).ToList()) WeeksGrid.Children.Remove(old);

        var byDay = TasksByDay();
        var archivedDone = Store.Data.Tasks.Where(t => t.Archived && t.Done && t.Day != null).GroupBy(t => t.Day!).ToDictionary(g => g.Key, g => g.Count());
        var first = single ? _dayDate : FirstMonday;
        Grid.SetIsSharedSizeScope(WeeksGrid, true); // lanes of multi-day tasks line up across the days of a week
        AssignLanes(first, WeekCount, days);
        for (int w = 0; w < WeekCount; w++)
            if (only == null || only.Contains(w))
            for (int c = 0; c < days; c++)
            {
                var date = first.AddDays(w * 7 + c);
                archivedDone.TryGetValue(DayKey(date), out var arch);
                var cell = BuildDay(date, DayTasks(date, byDay), arch, c == 0, w == 0, month, month && date.Month != _monthFirst.Month, w);
                Grid.SetRow(cell, w);
                Grid.SetColumn(cell, c);
                WeeksGrid.Children.Add(cell);
            }
    }

    /// <summary>On hold that day: a past day it was held, or its current day and the planned ones while it is held.</summary>
    static bool HeldOn(TaskItem t, string key) => t.DayStates?.GetValueOrDefault(key) == "hold" || (t.IsHold && string.CompareOrdinal(key, t.Day ?? "") >= 0);

    /// <summary>
    /// Estimated hours of a day: one-day tasks in full, a multi-day task with its share on each of its days
    /// (16 h over 2 days = 8 h a day) – not on the days it is on hold.
    /// </summary>
    static double DayLoad(string key, IEnumerable<TaskItem> dayTasks, bool openOnly)
    {
        // a held task: no work on it those days – its hours don't fill them
        double sum = dayTasks.Where(t => (!openOnly || !t.Done) && SpanDays(t) == null && !HeldOn(t, key)).Sum(t => t.Estimate ?? 0);
        foreach (var t in Store.Data.Tasks.Where(t => t.Estimate is > 0 && (!openOnly || !t.Done)))
            if (SpanDays(t) is { } days && days.Contains(key) && !HeldOn(t, key)) sum += t.Estimate!.Value / days.Count;
        return sum;
    }

    /// <summary>The day's full name in capitals: ŚRODA / WEDNESDAY.</summary>
    static string DayNameFull(DateTime d) => Pl.DateTimeFormat.GetDayName(d.DayOfWeek).ToUpper(Pl);

    /// <summary>A day planned over its working hours: a warning amber, not the red of errors.</summary>
    static readonly Color OverAmber = Color.FromRgb(0xF2, 0xA6, 0x5A);

    /// <summary>How wide <paramref name="s"/> is in the font of <paramref name="tb"/>.</summary>
    static double TextWidth(TextBlock tb, string s) =>
        new FormattedText(s, Pl, FlowDirection.LeftToRight, new Typeface(tb.FontFamily, tb.FontStyle, tb.FontWeight, tb.FontStretch), tb.FontSize, Brushes.Black,
            VisualTreeHelper.GetDpi(tb).PixelsPerDip).WidthIncludingTrailingWhitespace;

    FrameworkElement BuildDay(DateTime date, List<TaskItem> tasks, int archivedDone, bool firstCol, bool firstRow, bool compact, bool outside, int week = 0)
    {
        var key = DayKey(date);
        bool isToday = date == DateTime.Today;
        bool isPast = date < DateTime.Today;
        var dayOff = DaysOff.Name(date);
        var events = CalendarService.On(date);
        var holidayNames = events.Where(e => e.IsHoliday).Select(e => e.Title).ToList();
        if (dayOff != null && !holidayNames.Any(n => n.Equals(dayOff, StringComparison.OrdinalIgnoreCase))) holidayNames.Insert(0, dayOff);
        bool off = IsWeekend(date) || dayOff != null; // a day off: quieter (grey), never red – red is for overdue / errors
        var mark = Store.DayMark(key);
        var markInfo = Store.MarkTypeFor(mark);
        Color? markColor = markInfo != null ? ParseColor(markInfo.Color) : mark != null ? Color.FromRgb(0x9A, 0xA1, 0xB2) : null;

        var outer = new Border
        {
            BorderBrush = Res("Line"),
            BorderThickness = new Thickness(firstCol ? 0 : 1, firstRow ? 0 : 1, 0, 0),
            Opacity = outside ? 0.45 : 1,
        };
        // today: a frame in the accent and its header (above the progress bar) tinted – no line that competes with the bar
        var accentNow = ((SolidColorBrush)Res("AccentBrush")).Color;
        // days off (weekends, public holidays) a touch of the theme's ink – set apart, without an alarm colour
        Brush normalBg = markColor is { } mc && markInfo?.Ring != true ? B(A(mc, 0x16)) // a "ring" mark (HO) only shows its badge
            : off ? B(Th.Ink(Th.Light ? (byte)0x0C : (byte)0x08))
            : Brushes.Transparent;
        var inner = new Border
        {
            CornerRadius = new CornerRadius(compact ? 7 : 10),
            Margin = new Thickness(compact ? 2 : 4),
            Padding = compact ? new Thickness(6, 3, 4, 2) : new Thickness(8, 6, 6, 4),
            Background = normalBg,
            AllowDrop = true,
        };
        if (isToday)
        {
            inner.BorderBrush = B(A(accentNow, 0x90));
            inner.BorderThickness = new Thickness(1.2);
        }
        outer.Child = inner;

        var dock = new DockPanel();
        inner.Child = dock;

        // ----- header: two lines -----
        // 1st: "9 ŚRODA" (the day's mark, a holiday's name) – the done count on the right
        // 2nd: the weather (Settings → Pogoda: off / basic / full) – the planned hours on the right
        // weather off: one line, the numbers side by side
        bool weatherRow = S.Weather.Ready && S.Weather.CellDetail != "off";
        var header = new Grid { Margin = new Thickness(0, 0, 0, compact ? 2 : 5) };
        header.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, SharedSizeGroup = $"W{week}H0" }); // same header height across the week
        if (weatherRow) header.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, SharedSizeGroup = $"W{week}H1" });
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        DockPanel.SetDock(header, Dock.Top);
        // today in the accent; days off and past days in a quieter grey
        var numColor = isToday ? Res("AccentBrush") : off || isPast ? Res("FgDim") : Res("Fg");
        var nameColor = isToday ? Res("Fg") : off || isPast ? Res("FgDim") : Res("Fg");
        var line1 = new Grid();
        line1.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line1.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        // the month (the top bar shows it) only on the 1st of a month, where it changes: "1 GRU · WTOREK"; today never – "14 PONIEDZIAŁEK"
        bool withMonth = date.Day == 1 && !isToday;
        string num = withMonth ? date.ToString("d MMM", Pl).TrimEnd('.').ToUpper(Pl) : date.Day.ToString(), sep = withMonth ? " · " : " ";
        var nameText = new TextBlock { FontSize = 11.5, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap };
        var nameRun = new Run(sep + DayNameFull(date)) { Foreground = nameColor };
        nameText.Inlines.Add(new Run(num) { Foreground = numColor });
        nameText.Inlines.Add(nameRun);
        line1.Children.Add(nameText);
        Border? badge = null;
        if (markColor is { } mcol)
        {
            badge = new Border
            {
                Background = B(mcol),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 0, 5, 1),
                Margin = new Thickness(7, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = (markInfo?.Label ?? mark) + (Store.SeriesMark(key) == mark ? L.T("  ·  powtarzane") : ""),
                Child = new TextBlock { Text = MarkType.Show(mark), FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White },
            };
            Grid.SetColumn(badge, 1);
            line1.Children.Add(badge);
        }
        if (holidayNames.Count > 0)
        {
            // the holiday's name after the day's, in a calm tone (cut short when there is no room; whole in its tip)
            var holiday = new TextBlock
            {
                Text = string.Join(" · ", holidayNames.Distinct()),
                FontSize = 10, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap,
                Foreground = Res("FgFaint"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(7, 1, 0, 0),
                ToolTip = string.Join("\n", holidayNames.Distinct()) + (dayOff != null ? "\n" + L.T("(dzień ustawowo wolny)") : ""),
            };
            Grid.SetColumn(holiday, 2);
            line1.Children.Add(holiday);
        }
        // the full day name; a column too narrow for it (the month view on a small window) gets the short one – measured
        string fullText = num + sep + DayNameFull(date), shortText = num + sep + DayName(date);
        line1.SizeChanged += (_, e) =>
        {
            if (!e.WidthChanged) return;
            double room = e.NewSize.Width - (badge != null ? badge.DesiredSize.Width + badge.Margin.Left : 0) - 2;
            var want = sep + (TextWidth(nameText, fullText) <= room ? DayNameFull(date) : DayName(date));
            if (nameRun.Text != want) nameRun.Text = want;
        };
        header.Children.Add(line1);
        // weather (Settings → Pogoda): the second line – "☁ 13° / 4°   ☂ 35%   ≋ 12 km/h" (basic: the icon and temperatures)
        if (weatherRow && WeatherService.On(date) is { } wd)
        {
            bool full = S.Weather.CellDetail != "basic";
            var (symbol, desc) = WeatherService.Describe(wd.Code);
            double fsw = compact ? 9.5 : 10;
            var w = new TextBlock { FontSize = fsw, Foreground = Res("FgDim"), TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, compact ? 0 : 1, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            w.Inlines.Add(new Run(symbol + " ") { FontFamily = new FontFamily("Segoe UI Symbol"), Foreground = Res("AccentBrush") });
            w.Inlines.Add(new Run($"{Math.Round(wd.Max):0}°" + (double.IsNaN(wd.Min) ? "" : $"/{Math.Round(wd.Min):0}°")));
            if (full && S.Weather.ShowRain && wd.Rain is { } rain) // chance and the expected amount: "☂ 88% · 3,2 mm"
                w.Inlines.Add(new Run($"  ☂ {rain}%" + (wd.Mm is >= 0.1 and var mm ? " · " + mm.ToString(mm < 10 ? "0.#" : "0", Pl) + "mm" : "")) { Foreground = Res("FgFaint") });
            if (full && S.Weather.ShowWind && wd.Wind is { } wind)
            {
                w.Inlines.Add(new Run("  "));
                w.Inlines.Add(new InlineUIContainer(Icons.Wind(Res("FgFaint"), fsw + 1)) { BaselineAlignment = BaselineAlignment.Center });
                w.Inlines.Add(new Run($" {Math.Round(wind):0}km/h") { Foreground = Res("FgFaint") });
            }
            w.ToolTip = $"{desc}\n{L.F("max {0}°, min {1}°", Math.Round(wd.Max), Math.Round(wd.Min))}"
                + (wd.Rain is { } r ? "\n" + L.F("szansa opadów {0}%", r) : "")
                + (wd.Mm is { } mmTip ? "\n" + L.F("opady: {0} mm", mmTip.ToString("0.#", Pl)) : "")
                + (wd.Wind is { } wi ? "\n" + L.F("wiatr do {0} km/h", Math.Round(wi)) : "") + $"\n{S.Weather.City}";
            Grid.SetRow(w, 1);
            header.Children.Add(w);
        }

        // right: the done count (+ today's progress line) on the first line, the planned hours on the second
        double hours = DayLoad(key, tasks, openOnly: false);
        double meetingHours = events.Where(e => !e.IsHoliday).Sum(e => e.Hours) + Store.Alarms.Sum(a => a.HoursOn(date));
        var right1 = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 2, 0) };
        Grid.SetColumn(right1, 1);
        int total = tasks.Count + archivedDone, done = tasks.Count(t => t.Done) + archivedDone;
        var countKey = S.Layer + "|" + key;
        bool countKnown = _shownDoneCount.TryGetValue(countKey, out var doneBefore);
        _shownDoneCount[countKey] = done;
        if (isToday && !compact && ProgressLine(date) is FrameworkElement pl) // "12 w tyg. · 4 dni z rzędu" – quiet, before the count
        {
            pl.Margin = new Thickness(0, 0, 10, 0);
            pl.VerticalAlignment = VerticalAlignment.Center;
            right1.Children.Add(pl);
        }
        if (total > 0)
        {
            var counter = new TextBlock
            {
                FontSize = 10, FontWeight = FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center,
                Foreground = done == total ? Res("FgDim") : Res("FgFaint"), // plain numbers: the progress bar is the signal
                ToolTip = L.F("Zrobione {0} z {1}", done, total) + (archivedDone > 0 ? L.F(" (w tym {0} w archiwum)", archivedDone) : ""),
            };
            CountUp(counter, countKnown ? Math.Min(doneBefore, total) : done, done, total); // a change: it counts to the new number
            right1.Children.Add(counter);
        }
        bool overloaded = false;
        if (hours > 0 || meetingHours > 0)
        {
            double left_ = DayLoad(key, tasks, openOnly: true);
            bool workday = !off; // weekends and public holidays: just the hours, no 8 h limit
            double planned = hours + meetingHours;
            bool over = workday && planned > DayHours + 0.01;
            overloaded = over;
            var hoursText = new TextBlock
            {
                // the workday limit: tasks + meetings against 8 h ("6,5 / 8h"); over it, the number turns amber (a warning, not an error)
                Text = workday ? $"{planned.ToString("0.#", Pl)} / {Hours(DayHours)}" : Hours(planned),
                FontSize = 10, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
                Foreground = over ? Tx(OverAmber) : Res("FgFaint"), FontWeight = over ? FontWeights.SemiBold : FontWeights.Normal,
                ToolTip = (workday ? L.F("Zaplanowane {0} z {1} dnia pracy", Hours(planned), Hours(DayHours))
                        + "\n" + (over ? L.F("przeładowany o {0}", Hours(planned - DayHours)) : L.F("Wolne: {0}", Hours(DayHours - planned)))
                        : L.F("Zaplanowane {0} (dzień wolny)", Hours(planned)))
                    + "\n" + L.F("Zadania: {0} (zostało {1})", Hours(hours), Hours(left_)) + (meetingHours > 0 ? "\n" + L.F("Spotkania: {0}", Hours(meetingHours)) : ""),
            };
            if (weatherRow)
            {
                hoursText.Margin = new Thickness(6, compact ? 0 : 1, 2, 0);
                Grid.SetRow(hoursText, 1);
                Grid.SetColumn(hoursText, 1);
                header.Children.Add(hoursText);
            }
            else
            {
                hoursText.Margin = new Thickness(right1.Children.Count > 0 ? 8 : 0, 0, 0, 0);
                right1.Children.Add(hoursText);
            }
        }
        header.Children.Add(right1);
        if (isToday)
        {
            // the header of today (name, date, weather, numbers) on an accent tint, out to the frame; the progress bar under it
            var p0 = inner.Padding;
            var headBox = new Border
            {
                Background = B(A(accentNow, 0x1E)), CornerRadius = new CornerRadius(compact ? 6 : 9, compact ? 6 : 9, 0, 0),
                Margin = new Thickness(-p0.Left, -p0.Top, -p0.Right, header.Margin.Bottom - (compact ? 1 : 3)), Padding = new Thickness(p0.Left, p0.Top, p0.Right, compact ? 1 : 3), // same overall height: the bar stays level with the other days
            };
            header.Margin = new Thickness(0);
            DockPanel.SetDock(headBox, Dock.Top);
            headBox.Child = header;
            dock.Children.Add(headBox);
        }
        else dock.Children.Add(header);

        // ----- progress bar (done / all, archived done included) – always there (empty without tasks), the same height
        // everywhere, so the lanes of multi-day tasks start at the same height on every day -----
        bool justCompleted;
        {
            var track = new Grid { Height = 3, Margin = new Thickness(0, 0, 2, compact ? 3 : 6) };
            DockPanel.SetDock(track, Dock.Top);
            // more than a workday planned: the track turns orange (the numbers stay plain)
            var orange = Color.FromRgb(0xF2, 0xA6, 0x5A);
            track.Children.Add(new Border { CornerRadius = new CornerRadius(1.5), Background = overloaded && !isPast ? B(A(orange, 0x70)) : total > 0 ? B(Th.Ink(isPast ? (byte)0x10 : (byte)0x1A)) : Brushes.Transparent, ToolTip = overloaded ? L.T("Ponad dzień pracy (8 h)") : null });
            var fill = new Border
            {
                CornerRadius = new CornerRadius(1.5),
                HorizontalAlignment = HorizontalAlignment.Left,
                // past days in grey (done is history), today and ahead in the accent; a day over 8 h ahead in orange
                Background = isPast ? B(Th.Ink(0x58)) : B(A(overloaded ? orange : ((SolidColorBrush)Res("AccentBrush")).Color, done == total ? (byte)0xFF : isToday ? (byte)0xFF : (byte)0x90)),
                Visibility = total > 0 ? Visibility.Visible : Visibility.Collapsed,
                ToolTip = L.F("Zrobione {0} z {1}", done, total),
            };
            // checklists count too: a task with 2 of 4 items ticked fills half of its share
            double frac = total > 0 ? (tasks.Sum(t => t.Progress) + archivedDone) / total : 0;
            bool known = _progress.TryGetValue(key, out var before);
            _progress[key] = frac;
            bool animate = Anim.On && known && Math.Abs(before - frac) > 0.0001; // only a real change, never on plain rebuilds
            track.SizeChanged += (_, e) =>
            {
                double target = e.NewSize.Width * frac;
                if (animate && e.PreviousSize.Width == 0)
                    fill.BeginAnimation(WidthProperty, new DoubleAnimation(e.NewSize.Width * before, target, TimeSpan.FromMilliseconds(520)) { EasingFunction = new QuarticEase { EasingMode = EasingMode.EaseOut } });
                else { fill.BeginAnimation(WidthProperty, null); fill.Width = target; }
            };
            // the day just reached 100 %: once the bar is full, a soft accent glow once (no confetti)
            justCompleted = animate && frac >= 0.9999 && before < 0.9999;
            if (justCompleted) CompletePulse(track, inner, 420);
            track.Children.Add(fill);
            dock.Children.Add(track);
        }

        // ----- events + tasks -----
        var panel = new FitStack();
        // alarms, own meetings and calendar meetings in time order, then the tasks
        var timed = Store.Alarms.Where(a => a.Occurs(date) || a.ContinuesInto(date)).Select(a => (at: a.Occurs(date) ? a.TimeOfDay : TimeSpan.Zero, el: BuildAlarmRow(a, date, compact)))
            .Concat(events.Where(e => !e.IsHoliday).Select(e => (at: e.AllDay ? TimeSpan.Zero : e.Start.TimeOfDay, el: BuildEventRow(e, key, compact))))
            .OrderBy(x => x.at);
        // multi-day tasks of this day (the active one and the days it continued through) go right under the timed ones,
        // each in its week lane; timed block + lanes share their heights across the week, so a task stays in one line
        var lanes = _lanes.TryGetValue(week, out var lw) ? lw : new Dictionary<string, int>();
        // done tasks fold into one "✓ 3 zrobione" line at the top of the day (Settings → Tablica: always, or on days
        // that are over) – only the ones finished that day: earlier days of a multi-day task show the state it had then
        bool folding = S.CollapseDone || (S.FoldPastDone && isPast);
        bool fold = folding && !_showDone.Contains(key);
        int doneHere = tasks.Count(t => t.Done);
        var doneToggle = folding && doneHere > 0 ? DoneToggle(key, doneHere, fold, compact) : null;
        var spanAll = Store.Data.Tasks.Where(t => lanes.ContainsKey(t.Id))
            .Select(t => (t, days: SpanDays(t)!)).Where(x => x.days.Contains(key)).ToList();
        var spanIds = spanAll.Where(x => x.t.Day == key && !x.t.Archived).Select(x => x.t.Id).ToHashSet();
        var spanHere = spanAll.Where(x => !DayLayout.Folds(x.t, key, fold)).ToList(); // folded away: its lane is free that day
        var nested = Nest(tasks.Where(t => !spanIds.Contains(t.Id) && !DayLayout.Folds(t, key, fold)));
        if (spanHere.Count > 0)
        {
            var block = new Grid();
            block.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, SharedSizeGroup = $"W{week}T" });
            var timedPanel = new StackPanel();
            if (doneToggle != null) timedPanel.Children.Add(doneToggle); // inside the shared block: the lanes stay level across the week
            foreach (var (_, el) in timed) timedPanel.Children.Add(el);
            block.Children.Add(timedPanel);
            int maxLane = spanHere.Max(x => lanes[x.t.Id]);
            for (int l = 0; l <= maxLane; l++) block.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, SharedSizeGroup = $"W{week}L{l}" });
            foreach (var (t, days) in spanHere)
            {
                var span = (days.IndexOf(key) + 1, days.Count);
                var el = t.Day == key && !t.Archived ? BuildTaskRow(t, false, compact, span, inLane: true)
                    : BuildContinuedRow(t, span, compact, planned: string.CompareOrdinal(key, t.Day) > 0, dayKey: key);
                Grid.SetRow(el, lanes[t.Id] + 1);
                block.Children.Add(el);
            }
            // a lane nobody uses that day (a multi-day task ended or was shortened, or folded away): the day's own tasks
            // move up into it, one line each like the lanes, instead of an empty slot
            var free = DayLayout.FreeLanes(spanHere.Select(x => lanes[x.t.Id]));
            var parents = nested.Where(n => n.Depth > 0).Select(n => n.Task.ParentNotionId).ToHashSet();
            var fillers = _addingKey == key ? new List<TaskItem>() // typing a new task: the list keeps still
                : nested.Where(n => n.Depth == 0 && (n.Task.NotionId == null || !parents.Contains(n.Task.NotionId)) && !_expanded.Contains(n.Task.Id))
                    .Take(free.Count).Select(n => n.Task).ToList();
            for (int i = 0; i < fillers.Count; i++)
            {
                var el = BuildTaskRow(fillers[i], false, compact, null, inLane: true);
                Grid.SetRow(el, free[i] + 1);
                block.Children.Add(el);
            }
            if (fillers.Count > 0) nested = nested.Where(n => !fillers.Contains(n.Task)).ToList();
            panel.Children.Add(block);
            // subtasks of a multi-day task open under the lanes, on its current day only: the shared lane heights stay one line,
            // so the other days of the week get no empty space
            foreach (var (t, _) in spanHere.Where(x => x.t.Day == key && !x.t.Archived && _expanded.Contains(x.t.Id) && (x.t.Checklist is { Count: > 0 } || _checkAddFor == x.t.Id)).OrderBy(x => lanes[x.t.Id]))
            {
                var fsl = compact ? Math.Max(9.5, S.FontSize - 1.5) : S.FontSize;
                TaskItem.Tags(t.Text, out var restText);
                var head = new TextBlock { Text = "↳ " + (restText.Length > 0 ? restText : t.Text), FontSize = Math.Max(9, fsl - 2.5), Foreground = Res("FgFaint"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(compact ? 18 : 22, 4, 0, 0) };
                var sub = BuildChecklist(t, fsl);
                sub.Margin = new Thickness(compact ? 18 : 22, 0, 0, 2);
                panel.Children.Add(head);
                panel.Children.Add(sub);
            }
        }
        else
        {
            if (doneToggle != null) panel.Children.Add(doneToggle);
            foreach (var (_, el) in timed) panel.Children.Add(el);
        }
        // multi-day tasks without a lane in this week (only one of their days is here): a plain row with "↷ k/n"
        foreach (var t in Store.Data.Tasks.Where(t => !lanes.ContainsKey(t.Id) && t.Day != key && SpanDays(t)?.Contains(key) == true))
        {
            var days = SpanDays(t)!;
            panel.Children.Add(BuildContinuedRow(t, (days.IndexOf(key) + 1, days.Count), compact, planned: string.CompareOrdinal(key, t.Day) > 0, dayKey: key));
        }
        foreach (var (t, depth) in nested)
            panel.Children.Add(BuildTaskRow(t, false, compact, SpanDays(t) is { } sd ? (sd.IndexOf(key) + 1, sd.Count) : null, depth));
        var addRow = BuildAddRow(key, date, compact);
        if (isToday && _addingKey != key && EmptyState(tasks.Count == 0 && spanAll.Count == 0, total > 0 && done == total && spanAll.All(x => x.t.Done || x.t.Day == key), compact) is { } empty)
        {
            // an empty today: a friendly word and what can be typed; everything done: a quiet "well done"
            if (justCompleted) Anim.Enter(empty, 0, 4, 320, 500); // after the bar has filled
            panel.Children.Add(empty);
            panel.Uncounted.Add(empty);
        }
        if (isPast && _addingKey != key) // past days: "+ dodaj zadanie" only on hover (less clutter)
        {
            addRow.Opacity = 0;
            inner.MouseEnter += (_, _) => addRow.Opacity = 1;
            inner.MouseLeave += (_, _) => addRow.Opacity = 0;
        }
        _panels[key] = panel;

        // a list longer than its cell starts at the top and ends in a "+21 więcej" line instead of a half-cut row; a click
        // unfolds the day (then it scrolls, "Zwiń" at its end). Typing a new task into it: it scrolls as well.
        bool unfolded = _unfoldedDays.Contains(key);
        if (unfolded || _addingKey == key)
        {
            panel.Children.Add(addRow);
            if (unfolded) panel.Children.Add(FoldLine(key, compact));
            var sv = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = panel,
            };
            sv.ScrollChanged += (_, _) => UpdateFade(sv);
            sv.SizeChanged += (_, _) => UpdateFade(sv);
            if (_scrollOffsets.TryGetValue(key, out var offset)) sv.Loaded += (_, _) => sv.ScrollToVerticalOffset(offset);
            dock.Children.Add(sv);
        }
        else
        {
            // the "more" line sits before the add row: a drop gap in an empty day still opens above "+ dodaj zadanie"
            var more = MoreLine(key, compact, out var setCount);
            panel.More = more;
            panel.SetCount = setCount;
            panel.Uncounted.Add(addRow);
            panel.Children.Add(more);
            panel.Children.Add(addRow);
            dock.Children.Add(panel);
        }

        inner.DragOver += (_, e) => OnDragOverTarget(panel, e);
        inner.Drop += (_, e) => OnDrop(key, panel, e);
        inner.DragEnter += (_, _) => inner.Background = B(Th.Ink(0x14));
        inner.DragLeave += (_, _) => inner.Background = normalBg;
        inner.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            var menu = BuildDayMenu(key, date);
            menu.PlacementTarget = inner;
            menu.IsOpen = true;
        };
        return outer;
    }

    /// <summary>"✓ 3 zrobione ▸" – the first line of a day with done tasks folded away; a click shows / folds them.</summary>
    FrameworkElement DoneToggle(string key, int count, bool fold, bool compact)
    {
        var green = TaskMarks.DoneGreen;
        var tb = new TextBlock { FontSize = Math.Max(9.5, S.FontSize - (compact ? 2 : 1.5)), TextTrimming = TextTrimming.CharacterEllipsis };
        tb.Inlines.Add(new Run("✓  ") { FontWeight = FontWeights.Bold, Foreground = Tx(green) });
        tb.Inlines.Add(new Run(L.F("{0} zrobione", count)) { Foreground = Res("FgDim") });
        tb.Inlines.Add(new Run(fold ? "   ▸" : "   ▾") { Foreground = Res("FgFaint") });
        var pill = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(5, compact ? 1 : 2, 4, compact ? 1 : 2),
            Margin = new Thickness(-4, 0, 0, 2),
            Background = B(A(green, 0x16)),
            BorderBrush = B(A(green, 0x50)),
            BorderThickness = new Thickness(2, 0, 0, 0),
            Cursor = Cursors.Hand,
            Child = tb,
            ToolTip = fold ? L.T("Pokaż zrobione zadania") : L.T("Zwiń zrobione zadania"),
        };
        Anim.HoverBackground(pill, A(green, 0x16), A(green, 0x2C));
        pill.MouseLeftButtonUp += (_, e) => { e.Handled = true; if (!_showDone.Remove(key)) _showDone.Add(key); Rebuild(); };
        return pill;
    }

    /// <summary>Days whose long list was unfolded ("+21 więcej"): they scroll instead, until folded again.</summary>
    readonly HashSet<string> _unfoldedDays = new();

    /// <summary>"+21 więcej" – the last line of a day whose list is longer than its cell; a click unfolds the day.</summary>
    FrameworkElement MoreLine(string key, bool compact, out Action<int> setCount)
    {
        var tb = new TextBlock { FontSize = Math.Max(9.5, S.FontSize - (compact ? 2 : 1.5)), FontWeight = FontWeights.SemiBold, Foreground = Res("FgDim"), TextTrimming = TextTrimming.CharacterEllipsis };
        var pill = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(5, compact ? 1 : 2, 4, compact ? 1 : 2),
            Margin = new Thickness(-4, compact ? 0 : 1, 0, 0),
            Background = B(Th.Ink(0x10)),
            Cursor = Cursors.Hand,
            Child = tb,
            ToolTip = L.T("Pokaż wszystkie zadania tego dnia"),
        };
        Anim.HoverBackground(pill, Th.Ink(0x10), Th.Ink(0x22));
        pill.MouseLeftButtonDown += (_, e) => e.Handled = true; // not the start of a drag of the day
        pill.MouseLeftButtonUp += (_, e) => { e.Handled = true; _unfoldedDays.Add(key); Rebuild(); };
        setCount = n => tb.Text = L.F("+{0} więcej", n);
        return pill;
    }

    /// <summary>"▴ Zwiń" at the end of an unfolded day: back to the list that fits the cell.</summary>
    FrameworkElement FoldLine(string key, bool compact)
    {
        var tb = new TextBlock { Text = "▴  " + L.T("Zwiń listę"), FontSize = Math.Max(9, S.FontSize - (compact ? 2.5 : 2)), Foreground = Res("FgFaint"), Cursor = Cursors.Hand, Margin = new Thickness(1, 2, 0, 2) };
        tb.MouseLeftButtonDown += (_, e) => e.Handled = true;
        tb.MouseLeftButtonUp += (_, e) => { e.Handled = true; _unfoldedDays.Remove(key); _scrollOffsets.Remove(key); Rebuild(); };
        return tb;
    }

    /// <summary>Read-only meeting from Google Calendar.</summary>
    FrameworkElement BuildEventRow(CalEvent e, string dayKey, bool compact)
    {
        bool over = !e.AllDay && e.End < DateTime.Now;
        var row = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(5, compact ? 1 : 3, 4, compact ? 1 : 3),
            Margin = new Thickness(-4, 0, 0, 2),
            Background = B(A(MeetingColor, 0x1C)),
            BorderBrush = B(A(MeetingColor, 0x40)),
            BorderThickness = new Thickness(2, 0, 0, 0),
            Opacity = over ? 0.45 : 1,
            ToolTip = $"{e.Title}\n{e.TimeText}" + (e.Location != null ? $"\n{e.Location}" : "") + $"\n{e.Feed}",
        };
        var tb = new TextBlock { TextWrapping = compact ? TextWrapping.NoWrap : TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = Math.Max(9.5, S.FontSize - (compact ? 2 : 1)) };
        tb.Inlines.Add(new Run("  ") { FontFamily = (FontFamily)FindResource("IconFont"), FontSize = Math.Max(8, S.FontSize - 4), Foreground = Tx(MeetingColor) });
        tb.Inlines.Add(new Run(e.AllDay ? "" : e.Start.ToString("HH:mm") + "  ") { FontWeight = FontWeights.SemiBold, Foreground = Tx(MeetingColor) });
        tb.Inlines.Add(new Run(e.Title) { Foreground = Res("Fg") });
        if (!e.AllDay) MarkOverlap(row, tb, ParseKey(dayKey), e.Start, e.End, e);
        row.Child = tb;
        row.MouseRightButtonUp += (_, ev) =>
        {
            ev.Handled = true;
            var menu = new ContextMenu();
            var add = new MenuItem { Header = L.T("Dodaj jako zadanie [Meeting]") };
            add.Click += (_, _) =>
            {
                var siblings = Store.Data.Tasks.Where(x => x.Day == dayKey);
                var t = new TaskItem
                {
                    Text = $"[Meeting] {(e.AllDay ? "" : e.Start.ToString("HH:mm") + " ")}{e.Title}",
                    Day = dayKey,
                    Estimate = e.Hours > 0 ? Math.Round(e.Hours * 2) / 2 : null,
                    Order = siblings.Any() ? siblings.Min(x => x.Order) - 1 : 0,
                };
                _justAdded = t.Id;
                Do(() => Store.Add(t));
            };
            menu.Items.Add(add);
            menu.PlacementTarget = row;
            menu.IsOpen = true;
        };
        return row;
    }

    static readonly Color AlarmColor = Color.FromRgb(0xF2, 0xB1, 0x4C);

    /// <summary>The day's meetings with their hours: the board's own and the calendars'.</summary>
    /// <summary>The day's meetings (own and from the calendars) – once per day and build, however many rows ask.</summary>
    List<(object Source, string Title, DateTime From, DateTime To)> MeetingsOf(DateTime date) =>
        _meetingsCache.TryGetValue(date, out var cached) ? cached : _meetingsCache[date] = ComputeMeetings(date);

    readonly Dictionary<DateTime, List<(object Source, string Title, DateTime From, DateTime To)>> _meetingsCache = new();

    List<(object Source, string Title, DateTime From, DateTime To)> ComputeMeetings(DateTime date) =>
        Store.Alarms.SelectMany(a => a.PartsOn(date).Select(p => ((object)a, a.Text, p.From, p.To)))
            .Concat(CalendarService.On(date).Where(e => !e.IsHoliday && !e.AllDay).Select(e => ((object)e, e.Title, e.Start, e.End)))
            .ToList();

    /// <summary>A meeting that overlaps another one that day: a warning mark and who it collides with.</summary>
    void MarkOverlap(Border row, TextBlock tb, DateTime date, DateTime from, DateTime to, object self)
    {
        var clash = MeetingsOf(date).Where(m => !ReferenceEquals(m.Source, self) && m.From < to && from < m.To).ToList();
        if (clash.Count == 0) return;
        var warn = Color.FromRgb(0xF2, 0xA6, 0x5A);
        tb.Inlines.Add(new Run("  ⚠") { Foreground = Tx(warn), FontWeight = FontWeights.Bold });
        row.BorderBrush = B(warn);
        row.ToolTip = (row.ToolTip as string ?? "") + "\n\n⚠ " + L.T("Nakłada się z:") + "\n" + string.Join("\n", clash.Select(c => $"{c.From:HH:mm}–{c.To:HH:mm}  {c.Title}"));
    }

    /// <summary>Alarm or meeting on a day (not a task): click edits, right click deletes.</summary>
    FrameworkElement BuildAlarmRow(Alarm a, DateTime date, bool compact)
    {
        // the tail of yesterday's meeting that runs past midnight: from 00:00 to its end, marked "↩"
        bool tail = !a.Occurs(date) && a.ContinuesInto(date);
        var at = tail ? date.Date : a.At(date);
        var endAt = tail ? a.EndAt(date.AddDays(-1)) : a.EndAt(date);
        var color = a.IsMeeting ? MeetingColor : AlarmColor;
        bool past = (a.IsMeeting ? endAt : at) <= DateTime.Now;
        var what = a.IsMeeting ? L.T("Spotkanie") : L.T("Alarm");
        var time = tail ? $"↩ 00:00–{endAt:HH:mm}" : a.IsMeeting ? $"{a.Time}–{endAt:HH:mm}" : a.Time;
        var row = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(5, compact ? 1 : 3, 4, compact ? 1 : 3),
            Margin = new Thickness(-4, 0, 0, 2),
            Background = B(A(color, a.IsMeeting ? (byte)0x1C : (byte)0x18)),
            BorderBrush = B(A(color, 0x50)),
            BorderThickness = new Thickness(2, 0, 0, 0),
            Opacity = past ? 0.45 : 1,
            Cursor = Cursors.Hand,
            ToolTip = $"{what} {time}" + (a.Once ? "" : $"  ·  {a.RepeatLabel.ToLower(Pl)}")
                + (a.IsMeeting && a.Remind is { } m ? "\n" + L.F("przypomnienie {0}", m == 0 ? L.T("o czasie") : L.F("{0} min wcześniej", m)) : "")
                + (past ? "" : $"\n{AlarmService.Until(at)}") + "\n" + L.T("Kliknij, żeby zmienić"),
        };
        var tb = new TextBlock { TextWrapping = compact ? TextWrapping.NoWrap : TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = Math.Max(9.5, S.FontSize - (compact ? 2 : 1)) };
        tb.Inlines.Add(new Run(a.IsMeeting ? "  " : "  ") { FontFamily = (FontFamily)FindResource("IconFont"), FontSize = Math.Max(8, S.FontSize - 4), Foreground = Tx(color) });
        tb.Inlines.Add(new Run(time + "  ") { FontWeight = FontWeights.SemiBold, Foreground = Tx(color) });
        tb.Inlines.Add(new Run(a.Text.Length > 0 ? a.Text : what) { Foreground = Res("Fg") });
        if (!a.Once) tb.Inlines.Add(new Run("  ↻") { Foreground = Res("FgFaint") });
        row.Child = tb;
        if (a.IsMeeting) MarkOverlap(row, tb, date, at, endAt, a);
        AlarmFlash.Attach(row, a, tail ? date.AddDays(-1) : date, color); // pulses while it rings
        row.MouseLeftButtonUp += (_, e) => { e.Handled = true; AlarmWindow.Edit(Store, a, tail ? date.AddDays(-1) : date); }; // the tail: its own day
        row.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            var menu = new ContextMenu();
            var edit = new MenuItem { Header = a.IsMeeting ? L.T("Zmień spotkanie…") : L.T("Zmień alarm…") };
            edit.Click += (_, _) => AlarmWindow.Edit(Store, a, date);
            menu.Items.Add(edit);
            if (!a.Once)
            {
                var skip = new MenuItem { Header = L.T("Usuń tylko ten dzień") };
                skip.Click += (_, _) => { (a.Skips ??= new()).Add(DayKey(date)); Store.Changed(a); AlarmService.Reschedule(); };
                menu.Items.Add(skip);
            }
            var del = new MenuItem { Header = a.Once ? L.T("Usuń") : L.T("Usuń całą serię") };
            del.Click += (_, _) => { Store.DeleteAlarm(a); AlarmService.Reschedule(); };
            menu.Items.Add(del);
            menu.PlacementTarget = row;
            menu.IsOpen = true;
        };
        return row;
    }

    /// <summary>
    /// A multi-day task on one of its other days (earlier work or planned ahead): "↷ 1/3", one line (the lanes line up),
    /// in the same lane as on its other days. Done = done on all its days (tick + strike); before that, earlier days are
    /// a plain greyed row and planned days a dashed circle. Right click: start / end of the task.
    /// </summary>
    FrameworkElement BuildContinuedRow(TaskItem t, (int Index, int Total) span, bool compact, bool planned = false, string? dayKey = null)
    {
        double fs = compact ? Math.Max(9.5, S.FontSize - 1.5) : S.FontSize;
        // an earlier day: the state it had that day (in progress / review / tests), also once the task is done – it is
        // crossed out on the day it was finished; a planned day: dashed (done: done on all of them)
        var dayState = !planned && dayKey != null ? t.DayStates?.GetValueOrDefault(dayKey) ?? "started" : null;
        bool doneHere = planned ? t.Done : dayState == "done";
        var tags = TaskItem.Tags(t.Text, out var rest);
        // a card like the task's own row (one line; the second line unfolds under the mouse)
        var row = new Border
        {
            CornerRadius = new CornerRadius(6), Padding = new Thickness(4, compact ? 1 : 2, 1, compact ? 1 : 2), Margin = new Thickness(-4, 0, 0, compact ? 1 : 2),
            Opacity = doneHere ? 0.5 : planned ? 0.55 : 0.7, Cursor = Cursors.Hand,
        };
        var (cardBg, cardHover) = RowCard(tags.Count > 0 ? TagColor(tags[0]) : TaskMarks.ProjectColor(t), doneHere);
        Anim.HoverBackground(row, cardBg, cardHover);
        var grid = new Grid();
        row.Child = grid;
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        // an earlier day (not one planned ahead): its bar sets that day's state – the history can be put right afterwards
        bool pastDay = !planned && dayKey != null && t.Day != null && !t.Archived && string.CompareOrdinal(dayKey, t.Day) < 0;
        string next = dayState switch { "started" => "review", "review" => "tests", _ => "started" };
        var mark = TaskMarks.Status(t, TaskMarks.BarWidth, pastDay ? () => SetStateFrom(t, dayKey!, next, onlyThatDay: true) : null,
            dashed: planned && !t.Done, gap: compact ? 5 : 7, state: dayState);
        if (pastDay)
            mark.ToolTip = ParseKey(dayKey!).ToString("ddd d MMM", Pl) + ": " + TaskMarks.StateName(t, dayState) + "\n"
                + L.F("Kliknij: {0} tego dnia  ·  prawy przycisk: stan od dnia", TaskMarks.StateName(t, next));
        grid.Children.Add(mark);
        if (TaskMarks.Right(t) is { } proj) { Grid.SetColumn(proj, 3); proj.Margin = new Thickness(3, 1, 0, 1); grid.Children.Add(proj); }
        var text = new TextBlock { TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = fs, Foreground = Res("Fg") };
        var main = new Run(tags.Count > 0 ? rest : t.Text);
        if (doneHere) main.TextDecorations = TextDecorations.Strikethrough;
        text.Inlines.Add(main);
        // like the task's own row: the name first, the day / project / categories on a small second line
        var meta = new TextBlock { FontSize = Math.Max(8, fs - 3.5), TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Res("FgFaint"), Margin = new Thickness(0, 1, 0, 0), Height = MetaHeight(fs) };
        // project, categories, then the day of the run – the same order as on the task's own row
        foreach (var tag in tags) meta.Inlines.Add(new Run((tag == TaskItem.MeetingTag ? "Meeting" : tag) + "   ") { FontWeight = FontWeights.Bold, Foreground = Tx(TagColor(tag)) });
        meta.Inlines.Add(new Run($"↷ {span.Index}/{span.Total}")); // a plain fact, as quiet as the rest of the line
        if (t.Checklist is { Count: > 0 } cl) // the subtasks themselves open on the task's current day
            meta.Inlines.Add(new Run($"   ☑ {cl.Count(x => x.Done)}/{cl.Count}"));
        var lines = new StackPanel();
        lines.Children.Add(text);
        lines.Children.Add(meta);
        var clip = new Border { Child = lines, ClipToBounds = true };
        Grid.SetColumn(clip, 1);
        grid.Children.Add(clip);
        // folded: just the name; unfolded (under the mouse): the second line with "↷ 2/3", the categories and subtasks
        void Layout(bool open) => meta.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        Layout(false);
        UnfoldOnHover(row, clip, Layout);
        var where = t.Archived ? L.T("w archiwum") : ParseKey(t.Day!).ToString("dddd d MMM", Pl);
        row.ToolTip = t.Text + "\n" + L.F("Zadanie wielodniowe: dzień {0} z {1}. Teraz: {2}{3}", span.Index, span.Total, where, t.Done ? " – " + L.T("zrobione") : "")
            + (dayState != null ? "\n" + L.F("Tego dnia: {0}", TaskMarks.StateName(t, dayState)) : "")
            + (planned ? "\n" + L.T("Zaplanowane (Potrwa do…). Shift + przeciągnięcie na dzień zmienia koniec.") : "");
        row.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (e.OriginalSource is DependencyObject src && IsInside(src, mark)) return; // the bar: that day's state, no jump
            if (t.Day != null && !t.Archived) { _flashId = t.Id; JumpTo(ParseKey(t.Day)); }
        };
        row.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (Store.Find(t.Id) is not { } live) return;
            // the same menu as on its current day (one task, every day of it) – on an earlier day also that day's state
            var menu = BuildMenu(live, null, null, row, pastDay ? dayKey : null);
            menu.PlacementTarget = row;
            menu.IsOpen = true;
        };
        return row;
    }

    /// <summary>"Potrwa do…": the planned last day – the task shows on the workdays up to it (planning ahead).</summary>
    MenuItem PlannedMenu(TaskItem t)
    {
        var item = new MenuItem { Header = L.T("Potrwa do…") };
        if (t.Day == null) { item.IsEnabled = false; return item; }
        var day = ParseKey(t.Day);
        void Add(string header, string? end)
        {
            var mi = new MenuItem { Header = (t.PlanEnd == end ? "✓  " : "     ") + header };
            mi.Click += (_, _) => Do(() => { var real = Store.Materialize(t); real.PlanEnd = end; Store.Changed(real); });
            item.Items.Add(mi);
        }
        Add(L.F("Tylko {0}", day.ToString("ddd d MMM", Pl)), null);
        item.Items.Add(new Separator());
        int n = 1;
        for (var d = day.AddDays(1); n < 15; d = d.AddDays(1))
        {
            if (IsWeekend(d) || DaysOff.Name(d) != null) continue;
            n++;
            Add(L.F("do {0}  ({1} dni)", d.ToString("ddd d MMM", Pl), n), DayKey(d));
        }
        return item;
    }

    /// <summary>
    /// Puts a task's history right from an earlier day: its state since <paramref name="day"/> (or, with
    /// <paramref name="onlyThatDay"/>, on that day alone) – the history, the timeline and the reports show it from then on.
    /// One step of the undo (Ctrl+Z, or the bar's "Cofnij").
    /// </summary>
    void SetStateFrom(TaskItem t, string day, string state, bool onlyThatDay = false) => Do(() =>
    {
        var real = Store.Materialize(t);
        var today = DayKey(DateTime.Today);
        if (onlyThatDay) real.SetDayState(day, state, today);
        else real.SetStateSince(day, state, today, Store.IsWorkday);
        if ((real.Done || real.IsHold) && real.IsTracking) Store.StopTracking(real); // nothing is being done on it now
        Store.Changed(real);
        _justToggled = real.Id;
    }, after: () => ShowUndo((onlyThatDay ? L.F("{0}: {1} w dniu {2}", Short(t.Text), TaskMarks.StateName(t, state), ParseKey(day).ToString("ddd d MMM", Pl))
        : L.F("{0}: {1} od {2}", Short(t.Text), TaskMarks.StateName(t, state), ParseKey(day).ToString("ddd d MMM", Pl)))));

    /// <summary>The six states as one-click chips that set the task's state from (or on) <paramref name="day"/>.</summary>
    IEnumerable<MenuChip> StateChips(TaskItem t, string day, string? current, bool onlyThatDay)
    {
        var states = new (string Key, string Name)[]
        {
            ("todo", onlyThatDay ? L.T("Bez pracy") : L.T("Do zrobienia")), ("started", L.T("W trakcie")), ("review", L.T("Review")),
            ("tests", L.T("Testy")), ("done", L.T("Zrobione")), ("hold", "Hold"),
        };
        foreach (var (key, name) in states)
            yield return new MenuChip(name, current == key, key == "todo" ? null : TaskMarks.StateColor(t, key), () => SetStateFrom(t, day, key, onlyThatDay));
    }

    /// <summary>
    /// "Status od dnia…": a click forgotten on an earlier day (it went to review yesterday) – the task's state from a chosen
    /// day on: the days it was on the board and the last two weeks of workdays, each with the state it has in the history.
    /// </summary>
    MenuItem StateSinceMenu(ContextMenu menu, TaskItem t)
    {
        var item = new MenuItem { Header = L.T("Status od dnia…") };
        if (t.Day == null) { item.IsEnabled = false; return item; }
        item.ToolTip = L.T("Zapomniane kliknięcie? Stan od wybranego dnia – historia, oś czasu i raporty pokażą go od tamtej pory (Ctrl+Z cofa).");
        var today = DateTime.Today;
        var own = ParseKey(t.Day);
        var last = own < today ? own : today; // the days before it (a task planned ahead: before today)
        var days = new SortedSet<DateTime>();
        for (var d = last.AddDays(-1); days.Count < 10 && d > last.AddDays(-60); d = d.AddDays(-1))
            if (Store.IsWorkday(d)) days.Add(d);
        foreach (var k in t.WorkedDays ?? new()) if (Days.Parse(k) is { } wd && wd < last) days.Add(wd); // its days, also older ones
        var history = new Dictionary<string, string>();
        foreach (var (k, s) in Insights.History(t)) history[k] = s;
        foreach (var d in days.Reverse())
        {
            var k = DayKey(d);
            var label = d.ToString("dddd d MMM", Pl) + (d == today.AddDays(-1) ? "  " + L.T("(wczoraj)") : "");
            var dayItem = new MenuItem { Header = label, InputGestureText = history.TryGetValue(k, out var s) ? TaskMarks.StateName(t, s) : "" };
            dayItem.Items.Add(ChipRow(menu, L.F("Od {0} do dziś", d.ToString("ddd d MMM", Pl)), StateChips(t, k, null, onlyThatDay: false)));
            item.Items.Add(dayItem);
        }
        return item;
    }

    /// <summary>
    /// "Rozpoczęte…": when work on the task began – every workday from then until its day becomes part of it
    /// (or "only its own day": no history, e.g. taken from the backlog and not touched yet).
    /// </summary>
    MenuItem StartedMenu(TaskItem t)
    {
        var item = new MenuItem { Header = L.T("Rozpoczęte…") };
        if (t.Day == null) { item.IsEnabled = false; return item; }
        var day = ParseKey(t.Day);
        var first = SpanDays(t)?[0];
        void Add(string header, Action change)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += (_, _) => Do(() => { var real = Store.Materialize(t); change(); Store.Changed(real); });
            item.Items.Add(mi);
        }
        Add((first == null ? "✓  " : "     ") + L.F("Tylko {0} (bez wcześniejszych dni)", day.ToString("ddd d MMM", Pl)), () => Store.Materialize(t).WorkedDays = null);
        item.Items.Add(new Separator());
        // the last two weeks of workdays before the task's day
        var d = day.AddDays(-1);
        for (int n = 0; n < 10; d = d.AddDays(-1))
        {
            if (IsWeekend(d) || DaysOff.Name(d) != null) continue;
            n++;
            var from = d;
            var span = WorkdaysBetween(from, day);
            Add((first == DayKey(from) ? "✓  " : "     ") + L.F("od {0}  ({1} dni)", from.ToString("ddd d MMM", Pl), span.Count + 1), () =>
            {
                var real = Store.Materialize(t);
                var keep = real.WorkedDays?.Where(k => string.CompareOrdinal(k, DayKey(from)) >= 0) ?? Enumerable.Empty<string>(); // weekend days worked on stay
                real.WorkedDays = span.Select(DayKey).Concat(keep).Distinct().OrderBy(k => k, StringComparer.Ordinal).ToList();
                if (!real.Done) real.Started = true; // started earlier = in progress
            });
        }
        return item;
    }
}

/// <summary>
/// A day's list that fits its cell: the rows from the top that fit whole, then <see cref="More"/> ("+21 więcej") with the
/// count of what didn't – never a row cut in half. Without <see cref="More"/> (or in a scroller): a plain stack panel.
/// </summary>
sealed class FitStack : StackPanel
{
    /// <summary>The "more" line (one of the children); placed right after the last row shown, off-screen when all fit.</summary>
    public FrameworkElement? More;
    /// <summary>Writes the count of hidden rows into <see cref="More"/>.</summary>
    public Action<int>? SetCount;
    /// <summary>Children that are not rows (the add row, an empty day's words): they don't count as hidden ones.</summary>
    public readonly HashSet<UIElement> Uncounted = new();
    int _shown = int.MaxValue;
    bool _more;

    public FitStack() => ClipToBounds = true;

    /// <summary>How many rows a child holds: the multi-day block counts its lanes and the timed rows above them.</summary>
    int Weight(UIElement c) =>
        Uncounted.Contains(c) || c == More ? 0
        : c is Grid g ? g.Children.OfType<UIElement>().Sum(x => x is StackPanel sp && Grid.GetRow(sp) == 0 ? sp.Children.Count : 1)
        : 1;

    List<UIElement> Items() => Children.OfType<UIElement>().Where(c => c != More).ToList();

    protected override Size MeasureOverride(Size avail)
    {
        if (More == null || double.IsInfinity(avail.Height)) { _shown = int.MaxValue; return base.MeasureOverride(avail); }
        var inner = new Size(avail.Width, double.PositiveInfinity);
        var items = Items();
        double total = 0;
        foreach (var c in items) { c.Measure(inner); total += c.DesiredSize.Height; }
        _shown = items.Count;
        _more = false;
        if (total > avail.Height + 0.5)
        {
            int Fit(double room)
            {
                int k = 0;
                for (double y = 0; k < items.Count && y + items[k].DesiredSize.Height <= room + 0.5; k++) y += items[k].DesiredSize.Height;
                return k;
            }
            // all the rows fit and only the add row (or an empty day's words) doesn't: no "more" line, just what fits whole
            _shown = Fit(avail.Height);
            if (items.Skip(_shown).Sum(Weight) > 0)
            {
                More.Measure(inner);
                _shown = Fit(avail.Height - More.DesiredSize.Height);
                _more = true;
                SetCount?.Invoke(items.Skip(_shown).Sum(Weight));
            }
        }
        More.Measure(inner);
        return new Size(avail.Width, Math.Min(total, avail.Height));
    }

    protected override Size ArrangeOverride(Size size)
    {
        if (More == null || _shown == int.MaxValue) return base.ArrangeOverride(size);
        var items = Items();
        double y = 0, away = size.Height + 10000; // hidden rows: far below, out of the clip
        for (int i = 0; i < items.Count; i++)
        {
            var h = items[i].DesiredSize.Height;
            if (i < _shown) { items[i].Arrange(new Rect(0, y, size.Width, h)); y += h; }
            else items[i].Arrange(new Rect(0, away, size.Width, h));
        }
        More.Arrange(_more ? new Rect(0, y, size.Width, More.DesiredSize.Height) : new Rect(0, away, size.Width, More.DesiredSize.Height));
        return size;
    }
}
