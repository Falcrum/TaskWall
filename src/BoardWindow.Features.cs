using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace TaskWall;

/// <summary>Backlog drawer, task menu (incl. recurring series), global search, overdue, keyboard, top bar.</summary>
public partial class BoardWindow
{
    bool _drawerOpen, _pinnedVisible = true;
    bool _backlogStale; // changed while the drawer was closed
    string? _tagFilter;
    bool _archiveTab;
    string? _statusFilter;  // backlog: only this Notion status
    string? _prioFilter;    // backlog: only this priority (NoPriority = none set)
    string? _sourceFilter;  // backlog: only tasks of this Notion database (NotionSource)
    const string NoPriority = "0000none";

    /// <summary>High → medium → low → others, for the priority filter.</summary>
    int _backlogShown = 200; // backlog rows built (more on demand)

    // ---------- top bar icons ----------

    TextBlock? _backlogCount, _archiveCount, _layerName;
    FrameworkElement? _syncSpinner;
    bool? _barCaptions;

    /// <summary>Vector icons (src/Icons.cs) into the bar buttons; captions next to them when chosen in settings.</summary>
    void SetupBarIcons()
    {
        bool cap = S.BarCaptions;
        _barCaptions = cap;
        TodayButton.Content = Icons.Labeled(Icons.Today(), L.T("DZIŚ"), cap);
        DayViewButton.Content = Icons.Labeled(Icons.Day(), L.T("DZIEŃ"), cap);
        OneWeekButton.Content = Icons.Labeled(Icons.Week(), L.T("1 TYDZIEŃ"), cap);
        WeekViewButton.Content = Icons.Labeled(Icons.TwoWeeks(), L.T("2 TYGODNIE"), cap);
        MonthViewButton.Content = Icons.Labeled(Icons.Month(), L.T("MIESIĄC"), cap);
        YearButton.Content = Icons.Labeled(Icons.Year(), L.T("ROK"), cap);
        TimelineButton.Content = Icons.Labeled(Icons.Timeline(), "TIMELINE", cap);
        ReportButton.Content = Icons.Labeled(Icons.Report(), L.T("RAPORT"), cap);
        // one set of icons: the font glyphs of ‹ › ⋯ ⚙ and "hide" replaced by the same vector style as the rest
        PrevButton.Content = Icons.Chevron(false);
        NextButton.Content = Icons.Chevron(true);
        MoreButton.Content = Icons.More();
        HideButton.Content = Icons.Minimize();
        UpdateMaxButton();
        SearchButton.Content = Icons.Labeled(Icons.Search(), L.T("SZUKAJ"), cap);
        AlarmButton.Content = Icons.Labeled(Icons.Alarm(), L.T("ALARMY"), cap);
        BacklogButton.Content = Icons.Labeled(Icons.WithBadge(Icons.Backlog(), out var bc), "BACKLOG", cap);
        ArchiveButton.Content = Icons.Labeled(Icons.WithBadge(Icons.Archive(), out var ac), L.T("ARCHIWUM"), cap);
        _backlogCount = bc;
        _archiveCount = ac;
        // the sync icon with a small state dot: green = in sync, amber = waiting for the folder, red = an error
        var syncHost = new Grid();
        syncHost.Children.Add(Icons.Sync(out var spinner));
        _syncDot = new System.Windows.Shapes.Ellipse { Width = 6, Height = 6, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -2, -2), IsHitTestVisible = false };
        syncHost.Children.Add(_syncDot);
        SyncButton.Content = syncHost;
        if (SyncButton.ContextMenu == null)
        {
            var sm = new ContextMenu();
            var state = new MenuItem { Header = L.T("Stan synchronizacji…") };
            state.Click += (_, _) => App.Instance.ShowSettings("accounts");
            sm.Items.Add(state);
            SyncButton.ContextMenu = sm;
        }
        _syncSpinner = spinner;
        var layer = new StackPanel { Orientation = Orientation.Horizontal };
        layer.Children.Add(Icons.Layers());
        _layerName = new TextBlock { FontSize = 11.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 2, 0) };
        layer.Children.Add(_layerName);
        LayerButton.Content = layer;
        UpdateSyncIcon();
        InitDiscoverability(); // once: the shortcut hints, the top bar for the keyboard, the first-run guide
    }

    DateTime _spinSince;
    readonly System.Windows.Threading.DispatcherTimer _spinStop = new() { Interval = TimeSpan.FromMilliseconds(200) };

    /// <summary>
    /// The sync icon: spins while saving / reading the cloud folder (at least ~1 s, so it's noticeable), red on an error;
    /// the tool tip says when and what was synced (board and Notion) or what went wrong. Click = sync now.
    /// </summary>
    public void UpdateSyncIcon()
    {
        if (_syncSpinner == null) return;
        var st = Store;
        var rot = (RotateTransform)_syncSpinner.RenderTransform;
        if (st.Syncing || App.Instance.NotionRunning)
        {
            if (!rot.HasAnimatedProperties)
            {
                _spinSince = DateTime.Now;
                rot.BeginAnimation(RotateTransform.AngleProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(900)) { RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever });
            }
        }
        else if (rot.HasAnimatedProperties)
        {
            // stop on a full turn, after at least one
            var left = TimeSpan.FromMilliseconds(900 - (DateTime.Now - _spinSince).TotalMilliseconds % 900); // stop on a full turn
            _spinStop.Stop();
            _spinStop.Interval = left > TimeSpan.Zero ? left : TimeSpan.FromMilliseconds(1);
            _spinStop.Tick -= StopSpin;
            _spinStop.Tick += StopSpin;
            _spinStop.Start();
        }
        string T(DateTime? t) => t is { } v ? (v.Date == DateTime.Today ? v.ToString("HH:mm:ss") : v.ToString("ddd HH:mm", Pl)) : "—";
        var notion = S.AccountFor(S.Layer).Notion;
        var level = SyncIndicator.LevelOf(st);
        var tip = SyncIndicator.Health(st) + "\n\n" + L.F("Synchronizacja: {0}", App.AccountName(S.Layer)) + "\n" + st.Folder
            + (SettingsStore.DriveLabel(st.Folder) is { Length: > 0 } drive ? "\n" + L.F("Dysk: {0}", drive) : "")
            + "\n" + L.F("Zadań w danych: {0} (w archiwum {1})", st.Data.Tasks.Count(t => !t.Archived), st.Data.Tasks.Count(t => t.Archived))
            + "\n\n" + L.F("Zapisano: {0}", T(st.LastSaved))
            + "\n" + L.F("Sprawdzono folder: {0}", T(st.LastCheck))
            + "\n" + L.F("Zmiany z innego komputera: {0}", T(st.LastExternalChange))
            + DevicesLine(st)
            + (notion.Configured ? "\n" + L.F("Notion: {0}", notion.LastResult ?? "—") : "")
            + (st.Offline != null ? "\n\n⚠ " + L.F("Czekam na folder {0} – do tego czasu tablica pracuje na kopii z tego komputera; zmiany trafią do folderu, gdy się pojawi.", st.Offline) : "")
            + (st.LastError != null ? "\n\n⚠ " + st.LastError : "")
            + "\n\n" + L.T("Kliknij, żeby zsynchronizować teraz")
            + "\n" + L.T("Prawy przycisk: Stan synchronizacji… (Ustawienia → Konta)");
        SyncButton.ToolTip = tip;
        bool error = level == SyncIndicator.Level.Error || st.Offline != null || notion.LastResult?.Contains(L.T("błąd")) == true;
        SyncButton.Foreground = st.Syncing || App.Instance.NotionRunning || rot.HasAnimatedProperties ? Res("AccentBrush") // in the accent while it works
            : error ? B(Color.FromRgb(0xF2, 0x6D, 0x6D)) : Res("FgDim");
        if (_syncDot != null)
        {
            // the health level (green / amber / red); the size differs too, so the colour isn't the only signal
            bool red = level == SyncIndicator.Level.Error || (error && st.Offline == null);
            bool amber = !red && (level == SyncIndicator.Level.Waiting || st.Offline != null);
            _syncDot.Fill = B(red ? Color.FromRgb(0xF2, 0x6D, 0x6D) : amber ? Color.FromRgb(0xE8, 0xA2, 0x3A) : TaskMarks.DoneGreen);
            _syncDot.Width = _syncDot.Height = red || amber ? 7 : 6;
        }
    }

    System.Windows.Shapes.Ellipse? _syncDot;

    /// <summary>"Komputery: KAMIL-HOME (ten), QUESTLINE-KAMIL – 12 min temu" (when each one last wrote its file).</summary>
    static string DevicesLine(BoardStore st)
    {
        var list = st.Devices();
        if (list.Count == 0) return "";
        string Ago(DateTime t)
        {
            var d = DateTime.Now - t;
            return d.TotalMinutes < 1 ? L.T("przed chwilą") : d.TotalHours < 1 ? L.F("{0} min temu", (int)d.TotalMinutes)
                : d.TotalDays < 1 ? L.F("{0} h temu", (int)d.TotalHours) : t.ToString("ddd d MMM HH:mm", Pl);
        }
        return "\n" + L.T("Komputery:") + " " + string.Join(", ", list.Select(x => x.Computer + (x.Computer == BoardStore.Machine ? " (" + L.T("ten") + ")" : "") + " – " + Ago(x.Written)));
    }

    void StopSpin(object? s, EventArgs e)
    {
        _spinStop.Stop();
        if (_syncSpinner == null) return;
        // still busy: look again shortly (the end of the work may not raise another update for this account)
        if (Store.Syncing || App.Instance.NotionRunning) { _spinStop.Interval = TimeSpan.FromMilliseconds(300); _spinStop.Start(); return; }
        ((RotateTransform)_syncSpinner.RenderTransform).BeginAnimation(RotateTransform.AngleProperty, null);
        UpdateSyncIcon(); // back from the accent colour
    }

    async void Sync_Click(object sender, RoutedEventArgs e)
    {
        foreach (var b in App.Boards) b.FlushNotes();
        foreach (var (_, st) in App.OpenStores()) st.SyncNow();
        if (S.AccountFor(S.Layer).Notion.Configured) await App.Instance.RunNotion(S.Layer);
        SyncText.Text = L.T("zsynchronizowano");
        _syncFlash.Stop();
        _syncFlash.Start();
        UpdateSyncIcon();
    }

    /// <summary>The layers (accounts): pick one; Ctrl+1 / Ctrl+2 work too.</summary>
    void Layer_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = LayerButton, Placement = PlacementMode.Bottom };
        int i = 1;
        foreach (var acc in S.Accounts)
        {
            var id = acc.Id;
            var mi = new MenuItem { Header = (id == S.Layer ? "✓  " : "     ") + App.AccountName(id) + $"   (Ctrl+{i++})" };
            mi.Click += (_, _) => App.Instance.SwitchLayer(id);
            menu.Items.Add(mi);
        }
        menu.Items.Add(new Separator());
        var settings = new MenuItem { Header = L.T("Ustawienia warstw…") };
        settings.Click += (_, _) => App.Instance.ShowSettings();
        menu.Items.Add(settings);
        menu.IsOpen = true;
    }

    /// <summary>Pin: the drawer stays open while dragging tasks out of it and when clicking on the board.</summary>
    void DrawerLock_Click(object sender, RoutedEventArgs e)
    {
        S.DrawerLocked = !S.DrawerLocked;
        SettingsStore.Save(S);
        UpdateDrawerLock();
    }

    void UpdateDrawerLock()
    {
        DrawerLockButton.Content = S.DrawerLocked ? "" : ""; // pinned / pin
        DrawerLockButton.Foreground = S.DrawerLocked ? Res("AccentBrush") : Res("FgDim");
        DrawerLockButton.ToolTip = S.DrawerLocked
            ? L.T("Przypięty: panel zostaje otwarty przy przeciąganiu i klikaniu na tablicy. Kliknij, żeby odpiąć.")
            : L.T("Przypnij panel – zostaje otwarty");
    }

    void DrawerClose_Click(object sender, RoutedEventArgs e) => SetDrawer(false);

    void InitFeatures()
    {
        SetupBarIcons();
        BodyRoot.PreviewDragOver += EdgeScroll;
        BodyRoot.PreviewDrop += (_, _) => StopEdge();
        _edgeTimer.Tick += EdgeTick;
        UpdateDrawerLock();
        BacklogScroll.DragOver += (_, e) =>
        {
            if (_archiveTab) { AcceptDrop(e); HideDropLine(); }
            else OnDragOverTarget(BacklogList, e);
        };
        BacklogScroll.Drop += (_, e) =>
        {
            if (!_archiveTab) { OnDrop(null, BacklogList, e); return; }
            e.Handled = true; // dropped on the archive list: archive it
            if (DraggedTask(e) is { } t && !t.Archived) Dispatcher.BeginInvoke(() => Do(() => Store.Archive(t), after: () => ShowUndo(L.F("Zarchiwizowano: {0}", Short(t.Text)))));
        };
        // buttons need their own DragOver, otherwise the board's "not a target" handler refuses the drop
        foreach (var b in new[] { BacklogButton, ArchiveButton, BacklogTabButton, ArchiveTabButton }) b.DragOver += (_, e) => AcceptDrop(e);
        ArchiveButton.Drop += (_, e) => { e.Handled = true; if (DraggedTask(e) is { } t && !t.Archived) Dispatcher.BeginInvoke(() => Do(() => Store.Archive(t), after: () => ShowUndo(L.F("Zarchiwizowano: {0}", Short(t.Text))))); };
        BacklogButton.DragEnter += (_, _) => { if (S.BacklogMode == "drawer") SetDrawer(true); };
        BacklogButton.Drop += (_, e) => { e.Handled = true; if (DraggedTask(e) is { } t) Dispatcher.BeginInvoke(() => Do(() => ToBacklog(t))); };
        PreviewKeyDown += OnKey;
        // a Notion export dropped anywhere on the board opens the import
        BodyRoot.Drop += (_, e) =>
        {
            if (e.Handled || ExternalDrop.ImportFile(e.Data) is not { } file) return;
            e.Handled = true;
            Dispatcher.BeginInvoke(() => App.Instance.ImportNotion(file));
        };
        // drop a task on a tab: into the backlog / into the archive
        BacklogTabButton.Drop += (_, e) => { e.Handled = true; if (DraggedTask(e) is { } t) Dispatcher.BeginInvoke(() => Do(() => ToBacklog(t))); };
        ArchiveTabButton.Drop += (_, e) => { e.Handled = true; if (DraggedTask(e) is { } t && !t.Archived) Dispatcher.BeginInvoke(() => Do(() => Store.Archive(t), after: () => ShowUndo(L.F("Zarchiwizowano: {0}", Short(t.Text))))); };
        // forget a pressed row when the button goes up anywhere (else a later drag over it would start a drag)
        AddHandler(MouseLeftButtonUpEvent, new MouseButtonEventHandler((_, _) => _pressed = null), handledEventsToo: true);
        BodyRoot.SizeChanged += (_, _) =>
        {
            if (S.BacklogMode == "drawer") ApplyBacklogMode();
            SearchScroll.MaxHeight = Math.Max(120, BodyRoot.ActualHeight - 120);
        };
    }

    public void ShowMonth() => SetView(ViewMode.Month);
    public void ShowDay() => SetView(ViewMode.Day);

    /// <summary>Dev screenshots (--open notes): the day view with a sample note shown (not saved).</summary>
    public void DevNotes(string md, bool lineNumbers)
    {
        SetView(ViewMode.Day);
        var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        t.Tick += (_, _) => { t.Stop(); _dayView?.DevNotes(md, lineNumbers); };
        t.Start();
    }

    /// <summary>The period on screen: the day, the weeks, the month or the year.</summary>
    (DateTime From, DateTime To, string Name) VisiblePeriod() => _view switch
    {
        ViewMode.Year => (new DateTime(_year, 1, 1), new DateTime(_year, 12, 31), _year.ToString()),
        ViewMode.Timeline => (_timeline?.Visible.From ?? DateTime.Today, _timeline?.Visible.To ?? DateTime.Today, "timeline"),
        ViewMode.Report when _reportView is { } rv => (rv.From, rv.Month ? rv.From.AddMonths(1).AddDays(-1) : rv.From.AddDays(6), rv.Month ? rv.From.ToString("yyyy-MM") : $"T{WeekNo(rv.From)}-{rv.From.Year}"),
        ViewMode.Month => (_monthFirst, _monthFirst.AddMonths(1).AddDays(-1), _monthFirst.ToString("yyyy-MM")),
        ViewMode.Day => (_dayDate, _dayDate, DayKey(_dayDate)),
        _ => (FirstMonday, FirstMonday.AddDays(7 * WeekCount - 1), WeekCount == 1 ? $"T{WeekNo(FirstMonday)}-{FirstMonday.Year}" : $"T{WeekNo(FirstMonday)}-{WeekNo(FirstMonday.AddDays(7))}-{FirstMonday.Year}"),
    };

    /// <summary>The day a report starts from: today when it is on screen, otherwise the first day shown.</summary>
    DateTime ReportDay()
    {
        var (from, to, _) = VisiblePeriod();
        return DateTime.Today >= from && DateTime.Today <= to ? DateTime.Today : from;
    }

    TaskItem? DraggedTask(DragEventArgs e) =>
        e.Data.GetData(DragFormat) is string id ? Store.Find(id) : null;

    void AcceptDrop(DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DragFormat) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    static void ToBacklog(TaskItem t)
    {
        if (t.Archived) { t.Archived = false; t.ArchivedAt = null; }
        MoveToEnd(t, null);
    }

    /// <summary>Opens the side panel on the archive tab.</summary>
    public void ShowArchive()
    {
        _archiveTab = true;
        RevealBacklog();
    }

    void BacklogTab_Click(object sender, RoutedEventArgs e) { _archiveTab = false; BuildBacklog(); UpdateBacklogButton(); }
    void ArchiveTab_Click(object sender, RoutedEventArgs e) { _archiveTab = true; BuildBacklog(); UpdateBacklogButton(); }

    void EmptyArchive_Click(object sender, RoutedEventArgs e)
    {
        var all = Store.Data.Tasks.Where(t => t.Archived).ToList();
        if (all.Count == 0) return;
        if (MessageBox.Show(L.F("Przenieść {0} zarchiwizowanych zadań z warstwy „{1}” do kosza?\nZnikną z widoku roku; z kosza można je przywrócić przez 30 dni.", all.Count, App.LayerName(S.Layer)),
                "TaskWall", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        Do(() => { foreach (var t in all) Store.Discard(t); });
    }

    /// <summary>Called by App after Praca ⇄ Prywatne.</summary>
    public void OnLayerChanged()
    {
        _tagFilter = null;
        _addingKey = null;
        _progress.Clear();
        _scrollOffsets.Clear();
        SearchBox.Text = "";
        CloseSearch();
        Rebuild();
        Anim.Enter(_view == ViewMode.Year ? YearHost : _view == ViewMode.Timeline ? TimelineHost : _view == ViewMode.Report ? ReportHost : WeeksGrid, 0, 0, 240); // a fade (see SetView)
    }

    public void ShowSearch(string q)
    {
        OpenSearch();
        GlobalSearch.Text = q;
    }

    public void ShowTimeline() => SetView(ViewMode.Timeline);

    public void ShowYear()
    {
        _year = DateTime.Today.Year;
        SetView(ViewMode.Year);
    }

    // ---------- backlog ----------

    void BuildBacklog()
    {
        BacklogList.Children.Clear();
        var q = SearchBox.Text.Trim();
        SearchHint.Visibility = q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        int archived = Store.Data.Tasks.Count(t => t.Archived);
        ArchiveCount.Text = archived.ToString();
        foreach (var (btn, on) in new[] { (BacklogTabButton, !_archiveTab), (ArchiveTabButton, _archiveTab) })
        {
            btn.Background = on ? B(Th.Ink(0x22)) : Brushes.Transparent;
            btn.Opacity = on ? 1 : 0.7;
        }
        ImportButton.Visibility = _archiveTab ? Visibility.Collapsed : Visibility.Visible;
        EmptyArchiveButton.Visibility = _archiveTab && archived > 0 ? Visibility.Visible : Visibility.Collapsed;
        SearchHint.Text = _archiveTab ? L.T("Filtruj archiwum…") : L.T("Filtruj backlog…");
        BacklogCount.Text = Store.Data.Tasks.Count(t => t.IsBacklog && !t.Archived).ToString();
        if (_archiveTab) { BuildArchiveList(q); return; }

        var all = Store.Data.Tasks.Where(t => t.IsBacklog && !t.Archived).OrderBy(t => t.Order).ToList();

        var tagCounts = all.SelectMany(t => TaskItem.Tags(t.Text, out _).Distinct()).GroupBy(x => x).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).ToList();
        if (_tagFilter != null && tagCounts.All(g => g.Key != _tagFilter)) _tagFilter = null;
        // filters: category · priority · status (dropdowns with counts – a team's Notion has dozens of categories)
        TagChips.Children.Clear();
        var statusCounts = all.Where(t => !string.IsNullOrEmpty(t.Status)).GroupBy(t => t.Status!).OrderByDescending(g => g.Count()).ToList();
        var prioCounts = all.Where(t => !string.IsNullOrEmpty(t.Priority)).GroupBy(t => t.Priority!).OrderBy(g => PriorityRank(g.Key)).ThenBy(g => g.Key).ToList();
        if (_statusFilter != null && statusCounts.All(g => g.Key != _statusFilter)) _statusFilter = null;
        var sourceCounts = all.Where(t => t.NotionSource != null).GroupBy(t => t.NotionSource!).OrderBy(g => g.Key).ToList();
        if (_sourceFilter != null && sourceCounts.All(g => g.Key != _sourceFilter)) _sourceFilter = null;
        if (_prioFilter != null && _prioFilter != NoPriority && prioCounts.All(g => g.Key != _prioFilter)) _prioFilter = null;
        void Filter(string label, string? current, IEnumerable<(string Value, string Text)> options, Action<string?> set)
        {
            var box = new ComboBox { MinWidth = 120, Margin = new Thickness(0, 0, 6, 4), ToolTip = label };
            box.Items.Add(new ComboBoxItem { Content = label + ": " + L.T("wszystkie"), Tag = null });
            foreach (var (value, text) in options) box.Items.Add(new ComboBoxItem { Content = text, Tag = value });
            box.SelectedItem = box.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string?)i.Tag == current) ?? box.Items[0];
            box.SelectionChanged += (_, _) => { set((box.SelectedItem as ComboBoxItem)?.Tag as string); _backlogShown = 200; Dispatcher.BeginInvoke(BuildBacklog); };
            TagChips.Children.Add(box);
        }
        if (sourceCounts.Count > 1 || (sourceCounts.Count == 1 && sourceCounts[0].Count() < all.Count))
            Filter(L.T("Projekt"), _sourceFilter, sourceCounts.Select(g => (g.Key, $"{g.Key}  ({g.Count()})")), v => _sourceFilter = v);
        if (tagCounts.Count > 0)
            Filter(L.T("Kategoria"), _tagFilter, tagCounts.Select(g => (g.Key, $"{(g.Key == TaskItem.MeetingTag ? "Meeting" : Store.CategoryFor(g.Key)?.Name ?? g.Key)}  ({g.Count()})")), v => _tagFilter = v);
        if (prioCounts.Count > 0)
            Filter(L.T("Priorytet"), _prioFilter, prioCounts.Select(g => (g.Key, $"{PriorityShown(g.Key)}  ({g.Count()})"))
                .Append((NoPriority, $"{L.T("bez priorytetu")}  ({all.Count(t => string.IsNullOrEmpty(t.Priority))})")), v => _prioFilter = v);
        if (statusCounts.Count > 0)
            Filter(L.T("Status"), _statusFilter, statusCounts.Select(g => (g.Key, $"{g.Key}  ({g.Count()})")), v => _statusFilter = v);
        if (_tagFilter != null || _prioFilter != null || _statusFilter != null || _sourceFilter != null)
        {
            var clear = new Button { Style = (Style)FindResource("LinkButton"), Content = L.T("wyczyść filtry"), FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 4) };
            clear.Click += (_, _) => { _tagFilter = _prioFilter = _statusFilter = _sourceFilter = null; BuildBacklog(); };
            TagChips.Children.Add(clear);
        }
        TagChips.Visibility = TagChips.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        var shown = all.Where(t =>
            (_tagFilter == null || TaskItem.Tags(t.Text, out _).Contains(_tagFilter)) &&
            (_statusFilter == null || t.Status == _statusFilter) &&
            (_sourceFilter == null || t.NotionSource == _sourceFilter) &&
            (_prioFilter == null || (_prioFilter == NoPriority ? string.IsNullOrEmpty(t.Priority) : t.Priority == _prioFilter)) &&
            (q.Length == 0 || Matches(t.Text, q) || Matches(t.Status, q) || Matches(t.Priority, q))).ToList();

        BacklogCount.Text = shown.Count == all.Count ? all.Count.ToString() : $"{shown.Count}/{all.Count}";
        // thousands of rows would freeze the drawer: the first ones, then "show more"
        foreach (var (t, depth) in Nest(shown.Take(_backlogShown))) BacklogList.Children.Add(BuildTaskRow(t, true, depth: depth));
        if (all.Count == 0) // an empty backlog says what it is for
            BacklogList.Children.Add(new TextBlock
            {
                Text = L.T("Backlog jest pusty. Trafiają tu zadania bez dnia – z Notion albo wpisane poniżej. Komendy działają też tutaj, np. „jutro Raport 2h #art” od razu planuje zadanie."),
                TextWrapping = TextWrapping.Wrap, Foreground = Res("FgFaint"), FontSize = 11.5, Margin = new Thickness(2, 6, 6, 8),
            });
        if (shown.Count > _backlogShown)
        {
            var moreRows = new Button { Style = (Style)FindResource("BarButton"), Content = L.F("POKAŻ KOLEJNE ({0} z {1})", Math.Min(200, shown.Count - _backlogShown), shown.Count - _backlogShown), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 4) };
            moreRows.Click += (_, _) => { _backlogShown += 200; BuildBacklog(); };
            BacklogList.Children.Add(moreRows);
        }
        BacklogList.Children.Add(BuildAddRow(BacklogKey, null));
        if (all.Count == 0)
            BacklogList.Children.Add(new TextBlock
            {
                Text = L.T("Backlog jest pusty. Zaimportuj zadania z Notion (eksport CSV albo ZIP) albo dodaj własne. Zadania przeciągaj stąd na konkretne dni."),
                TextWrapping = TextWrapping.Wrap,
                Foreground = Res("FgFaint"),
                FontSize = 11.5,
                Margin = new Thickness(2, 10, 6, 0),
            });
        _panels[BacklogKey] = BacklogList;
    }

    /// <summary>Archive tab: newest first; drag a row onto a day (or the Backlog tab) to restore it.</summary>
    bool _binView;

    /// <summary>"Archiwum · Kosz (n)" switch at the top of the archive tab.</summary>
    void AddBinSwitch()
    {
        int n = Store.BinItems.Count();
        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        TextBlock Tab(string label, bool on, Action click)
        {
            var tb = new TextBlock
            {
                Text = label, FontSize = 11, FontWeight = on ? FontWeights.Bold : FontWeights.Normal, Cursor = Cursors.Hand,
                Foreground = on ? Res("Fg") : Res("FgDim"), Margin = new Thickness(0, 0, 14, 0),
            };
            tb.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
            return tb;
        }
        var tabs = new StackPanel { Orientation = Orientation.Horizontal };
        tabs.Children.Add(Tab(L.T("Zarchiwizowane"), !_binView, () => { _binView = false; BuildBacklog(); }));
        tabs.Children.Add(Tab(L.F("Kosz ({0})", n), _binView, () => { _binView = true; BuildBacklog(); }));
        if (_binView && n > 0)
        {
            var empty = Tab(L.T("Opróżnij kosz"), false, () =>
            {
                if (MessageBox.Show(L.F("Usunąć na zawsze {0} zadań z kosza?", n), "TaskWall", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
                Store.EmptyBin();
                BuildBacklog();
            });
            empty.Margin = new Thickness(0);
            DockPanel.SetDock(empty, Dock.Right);
            bar.Children.Add(empty);
        }
        bar.Children.Add(tabs);
        BacklogList.Children.Add(bar);
    }

    void BuildBinList(string q)
    {
        var list = Store.BinItems.Where(e => q.Length == 0 || Matches(e.Task.Text, q)).OrderByDescending(e => e.Deleted).ToList();
        foreach (var e in list)
        {
            var row = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(4, 3, 1, 3), Margin = new Thickness(-4, 0, 0, 1) };
            Anim.HoverBackground(row, Colors.Transparent, Th.Ink(0x16));
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = e.Task.Text, TextWrapping = TextWrapping.Wrap, Foreground = Res("FgDim"), FontSize = S.FontSize });
            int left = Math.Max(0, BoardStore.BinDays - (int)(DateTime.UtcNow - e.Deleted).TotalDays);
            sp.Children.Add(new TextBlock
            {
                Text = L.F("usunięte {0} · zostanie jeszcze {1} dni", e.Deleted.ToLocalTime().ToString("d MMM, HH:mm", Pl), left),
                FontSize = 10.5, Foreground = Res("FgFaint"), Margin = new Thickness(0, 2, 0, 1),
            });
            g.Children.Add(sp);
            var restore = new Button { Style = (Style)FindResource("LinkButton"), Content = L.T("Przywróć"), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Top, Padding = new Thickness(6, 2, 6, 2) };
            var entry = e;
            restore.Click += (_, _) => Do(() => { Store.RestoreFromBin(entry); _flashId = entry.Task.Id; });
            Grid.SetColumn(restore, 1);
            g.Children.Add(restore);
            row.Child = g;
            BacklogList.Children.Add(row);
        }
        if (list.Count == 0)
            BacklogList.Children.Add(new TextBlock
            {
                Text = q.Length > 0 ? L.T("Nic nie znaleziono.") : L.F("Kosz jest pusty. Usunięte zadania można tu przywrócić przez {0} dni.", BoardStore.BinDays),
                TextWrapping = TextWrapping.Wrap, Foreground = Res("FgFaint"), FontSize = 11.5, Margin = new Thickness(2, 10, 6, 0),
            });
    }

    void BuildArchiveList(string q)
    {
        TagChips.Visibility = Visibility.Collapsed;
        AddBinSwitch();
        if (_binView) { BuildBinList(q); return; }
        var list = Store.Data.Tasks.Where(t => t.Archived && (q.Length == 0 || Matches(t.Text, q)))
            .OrderByDescending(t => t.ArchivedAt ?? t.Modified).Take(300).ToList();
        string? lastGroup = null;
        foreach (var t in list)
        {
            var when = (t.ArchivedAt ?? t.Modified).ToLocalTime();
            var group = when.Date == DateTime.Today ? L.T("Dziś") : when.Date == DateTime.Today.AddDays(-1) ? L.T("Wczoraj") : Pl.TextInfo.ToTitleCase(when.ToString("MMMM yyyy", Pl));
            if (group != lastGroup)
            {
                BacklogList.Children.Add(new TextBlock { Text = group, FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = Res("FgFaint"), Margin = new Thickness(0, lastGroup == null ? 2 : 10, 0, 4) });
                lastGroup = group;
            }
            BacklogList.Children.Add(BuildArchiveRow(t));
        }
        if (list.Count == 0)
            BacklogList.Children.Add(new TextBlock
            {
                Text = q.Length > 0 ? L.T("Nic nie znaleziono.") : L.T("Archiwum jest puste. Trafiają tu zadania z ✕, środkowego przycisku myszy i „Wyczyść zrobione”."),
                TextWrapping = TextWrapping.Wrap, Foreground = Res("FgFaint"), FontSize = 11.5, Margin = new Thickness(2, 10, 6, 0),
            });
    }

    /// <summary>Archive row: same layout as a backlog row (circle, text, meta line), in one neutral grey.</summary>
    FrameworkElement BuildArchiveRow(TaskItem t)
    {
        var neutral = Color.FromRgb(0x9A, 0xA1, 0xB2);
        var row = new Border { Tag = t, CornerRadius = new CornerRadius(6), Padding = new Thickness(4, 3, 1, 3), Margin = new Thickness(-4, 0, 0, 1) };
        Anim.HoverBackground(row, Colors.Transparent, Th.Ink(0x16));
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var circle = new Border
        {
            Width = 14, Height = 14, CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(1.3),
            BorderBrush = B(A(neutral, 0xB0)), Background = t.Done ? B(A(neutral, 0x90)) : Brushes.Transparent,
            Margin = new Thickness(0, Math.Max(0, (S.FontSize * 1.33 - 14) / 2), 8, 0), VerticalAlignment = VerticalAlignment.Top,
        };
        if (t.Done)
            circle.Child = new TextBlock { Text = "\uE73E", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 8.5, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        g.Children.Add(circle);

        var sp = new StackPanel();
        Grid.SetColumn(sp, 1);
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Res("Fg"), FontSize = S.FontSize };
        var tags = TaskItem.Tags(t.Text, out var rest);
        foreach (var tag in tags)
            text.Inlines.Add(new InlineUIContainer(new Border
            {
                CornerRadius = new CornerRadius(4), Padding = new Thickness(4, 0, 4, 1), Margin = new Thickness(0, 0, 5, 0), Background = B(A(neutral, 0x2E)),
                Child = new TextBlock { Text = tag == TaskItem.MeetingTag ? "Meeting" : tag, FontSize = Math.Max(8.5, S.FontSize - 3), FontWeight = FontWeights.Bold, Foreground = Tx(neutral) },
            }) { BaselineAlignment = BaselineAlignment.Center });
        text.Inlines.Add(new Run(tags.Count > 0 ? rest : t.Text));
        if (t.Done) { text.TextDecorations = TextDecorations.Strikethrough; text.Opacity = 0.75; }
        sp.Children.Add(text);
        var where = t.Day == null ? L.T("z backlogu") : ParseKey(t.Day).ToString("ddd, d MMM yyyy", Pl);
        var meta = new WrapPanel { Margin = new Thickness(0, 3, 0, 1) };
        meta.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 0, 5, 1), Margin = new Thickness(0, 0, 7, 0), Background = B(A(neutral, 0x40)),
            Child = new TextBlock { Text = t.Done ? L.T("zrobione") : L.T("niezrobione"), FontSize = 10.5, Foreground = Res("Fg") },
        });
        meta.Children.Add(new TextBlock { Text = where, FontSize = 10.5, Foreground = Res("FgFaint"), VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(meta);
        g.Children.Add(sp);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Hidden };
        Grid.SetColumn(buttons, 2);
        Button Icon(string glyph, string tip, Action a)
        {
            var b = new Button { Style = (Style)FindResource("IconButton"), Content = glyph, FontSize = 10, Padding = new Thickness(5, 3, 5, 3), ToolTip = tip };
            AutomationProperties.SetName(b, tip); // icon-only: screen readers read the tool tip, not the glyph
            b.Click += (_, _) => a();
            return b;
        }
        buttons.Children.Add(Icon("\uE7A7", L.T("Przywróć na swoje miejsce"), () => Do(() => Store.Unarchive(Store.Materialize(t)))));
        buttons.Children.Add(Icon("\uE74D", L.T("Usuń do kosza (30 dni)"), () => DeleteForGood(t, row)));
        g.Children.Add(buttons);
        row.Child = g;
        row.MouseEnter += (_, _) => buttons.Visibility = Visibility.Visible;
        row.MouseLeave += (_, _) => buttons.Visibility = Visibility.Hidden;
        row.MouseLeftButtonDown += (_, e) => { _pressed = t; _pressPoint = e.GetPosition(this); };
        row.MouseMove += (_, e) =>
        {
            if (_pressed != t || e.LeftButton != MouseButtonState.Pressed) return;
            var d = e.GetPosition(this) - _pressPoint;
            if (Math.Abs(d.X) + Math.Abs(d.Y) < 5) return;
            _pressed = null;
            StartDrag(t, row);
        };
        row.ToolTip = L.T("Przeciągnij na dzień albo na BACKLOG, żeby przywrócić");
        if (_flashId == t.Id) Flash(row);
        return row;
    }
    /// <summary>BACKLOG (n) and ARCHIWUM (n): highlighted while their tab is showing.</summary>
    void UpdateBacklogButton()
    {
        int n = Store.Data.Tasks.Count(t => t.IsBacklog && !t.Archived);
        int a = Store.Data.Tasks.Count(t => t.Archived);
        bool shown = S.BacklogMode == "drawer" ? _drawerOpen : _pinnedVisible;
        if (_backlogCount != null) _backlogCount.Text = n > 999 ? "999+" : n.ToString();
        if (_archiveCount != null) _archiveCount.Text = a > 999 ? "999+" : a.ToString();
        BacklogButton.ToolTip = L.F("Backlog: {0} zadań", n);
        ArchiveButton.ToolTip = L.F("Archiwum: {0} zadań (upuść tu zadanie, żeby je zarchiwizować)", a);
        foreach (var (btn, on) in new[] { (BacklogButton, shown && !_archiveTab), (ArchiveButton, shown && _archiveTab) })
        {
            btn.Background = on ? B(Th.Ink(0x26)) : Brushes.Transparent;
            btn.Foreground = on ? Res("Fg") : Res("FgDim");
        }
    }

    /// <summary>Opens the panel on a tab; clicking the button of the tab already showing closes it.</summary>
    void TogglePanel(bool archive)
    {
        bool shown = S.BacklogMode == "drawer" ? _drawerOpen : _pinnedVisible;
        if (shown && _archiveTab == archive)
        {
            if (S.BacklogMode == "drawer") SetDrawer(false);
            else { _pinnedVisible = false; Rebuild(); }
            return;
        }
        _archiveTab = archive;
        if (S.BacklogMode == "drawer") { BuildBacklog(); SetDrawer(true); }
        else { _pinnedVisible = true; Rebuild(); }
        UpdateBacklogButton();
    }

    void ToggleArchive_Click(object sender, RoutedEventArgs e) => TogglePanel(archive: true);

    public void RevealBacklog()
    {
        if (S.BacklogMode == "drawer") SetDrawer(true);
        else _pinnedVisible = true;
        Rebuild();
    }

    /// <summary>Drawer covers exactly the last two day columns (Saturday + Sunday) up to the right edge.</summary>
    double DrawerWidth()
    {
        double area = BoardArea.ActualWidth;
        if (area <= 0) return S.BacklogWidth;
        int days = Weekends ? 7 : 5;
        var m = BoardArea.Margin;
        return area / days * 2 + m.Right + 4;
    }

    void ApplyBacklogMode()
    {
        if (S.BacklogMode == "drawer")
        {
            BacklogColumn.Width = new GridLength(0);
            Grid.SetColumn(BacklogPanel, 0);
            Grid.SetColumnSpan(BacklogPanel, 2);
            BacklogPanel.HorizontalAlignment = HorizontalAlignment.Right;
            BacklogPanel.Width = DrawerWidth();
            Panel.SetZIndex(BacklogPanel, 10);
            // the board's own tint over the frosted strip (opaque when Wygląd → Tło is solid, like the board): no wallpaper through it
            BacklogSurface.SetResourceReference(Border.BackgroundProperty, "GlassTint");
            BacklogSurface.BorderBrush = B(Th.Ink(0x30));
            if (!_drawerOpen && !DrawerShift.HasAnimatedProperties) DrawerShift.X = DrawerWidth() + 30;
            BacklogPanel.Visibility = _drawerOpen || DrawerShift.HasAnimatedProperties ? Visibility.Visible : Visibility.Collapsed;
            UpdateDrawerGlass();
            DrawerShadow.Visibility = Visibility.Visible;
            DrawerCloseButton.Visibility = Visibility.Visible;
        }
        else
        {
            DrawerShadow.Visibility = Visibility.Collapsed;
            DrawerCloseButton.Visibility = Visibility.Collapsed;
            BacklogColumn.Width = new GridLength(_pinnedVisible ? S.BacklogWidth : 0);
            Grid.SetColumn(BacklogPanel, 1);
            Grid.SetColumnSpan(BacklogPanel, 1);
            BacklogPanel.HorizontalAlignment = HorizontalAlignment.Stretch;
            BacklogPanel.Width = double.NaN;
            Panel.SetZIndex(BacklogPanel, 0);
            DrawerShift.BeginAnimation(TranslateTransform.XProperty, null);
            DrawerShift.X = 0;
            DrawerGlass.Background = null;
            BacklogSurface.ClearValue(Border.BackgroundProperty);
            BacklogSurface.Background = B(Th.Ink(0x08));
            BacklogSurface.BorderBrush = Res("Line");
            BacklogPanel.Visibility = _pinnedVisible ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>The drawer shows the same frosted wallpaper as the window behind it (right-hand strip).</summary>
    public void UpdateDrawerGlass()
    {
        // solid background (no transparency): the drawer is solid too – no wallpaper under it
        if (S.BacklogMode != "drawer" || S.Opaque || GlassBrush?.ImageSource is not { } img || ActualWidth <= 0) { DrawerGlass.Background = null; return; }
        double frac = Math.Min(1, DrawerWidth() * S.UiScale / ActualWidth);
        DrawerGlass.Background = new ImageBrush(img)
        {
            ViewboxUnits = BrushMappingMode.RelativeToBoundingBox,
            Viewbox = new Rect(1 - frac, 0, frac, 1),
            Stretch = Stretch.Fill,
        };
    }

    void SetDrawer(bool open)
    {
        if (S.BacklogMode != "drawer" || _drawerOpen == open) return;
        _drawerOpen = open;
        if (open && _backlogStale) { _backlogStale = false; BuildBacklog(); }
        BacklogPanel.Visibility = Visibility.Visible;
        double hidden = DrawerWidth() + 30;
        double from = DrawerShift.HasAnimatedProperties ? DrawerShift.X : open ? hidden : 0; // reversing mid-slide continues smoothly
        Anim.Slide(BacklogPanel, from, open ? 0 : hidden, 300, () =>
        {
            DrawerShift.BeginAnimation(TranslateTransform.XProperty, null);
            DrawerShift.X = _drawerOpen ? 0 : hidden;
            if (!_drawerOpen) BacklogPanel.Visibility = Visibility.Collapsed;
        });
        UpdateBacklogButton();
    }

    void BodyRoot_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject src) return;
        if (_drawerOpen && !S.DrawerLocked && !IsInside(src, BacklogPanel) && !IsInside(src, BacklogButton)) SetDrawer(false);
        if (SearchPanel.Visibility == Visibility.Visible && !IsInside(src, SearchPanel) && !IsInside(src, SearchButton)) CloseSearch();
    }

    static bool IsInside(DependencyObject? d, DependencyObject container)
    {
        for (; d != null; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (ReferenceEquals(d, container)) return true;
        return false;
    }

    // ---------- task context menu ----------

    /// <param name="dayKey">An earlier day of a multi-day task the menu was opened on: that day's own state comes first.</param>
    ContextMenu BuildMenu(TaskItem t, StackPanel? content, TextBlock? text, FrameworkElement row, string? dayKey = null)
    {
        // order: status and priority (one click, no sub-menus) · edit · when · details · archive / delete
        var menu = new ContextMenu();
        MenuItem Item(string header, Action action, bool enabled = true, string? value = null)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled, InputGestureText = value ?? "" };
            mi.Click += (_, _) => action();
            return mi;
        }

        // ----- an earlier day of the task: its state that day (the history, put right by hand) -----
        if (dayKey != null && t.Day != null && string.CompareOrdinal(dayKey, t.Day) < 0)
            menu.Items.Add(ChipRow(menu, L.F("Stan w dniu {0}", ParseKey(dayKey).ToString("ddd d MMM", Pl)),
                StateChips(t, dayKey, t.DayStates?.GetValueOrDefault(dayKey) ?? "started", onlyThatDay: true)));
        // ----- status: the five states of the bar -----
        menu.Items.Add(ChipRow(menu, L.T("Status"), new[]
        {
            new MenuChip(L.T("Do zrobienia"), !t.Done && !t.IsHold && !t.IsStarted, TaskMarks.StateColor(t, "todo"), () => SetState(t, TaskState.Todo)),
            new MenuChip(L.T("W trakcie"), !t.IsHold && t.IsStarted && !t.IsReview && !t.IsTesting, TaskMarks.InProgressOrange, () => SetState(t, TaskState.Started)),
            new MenuChip(L.T("Review"), !t.IsHold && t.IsReview, TaskMarks.ReviewViolet, () => SetState(t, TaskState.Review)),
            new MenuChip(L.T("Testy"), !t.IsHold && t.IsTesting, TaskMarks.TestsTeal, () => SetState(t, TaskState.Tests)),
            new MenuChip(L.T("Zrobione"), t.Done, TaskMarks.DoneGreen, () => SetState(t, TaskState.Done)),
            new MenuChip("Hold", t.IsHold, TaskMarks.HoldRed, () => SetState(t, t.IsHold ? WorkState(t) : TaskState.Hold)), // blocked: on top of the state, a second click releases
        }));
        // ----- priority (own tasks too; Notion tasks get theirs back from Notion on the next sync) -----
        var prios = new List<MenuChip> { new("—", string.IsNullOrEmpty(t.Priority), null, () => SetPriority(t, null)) };
        foreach (var level in new[] { 1, 2, 3 })
        {
            var name = SmartAdd.PriorityName(level);
            prios.Add(new MenuChip(new string('!', level) + "  " + name, string.Equals(t.Priority, name, StringComparison.OrdinalIgnoreCase), PriorityColor(name), () => SetPriority(t, name)));
        }
        menu.Items.Add(ChipRow(menu, L.T("Priorytet"), prios));
        if (t.Day != null && !t.IsVirtual) menu.Items.Add(StateSinceMenu(menu, t)); // a state change forgotten on an earlier day
        menu.Items.Add(new Separator());

        // ----- edit -----
        if (t.HasLink) menu.Items.Add(Item(L.T("Otwórz w Notion"), () => OpenLink(t)));
        menu.Items.Add(Item(t.HasLink ? L.T("Edytuj tekst") : L.T("Edytuj"), () => EditSomewhere(t, content, text)));
        bool hasList = t.Checklist is { Count: > 0 };
        menu.Items.Add(Item(hasList ? (_expanded.Contains(t.Id) ? L.T("Zwiń podzadania") : L.T("Pokaż podzadania")) : L.T("Dodaj podzadania"), () =>
        {
            if (hasList && _expanded.Contains(t.Id)) _expanded.Remove(t.Id);
            else { _expanded.Add(t.Id); if (!hasList) _checkAddFor = t.Id; }
            Rebuild();
        }, value: hasList ? $"{t.Checklist!.Count(x => x.Done)}/{t.Checklist!.Count}" : null));
        if (hasList)
            menu.Items.Add(Item(L.F("Usuń podzadania ({0})", t.Checklist!.Count), () =>
            {
                _expanded.Remove(t.Id);
                Do(() => { var real = Store.Materialize(t); real.Checklist = null; Store.Changed(real); });
            }));
        // the work timer (optional): measured time on the task, shown under its name and in the reports
        if (!t.IsVirtual && !t.Done)
            menu.Items.Add(t.IsTracking
                ? Item(L.T("⏹ Zatrzymaj licznik czasu"), () => Do(() => Store.StopTracking(Store.Materialize(t))), value: Duration(t.TrackedNow))
                : Item(L.T("⏵ Mierz czas pracy"), () => Do(() =>
                {
                    // one timer at a time across the accounts too
                    foreach (var (_, other) in App.OpenStores()) if (!ReferenceEquals(other, Store)) foreach (var x in other.Data.Tasks.Where(x => x.IsTracking).ToList()) other.StopTracking(x);
                    Store.StartTracking(Store.Materialize(t));
                }), value: t.TrackedMinutes > 0 ? Duration(t.TrackedMinutes) : null));
        if (t.TrackedMinutes > 0 && !t.IsTracking)
            menu.Items.Add(Item(L.T("Wyzeruj zmierzony czas"), () => Do(() => { var real = Store.Materialize(t); real.TrackedMinutes = 0; Store.Changed(real); })));
        menu.Items.Add(Item(L.T("Duplikuj"), () =>
        {
            var copy = t.Clone();
            copy.Id = Guid.NewGuid().ToString("N");
            copy.IsVirtual = false;
            copy.RuleId = copy.RuleDay = null;
            copy.NotionId = null; // re-imports keep updating only the original
            copy.Order = t.Order + 0.001;
            // a fresh copy: no time measured, not started, no days worked yet
            copy.TrackStart = null;
            copy.TrackedMinutes = 0;
            copy.Done = false;
            copy.Started = null;
            copy.WorkedDays = null;
            copy.Review = copy.Testing = copy.Hold = null;
            copy.DayStates = null;
            _justAdded = copy.Id;
            Do(() => Store.Add(copy));
        }));
        menu.Items.Add(new Separator());

        // ----- when -----
        var todayKey = DayKey(DateTime.Today);
        if (t.Day != todayKey) menu.Items.Add(Item(L.T("Przenieś na dziś"), () => Do(() => MoveToEnd(t, todayKey))));
        var move = new MenuItem { Header = L.T("Przenieś do") };
        if (!t.IsBacklog) move.Items.Add(Item("Backlog", () => Do(() => MoveToEnd(t, null))));
        if (t.Day != null)
            move.Items.Add(Item(L.T("Ten sam dzień za tydzień"), () => Do(() => MoveToEnd(t, DayKey(ParseKey(t.Day).AddDays(7))))));
        move.Items.Add(new Separator());
        var first = IsWeekView ? FirstMonday : Monday(DateTime.Today);
        int span = IsWeekView ? 7 * WeekCount : 14;
        for (int i = 0; i < span; i++)
        {
            var date = first.AddDays(i);
            if (!Weekends && IsWeekend(date)) continue;
            var key = DayKey(date);
            var label = date.ToString("dddd, d MMM", Pl);
            if (date == DateTime.Today) label += "  " + L.T("(dziś)");
            move.Items.Add(Item(label, () => Do(() => MoveToEnd(t, key)), key != t.Day));
        }
        menu.Items.Add(move);
        if (t.Day != null)
        {
            menu.Items.Add(StartedMenu(t));
            menu.Items.Add(PlannedMenu(t));
            menu.Items.Add(RepeatMenu(t, content, text));
        }
        if (t.Time != null)
            menu.Items.Add(Item(L.F("Usuń godziny ({0})", t.End != null ? $"{t.Time}–{t.End}" : t.Time), () => Do(() => { var real = Store.Materialize(t); real.Time = real.End = null; Store.Changed(real); })));
        menu.Items.Add(new Separator());

        // ----- details -----
        var est = new MenuItem { Header = L.T("Estymacja"), InputGestureText = t.Estimate is > 0 ? Est(t.Estimate.Value) : "" };
        foreach (var h in new double?[] { null, 0.25, 0.5, 1, 2, 3, 4, 6, 8, 16, 24, 32, 40 })
        {
            var label = h == null ? L.T("Brak") : Est(h.Value, longForm: true);
            est.Items.Add(Item((t.Estimate == h ? "✓  " : "     ") + label, () => SetEstimate(t, h)));
        }
        est.Items.Add(new Separator());
        bool custom = t.Estimate is { } ce && !new[] { 0.25, 0.5, 1, 2, 3, 4, 6, 8, 16, 24, 32, 40 }.Contains(ce);
        est.Items.Add(Item((custom ? "✓  " : "     ") + L.T("Inna…") + (custom ? $"  ({Est(t.Estimate!.Value, true)})" : ""), () =>
        {
            var answer = AskWindow.Ask(L.T("Estymacja"), L.T("Czas zadania, np. 45min, 1,5h, 1h30, 2d (dzień = 8 h):"),
                t.Estimate is { } cur ? Est(cur) : "", s => s.Trim().Length == 0 || ParseEstimate(s) != null ? "" : L.T("Nie rozpoznano – np. 45min, 2h, 3d"));
            if (answer != null && ParseEstimate(answer) is { } v) SetEstimate(t, v);
        }));
        menu.Items.Add(est);

        // project (FoA / Tuathan / Evershade …): own tasks by hand or "@FoA"; a Notion task belongs to its database
        var projects = S.AccountFor(S.Layer).Projects.ToList();
        if (projects.Count > 0)
        {
            // always editable (also older tasks imported before projects existed); a Notion task still in its database's
            // results gets that database's project back on the next sync
            var proj = new MenuItem { Header = L.T("Projekt"), InputGestureText = t.NotionSource ?? "" };
            if (t.NotionId != null) proj.ToolTip = L.T("Zadanie z Notion: synchronizacja ustawia projekt jego bazy (dopóki zadanie jest w jej wynikach)");
            foreach (var pr in projects.Append(null))
            {
                var name = pr?.Name;
                var mi = Item((string.Equals(t.NotionSource, name, StringComparison.OrdinalIgnoreCase) ? "✓  " : "     ") + (name ?? L.T("Brak")), () => Do(() =>
                {
                    var real = Store.Materialize(t);
                    real.NotionSource = name;
                    Store.Changed(real);
                }), value: name != null ? "@" + name : null);
                if (pr != null) mi.Icon = new System.Windows.Shapes.Rectangle { Width = 9, Height = 9, RadiusX = 2, RadiusY = 2, Fill = B(ParseColor(pr.Color)) };
                proj.Items.Add(mi);
            }
            menu.Items.Add(proj);
        }

        var tags = TaskItem.Tags(t.Text, out _);
        var cats = new MenuItem { Header = L.T("Kategoria"), InputGestureText = string.Join(", ", tags.Select(x => Store.CategoryFor(x)?.Name ?? x)) };
        foreach (var c in Store.Categories)
        {
            bool has = tags.Contains(c.Key);
            var mi = Item(c.Name, () => Do(() =>
            {
                var real = Store.Materialize(t);
                real.Text = ToggleCategory(real.Text, c.Name);
                Store.Changed(real);
            }), value: has ? "✓" : null);
            try { mi.Icon = new System.Windows.Shapes.Ellipse { Width = 9, Height = 9, Fill = B((Color)ColorConverter.ConvertFromString(c.Color)) }; } catch { }
            cats.Items.Add(mi);
        }
        cats.Items.Add(new Separator());
        cats.Items.Add(Item(L.T("Edytuj kategorie…"), () => App.Instance.ShowSettings()));
        menu.Items.Add(cats);
        menu.Items.Add(new Separator());

        // ----- archive / delete -----
        menu.Items.Add(Item(t.IsVirtual ? L.T("Pomiń to wystąpienie") : L.T("Archiwizuj"), () => ArchiveRow(t, row)));
        if (!t.IsVirtual)
        {
            var del = Item(L.T("Usuń"), () => DeleteForGood(t, row), value: L.T("kosz, 30 dni"));
            del.Foreground = Tx(Color.FromRgb(0xF2, 0x6D, 0x6D));
            menu.Items.Add(del);
        }
        return menu;
    }

    MenuItem RepeatMenu(TaskItem t, StackPanel? content, TextBlock? text)
    {
        MenuItem Item(string header, Action action)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += (_, _) => action();
            return mi;
        }
        var rule = Store.Rule(t.RuleId);
        var rep = new MenuItem { Header = L.T("Powtarzaj"), InputGestureText = rule?.Summary ?? "" };
        rep.Items.Add(Item(rule != null ? L.T("Zmień powtarzanie…") : L.T("Powtarzaj…  (co N, wybrane dni, okres od–do)"), () => RepeatWindow.ForTask(Store, t)));
        rep.Items.Add(new Separator());
        foreach (var (code, label) in RecurringRule.Patterns)
        {
            var d = ParseKey(t.Day!);
            var detail = code switch
            {
                "weekly" or "biweekly" => $" ({d.ToString("dddd", Pl)})",
                "monthly" => " " + L.F("({0}. dnia)", d.Day),
                _ => "",
            };
            rep.Items.Add(Item((rule?.Pattern == code ? "✓  " : "     ") + label + detail, () => Do(() =>
            {
                if (rule != null) { rule.Pattern = code; rule.Interval = 1; rule.Weekdays = null; rule.Start = t.RuleDay ?? t.Day!; Store.Changed(rule); return; }
                var real = Store.Materialize(t);
                var r = new RecurringRule { Text = real.Text, Pattern = code, Start = real.Day!, Estimate = real.Estimate, Order = real.Order };
                Store.AddRule(r);
                real.RuleId = r.Id;
                real.RuleDay = real.Day;
                Store.Changed(real);
            })));
        }
        if (rule != null)
        {
            rep.Items.Add(new Separator());
            rep.Items.Add(Item(L.T("Zmień nazwę serii"), () => EditSomewhere(t, content, text, series: true)));
            rep.Items.Add(Item(L.T("Zakończ serię na tym dniu"), () => Do(() => { rule.End = t.RuleDay ?? t.Day; Store.Changed(rule); })));
            rep.Items.Add(Item(L.T("Usuń serię (wykonane zostają)"), () => Do(() => { rule.Deleted = true; Store.Changed(rule); })));
        }
        return rep;
    }

    void SetPriority(TaskItem t, string? value) => Do(() => { var real = Store.Materialize(t); real.Priority = value; Store.Changed(real); });
    void SetEstimate(TaskItem t, double? hours) => Do(() =>
    {
        var real = Store.Materialize(t);
        var old = real.Estimate;
        real.Estimate = hours;
        ApplyAutoPlan(real, real.Day, old); // more than 8 h: planned over the next workdays
        Store.Changed(real);
    });

    sealed record MenuChip(string Text, bool Selected, Color? Color, Action Click);

    /// <summary>A row of one-click choices inside a context menu (status, priority) – no sub-menu to open.</summary>
    static MenuItem ChipRow(ContextMenu menu, string caption, IEnumerable<MenuChip> chips)
    {
        var panel = new StackPanel { Margin = new Thickness(8, 4, 8, 4) };
        panel.Children.Add(new TextBlock { Text = L.Up(caption), FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = Res("FgFaint"), Margin = new Thickness(2, 0, 0, 4) });
        var wrap = new WrapPanel();
        foreach (var c in chips)
        {
            var fg = c.Color is { } col ? Tx(col) : c.Selected ? Res("Fg") : Res("FgDim");
            var chip = new Border
            {
                CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 3, 8, 4), Margin = new Thickness(0, 0, 4, 0), Cursor = Cursors.Hand,
                BorderThickness = new Thickness(1),
                BorderBrush = c.Selected ? Res("AccentBrush") : Res("Line"),
                Background = c.Selected ? Res("AccentSoft") : Brushes.Transparent,
                Child = new TextBlock { Text = c.Text, FontSize = 11.5, FontWeight = c.Selected ? FontWeights.SemiBold : FontWeights.Normal, Foreground = fg },
            };
            if (!c.Selected) Anim.HoverBackground(chip, Colors.Transparent, Th.Ink(0x1C));
            var click = c.Click;
            chip.MouseLeftButtonUp += (_, e) => { e.Handled = true; menu.IsOpen = false; click(); };
            wrap.Children.Add(chip);
        }
        panel.Children.Add(wrap);
        return new MenuItem { Header = panel, Template = PlainItem, Focusable = false };
    }

    /// <summary>Menu item without hover / highlight – a container for custom content.</summary>
    static readonly ControlTemplate PlainItem = MakePlainItem();
    static ControlTemplate MakePlainItem()
    {
        var t = new ControlTemplate(typeof(MenuItem));
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(ContentPresenter.ContentSourceProperty, "Header");
        t.VisualTree = cp;
        return t;
    }

    /// <summary>Adds "[Name] " at the front, or removes it when it's already there.</summary>
    public static string ToggleCategory(string text, string name)
    {
        var rx = new System.Text.RegularExpressions.Regex(@"\[\s*" + System.Text.RegularExpressions.Regex.Escape(name) + @"\s*\]\s*", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        TaskItem.Tags(text, out var rest);
        var prefix = text[..^rest.Length];
        if (rx.IsMatch(prefix))
        {
            var left = rx.Replace(prefix, "", 1).Trim();
            return left.Length > 0 ? left + " " + rest : rest;
        }
        return $"[{name}] " + text.TrimStart();
    }

    // ---------- global search ----------

    static readonly CompareInfo Cmp = CultureInfo.InvariantCulture.CompareInfo;

    /// <summary>Case- and accent-insensitive "contains" (zolw → żółw).</summary>
    static bool Matches(string? text, string q) =>
        text != null && Cmp.IndexOf(text, q, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;

    void OpenSearch()
    {
        SetDrawer(false);
        SearchPanel.Visibility = Visibility.Visible;
        Anim.Enter(SearchPanel, 0, -8, 200);
        Activate();
        GlobalSearch.Focus();
        Keyboard.Focus(GlobalSearch);
        GlobalSearch.SelectAll();
        RunSearch();
    }

    void CloseSearch() => SearchPanel.Visibility = Visibility.Collapsed;

    void GlobalSearch_Changed(object sender, TextChangedEventArgs e) => RunSearch();

    sealed record Hit(DateTime? Date, string Label, string Text, bool Done, Action Go, bool Meeting = false, bool Archived = false);

    void RunSearch()
    {
        var q = GlobalSearch.Text.Trim();
        GlobalSearchHint.Visibility = q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        SearchResults.Children.Clear();
        if (q.Length < 2)
        {
            SearchInfo.Text = L.T("Wpisz co najmniej 2 znaki. Szuka bez względu na wielkość liter i polskie znaki.");
            return;
        }

        var hits = new List<Hit>();
        foreach (var t in Store.Data.Tasks.Where(t => Matches(t.Text, q) || Matches(t.Status, q)))
        {
            var task = t;
            DateTime? d = t.Day != null ? ParseKey(t.Day) : null;
            var label = t.Archived ? L.T("Archiwum") +(d != null ? " · " + d.Value.ToString("d MMM yyyy", Pl) : "")
                : d == null ? "Backlog" : d.Value.ToString("ddd, d MMM yyyy", Pl);
            hits.Add(new Hit(d, label, t.Text, t.Done, () =>
            {
                _flashId = task.Id;
                if (task.Archived || task.Day == null)
                {
                    // make sure the row is actually listed: right tab, no filters
                    _archiveTab = task.Archived;
                    _tagFilter = null;
                    SearchBox.Text = "";
                    RevealBacklog();
                }
                else JumpTo(ParseKey(task.Day));
                _flashId = null;
            }, task.IsMeeting, task.Archived));
        }
        foreach (var r in Store.Data.Rules.Where(r => !r.Deleted && Matches(r.Text, q)))
        {
            var next = Enumerable.Range(0, 400).Select(i => DateTime.Today.AddDays(i)).FirstOrDefault(r.Occurs);
            if (next == default) continue;
            var label = L.F("Seria · {0} · najbliżej {1}", r.Summary, next.ToString("ddd d MMM", Pl));
            hits.Add(new Hit(next, label, r.Text, false, () => JumpTo(next)));
        }
        foreach (var ev in CalendarService.All.Where(e => !e.IsHoliday && Matches(e.Title, q)))
        {
            var date = ev.Start.Date;
            hits.Add(new Hit(date, date.ToString("ddd, d MMM yyyy", Pl) + (ev.AllDay ? "" : " · " + ev.Start.ToString("HH:mm")), ev.Title, false, () => JumpTo(date), Meeting: true));
        }

        // backlog first, then closest to today
        var ordered = hits.OrderBy(h => h.Date == null && !h.Archived ? 0 : 1)
            .ThenBy(h => h.Archived ? 1 : 0)
            .ThenBy(h => h.Date == null ? 0 : Math.Abs((h.Date.Value - DateTime.Today).TotalDays))
            .Take(80).ToList();
        SearchInfo.Text = hits.Count == 0 ? L.T("Nic nie znaleziono.") : hits.Count > ordered.Count ? L.F("Wyniki: {0} (pokazuję {1} najbliższych)", hits.Count, ordered.Count) : L.F("Wyniki: {0}", hits.Count);

        foreach (var h in ordered)
        {
            var row = new Grid { Margin = new Thickness(0, 1, 0, 1) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.Children.Add(new TextBlock { Text = h.Label, FontSize = 11, Foreground = h.Date == DateTime.Today ? Res("AccentBrush") : Res("FgFaint"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 8, 0), TextTrimming = TextTrimming.CharacterEllipsis });
            var tb = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Foreground = Res("Fg") };
            if (h.Meeting) tb.Inlines.Add(new Run("  ") { FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 10, Foreground = Tx(MeetingColor) });
            tb.Inlines.Add(new Run(h.Text));
            if (h.Done) { tb.TextDecorations = TextDecorations.Strikethrough; tb.Opacity = 0.5; }
            Grid.SetColumn(tb, 1);
            row.Children.Add(tb);
            var bd = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 5, 8, 5), Cursor = Cursors.Hand, Child = row };
            Anim.HoverBackground(bd, Colors.Transparent, Th.Ink(0x1C));
            var go = h.Go;
            bd.MouseLeftButtonUp += (_, _) => { CloseSearch(); go(); };
            SearchResults.Children.Add(bd);
        }
    }

    // ---------- overdue ----------

    static List<TaskItem> Overdue()
    {
        var today = DayKey(DateTime.Today);
        // a multi-day task still within its planned days (Mon–Fri on Wednesday) isn't late
        return Store.Data.Tasks.Where(t => !t.Done && !t.Archived && t.Day != null && string.CompareOrdinal(t.Day, today) < 0
                && !(t.PlanEnd != null && string.CompareOrdinal(t.PlanEnd, today) >= 0)
                && !(S.StretchActive && (t.IsStarted || t.IsHold))) // in progress / review / tests: they carry on to working days by themselves
            .OrderBy(t => t.Day).ThenBy(t => t.Order).ToList();
    }

    /// <summary>Moves unfinished tasks from past days to today. Returns how many were moved.</summary>
    public int RollOverdue()
    {
        var list = Overdue();
        if (list.Count == 0) return 0;
        Store.Checkpoint();
        foreach (var t in list) MoveToEnd(t, DayKey(DateTime.Today));
        Rebuild();
        return list.Count;
    }

    void Overdue_Click(object sender, RoutedEventArgs e) => RollOverdue();

    // ---------- keyboard ----------

    void OnKey(object sender, KeyEventArgs e)
    {
        // writing in the day's notebook: every key belongs to the text – letters, digits, Ctrl+Z, Ctrl+1/2/3 … (only F1: help)
        if (Keyboard.FocusedElement is RichTextBox)
        {
            if (e.Key == Key.F1) { e.Handled = true; HelpWindow.ShowHelp(); }
            return;
        }
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; OpenSearch(); return; }
        if (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; OpenPalette(); return; }
        if (_palette?.IsVisible == true) return; // the palette's own keys
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.D1 or Key.D2 && Keyboard.FocusedElement is not TextBox) // not while typing (the notebook uses Ctrl+1/2 for headings)
        {
            e.Handled = true;
            App.Instance.SwitchLayer(e.Key == Key.D1 ? "work" : "private");
            return;
        }
        if (e.Key == Key.Escape && SearchPanel.Visibility == Visibility.Visible) { e.Handled = true; CloseSearch(); return; }
        if (e.Key == Key.F1) { e.Handled = true; HelpWindow.ShowHelp(); return; }
        if (e.Key == Key.F11 && !IsSecond) { e.Handled = true; ToggleMax(); return; }
        if (e.Key is Key.OemQuestion or Key.Divide && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; HelpWindow.ShowHelp(); return; } // the cheat sheet
        if (Keyboard.FocusedElement is TextBox) return;
        // the day view: ↑ ↓ pick a block, Alt+↑ ↓ move it, Alt+Shift+↑ ↓ change its length, Esc lets it go
        if (_view == ViewMode.Day && _dayView?.HandleKey(e) == true) { e.Handled = true; return; }
        // the task under the mouse: Space = next state (○ → ◐ → ✓), Shift+1/2/3 = priority (! !! !!!), Shift+0 = none,
        // F2 = edit, Delete = to the bin
        // the arrows: a task picked with ↑ ↓ (then ← → go to the next day, Ctrl+← → takes it along)
        if (e.Key is Key.Up or Key.Down or Key.Left or Key.Right && Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Control
            && IsWeekView && _view != ViewMode.Day && Arrow(e.Key, Keyboard.Modifiers == ModifierKeys.Control)) { e.Handled = true; return; }
        if (e.Key == Key.Escape && _sel != null) { e.Handled = true; Select("", null); return; }
        // the keys below work on the task under the mouse, or else the selected one
        var target = _hover is { } hv && hv.Row.IsMouseOver ? ((TaskItem Task, StackPanel? Content, TextBlock? Text, FrameworkElement Row)?)(hv.Task, hv.Content, hv.Text, hv.Row)
            : SelectedRow() is { } sr ? ((TaskItem)sr.Tag, null, null, sr) : null;
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None && target is { } te && SelectedRow() == te.Row && Store.Find(te.Task.Id) is { } et)
        { e.Handled = true; EditSomewhere(et, null, null); return; }
        if (target is { } h && (h.Task.IsVirtual ? h.Task : Store.Find(h.Task.Id)) is { } ht)
        {
            Action? act = (e.Key, Keyboard.Modifiers) switch
            {
                (Key.Space, ModifierKeys.None) => () => SetState(ht, NextState(ht)),
                (Key.H, ModifierKeys.None) => () => SetState(ht, ht.IsHold ? WorkState(ht) : TaskState.Hold), // hold / release
                (Key.D1 or Key.NumPad1, ModifierKeys.Shift) => () => SetPriority(ht, SmartAdd.PriorityName(1)),
                (Key.D2 or Key.NumPad2, ModifierKeys.Shift) => () => SetPriority(ht, SmartAdd.PriorityName(2)),
                (Key.D3 or Key.NumPad3, ModifierKeys.Shift) => () => SetPriority(ht, SmartAdd.PriorityName(3)),
                (Key.D0 or Key.NumPad0, ModifierKeys.Shift) => () => SetPriority(ht, null),
                (Key.F2, ModifierKeys.None) => () => EditSomewhere(ht, h.Content, h.Text),
                (Key.Delete, ModifierKeys.None) => () => DeleteForGood(ht, h.Row),
                _ => null,
            };
            if (act != null) { e.Handled = true; act(); return; }
        }
        // keyboard navigation (not while typing): ← → periods, T / Home today, 1–5 views, B backlog, A archive
        if (Keyboard.Modifiers == ModifierKeys.None)
        {
            Action? nav = e.Key switch
            {
                Key.Left or Key.PageUp => () => Step(-1),
                Key.Right or Key.PageDown => () => Step(1),
                Key.T or Key.Home => () => Today_Click(this, new RoutedEventArgs()),
                Key.D1 or Key.NumPad1 => () => SetView(ViewMode.Day),
                Key.D2 or Key.NumPad2 => () => SetView(ViewMode.Week1),
                Key.D3 or Key.NumPad3 => () => SetView(ViewMode.Week2),
                Key.D4 or Key.NumPad4 => () => SetView(ViewMode.Month),
                Key.D5 or Key.NumPad5 => () => SetView(ViewMode.Year),
                Key.D6 or Key.NumPad6 => () => SetView(ViewMode.Timeline),
                Key.D7 or Key.NumPad7 => () => SetView(ViewMode.Report),
                Key.B => () => TogglePanel(archive: false),
                Key.R => () => ShowReport(ReportDay(), month: _view is ViewMode.Month or ViewMode.Year),
                Key.A => () => TogglePanel(archive: true),
                _ => null,
            };
            if (nav != null) { e.Handled = true; nav(); return; }
        }
        if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            Undo();
        }
        else if (e.Key == Key.Escape)
        {
            if (_drawerOpen) SetDrawer(false);
            else if (!IsWeekView) SetView(_lastWeekView);
            else if (IsPeeking) Peek(false);
        }
    }

    public void Undo()
    {
        if (Store.Undo()) Rebuild();
        else { SyncText.Text = L.T("tablica: nie ma czego cofnąć (Ctrl+Z)"); _syncFlash.Stop(); _syncFlash.Start(); }
    }

    // ---------- top bar ----------

    void Prev_Click(object sender, RoutedEventArgs e) => Step(-1);
    void Next_Click(object sender, RoutedEventArgs e) => Step(1);

    void Step(int dir)
    {
        _slideDir = dir;
        switch (_view)
        {
            case ViewMode.Timeline: _timeline?.Step(dir); UpdateTimelineRange(); return;
            case ViewMode.Report: _reportView?.Step(dir); return;
            case ViewMode.Year: _year += dir; break;
            case ViewMode.Day: _dayDate = _dayDate.AddDays(dir); break;
            case ViewMode.Month:
                int rows = MonthRows();
                _monthFirst = _monthFirst.AddMonths(dir);
                Rebuild();
                if (rows != MonthRows()) App.Instance.LayoutWindows();
                return;
            default: _weekOffset += dir; break;
        }
        Rebuild();
    }

    void Today_Click(object sender, RoutedEventArgs e)
    {
        switch (_view)
        {
            case ViewMode.Timeline: _timeline?.ScrollToToday(); UpdateTimelineRange(); return;
            case ViewMode.Report: _reportView?.ThisPeriod(); return;
            case ViewMode.Year: _slideDir = Math.Sign(DateTime.Today.Year - _year); _year = DateTime.Today.Year; break;
            case ViewMode.Day: _slideDir = Math.Sign((DateTime.Today - _dayDate).TotalDays); _dayDate = DateTime.Today; break;
            case ViewMode.Month:
                var m = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
                _slideDir = Math.Sign((m - _monthFirst).TotalDays);
                _monthFirst = m;
                Rebuild();
                App.Instance.LayoutWindows();
                return;
            default: _slideDir = Math.Sign(-_weekOffset); _weekOffset = 0; break;
        }
        Rebuild();
    }

    void DayView_Click(object sender, RoutedEventArgs e) => SetView(ViewMode.Day);
    void OneWeek_Click(object sender, RoutedEventArgs e) => SetView(ViewMode.Week1);
    void Hide_Click(object sender, RoutedEventArgs e) => App.Instance.SetBoardHidden(true);
    void Max_Click(object sender, RoutedEventArgs e) => ToggleMax();

    /// <summary>The board over the whole screen under the top bar, and back (F11).</summary>
    void ToggleMax()
    {
        S.BoardMax = !S.BoardMax;
        SettingsStore.Save(S);
        UpdateMaxButton();
        App.Instance.LayoutWindows();
        Rebuild();
    }

    void UpdateMaxButton()
    {
        // the second screen is always whole; a board already set to the whole width and height has nothing to grow into
        // (the button only changed its icon then) – F11 still works
        bool whole = S.WidthPercent >= 99 && S.WeekHeightPercent >= 99 && !S.BoardMax;
        MaxButton.Visibility = IsSecond || whole ? Visibility.Collapsed : Visibility.Visible;
        MaxButton.Content = Icons.Maximize(S.BoardMax);
        MaxButton.ToolTip = S.BoardMax ? L.T("Tablica w swoim rozmiarze (F11)") : L.T("Tablica na cały ekran (F11)");
    }
    void WeekView_Click(object sender, RoutedEventArgs e) => SetView(ViewMode.Week2);
    void MonthView_Click(object sender, RoutedEventArgs e) => SetView(ViewMode.Month);
    void Year_Click(object sender, RoutedEventArgs e) => SetView(ViewMode.Year);
    void Timeline_Click(object sender, RoutedEventArgs e) => SetView(ViewMode.Timeline);
    void Report_Click(object sender, RoutedEventArgs e) => SetView(ViewMode.Report);
    void Search_Click(object sender, RoutedEventArgs e) { if (SearchPanel.Visibility == Visibility.Visible) CloseSearch(); else OpenSearch(); }
    void Settings_Click(object sender, RoutedEventArgs e) => App.Instance.ShowSettings();
    void Bar_RightClick(object sender, MouseButtonEventArgs e) => App.Instance.ShowSettings();
    void Import_Click(object sender, RoutedEventArgs e) => App.Instance.ImportNotion();
    void Search_Changed(object sender, TextChangedEventArgs e) { if (IsLoaded) BuildBacklog(); }

    void More_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = MoreButton, Placement = PlacementMode.Bottom };
        void Add(string header, Action a, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            mi.Click += (_, _) => a();
            menu.Items.Add(mi);
        }
        Add(L.T("Szukaj…  (Ctrl+F)"), OpenSearch);
        Add(L.T("Cofnij  (Ctrl+Z)"), Undo, Store.CanUndo);
        Add(L.T("Wyczyść zrobione → archiwum"), () => ClearDone_Click(this, new RoutedEventArgs()), _view is not (ViewMode.Year or ViewMode.Timeline or ViewMode.Report));
        Add(L.T("Komendy i skróty…  (F1, Ctrl+/)"), HelpWindow.ShowHelp);
        Add(L.T("Paleta komend…  (Ctrl+K)"), OpenPalette);
        if (!IsSecond) Add(L.T("Pokaż przewodnik"), ShowWelcome);
        menu.Items.Add(new Separator());
        if (S.AccountFor(S.Layer).Notion.Configured)
            Add(L.T("Synchronizuj Notion teraz"), async () => { var r = await NotionSync.Run(S.Layer); SyncText.Text = r.Error ?? L.F("Notion: nowe {0}, zmienione {1}", r.Added, r.Updated); _syncFlash.Stop(); _syncFlash.Start(); });
        Add(L.T("Importuj z Notion…"), () => App.Instance.ImportNotion());
        Add(L.T("Raport tygodnia…  (R)"), () => ShowReport(ReportDay(), month: false));
        Add(L.T("Raport miesiąca…"), () => ShowReport(ReportDay(), month: true));
        Add(L.T("Odśwież kalendarze"), () => App.Instance.RefreshCalendars());
        Add(L.T("Otwórz folder danych"), () => OpenUrl(Store.Folder));
        Add(L.T("Ustawienia…"), () => App.Instance.ShowSettings());
        menu.IsOpen = true;
    }


    /// <summary>Upcoming alarms and meetings of this account (next 7 days) + "Nowy alarm…" / "Nowe spotkanie…".</summary>
    void Alarm_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = AlarmButton, Placement = PlacementMode.Bottom };
        var now = DateTime.Now;
        var upcoming = Store.Alarms.Select(a => (a, at: a.NextStart(now))).Where(x => x.at is { } t && t < now.AddDays(7))
            .OrderBy(x => x.at).Take(14).ToList();
        if (upcoming.Count == 0) menu.Items.Add(new MenuItem { Header = L.T("Brak alarmów i spotkań w najbliższym tygodniu"), IsEnabled = false });
        foreach (var (a, at) in upcoming)
        {
            var d = at!.Value;
            var when = d.Date == DateTime.Today ? L.T("dziś") : d.Date == DateTime.Today.AddDays(1) ? L.T("jutro") : d.ToString("ddd d MMM", Pl);
            var time = a.IsMeeting ? $"{a.Time}–{a.EndAt(d):HH:mm}" : a.Time;
            var mi = new MenuItem
            {
                Header = $"{(a.IsMeeting ? "◆" : "⏰")}  {when} {time}   {(a.Text.Length > 0 ? a.Text : a.IsMeeting ? L.T("Spotkanie") : L.T("Alarm"))}{(a.Once ? "" : "  ↻")}",
                ToolTip = AlarmService.Until(d),
            };
            mi.Click += (_, _) => AlarmWindow.Edit(Store, a, d.Date);
            menu.Items.Add(mi);
        }
        menu.Items.Add(new Separator());
        var add = new MenuItem { Header = L.T("Nowy alarm…") };
        add.Click += (_, _) => AlarmWindow.Edit(Store);
        menu.Items.Add(add);
        var meet = new MenuItem { Header = L.T("Nowe spotkanie…") };
        meet.Click += (_, _) => AlarmWindow.Edit(Store, null, DateTime.Today, meeting: true);
        menu.Items.Add(meet);
        menu.IsOpen = true;
    }

    void ToggleBacklog_Click(object sender, RoutedEventArgs e) => TogglePanel(archive: false);

    void ClearDone_Click(object sender, RoutedEventArgs e)
    {
        var (first, last, _) = VisiblePeriod();
        var keys = Enumerable.Range(0, (int)(last - first).TotalDays + 1).Select(i => first.AddDays(i))
            .Where(d => _view == ViewMode.Day || Weekends || !IsWeekend(d)).Select(DayKey).ToHashSet(); // only what's on screen
        var done = Store.Data.Tasks.Where(t => t.Done && !t.Archived && (t.IsBacklog || keys.Contains(t.Day!))).ToList();
        if (done.Count == 0) return;
        Do(() => { foreach (var t in done) Store.Archive(t); }, after: () => ShowUndo(L.F("Zarchiwizowano zrobione: {0}", done.Count)));
        SyncText.Text = L.F("zarchiwizowano {0}", done.Count);
        _syncFlash.Stop();
        _syncFlash.Start();
    }
}
