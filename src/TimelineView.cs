using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace TaskWall;

/// <summary>What the timeline shows and how (kept in the settings, shared between computers).</summary>
public sealed class TimelineSettings
{
    /// <summary>Width of one day in px (zoom): 8 … a third of the screen (three days across).</summary>
    public double DayWidth { get; set; } = 38;
    /// <summary>"none", "project", "category", "priority", "state".</summary>
    public string Group { get; set; } = "project";
    /// <summary>"start", "priority", "name", "added", "length".</summary>
    public string Sort { get; set; } = "start";
    public string? Project { get; set; }
    public string? Category { get; set; }
    public string? Priority { get; set; }
    /// <summary>"all", "open", "started", "review", "tests", "hold", "done".</summary>
    public string State { get; set; } = "all";
    /// <summary>The meetings group open (up to three rows a day) or folded to one row (the first one, "+N").</summary>
    public bool MeetingsOpen { get; set; }
    /// <summary>Lower rows: more tasks on screen.</summary>
    public bool Compact { get; set; }
    /// <summary>Groups folded to their header (by name).</summary>
    public List<string>? Folded { get; set; }
}

/// <summary>
/// Timeline: the same tasks as the other views on an endless horizontal line of days. A task is a bar over the days it
/// was worked on and its current day; its planned days (Potrwa do… / estimate over 8 h) continue it dashed, like the
/// planned days elsewhere. Weekends and public holidays are hatched at 45°. Drag (or Shift + wheel) to move along,
/// Ctrl + wheel to zoom, wheel to scroll the rows. Filters, sorting and grouping in its own bar.
/// </summary>
public sealed class TimelineView : Grid
{
    readonly Func<BoardStore> _store;
    readonly Func<TaskItem, FrameworkElement, ContextMenu> _menu;
    readonly Action<DateTime> _open;
    readonly Action<TaskItem, int> _moveBy;
    readonly Action<TaskItem, DateTime> _setEnd;
    readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMinutes(1) };
    readonly DispatcherTimer _saveZoom = new() { Interval = TimeSpan.FromSeconds(1.2) };
    bool _menuOpen;
    readonly Canvas _header = new() { ClipToBounds = true, Height = 62, Background = Brushes.Transparent };
    readonly Canvas _days = new() { ClipToBounds = true, IsHitTestVisible = false };
    readonly Canvas _bars = new() { Background = Brushes.Transparent };
    readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    readonly Canvas _overlay = new() { IsHitTestVisible = false, ClipToBounds = true };
    readonly WrapPanel _toolbar = new() { Margin = new Thickness(2, 0, 0, 6) };
    readonly DispatcherTimer _renderSoon = new() { Interval = TimeSpan.FromMilliseconds(15) };

    /// <summary>Left edge of the view, in days from <see cref="Origin"/> (fractional while dragging).</summary>
    double _left;
    static readonly DateTime Origin = new(2000, 1, 3); // a Monday
    List<Item> _items = new();
    double _contentHeight;
    Point? _dragFrom;
    double _dragLeft;
    bool _dragged;

    /// <summary>A task on its row; <see cref="NextStart"/>: where the next task on the same row begins (how far a name written
    /// after a short bar may run).</summary>
    sealed record Item(TaskItem Task, DateTime Start, DateTime Current, DateTime End, int Row, string Group, int Workdays, DateTime? NextStart = null);
    /// <summary>A group's header: its first row and how many rows (lanes) its tasks take.</summary>
    sealed record GroupHead(string Name, int Row, int Count, int Done, bool Folded, int Lanes);
    readonly List<GroupHead> _groupHeads = new();
    static readonly Color WeekendRed = Color.FromRgb(0xF2, 0x6D, 0x6D); // days off, as on the board

    static TimelineSettings S => App.Settings.Timeline;
    static Brush Res(string key) => (Brush)Application.Current.Resources[key];
    static SolidColorBrush B(Color c) => Ui.Brush(c); // shared, frozen
    static Color A(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);
    static SolidColorBrush Tx(Color c) => new(Th.Light ? Color.FromArgb(c.A, (byte)(c.R * 0.6), (byte)(c.G * 0.6), (byte)(c.B * 0.6)) : c);
    static bool DayOff(DateTime d) => d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday || DaysOff.Name(d) != null;
    double W => Math.Clamp(S.DayWidth, 8, MaxW);
    /// <summary>The closest zoom: three days across the screen.</summary>
    double MaxW => Math.Max(160, ActualWidth / 3);
    double RowHeight => Math.Round(S.Compact ? App.Settings.FontSize * 1.9 + 4 : App.Settings.FontSize * 2.5 + 6);

    /// <summary>The board closed: no more ticks.</summary>
    public void StopTimers() { _clock.Stop(); _saveZoom.Stop(); _renderSoon.Stop(); }

    public TimelineView(Func<BoardStore> store, Func<TaskItem, FrameworkElement, ContextMenu> menu, Action<DateTime> open, Action<TaskItem, int> moveBy, Action<TaskItem, DateTime> setEnd)
    {
        _store = store;
        _menu = menu;
        _open = open;
        _moveBy = moveBy;
        _setEnd = setEnd;
        // the "now" line follows the clock
        _clock.Tick += (_, _) => { if (IsVisible && _barDrag == null && _dragFrom == null && !_menuOpen) Render(); };
        LostMouseCapture += (_, _) =>
        {
            if (_barDrag is { } lost) { lost.Bar.RenderTransform = null; lost.Bar.Width = lost.Width; }
            _barDrag = null;
            _dragFrom = null;
            Cursor = null;
        };
        _clock.Start();
        _saveZoom.Tick += (_, _) => { _saveZoom.Stop(); SettingsStore.Save(App.Settings); };
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition());
        SetRow(_toolbar, 0);
        Children.Add(_toolbar);
        SetRow(_header, 1);
        Children.Add(_header);

        var body = new Grid { ClipToBounds = true };
        SetRow(body, 2);
        body.Children.Add(_days);           // day columns, hatched days off (not scrolled: they go the whole height)
        var host = new Grid();
        host.Children.Add(_bars);
        _scroll.Content = host;
        body.Children.Add(_scroll);
        body.Children.Add(_overlay);        // the "today" line on top
        body.Children.Add(_sticky);         // the header of the group scrolled through, pinned at the top
        Children.Add(body);
        _scroll.ScrollChanged += (_, e) => { if (e.VerticalChange != 0 || e.ViewportHeightChange != 0) UpdateSticky(); };

        _renderSoon.Tick += (_, _) => { _renderSoon.Stop(); Render(); };
        SizeChanged += (_, _) => Render();
        Loaded += (_, _) => { if (_items.Count == 0) Refresh(); };

        // move along: drag the empty area or the dates; zoom: Ctrl + wheel (around the cursor), Shift + wheel: move
        _header.MouseLeftButtonDown += StartDrag;
        _bars.MouseLeftButtonDown += StartDrag;
        PreviewMouseMove += (_, e) =>
        {
            if (_barDrag is { } bd && e.LeftButton == MouseButtonState.Pressed)
            {
                double bdx = e.GetPosition(this).X - bd.StartX;
                if (Math.Abs(bdx) < SystemParameters.MinimumHorizontalDragDistance * 2) bdx = 0;
                double snapped = Math.Round(bdx / W) * W; // whole days
                if (bd.Resize) bd.Bar.Width = Math.Max(W * 0.8, bd.Width + snapped);
                else bd.Bar.RenderTransform = new TranslateTransform(snapped, 0);
                return;
            }
            if (_dragFrom is not { } from || e.LeftButton != MouseButtonState.Pressed) return;
            var dx = e.GetPosition(this).X - from.X;
            if (Math.Abs(dx) > 3) _dragged = true;
            _left = _dragLeft - dx / W;
            RenderSoon();
        };
        PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (_barDrag is { } bd)
            {
                _barDrag = null;
                bool captured = IsMouseCaptured;
                ReleaseMouseCapture();
                double upDx = e.GetPosition(this).X - bd.StartX;
                int days = !captured || Math.Abs(upDx) < SystemParameters.MinimumHorizontalDragDistance * 2 ? 0 : (int)Math.Round(upDx / W);
                if (days == 0) { bd.Bar.RenderTransform = null; bd.Bar.Width = bd.Width; return; }
                var span = Span(bd.Task);
                if (bd.Resize) _setEnd(bd.Task, (span.End.AddDays(days) < span.Current ? span.Current : span.End.AddDays(days)));
                else _moveBy(bd.Task, days);
                return;
            }
            if (_dragFrom != null) { _dragFrom = null; ReleaseMouseCapture(); Cursor = null; }
        };
        PreviewMouseWheel += (_, e) =>
        {
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            {
                e.Handled = true;
                Zoom(e.Delta > 0 ? 1.18 : 1 / 1.18, e.GetPosition(this).X);
            }
            else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                e.Handled = true;
                _left -= e.Delta / 120.0 * Math.Max(1, 120 / W);
                RenderSoon();
            }
        };
        BuildToolbar();
        ScrollToToday();
    }

    void StartDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement { Tag: TaskItem }) return;
        _dragFrom = e.GetPosition(this);
        _dragLeft = _left;
        _dragged = false;
        CaptureMouse();
        Cursor = Cursors.SizeWE;
        e.Handled = true;
    }

    void RenderSoon() { if (!_renderSoon.IsEnabled) _renderSoon.Start(); }

    // ---------- navigation (the top bar's ‹ › and Today, the keys) ----------

    public void ScrollToToday()
    {
        double visible = Math.Max(7, (ActualWidth > 0 ? ActualWidth : 1200) / W);
        _left = (DateTime.Today - Origin).TotalDays - visible * 0.25; // today a quarter in
        Render();
    }

    public void Step(int dir)
    {
        double visible = Math.Max(7, ActualWidth / W);
        _left += dir * Math.Max(7, Math.Round(visible / 2 / 7) * 7);
        Render();
    }

    public void Zoom(double factor, double? atX = null)
    {
        double x = atX ?? ActualWidth / 2;
        double dayAtX = _left + x / W;
        S.DayWidth = Math.Clamp(W * factor, 8, MaxW);
        _left = dayAtX - x / W;
        _saveZoom.Stop();
        _saveZoom.Start();
        Refresh();
        (Window.GetWindow(this) as BoardWindow)?.UpdateTimelineRange(); // the board it sits on (either screen)
    }

    /// <summary>First and last day on screen (the top bar shows them).</summary>
    public (DateTime From, DateTime To) Visible
    {
        get
        {
            var from = Origin.AddDays(Math.Floor(_left));
            return (from, Origin.AddDays(Math.Floor(_left + Math.Max(1, (ActualWidth > 0 ? ActualWidth : 1200) / W) - 0.001)));
        }
    }

    // ---------- data ----------

    /// <summary>Re-reads the tasks (after any change): filters, sorting, groups and rows.</summary>
    public void Refresh()
    {
        var store = _store();
        var all = store.Data.Tasks.Where(t => !t.Archived && t.Text.Length > 0 && TryKey(t.Day, out _)).Select(t => Span(t)).ToList();
        IEnumerable<(TaskItem T, DateTime Start, DateTime Current, DateTime End, int Workdays)> list = all;
        if (S.Project != null) list = list.Where(x => string.Equals(x.T.NotionSource, S.Project == "" ? null : S.Project, StringComparison.OrdinalIgnoreCase));
        if (S.Category != null) list = list.Where(x => TaskItem.Tags(x.T.Text, out _).Contains(S.Category));
        if (S.Priority != null) list = list.Where(x => S.Priority == "" ? string.IsNullOrEmpty(x.T.Priority) : string.Equals(x.T.Priority, S.Priority, StringComparison.OrdinalIgnoreCase));
        list = S.State switch
        {
            "open" => list.Where(x => !x.T.Done),
            "started" => list.Where(x => x.T.State == "started"),
            "review" => list.Where(x => x.T.State == "review"),
            "tests" => list.Where(x => x.T.State == "tests"),
            "hold" => list.Where(x => x.T.IsHold),
            "done" => list.Where(x => x.T.Done),
            _ => list,
        };
        list = S.Sort switch
        {
            "priority" => list.OrderBy(x => Rank(x.T.Priority)).ThenBy(x => x.Start),
            "name" => list.OrderBy(x => Title(x.T), StringComparer.CurrentCultureIgnoreCase).ThenBy(x => x.Start),
            "added" => list.OrderBy(x => x.T.Created ?? DateTime.MinValue).ThenBy(x => x.Start).ThenBy(x => x.T.Order),
            "length" => list.OrderByDescending(x => (x.End - x.Start).TotalDays).ThenBy(x => x.Start),
            _ => list.OrderBy(x => x.Start).ThenBy(x => x.T.Order),
        };
        var sorted = list.ToList();

        // groups in a fixed order; inside each, rows packed: a task takes the first row free over all its days
        var groups = sorted.GroupBy(x => GroupOf(x.T)).OrderBy(g => GroupRank(g.Key)).ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase);
        var items = new List<Item>();
        // meetings first, in their own group: as many rows as meetings overlap on one day
        _meetingRows = MeetingLanes(store);
        int row = _meetingRows > 0 ? _meetingRows + 1 : 0;
        _groupHeads.Clear();
        foreach (var g in groups)
        {
            // each group: its header (name, how many, how many done); folded = the header alone
            bool folded = S.Group != "none" && S.Folded?.Contains(g.Key) == true;
            if (folded) { _groupHeads.Add(new GroupHead(g.Key, row, g.Count(), g.Count(x => x.T.Done), true, 1)); row += 1; continue; }
            var ends = new List<DateTime>();
            foreach (var x in g)
            {
                var reach = x.End;
                int lane = ends.FindIndex(e => e < x.Start);
                if (lane < 0) { lane = ends.Count; ends.Add(reach); } else ends[lane] = reach;
                items.Add(new Item(x.T, x.Start, x.Current, x.End, row + lane, g.Key, x.Workdays));
            }
            _groupHeads.Add(new GroupHead(g.Key, row, g.Count(), g.Count(x => x.T.Done), false, Math.Max(1, ends.Count)));
            row += Math.Max(1, ends.Count) + (S.Group == "none" ? 0 : 1); // a gap row under each group (its label sits in it)
        }
        // each task learns where the next one on its row begins (a name written after a short bar stops before it)
        var linked = new List<Item>(items.Count);
        foreach (var onRow in items.GroupBy(i => i.Row))
        {
            var byStart = onRow.OrderBy(i => i.Start).ToList();
            for (int k = 0; k < byStart.Count; k++) linked.Add(byStart[k] with { NextStart = k + 1 < byStart.Count ? byStart[k + 1].Start : null });
        }
        _items = linked.OrderBy(i => i.Row).ToList(); // sorted once here, not on every pan frame
        _stickyFor = null;
        _contentHeight = (row + 1) * RowHeight;
        Render();
    }

    /// <summary>Its days: from the first day worked on, through its current day, to the planned end.</summary>
    static bool TryKey(string? k, out DateTime d) => DateTime.TryParseExact(k, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d) && d.Year is > 1990 and < 2200;

    static (TaskItem T, DateTime Start, DateTime Current, DateTime End, int Workdays) Span(TaskItem t)
    {
        TryKey(t.Day, out var current); // (callers keep only tasks with a valid day)
        var worked = (t.WorkedDays ?? new()).Select(k => TryKey(k, out var d) ? d : (DateTime?)null).Where(d => d != null && d < current).Select(d => d!.Value).ToList();
        var start = worked.Count > 0 ? worked.Min() : current;
        var end = current;
        if (TryKey(t.PlanEnd, out var pe) && pe > current) end = pe < current.AddYears(2) ? pe : current.AddYears(2);
        int workdays = 0;
        for (var d = start; d <= end; d = d.AddDays(1)) if (!DayOff(d)) workdays++;
        return (t, start, current, end, Math.Max(1, workdays));
    }

    static string Title(TaskItem t) { TaskItem.Tags(t.Text, out var rest); return rest.Length > 0 ? rest : t.Text; }
    static int Rank(string? p) => BoardWindow.PriorityRank(p);

    string GroupOf(TaskItem t) => S.Group switch
    {
        "project" => t.NotionSource ?? "",
        "category" => TaskItem.Tags(t.Text, out _).FirstOrDefault() is { } tag ? (_store().CategoryFor(tag)?.Name ?? tag) : "",
        "priority" => string.IsNullOrEmpty(t.Priority) ? "" : BoardWindow.PriorityLevel(t.Priority) switch { 3 => SmartAdd.PriorityName(3), 2 => SmartAdd.PriorityName(2), 1 => SmartAdd.PriorityName(1), _ => t.Priority! },
        "state" => t.Done ? L.T("Zrobione") : t.IsHold ? "Hold" : t.IsTesting ? L.T("Testy") : t.IsReview ? L.T("Review") : t.IsStarted ? L.T("W trakcie") : L.T("Do zrobienia"),
        _ => "",
    };

    /// <summary>Grouped by state: each group's header in its state's colour.</summary>
    static Color StateGroupColor(string g) => TaskMarks.StateColor(null!, g == L.T("Zrobione") ? "done" : g == "Hold" ? "hold" : g == L.T("Testy") ? "tests" : g == L.T("Review") ? "review" : g == L.T("W trakcie") ? "started" : "todo");

    int GroupRank(string g) => S.Group switch
    {
        "state" => g == "Hold" ? 0 : g == L.T("Testy") ? 1 : g == L.T("Review") ? 2 : g == L.T("W trakcie") ? 3 : g == L.T("Do zrobienia") ? 4 : 5,
        "priority" => Rank(g),
        _ => g.Length == 0 ? 1 : 0, // "no project / category" last
    };

    // ---------- drawing ----------

    /// <summary>45° lines (weekends, public holidays, day marks like BŚU in their colour); offset with the scroll, so the
    /// pattern runs on unbroken from one day to the next and moves with them.</summary>
    Brush MakeHatch(Color color)
    {
        var pen = new Pen(new SolidColorBrush(color), 1.2);
        var brush = new DrawingBrush(new GeometryDrawing(null, pen, Geometry.Parse("M0,10 L10,0 M-3,3 L3,-3 M7,13 L13,7")))
        {
            TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 10, 10), ViewportUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, 10, 10), ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.None,
            Transform = new TranslateTransform(-((_left * W) % 10), 0),
        };
        return brush;
    }

    const double DateRows = 40, EventStrip = 20; // header: months + days, then a strip with day marks and meetings

    void Render()
    {
        double width = ActualWidth, w = W;
        if (width <= 0) return;
        try { RenderCore(width, w); }
        finally
        {
            // tool tips at once (meetings and bars are small targets): 150 ms instead of the default second – after every redraw
            foreach (var el in _bars.Children.OfType<FrameworkElement>().Concat(_header.Children.OfType<FrameworkElement>()))
                if (el.ToolTip != null) { ToolTipService.SetInitialShowDelay(el, 150); ToolTipService.SetBetweenShowDelay(el, 50); }
            // panned to days with (more) meetings: their rows grow once the drag is over
            if (_growMeetings && _barDrag == null && _dragFrom == null) { _growMeetings = false; Dispatcher.BeginInvoke(Refresh, DispatcherPriority.Background); }
        }
    }

    void RenderCore(double width, double w)
    {
        _header.Children.Clear();
        _days.Children.Clear();
        _bars.Children.Clear(); // (the hover band goes with them)
        _overlay.Children.Clear();
        int first = (int)Math.Floor(_left), count = (int)Math.Ceiling(width / w) + 2;
        double X(DateTime d) => ((d - Origin).TotalDays - _left) * w;
        double bodyHeight = Math.Max(_scroll.ActualHeight, 50);
        var store = _store();
        var marks = new Dictionary<DateTime, string?>();
        string? Mark(DateTime d) => marks.TryGetValue(d, out var m) ? m : marks[d] = store.DayMark(BoardWindow.DayKey(d));

        // ----- days: columns, hatched days off, month lines -----
        var offDays = new GeometryGroup();
        var marked = new Dictionary<Color, GeometryGroup>(); // BŚU, leave … (filled marks): their days hatched in their colour
        for (int i = 0; i < count; i++)
        {
            var d = Origin.AddDays(first + i);
            double x = X(d);
            if (DayOff(d)) offDays.Children.Add(new RectangleGeometry(new Rect(x, 0, w, 4000)));
            else if (Mark(d) is { } mcode && store.MarkTypeFor(mcode) is { Ring: false } mtype)
            {
                var mc = BoardWindow.ParseColor(mtype.Color);
                if (!marked.TryGetValue(mc, out var g)) marked[mc] = g = new GeometryGroup();
                g.Children.Add(new RectangleGeometry(new Rect(x, 0, w, 4000)));
                _days.Children.Add(At(new Rectangle { Width = w, Height = 4000, Fill = B(A(mc, 0x10)) }, x, 0));
            }
            bool monthStart = d.Day == 1, weekStart = d.DayOfWeek == DayOfWeek.Monday;
            if (monthStart || (w >= 14 && (w >= 26 || weekStart)))
                _days.Children.Add(At(new Rectangle { Width = 1, Height = 4000, Fill = B(Th.Ink(monthStart ? (byte)0x30 : weekStart ? (byte)(Th.Light ? 0x22 : 0x18) : (byte)(Th.Light ? 0x14 : 0x0C))) }, x, 0));
        }

        // days off: tinted in the board's weekend red and lightly hatched (neither competes with the bars); today: a band in the accent
        _days.Children.Insert(0, new Rectangle { Width = width, Height = 4000, Fill = MakeHatch(Th.Ink(Th.Light ? (byte)0x1C : (byte)0x0E)), Clip = offDays });
        _days.Children.Insert(0, new Rectangle { Width = width, Height = 4000, Fill = B(A(WeekendRed, Th.Light ? (byte)0x0E : (byte)0x0B)), Clip = offDays });
        _days.Children.Add(At(new Rectangle { Width = w, Height = 4000, Fill = B(A(((SolidColorBrush)Res("AccentBrush")).Color, 0x1C)) }, X(DateTime.Today), 0));
        foreach (var (mc, g) in marked)
            _days.Children.Add(new Rectangle { Width = width, Height = 4000, Fill = MakeHatch(A(mc, 0x60)), Clip = g });

        // ----- header: months on top, then days (wide) / weeks (narrow) -----
        var pl = BoardWindow.Pl;
        for (int i = -40; i < count; i++)
        {
            var d = Origin.AddDays(first + i);
            if (d.Day != 1) continue;
            var m = d;
            double x = Math.Max(X(m), 0);
            var next = X(m.AddMonths(1));
            if (next < 0 || x > width) continue;
            var text = new TextBlock
            {
                Text = (m.Year == DateTime.Today.Year ? m.ToString("MMMM", pl) : m.ToString("MMMM yyyy", pl)).ToUpper(pl),
                FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = m.Year == DateTime.Today.Year && m.Month == DateTime.Today.Month ? Res("AccentBrush") : Res("FgDim"),
                MaxWidth = Math.Max(0, next - x - 6), TextTrimming = TextTrimming.CharacterEllipsis,
            };
            _header.Children.Add(At(text, x + 6, 2));
        }
        for (int i = 0; i < count; i++)
        {
            var d = Origin.AddDays(first + i);
            double x = X(d);
            bool today = d == DateTime.Today, off = DayOff(d);
            // days off: their header cell tinted like the board's weekend days (the column under it too)
            if (off && w >= 8) _header.Children.Add(At(new Rectangle { Width = w, Height = DateRows - 17, Fill = B(A(WeekendRed, Th.Light ? (byte)0x14 : (byte)0x10)) }, x, 17));
            if (w >= 22)
            {
                // "8 WT", bold and upper case like the week view's day headers; wide: "8 GRUDNIA, WTOREK"; narrow: the day alone
                var label = new TextBlock
                {
                    Text = w >= 200 ? L.Up(d.ToString("d MMMM, dddd", pl)) : w >= 40 ? $"{d.Day} {L.Up(pl.DateTimeFormat.GetAbbreviatedDayName(d.DayOfWeek).TrimEnd('.'))}" : d.Day.ToString(),
                    FontSize = 10.5, Width = w, TextAlignment = TextAlignment.Center, FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = today ? Brushes.White : off ? B(WeekendRed) : d < DateTime.Today ? Res("FgDim") : Res("Fg"),
                };
                if (today)
                    _header.Children.Add(At(new Border { Width = w - 4, Height = 17, CornerRadius = new CornerRadius(8.5), Background = Res("AccentBrush") }, x + 2, 19));
                _header.Children.Add(At(label, x, 20));
            }
            else if (d.DayOfWeek == DayOfWeek.Monday)
                _header.Children.Add(At(new TextBlock { Text = L.F("T {0}", ISOWeek.GetWeekOfYear(d)), FontSize = 10, Foreground = Res("FgFaint") }, x + 3, 20));
        }
        if (w < 22) // narrow: today as a pill over the week numbers
        {
            var x = X(DateTime.Today) + w / 2;
            var pill = new Border { CornerRadius = new CornerRadius(8.5), Background = Res("AccentBrush"), Padding = new Thickness(7, 1, 7, 2),
                Child = new TextBlock { Text = L.T("Dziś"), FontSize = 10, FontWeight = FontWeights.Bold, Foreground = Brushes.White } };
            pill.Measure(new Size(200, 40));
            _header.Children.Add(At(pill, x - pill.DesiredSize.Width / 2, 19));
        }

        // ----- the strip under the dates: day marks (HO, BŚU, leave …) as runs of days, meetings as marks at their hour -----
        _header.Children.Add(At(new Rectangle { Width = width, Height = 1, Fill = Res("Line") }, 0, DateRows));
        for (int i = 0; i < count; i++)
        {
            var d = Origin.AddDays(first + i);
            var code = Mark(d);
            if (code == null) continue;
            // a run of the same mark: drawn once, from its first visible day
            if (i > 0 && Mark(d.AddDays(-1)) == code) continue;
            int len = 1;
            while (i + len < count + 30 && Mark(d.AddDays(len)) == code) len++;
            var mt = store.MarkTypeFor(code);
            var mc = mt != null ? BoardWindow.ParseColor(mt.Color) : Color.FromRgb(0x9A, 0xA1, 0xB2);
            var run = new Border
            {
                Width = Math.Max(4, len * w - 4), Height = 14, CornerRadius = new CornerRadius(4),
                Background = mt?.Ring == true ? Brushes.Transparent : B(A(mc, 0x70)), BorderBrush = B(mc), BorderThickness = new Thickness(mt?.Ring == true ? 1.2 : 0),
                ToolTip = (mt?.Label is { Length: > 0 } lab && lab != code ? $"{MarkType.Show(code)} · {MarkType.ShowLabel(code, lab)}" : MarkType.Show(code)) + "\n" + (len == 1 ? d.ToString("dddd d MMM", pl) : $"{d.ToString("d MMM", pl)} – {d.AddDays(len - 1).ToString("d MMM", pl)}"),
                Child = w * len >= 26 ? new TextBlock { Text = MarkType.Show(code), FontSize = 9, FontWeight = FontWeights.Bold, Foreground = mt?.Ring == true ? Tx(mc) : Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } : null,
            };
            _header.Children.Add(At(run, X(d) + 2, DateRows + 3));
        }
        // ----- now: the line at the current hour of today -----
        {
            double x = X(DateTime.Today) + w * DateTime.Now.TimeOfDay.TotalHours / 24;
            var accent = ((SolidColorBrush)Res("AccentBrush")).Color;
            _overlay.Children.Add(At(new Rectangle { Width = 1.5, Height = 4000, Fill = B(A(accent, 0xD0)) }, x - 0.75, 0));
            _header.Children.Add(At(new Polygon { Points = new PointCollection { new(0, 0), new(8, 0), new(4, 5) }, Fill = B(accent) }, x - 4, DateRows + 1));
            _header.Children.Add(At(new Rectangle { Width = 1.5, Height = EventStrip - 6, Fill = B(A(accent, 0xD0)) }, x - 0.75, DateRows + 6));
        }

        // ----- bars (only those on screen), groups with their label and a dashed line in the project's colour -----
        _bars.Height = Math.Max(_contentHeight, bodyHeight);
        _bars.Width = width;
        var viewFrom = Origin.AddDays(first - 1);
        var viewTo = Origin.AddDays(first + count + 1);
        if (_meetingRows == 0 && _barDrag == null && _dragFrom == null)
            for (int i = -1; i < count + 1 && !_growMeetings; i++)
                if (MeetingsOn(store, Origin.AddDays(first + i)).Count > 0) _growMeetings = true; // panned to days with meetings: make their rows
        if (_meetingRows > 0)
        {
            var violet = Color.FromRgb(0x8C, 0x9B, 0xFF);
            // folded (the default): one row – each day's first meeting and "+N"; open: up to three rows a day
            var meetHead = new Border
            {
                CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 0, 6, 1), Background = B(A(violet, 0x26)), Cursor = Cursors.Hand,
                Child = new TextBlock { Text = (S.MeetingsOpen ? "▾  " : "▸  ") + L.Up(L.T("Spotkania")), FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = Tx(violet) },
                ToolTip = S.MeetingsOpen ? L.T("Zwiń spotkania do jednego wiersza") : L.T("Rozwiń spotkania (do trzech wierszy dziennie)"),
            };
            meetHead.MouseLeftButtonDown += (_, e) => { e.Handled = true; S.MeetingsOpen = !S.MeetingsOpen; SettingsStore.Save(App.Settings); Refresh(); };
            _bars.Children.Add(At(meetHead, 8, -1));
            for (int i = -1; i < count + 1; i++)
            {
                var d = Origin.AddDays(first + i);
                var day = MeetingsOn(store, d);
                int wanted = w < MeetingListWidth || !S.MeetingsOpen ? Math.Min(day.Count, 1) : Math.Min(day.Count, 3);
                if (wanted > _meetingRows && _barDrag == null && _dragFrom == null) _growMeetings = true;
                if (day.Count == 0) continue;
                string Line1(Meeting m) => $"{m.From:hh\\:mm}–{(m.To >= TimeSpan.FromHours(24) ? "24:00" : m.To.ToString(@"hh\:mm"))}  {m.Title}" + (m.Own ? "" : "  (" + L.T("z kalendarza") + ")");
                var tipAll = d.ToString("dddd d MMM", pl) + "\n" + string.Join("\n", day.Select(Line1));
                if (w < MeetingListWidth)
                {
                    // zoomed out: how many, the list in the tool tip
                    _bars.Children.Add(At(new Border
                    {
                        Height = RowHeight - 14, MinWidth = 16, CornerRadius = new CornerRadius(4), Padding = new Thickness(4, 0, 4, 0), Background = B(A(violet, 0x50)),
                        BorderBrush = B(A(violet, 0xB0)), BorderThickness = new Thickness(0.8), ToolTip = tipAll,
                        Child = new TextBlock { Text = day.Count.ToString(), FontSize = 10, FontWeight = FontWeights.Bold, Foreground = Tx(violet), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center },
                    }, X(d) + Math.Max(1, w / 2 - 9), 16));
                    continue;
                }
                // a small agenda per day, like a calendar's month view: "10:00 Daily", one row each; more than fit: "+N"
                int rows = Math.Max(1, _meetingRows), shown = day.Count > rows ? rows - 1 : day.Count;
                if (rows == 1 && day.Count > 1)
                {
                    // one row: the first meeting with "+N" after it, all of them in the tool tip
                    var one = new TextBlock { FontSize = Math.Max(9.5, App.Settings.FontSize - 2.5), Foreground = Res("Fg"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
                    one.Inlines.Add(new System.Windows.Documents.Run(day[0].From.ToString(@"hh\:mm") + "  ") { FontWeight = FontWeights.SemiBold, Foreground = Tx(violet) });
                    one.Inlines.Add(new System.Windows.Documents.Run(day[0].Title));
                    var plus = new TextBlock { Text = $"+{day.Count - 1}", FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = Tx(violet), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
                    var dock = new DockPanel();
                    DockPanel.SetDock(plus, Dock.Right);
                    dock.Children.Add(plus);
                    dock.Children.Add(one);
                    _bars.Children.Add(At(new Border
                    {
                        Width = Math.Max(10, w - 6), Height = RowHeight - 14, CornerRadius = new CornerRadius(4), Padding = new Thickness(6 + Math.Min(Math.Max(0, -(X(d) + 3)), Math.Max(0, w - 66)), 0, 4, 0),
                        Background = B(A(violet, 0x40)), BorderBrush = B(A(violet, 0xC0)), BorderThickness = new Thickness(2.5, 0, 0, 0), ToolTip = tipAll, Child = dock,
                    }, X(d) + 3, 16));
                    continue;
                }
                for (int k = 0; k <= shown && k < rows; k++)
                {
                    bool more = k == shown;
                    if (more && day.Count <= shown) break;
                    var m = more ? null : day[k];
                    var pill = new Border
                    {
                        Width = Math.Max(10, w - 6), Height = RowHeight - 14, CornerRadius = new CornerRadius(4), Padding = new Thickness(6 + Math.Min(Math.Max(0, -(X(d) + 3)), Math.Max(0, w - 66)), 0, 4, 0),
                        Background = B(A(violet, m?.Own == true ? (byte)0x4A : (byte)0x30)), BorderBrush = B(A(violet, 0xC0)), BorderThickness = new Thickness(2.5, 0, 0, 0),
                        ToolTip = more ? tipAll : Line1(m!) + "\n" + d.ToString("dddd d MMM", pl),
                    };
                    var label = new TextBlock { FontSize = Math.Max(9.5, App.Settings.FontSize - 2.5), Foreground = Res("Fg"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
                    if (more) label.Text = L.F("+{0} więcej", day.Count - shown);
                    else
                    {
                        label.Inlines.Add(new System.Windows.Documents.Run(m!.From.ToString(@"hh\:mm") + "  ") { FontWeight = FontWeights.SemiBold, Foreground = Tx(violet) });
                        label.Inlines.Add(new System.Windows.Documents.Run(m.Title));
                    }
                    pill.Child = label;
                    ToolTipService.SetInitialShowDelay(pill, 150);
                    _bars.Children.Add(At(pill, X(d) + 3, k * RowHeight + 16));
                }
            }
        }
        // rows: every other row of a group a shade lighter (zebra), so a long bar is easy to follow across – one shape for all
        {
            double rh = RowHeight;
            var zebra = new GeometryGroup();
            foreach (var gh in _groupHeads)
                if (!gh.Folded)
                    for (int k = 1; k < gh.Lanes; k += 2) zebra.Children.Add(new RectangleGeometry(new Rect(0, (gh.Row + k) * rh + 9, width, rh)));
            if (zebra.Children.Count > 0)
                _bars.Children.Add(new Path { Data = zebra, Fill = B(Th.Ink(Th.Light ? (byte)0x08 : (byte)0x06)), IsHitTestVisible = false });
        }
        // groups: a line and a header "▾ FOA  12 · 4 ✓" – a click folds the group to its header and back
        if (S.Group != "none")
            foreach (var gh in _groupHeads)
            {
                var gc = GroupColor(gh);
                double gy = gh.Row * RowHeight - 4;
                _bars.Children.Add(At(new Line { X1 = 0, X2 = width, Stroke = B(A(gc, 0x50)), StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 5, 4 } }, 0, Math.Max(1, gy)));
                var head = new Border
                {
                    CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 0, 7, 1), Background = B(A(gc, 0x26)), Child = GroupLabel(gh, gc), Cursor = Cursors.Hand,
                    ToolTip = (gh.Folded ? L.T("Rozwiń grupę") : L.T("Zwiń grupę")) + "\n" + L.F("Zrobione {0} z {1} zadań w grupie", gh.Done, gh.Count),
                };
                var key = gh.Name;
                head.MouseLeftButtonDown += (_, e) =>
                {
                    e.Handled = true;
                    var folded = S.Folded ??= new List<string>();
                    if (!folded.Remove(key)) folded.Add(key);
                    SettingsStore.Save(App.Settings);
                    Refresh();
                };
                _bars.Children.Add(At(head, 8, gy + 3));
            }
        foreach (var it in _items)
        {
            if (it.End < viewFrom || it.Start > viewTo) continue;
            BuildBar(it, X, w);
        }
        if (_items.Count == 0 && _groupHeads.Count == 0)
            _bars.Children.Add(At(new TextBlock { Text = L.T("Brak zadań do pokazania – zmień filtry albo dodaj zadania na dni."), Foreground = Res("FgFaint"), FontSize = 12 }, 12, 14));
        UpdateSticky();
        (Window.GetWindow(this) as BoardWindow)?.UpdateTimelineRange(); // the board it sits on (either screen)
    }

    // ---------- group headers: their colour and label, the one pinned at the top ----------

    string GroupName(GroupHead gh) => gh.Name.Length > 0 ? gh.Name : S.Group switch { "project" => L.T("bez projektu"), "category" => L.T("bez kategorii"), "priority" => L.T("bez priorytetu"), _ => "" };

    Color GroupColor(GroupHead gh) => S.Group == "project" && gh.Name.Length > 0 ? ProjectColor(gh.Name)
        : S.Group == "priority" && gh.Name.Length > 0 ? BoardWindow.PriorityColor(gh.Name)
        : S.Group == "state" ? StateGroupColor(gh.Name) : Th.Ink(0x90);

    /// <summary>"▾ FOA   12 · 4 ✓".</summary>
    TextBlock GroupLabel(GroupHead gh, Color gc)
    {
        var label = new TextBlock { FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = Tx(gc) };
        label.Inlines.Add(new System.Windows.Documents.Run((gh.Folded ? "▸  " : "▾  ") + L.Up(GroupName(gh))));
        label.Inlines.Add(new System.Windows.Documents.Run("   " + (gh.Done > 0 ? L.F("{0} z {1} zrobione", gh.Done, gh.Count) : gh.Count.ToString())) { FontWeight = FontWeights.Normal, Foreground = Res("FgFaint") });
        return label;
    }

    /// <summary>The header of the group scrolled through, pinned at the top of the rows (on a solid card, so the bars under it
    /// don't show through); a click scrolls back up to the group's own header.</summary>
    readonly Border _sticky = new() { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(8, 2, 0, 0), CornerRadius = new CornerRadius(4), Visibility = Visibility.Collapsed, Cursor = Cursors.Hand };
    string? _stickyFor;
    GroupHead? _stickyHead;

    void UpdateSticky()
    {
        double off = _scroll.VerticalOffset, rh = RowHeight;
        GroupHead? cur = null;
        if (S.Group != "none")
            foreach (var gh in _groupHeads) // by row, top down
            {
                if (gh.Row * rh + 4 > off) break; // its own header (at the row's top) still mostly on screen
                cur = gh;
            }
        // only once the group's own header has gone up off the screen, and while some of its rows are still there
        if (cur == null || cur.Folded || (cur.Row + cur.Lanes) * rh + 9 <= off + 18)
        {
            _sticky.Visibility = Visibility.Collapsed;
            return;
        }
        if (_stickyFor != cur.Name || _sticky.Child == null)
        {
            if (_sticky.Tag == null)
            {
                _sticky.Tag = "wired";
                _sticky.SetResourceReference(Border.BackgroundProperty, "MenuBg");
                _sticky.ToolTip = L.T("Przewiń do nagłówka grupy");
                _sticky.MouseLeftButtonDown += (_, e) =>
                {
                    e.Handled = true;
                    if (_stickyHead is { } h) _scroll.ScrollToVerticalOffset(Math.Max(0, h.Row * RowHeight - 8));
                };
            }
            var gc = GroupColor(cur);
            _sticky.Child = new Border { CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 0, 7, 1), Background = B(A(gc, 0x26)), BorderBrush = B(A(gc, 0x70)), BorderThickness = new Thickness(1), Child = GroupLabel(cur, gc), ToolTip = L.F("Zrobione {0} z {1} zadań w grupie", cur.Done, cur.Count) };
            _stickyFor = cur.Name;
        }
        _stickyHead = cur;
        _sticky.Visibility = Visibility.Visible;
    }

    int _meetingRows;
    bool _growMeetings;

    sealed record Meeting(TimeSpan From, TimeSpan To, string Title, bool Own);

    /// <summary>Meetings of a day: from the calendars and the board's own (repeating ones too), by start.</summary>
    static List<Meeting> MeetingsOn(BoardStore store, DateTime d) =>
        CalendarService.On(d).Where(e => !e.IsHoliday && !e.AllDay)
            // over midnight or several days: only the part on this day
            .Select(e => new Meeting(e.Start.Date < d ? TimeSpan.Zero : e.Start.TimeOfDay, e.End.Date > d ? TimeSpan.FromHours(24) : e.End.TimeOfDay, e.Title, false))
            .Where(m => m.To > m.From)
            // own meetings: each part on this day (the tail of yesterday's from 00:00, today's up to 24:00)
            .Concat(store.Alarms.SelectMany(a => a.PartsOn(d).Select(p => new Meeting(p.From.TimeOfDay, p.To.Date > d ? TimeSpan.FromHours(24) : p.To.TimeOfDay, a.Text, true))))
            .OrderBy(m => m.From).ToList();

    /// <summary>Rows the meeting group needs: the most meetings on one day around what is on screen.</summary>
    const double MeetingListWidth = 56;
    int MeetingLanes(BoardStore store)
    {
        int max = 0;
        var center = Origin.AddDays(Math.Floor(_left));
        var last = Visible.To.AddDays(45); // always all that is on screen (so drawing never needs more rows than this)
        for (var d = center.AddDays(-45); d <= last; d = d.AddDays(1))
        {
            var day = MeetingsOn(store, d);
            max = Math.Max(max, day.Count);
        }
        // a list per day: up to three rows (the third says "+N"); zoomed out, one badge per day
        return W < MeetingListWidth || !S.MeetingsOpen ? Math.Min(max, 1) : Math.Min(max, 3); // folded: one row
    }

    static Color ProjectColor(string name) =>
        App.Settings.Accounts.SelectMany(a => a.Projects).FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) is { } p
            ? BoardWindow.ParseColor(p.Color) : Color.FromRgb(0x8A, 0x94, 0xA6);

    static T At<T>(T el, double x, double y) where T : UIElement
    {
        Canvas.SetLeft(el, x);
        Canvas.SetTop(el, y);
        return el;
    }

    // ---------- a task's bar: only its name inside; the rest in the tool tip. Drag = move, the right edge = its end ----------

    (TaskItem Task, Grid Bar, bool Resize, double StartX, double Width)? _barDrag;
    readonly Rectangle _rowBand = new() { IsHitTestVisible = false, Fill = new SolidColorBrush(Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF)) };

    /// <summary>The state of each day worked on the task, from its first day to its current one ("started", "review", "tests", "done").</summary>
    static List<(DateTime Day, string State)> StateHistory(TaskItem t, DateTime from, DateTime current)
    {
        var list = new List<(DateTime, string)>();
        var worked = new HashSet<string>(t.WorkedDays ?? new());
        for (var d = from; d <= current; d = d.AddDays(1))
        {
            var k = Days.Key(d);
            if (k == t.Day) { if (t.State != "todo") list.Add((d, t.State)); }
            else if (worked.Contains(k)) list.Add((d, t.DayStates?.GetValueOrDefault(k) ?? "started"));
        }
        return list;
    }

    /// <summary>The strength of a day's colour in the bar: enough to read the state, little enough for the name over it.</summary>
    static byte DayAlpha => Th.Light ? (byte)0x58 : (byte)0x4C;
    static byte DayAlphaHover => Th.Light ? (byte)0x80 : (byte)0x72;

    /// <summary>A day's colour in the bar: its state's (the board's colours), to do neutral.</summary>
    static Color DayColor(TaskItem t, string? state, byte a) => state is null or "todo" ? Th.Ink((byte)(a * 0.45)) : A(TaskMarks.StateColor(t, state), a);

    /// <summary>
    /// The bar's background: each day worked in the colour of its state that day; a day between them not worked on (a weekend)
    /// in the colour of the day before, fainter; its current day still to do: neutral. Neighbouring days blend over a few
    /// pixels, so the bar reads as one piece. One gradient brush per bar (stops only where the colour changes, only over the
    /// days on screen), not an element per day.
    /// </summary>
    static Brush DayFill(TaskItem t, List<(DateTime Day, string State)> history, DateTime start, DateTime current, DateTime visFrom, DateTime visTo,
        Func<DateTime, double> X, double x0, double width, double w, byte a)
    {
        var byDay = new Dictionary<DateTime, string>();
        foreach (var (day, state) in history) byDay[day] = state;
        var from = start < visFrom ? visFrom : start;
        var to = current > visTo ? visTo : current;
        string? last = null; // the state of the last day worked before the first one drawn
        foreach (var (day, state) in history) { if (day >= from) break; last = state; }
        var runs = new List<(double From, Color C)>();
        for (var d = from; d <= to; d = d.AddDays(1))
        {
            Color c;
            if (byDay.TryGetValue(d, out var s)) { c = DayColor(t, s, a); last = s; }
            else if (last is not (null or "todo" or "done") && d < current) { var lc = DayColor(t, last, a); c = Color.FromArgb((byte)(lc.A * 0.5), lc.R, lc.G, lc.B); }
            else c = DayColor(t, null, a);
            if (runs.Count == 0 || runs[^1].C != c) runs.Add((Math.Max(0, X(d) - x0), c));
        }
        if (runs.Count == 0) return B(DayColor(t, null, a));
        if (runs.Count == 1) return B(runs[0].C);
        double blend = Math.Min(3, w * 0.18);
        var stops = new GradientStopCollection(runs.Count * 2);
        for (int i = 0; i < runs.Count; i++)
        {
            double f = i == 0 ? 0 : runs[i].From + blend;
            double e = i + 1 < runs.Count ? runs[i + 1].From - blend : width;
            stops.Add(new GradientStop(runs[i].C, Math.Clamp(f / width, 0, 1)));
            stops.Add(new GradientStop(runs[i].C, Math.Clamp(Math.Max(f, e) / width, 0, 1)));
        }
        var brush = new LinearGradientBrush(stops, new Point(0, 0), new Point(width, 0)) { MappingMode = BrushMappingMode.Absolute };
        brush.Freeze();
        return brush;
    }

    /// <summary>The bar's tool tip: project, categories and name; its state now; its days; then its history – each run of days
    /// in one state with its dates and length, in that state's colour (the latest twelve); estimate, priority, status; the gestures.</summary>
    FrameworkElement BarTip(Item it, List<(DateTime Day, string State)> history)
    {
        var t = it.Task;
        var pl = BoardWindow.Pl;
        var tip = new StackPanel { MaxWidth = 420 };
        TextBlock Line(string text, string brush = "FgDim", double size = 11.5) =>
            new() { Text = text, Foreground = Res(brush), FontSize = size, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 1) };
        FrameworkElement Swatch(Color c) => new Border { Width = 18, Height = 10, CornerRadius = new CornerRadius(3), Background = B(A(c, 0xA0)), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        string Days(int n) => n == 1 ? L.T("1 dzień") : L.F("{0} dni", n);
        string Range(DateTime a, DateTime b) => a == b ? a.ToString("ddd d MMM", pl) : $"{a.ToString("d MMM", pl)} – {b.ToString("d MMM", pl)}";

        var tags = TaskItem.Tags(t.Text, out _);
        if (t.NotionSource != null || tags.Count > 0)
            tip.Children.Add(Line(string.Join(" · ", new[] { t.NotionSource }.Where(p => p != null).Concat(tags.Select(c => _store().CategoryFor(c)?.Name ?? c))!), "FgFaint", 10.5));
        var head = Line(Title(t), "Fg", 12.5);
        head.FontWeight = FontWeights.SemiBold;
        tip.Children.Add(head);
        var now = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 1) };
        now.Children.Add(Swatch(TaskMarks.StateColor(t)));
        now.Children.Add(Line(TaskMarks.StateName(t), "Fg"));
        tip.Children.Add(now);
        tip.Children.Add(Line(Range(it.Start, it.End) + "  ·  " + Days(it.Workdays)));
        if (it.End > it.Current) tip.Children.Add(Line(L.F("Planowany koniec: {0}", it.End.ToString("dddd d MMM", pl))));

        // runs of days in one state (a day not worked – a weekend – ends a run)
        var runs = new List<(DateTime From, DateTime To, string State, int Days)>();
        foreach (var (day, state) in history)
        {
            if (runs.Count > 0 && runs[^1].State == state && (day - runs[^1].To).TotalDays <= 3 && Enumerable.Range(1, (int)(day - runs[^1].To).TotalDays - 1).All(k => DayOff(runs[^1].To.AddDays(k))))
                runs[^1] = (runs[^1].From, day, state, runs[^1].Days + 1); // over a weekend in the same state: one run
            else runs.Add((day, day, state, 1));
        }
        if (runs.Count > 0)
        {
            var h = Line(L.Up(L.T("Historia stanów")), "FgFaint", 9.5);
            h.FontWeight = FontWeights.Bold;
            h.Margin = new Thickness(0, 8, 0, 2);
            tip.Children.Add(h);
            const int most = 12;
            if (runs.Count > most) tip.Children.Add(Line(L.F("… i {0} wcześniejszych", runs.Count - most), "FgFaint", 10.5));
            foreach (var r in runs.Skip(Math.Max(0, runs.Count - most)))
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 0, 1) };
                row.Children.Add(Swatch(TaskMarks.StateColor(t, r.State)));
                var text = Line(Range(r.From, r.To) + "   ", "FgDim");
                text.Inlines.Add(new System.Windows.Documents.Run(TaskMarks.StateName(t, r.State)) { Foreground = Res("Fg") });
                if (r.Days > 1) text.Inlines.Add(new System.Windows.Documents.Run("  ·  " + Days(r.Days)));
                row.Children.Add(text);
                tip.Children.Add(row);
            }
        }
        var extra = new List<string>();
        if (t.Estimate is > 0) extra.Add(L.F("Estymacja: {0}", BoardWindow.Est(t.Estimate.Value, true)));
        if (t.Priority != null) extra.Add(L.F("Priorytet: {0}", BoardWindow.PriorityShown(t.Priority)));
        if (t.Status != null) extra.Add("Status: " + t.Status);
        if (extra.Count > 0) { var e = Line(string.Join("\n", extra)); e.Margin = new Thickness(0, 8, 0, 0); tip.Children.Add(e); }
        var hint = Line(L.T("Przeciągnij: przesuń · prawa krawędź: zmień koniec · dwuklik: pokaż w tygodniu · prawy przycisk: menu"), "FgFaint", 10.5);
        hint.Margin = new Thickness(0, 8, 0, 0);
        tip.Children.Add(hint);
        return tip;
    }

    void BuildBar(Item it, Func<DateTime, double> X, double w)
    {
        var t = it.Task;
        double rh = RowHeight, top = it.Row * rh + 14, height = rh - 10;
        double x0 = X(it.Start) + 2, xCur = X(it.Current.AddDays(1)) - 2, x1 = X(it.End.AddDays(1)) - 2;
        double fullWidth = Math.Max(6, x1 - x0);
        var accent = ((SolidColorBrush)Res("AccentBrush")).Color;

        var bar = new Grid { Width = fullWidth, Height = height, Tag = t, Cursor = Cursors.Hand, Opacity = t.Done ? 0.5 : 1, Background = Brushes.Transparent };
        // the part already worked on / its day: a solid card; the planned days after it: dashed, lighter
        double solid = Math.Clamp(xCur - x0, 6, fullWidth);
        // the card's background: each day in the colour of the state the task had that day (in progress, review, tests, hold,
        // done – the board's colours), at a moderate strength so the name over it stays readable; to do stays neutral
        var history = StateHistory(t, it.Start, it.Current);
        var visFrom = Origin.AddDays(Math.Floor(_left) - 1);
        var visTo = Origin.AddDays(Math.Floor(_left + ActualWidth / w) + 1);
        Brush DaysBg(byte a) => DayFill(t, history, it.Start, it.Current, visFrom, visTo, X, x0, solid, w, a);
        bar.Children.Add(new Border
        {
            Width = solid, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(4, solid >= fullWidth - 1 ? 4 : 0, solid >= fullWidth - 1 ? 4 : 0, 4),
            Background = DaysBg(DayAlpha), BorderBrush = B(Th.Ink(0x1A)), BorderThickness = new Thickness(1),
        });
        if (fullWidth - solid > 1)
            bar.Children.Add(new Rectangle
            {
                Width = fullWidth - solid, HorizontalAlignment = HorizontalAlignment.Right, RadiusX = 4, RadiusY = 4,
                Fill = B(Th.Ink(0x08)), Stroke = B(Th.Ink(0x40)), StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 4, 3 },
            });
        // the state bar at its start (priority colour, green when done; empty / half / full) and the project's on the right
        var mark = TaskMarks.Status(t, TaskMarks.BarWidth, gap: 0, middle: true);
        mark.Margin = new Thickness(3 + Math.Max(0, -x0), 2, 0, 2); // sticky like the title: visible when the bar starts left of the screen
        mark.IsHitTestVisible = false;
        bar.Children.Add(mark);
        if (TaskMarks.Right(t) is { } proj) { proj.Margin = new Thickness(0, 3, 3, 3); proj.IsHitTestVisible = false; bar.Children.Add(proj); }

        // the name, inside; it stays readable when the bar starts left of the screen (sticky). A bar too short for it: the
        // name after the bar instead (up to the next task on the row), so every task can be read without hovering
        double shift = Math.Max(0, -x0);
        double fs = Math.Max(10, App.Settings.FontSize - 1);
        var name = Title(t);
        double pad = 6 + TaskMarks.MarkWidth() + shift, room = fullWidth - pad - 8;
        bool inside = room >= Math.Min(name.Length * fs * 0.5 + 6, 70);
        if (inside)
        {
            var title = new TextBlock
            {
                // "‹": it began before the screen's left edge; the text starts after the state mark (a bar or a wider circle)
                Text = (shift > 0 ? "‹ " : "") + name, FontSize = fs, FontWeight = FontWeights.Medium, Foreground = Res("Fg"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(pad, 0, 8, 1), IsHitTestVisible = false,
            };
            if (t.Done) title.TextDecorations = TextDecorations.Strikethrough;
            bar.Children.Add(title);
        }
        // the right edge: drag it to change how long the task lasts (Potrwa do…)
        var grip = new Border { Width = Math.Min(7, fullWidth / 4), Visibility = fullWidth < 18 ? Visibility.Collapsed : Visibility.Visible, HorizontalAlignment = HorizontalAlignment.Right, Background = Brushes.Transparent, Cursor = Cursors.SizeWE, ToolTip = L.T("Przeciągnij, żeby zmienić koniec") };
        bar.Children.Add(grip);

        // the tool tip: the task, its dates and its way through the states day by day – built when it opens, not for every bar
        bar.ToolTip = name;
        bar.ToolTipOpening += (_, _) => { if (bar.ToolTip is string) bar.ToolTip = BarTip(it, history); };

        // a planned end (Potrwa do…): a diamond just after the bar, like a milestone
        double after = x1 + 4;
        if (it.End > it.Current && !t.Done)
        {
            double s = Math.Round(Math.Min(10, height * 0.45));
            var diamond = new Rectangle
            {
                Width = s, Height = s, Fill = B(Th.Ink(0xB0)), Stroke = B(Th.Ink(0x40)), StrokeThickness = 1, RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new RotateTransform(45), IsHitTestVisible = false,
            };
            _bars.Children.Add(At(diamond, x1 + 3, top + (height - s) / 2));
            after = x1 + s + 8;
        }
        if (!inside)
        {
            double limit = (it.NextStart is { } next ? X(next) - 6 : after + 420) - after;
            if (limit >= 24)
                _bars.Children.Add(At(new TextBlock
                {
                    Text = name, FontSize = fs, Foreground = Res("FgDim"), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = limit, IsHitTestVisible = false,
                    TextDecorations = t.Done ? TextDecorations.Strikethrough : null, Opacity = t.Done ? 0.6 : 1,
                }, after, top + (height - fs * 1.33) / 2 - 0.5));
        }

        var card = (Border)bar.Children[0];
        var normalBg = card.Background;
        Brush? hoverBg = null;
        // hover: the card lights up and its whole row gets a soft band, so a long bar is easy to follow across
        bar.MouseEnter += (_, _) =>
        {
            card.Background = hoverBg ??= DaysBg(DayAlphaHover); card.BorderBrush = B(A(accent, 0xC0));
            _rowBand.Width = _bars.Width; _rowBand.Height = rh; _rowBand.Fill = B(Th.Ink(0x10));
            Canvas.SetTop(_rowBand, top - 5);
            if (_rowBand.Parent == null) _bars.Children.Insert(0, _rowBand);
        };
        bar.MouseLeave += (_, _) => { card.Background = normalBg; card.BorderBrush = B(Th.Ink(0x1A)); _bars.Children.Remove(_rowBand); };
        bar.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            if (e.ClickCount == 2) { _barDrag = null; _open(it.Current); return; }
            _barDrag = (t, bar, e.OriginalSource == grip || IsInside(e.OriginalSource as DependencyObject, grip), e.GetPosition(this).X, fullWidth);
            CaptureMouse();
        };
        bar.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            var menu = _menu(t, bar);
            menu.PlacementTarget = bar;
            _menuOpen = true;
            menu.Closed += (_, _) => _menuOpen = false;
            menu.IsOpen = true;
        };
        _bars.Children.Add(At(bar, x0, top));
    }

    static bool IsInside(DependencyObject? el, DependencyObject parent)
    {
        for (; el != null; el = VisualTreeHelper.GetParent(el)) if (ReferenceEquals(el, parent)) return true;
        return false;
    }

    // ---------- the bar with filters, sorting, grouping and zoom ----------

    public void BuildToolbar()
    {
        _toolbar.Children.Clear();
        var store = _store();
        ComboBox Combo(Panel into, string label, string? current, IEnumerable<(string? Value, string Text)> options, Action<string?> set, double minWidth = 130)
        {
            var box = new ComboBox { MinWidth = minWidth, Margin = new Thickness(0, 0, 6, into == _toolbar ? 0 : 6), ToolTip = label };
            GlassField(box);
            foreach (var (value, text) in options) box.Items.Add(new ComboBoxItem { Content = text, Tag = value });
            var match = box.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string?)i.Tag == current);
            if (match == null && current != null) set((box.Items[0] as ComboBoxItem)?.Tag as string);
            box.SelectedItem = match ?? box.Items[0];
            box.SelectionChanged += (_, _) =>
            {
                set((box.SelectedItem as ComboBoxItem)?.Tag as string);
                SettingsStore.Save(App.Settings);
                Refresh();
                FillChips();
            };
            into.Children.Add(box);
            return box;
        }
        Button SmallIcon(object content, string tip, Action a)
        {
            var b = new Button { Style = (Style)Application.Current.Resources["BarIcon"], Content = content, ToolTip = tip, VerticalAlignment = VerticalAlignment.Center, Foreground = Res("FgDim") };
            b.Click += (_, _) => a();
            return b;
        }
        Border Sep() => new() { Width = 1, Height = 18, Margin = new Thickness(6, 0, 8, 0), Background = Res("Line"), VerticalAlignment = VerticalAlignment.Center };

        // the filters in one popup ("Filtry"); what is on shows as chips next to it, × takes it off
        var tasks = store.Data.Tasks.Where(t => t.Day != null && !t.Archived).ToList();
        var filters = new StackPanel { Margin = new Thickness(10) };
        var projects = App.Settings.AccountFor(App.Settings.Layer).Projects.Select(p => p.Name).Concat(tasks.Select(t => t.NotionSource).Where(p => p != null).Select(p => p!))
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p => p).ToList();
        Combo(filters, L.T("Projekt"), S.Project, new (string?, string)[] { (null, L.T("Projekt: wszystkie")) }.Concat(projects.Select(p => ((string?)p, p))).Append(("", L.T("bez projektu"))), v => S.Project = v, 220);
        var cats = tasks.SelectMany(t => TaskItem.Tags(t.Text, out _)).Distinct().OrderBy(c => c).ToList();
        Combo(filters, L.T("Kategoria"), S.Category, new (string?, string)[] { (null, L.T("Kategoria: wszystkie")) }.Concat(cats.Select(c => ((string?)c, store.CategoryFor(c)?.Name ?? c))), v => S.Category = v, 220);
        var prios = tasks.Select(t => t.Priority).Where(p => !string.IsNullOrEmpty(p)).Select(p => p!).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(Rank).ToList();
        Combo(filters, L.T("Priorytet"), S.Priority, new (string?, string)[] { (null, L.T("Priorytet: wszystkie")) }.Concat(prios.Select(p => ((string?)p, BoardWindow.PriorityShown(p)))).Append(("", L.T("bez priorytetu"))), v => S.Priority = v, 220);
        Combo(filters, L.T("Stan"), S.State, StateOptions(), v => S.State = v ?? "all", 220);
        var popupBox = new Border { Child = filters, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), BorderBrush = Res("Line") };
        popupBox.SetResourceReference(Border.BackgroundProperty, "MenuBg");
        var filterButton = new Button { Style = (Style)Application.Current.Resources["BarButton"], VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        var popup = new Popup { Child = popupBox, PlacementTarget = filterButton, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true };
        filterButton.Click += (_, _) => popup.IsOpen = !popup.IsOpen;
        _toolbar.Children.Add(filterButton);
        _toolbar.Children.Add(_chips);
        _filterButton = filterButton;
        FillChips();

        _toolbar.Children.Add(Sep());
        Combo(_toolbar, L.T("Sortuj"), S.Sort, new (string?, string)[] { ("start", L.T("Sortuj: data rozpoczęcia")), ("priority", L.T("Sortuj: priorytet")), ("name", L.T("Sortuj: nazwa")), ("added", L.T("Sortuj: kolejność dodania")), ("length", L.T("Sortuj: długość")) }, v => S.Sort = v ?? "start", 170);
        Combo(_toolbar, L.T("Grupuj"), S.Group, new (string?, string)[] { ("project", L.T("Grupuj: projekt")), ("category", L.T("Grupuj: kategoria")), ("priority", L.T("Grupuj: priorytet")), ("state", L.T("Grupuj: stan")), ("none", L.T("Bez grup")) }, v => S.Group = v ?? "none", 150);

        _toolbar.Children.Add(Sep());
        // density and "fit": more tasks on screen at once
        _toolbar.Children.Add(SmallIcon(new TextBlock { Text = S.Compact ? "☰" : "≡", FontSize = 15 }, S.Compact ? L.T("Wiersze: wygodne") : L.T("Wiersze: kompaktowe (więcej zadań na ekranie)"), () =>
        {
            S.Compact = !S.Compact;
            SettingsStore.Save(App.Settings);
            BuildToolbar();
            Refresh();
        }));
        _toolbar.Children.Add(SmallIcon(new TextBlock { Text = "⤢", FontSize = 14 }, L.T("Dopasuj do ekranu: wszystkie niezrobione zadania naraz"), FitAll));
        var zoomTip = "\n" + L.T("przeciągnij, żeby przesunąć · Shift + kółko: w bok · Ctrl + kółko: skala");
        _toolbar.Children.Add(SmallIcon(Icons.Zoom(false), L.T("Oddal (Ctrl + kółko myszy)") + zoomTip, () => Zoom(1 / 1.4)));
        _toolbar.Children.Add(SmallIcon(Icons.Zoom(true), L.T("Przybliż (Ctrl + kółko myszy)") + zoomTip, () => Zoom(1.4)));
        _toolbar.Children.Add(Sep());
        _toolbar.Children.Add(Legend());
    }

    /// <summary>
    /// A drop-down on the board's glass: translucent ink like the rest of the bar, so it follows Settings → Wygląd → Tło – the
    /// theme's own field is solid in the dark theme ("studio"), which left these two boxes opaque on a see-through board. With
    /// "Pełne, bez przezroczystości" the theme's field, as everywhere else.
    /// </summary>
    static void GlassField(Control c)
    {
        if (App.Settings.Opaque)
        {
            c.SetResourceReference(Control.BackgroundProperty, "Field");
            c.SetResourceReference(Control.BorderBrushProperty, "FieldBorder");
            return;
        }
        c.Background = B(Th.Ink(0x12));
        c.BorderBrush = B(Th.Ink(0x2A));
    }

    static (string?, string)[] StateOptions() => new (string?, string)[]
    {
        ("all", L.T("Stan: wszystkie")), ("open", L.T("niezrobione")), ("started", L.T("w trakcie")), ("review", L.T("review")), ("tests", L.T("testy")), ("hold", "hold"), ("done", L.T("zrobione")),
    };

    readonly WrapPanel _chips = new() { VerticalAlignment = VerticalAlignment.Center };
    Button? _filterButton;

    /// <summary>The filters that are on, as chips ("Projekt: FoA ×"); the button says how many.</summary>
    void FillChips()
    {
        _chips.Children.Clear();
        var store = _store();
        var on = new List<(string Text, Action Clear)>();
        if (S.Project != null) on.Add((L.T("Projekt") + ": " + (S.Project == "" ? L.T("bez projektu") : S.Project), () => S.Project = null));
        if (S.Category != null) on.Add((L.T("Kategoria") + ": " + (store.CategoryFor(S.Category)?.Name ?? S.Category), () => S.Category = null));
        if (S.Priority != null) on.Add((L.T("Priorytet") + ": " + (S.Priority == "" ? L.T("bez priorytetu") : BoardWindow.PriorityShown(S.Priority)), () => S.Priority = null));
        if (S.State != "all") on.Add((L.T("Stan") + ": " + (StateOptions().FirstOrDefault(o => o.Item1 == S.State).Item2 ?? S.State), () => S.State = "all"));
        if (_filterButton != null) _filterButton.Content = on.Count > 0 ? L.F("Filtry ({0}) ▾", on.Count) : L.T("Filtry ▾");
        foreach (var (text, clear) in on)
        {
            var chip = new Border
            {
                CornerRadius = new CornerRadius(9), Padding = new Thickness(8, 1, 6, 2), Margin = new Thickness(0, 0, 5, 0), Background = B(A(((SolidColorBrush)Res("AccentBrush")).Color, 0x2A)),
                Cursor = Cursors.Hand, ToolTip = L.T("Kliknij, żeby zdjąć ten filtr"), VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = text + "  ×", FontSize = 11, Foreground = Res("Fg") },
            };
            chip.MouseLeftButtonUp += (_, e) => { e.Handled = true; clear(); SettingsStore.Save(App.Settings); BuildToolbar(); Refresh(); };
            _chips.Children.Add(chip);
        }
    }

    /// <summary>Zoom and scroll so all open tasks (or all, when everything is done) fit on screen.</summary>
    void FitAll()
    {
        var open = _items.Where(i => !i.Task.Done).ToList();
        var list = open.Count > 0 ? open : _items;
        if (list.Count == 0 || ActualWidth <= 0) return;
        var from = list.Min(i => i.Start).AddDays(-1);
        var to = list.Max(i => i.End).AddDays(2);
        double days = Math.Max(7, (to - from).TotalDays);
        S.DayWidth = Math.Clamp(ActualWidth / days, 8, MaxW);
        _left = (from - Origin).TotalDays;
        _saveZoom.Stop();
        _saveZoom.Start();
        Refresh();
        (Window.GetWindow(this) as BoardWindow)?.UpdateTimelineRange();
    }

    /// <summary>
    /// "Legenda": a button with a small card under it – what the colours and marks of the timeline mean, each next to a sample
    /// drawn the way the timeline draws it. Pointing at the button shows the card (and moving away hides it); a click pins it
    /// open until a click elsewhere. (A card rather than a row always on screen: the toolbar stays one line on a narrow board,
    /// and the samples of all states, marks and days need more room than a row has.)
    /// </summary>
    FrameworkElement Legend()
    {
        var list = new StackPanel { Margin = new Thickness(14, 10, 16, 12), MaxWidth = 400 };
        var accent = ((SolidColorBrush)Res("AccentBrush")).Color;
        void Head(string text)
        {
            list.Children.Add(new TextBlock
            {
                Text = L.Up(text), FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = Res("FgFaint"),
                Margin = new Thickness(0, list.Children.Count == 0 ? 0 : 10, 0, 3),
            });
        }
        void Row(UIElement sample, string text)
        {
            var r = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            var box = new Grid { Width = 34, Height = 16, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            box.Children.Add(sample);
            DockPanel.SetDock(box, Dock.Left);
            r.Children.Add(box);
            r.Children.Add(new TextBlock { Text = text, FontSize = 11.5, Foreground = Res("Fg"), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
            list.Children.Add(r);
        }
        Border Card(Brush bg) => new() { Height = 12, CornerRadius = new CornerRadius(3), Background = bg, BorderBrush = B(Th.Ink(0x1A)), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center };

        Head(L.T("Tło paska: stan zadania w każdym dniu"));
        foreach (var s in new[] { "todo", "started", "review", "tests", "hold", "done" })
            Row(Card(B(DayColor(null!, s, (byte)Math.Min(255, DayAlpha * 1.4)))), TaskMarks.StateName(null!, s));
        var mixed = new LinearGradientBrush(new GradientStopCollection
        {
            new(DayColor(null!, "started", DayAlpha), 0), new(DayColor(null!, "started", DayAlpha), 0.3), new(DayColor(null!, "review", DayAlpha), 0.36),
            new(DayColor(null!, "review", DayAlpha), 0.64), new(DayColor(null!, "tests", DayAlpha), 0.7), new(DayColor(null!, "tests", DayAlpha), 1),
        }, 0);
        Row(Card(mixed), L.T("każdy dzień w kolorze stanu, jaki zadanie miało tego dnia"));

        Head(L.T("Znaczniki"));
        Row(new Rectangle { Height = 12, RadiusX = 3, RadiusY = 3, Fill = B(Th.Ink(0x08)), Stroke = B(Th.Ink(0x40)), StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 4, 3 }, VerticalAlignment = VerticalAlignment.Center },
            L.T("przerywana ramka: dni zaplanowane (Potrwa do…)"));
        Row(new Rectangle { Width = 9, Height = 9, Fill = B(Th.Ink(0xB0)), Stroke = B(Th.Ink(0x40)), StrokeThickness = 1, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new RotateTransform(45), HorizontalAlignment = HorizontalAlignment.Center },
            L.T("romb: planowany koniec (Potrwa do…)"));
        Row(new Border { Width = TaskMarks.BarWidth, Height = 13, CornerRadius = new CornerRadius(1.5), Background = B(TaskMarks.StateColor(null!, "review")), HorizontalAlignment = HorizontalAlignment.Center },
            L.T("kreska na początku paska: stan teraz, jak na tablicy"));
        Row(new TextBlock { Text = "‹", FontSize = 14, FontWeight = FontWeights.Bold, Foreground = Res("Fg"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            L.T("‹ przed nazwą: zadanie zaczęło się przed lewą krawędzią"));

        Head(L.T("Dni"));
        var now = new Grid();
        now.Children.Add(new Rectangle { Width = 14, Fill = B(A(accent, 0x30)) });
        now.Children.Add(new Rectangle { Width = 1.5, Fill = B(accent) });
        Row(now, L.T("linia i kolumna w kolorze akcentu: teraz i dziś"));
        var offSample = new Grid();
        offSample.Children.Add(new Rectangle { Fill = B(A(WeekendRed, 0x22)) });
        offSample.Children.Add(new Rectangle { Fill = MakeHatch(Th.Ink(Th.Light ? (byte)0x30 : (byte)0x24)) });
        Row(offSample, L.T("czerwonawe, kreskowane kolumny: weekendy i dni wolne"));
        Row(new Border { Height = 12, CornerRadius = new CornerRadius(3), Background = B(A(Color.FromRgb(0x8C, 0x9B, 0xFF), 0x50)), VerticalAlignment = VerticalAlignment.Center },
            L.T("pasek pod datami: oznaczenia dni (HO, urlop…) i spotkania"));
        list.Children.Add(new TextBlock
        {
            Text = L.T("Kliknij nagłówek grupy, żeby ją zwinąć; przypięty u góry, gdy grupa jest dłuższa niż ekran.") + "\n" + L.T("przeciągnij, żeby przesunąć · Shift + kółko: w bok · Ctrl + kółko: skala"),
            FontSize = 10.5, Foreground = Res("FgDim"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0),
        });

        var card = new Border { Child = list, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), BorderBrush = Res("Line") };
        card.SetResourceReference(Border.BackgroundProperty, "MenuBg");
        var button = new Button { Style = (Style)Application.Current.Resources["BarButton"], Content = "ⓘ " + L.T("Legenda"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 0, 0) };
        var popup = new Popup { Child = card, PlacementTarget = button, Placement = PlacementMode.Bottom, VerticalOffset = 4, StaysOpen = true, AllowsTransparency = true, PopupAnimation = PopupAnimation.Fade };
        bool pinned = false;
        var closedAt = DateTime.MinValue;
        popup.Closed += (_, _) => { closedAt = DateTime.UtcNow; pinned = false; };
        // hover: open after a moment over the button, close a moment after the pointer left both the button and the card
        var hover = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        hover.Tick += (_, _) =>
        {
            hover.Stop();
            if (!popup.IsOpen && button.IsMouseOver) { popup.StaysOpen = true; popup.IsOpen = true; }
            else if (popup.IsOpen && !pinned && !button.IsMouseOver && !card.IsMouseOver) popup.IsOpen = false;
        };
        void Poke() { hover.Stop(); hover.Start(); }
        button.MouseEnter += (_, _) => Poke();
        button.MouseLeave += (_, _) => Poke();
        card.MouseLeave += (_, _) => Poke();
        // a click pins it (a click elsewhere closes it); a click on the button of a pinned card closes it
        button.Click += (_, _) =>
        {
            hover.Stop();
            if ((DateTime.UtcNow - closedAt).TotalMilliseconds < 250) return; // the press that closed the pinned card
            if (popup.IsOpen && pinned) { popup.IsOpen = false; return; }
            pinned = true;
            popup.IsOpen = true;
            popup.StaysOpen = false;
        };
        return button;
    }
}
