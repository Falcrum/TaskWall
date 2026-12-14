using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace TaskWall;

/// <summary>
/// The keyboard: a selected task moved with the arrows (↑ ↓ in the day, ← → to the next day, Ctrl+← → takes the task
/// along) and the list of every board action with its shortcut – the command palette (Ctrl+K, src/CommandPalette.cs)
/// and the shortcut hints (Ctrl held, src/ShortcutHints.cs) both read it.
/// </summary>
public partial class BoardWindow
{
    // ---------- the selected task (arrows) ----------

    (string Id, string Day)? _sel;

    /// <summary>Every task row of a day in the order on screen: the lanes' block first (by lane), then the list.</summary>
    static List<FrameworkElement> NavRows(Panel panel)
    {
        var rows = new List<FrameworkElement>();
        foreach (var c in panel.Children.OfType<FrameworkElement>())
            if (c.Tag is TaskItem) rows.Add(c);
            else if (c is Grid block) rows.AddRange(block.Children.OfType<FrameworkElement>().Where(r => r.Tag is TaskItem).OrderBy(Grid.GetRow));
        return rows;
    }

    /// <summary>The days on screen with their rows, in date order.</summary>
    List<(string Day, List<FrameworkElement> Rows)> NavDays() =>
        _panels.OrderBy(kv => kv.Key, StringComparer.Ordinal).Where(kv => kv.Key != BacklogKey).Select(kv => (kv.Key, NavRows(kv.Value))).ToList();

    FrameworkElement? SelectedRow() =>
        _sel is { } s && _panels.TryGetValue(s.Day, out var p) ? NavRows(p).FirstOrDefault(r => ((TaskItem)r.Tag).Id == s.Id) : null;

    TaskItem? SelectedTask() => SelectedRow()?.Tag as TaskItem is { } t ? (t.IsVirtual ? t : Store.Find(t.Id)) : null;

    Border? _selFrame;

    /// <summary>A frame in the accent round the selected row (again after every build).</summary>
    void ApplySelection()
    {
        if (_selFrame != null) { _selFrame.BorderThickness = new Thickness(0); _selFrame.Padding = Pad(_selFrame, -1); _selFrame = null; }
        if (SelectedRow() is not Border row) { if (_sel != null && !_panels.ContainsKey(_sel.Value.Day)) _sel = null; return; }
        row.BorderBrush = Res("AccentBrush");
        row.BorderThickness = new Thickness(1);
        row.Padding = Pad(row, 1); // the frame takes the padding's place: nothing moves
        _selFrame = row;
        row.BringIntoView();
    }

    static Thickness Pad(Border b, double less) => new(Math.Max(0, b.Padding.Left - less), Math.Max(0, b.Padding.Top - less), Math.Max(0, b.Padding.Right - less), Math.Max(0, b.Padding.Bottom - less));

    void Select(string day, FrameworkElement? row)
    {
        _sel = row?.Tag is TaskItem t ? (t.Id, day) : null;
        ApplySelection();
    }

    /// <summary>↑ ↓ ← → on the board; false when the arrows mean something else here (no days on screen).</summary>
    bool Arrow(Key key, bool ctrl)
    {
        var days = NavDays();
        if (days.Count == 0) return false;
        int d = _sel is { } s ? days.FindIndex(x => x.Day == s.Day) : -1;
        int i = d >= 0 ? days[d].Rows.FindIndex(r => ((TaskItem)r.Tag).Id == _sel!.Value.Id) : -1;
        if (d < 0 || i < 0)
        {
            // nothing selected yet: ← → still go through the periods, ↓ ↑ pick a task (today's first, or the first day's)
            if (key is Key.Left or Key.Right) return false;
            var start = days.FindIndex(x => x.Day == DayKey(DateTime.Today) && x.Rows.Count > 0);
            if (start < 0) start = days.FindIndex(x => x.Rows.Count > 0);
            if (start >= 0) Select(days[start].Day, days[start].Rows[0]);
            return true;
        }
        if (ctrl && key is Key.Left or Key.Right && SelectedTask() is { IsVirtual: false } moving)
        {
            // the task goes along to the day before / after (a weekend skipped when it isn't shown)
            var to = ParseKey(days[d].Day).AddDays(key == Key.Left ? -1 : 1);
            while (!Weekends && IsWeekend(to)) to = to.AddDays(key == Key.Left ? -1 : 1);
            var toKey = DayKey(to);
            _sel = (moving.Id, toKey);
            Do(() => MoveToEnd(moving, toKey));
            if (!_panels.ContainsKey(toKey)) JumpTo(to);
            return true;
        }
        switch (key)
        {
            case Key.Up: if (i > 0) Select(days[d].Day, days[d].Rows[i - 1]); break;
            case Key.Down: if (i < days[d].Rows.Count - 1) Select(days[d].Day, days[d].Rows[i + 1]); break;
            default:
                int dir = key == Key.Left ? -1 : 1;
                // the next day with tasks; past the edge of the screen: the next period, its first day
                for (int n = d + dir; n >= 0 && n < days.Count; n += dir)
                    if (days[n].Rows.Count > 0) { Select(days[n].Day, days[n].Rows[Math.Min(i, days[n].Rows.Count - 1)]); return true; }
                Step(dir);
                var next = NavDays();
                var edge = dir > 0 ? next.FirstOrDefault(x => x.Rows.Count > 0) : next.LastOrDefault(x => x.Rows.Count > 0);
                if (edge.Rows != null) Select(edge.Day, edge.Rows[0]); else _sel = null;
                break;
        }
        return true;
    }

    // ---------- every board action with its shortcut (the command palette, the shortcut hints) ----------

    /// <summary>
    /// One action of the board: what it says, its group, what it does, its shortcut (shown as key caps), a faint hint
    /// after the title and the key it is remembered by among the last used ones ("" = never remembered: it names a task).
    /// </summary>
    sealed record Command(string Title, string Group, Action Run, string? Keys = null, string? Hint = null, string? Id = null)
    {
        public string Key => Id ?? Title;
    }

    /// <summary>The settings' sections as the palette offers them (key, Polish title – as in SettingsWindow).</summary>
    static readonly (string Key, string Title)[] SettingsSections =
    {
        ("general", "Ogólne"), ("look", "Wygląd"), ("board", "Tablica"), ("screen", "Ekran i rozmiar"), ("bar", "Pasek i dock"),
        ("weather", "Pogoda"), ("accounts", "Konta"), ("connections", "Połączenia"), ("info", "Info"),
    };

    /// <summary>
    /// The main shortcuts, for the overlay shown while Ctrl / Alt is held (and the first-run guide): the same keys the
    /// palette shows next to its actions.
    /// </summary>
    static (string Keys, string What)[] MainShortcuts() => new[]
    {
        ("Ctrl+K", L.T("Paleta komend – wszystkie akcje")),
        ("Ctrl+F", L.T("Szukaj wszędzie")),
        ("Ctrl+Z", L.T("Cofnij")),
        ("F1", L.T("Skróty i pomoc")),
        ("1 … 7", L.T("Widoki: dzień, tygodnie (2: 1 tydzień, 3: 2 tygodnie, 4: miesiąc), rok, timeline, raport")),
        ("+ / −", L.T("Tygodnie: przybliż / oddal (też Ctrl+kółko myszy)")),
        ("← →", L.T("Poprzedni / następny okres")),
        ("T", L.T("Dziś")),
        ("B / A", L.T("Backlog / archiwum")),
        ("↑ ↓", L.T("Wybierz zadanie")),
        ("Ctrl+← →", L.T("Przenieś wybrane zadanie o dzień")),
        ("Spacja", L.T("Następny stan zadania")),
        ("Shift+1 … 3", L.T("Priorytet ! !! !!! (Shift+0: bez)")),
        ("F2 / Enter", L.T("Edytuj zadanie")),
        ("H", L.T("Wstrzymaj / wznów (hold)")),
        ("Delete", L.T("Usuń zadanie")),
        ("Ctrl+1 / 2", L.T("Konto Praca / Prywatne")),
        ("F11", L.T("Tablica na cały ekran")),
    };

    /// <summary>"T45" / "tydzień 45" → that week's Monday; otherwise a day as the add box reads it ("pt", "12.11", "jutro").</summary>
    static DateTime? WeekOrDay(string q)
    {
        var m = Regex.Match(q, @"^(?:t|tc|tydzie[nń]|w|wk|week)\s*(\d{1,2})$", RegexOptions.IgnoreCase);
        if (m.Success && int.TryParse(m.Groups[1].Value, out var w) && w is >= 1 and <= 53)
        {
            int year = DateTime.Today.Year;
            try { return ISOWeek.ToDateTime(year, Math.Min(w, ISOWeek.GetWeeksInYear(year)), DayOfWeek.Monday); } catch { return null; }
        }
        // only the whole text as a day: "zrobić raport w pt" is a task, not a date
        var p = SmartAdd.Parse(q, Store.Categories);
        if (p.Day is { } pd && p.Text.Trim().Length == 0) return pd;
        return SmartAdd.ParseDay(q) is { } d && p.Text.Trim() == q ? d : null; // a bare date the add box keeps as text ("12.11")
    }

    /// <summary>Every action of the board right now, in groups: the selected task's, views, actions, settings, help.</summary>
    List<Command> PaletteCommands()
    {
        var list = new List<Command>();
        var t = SelectedTask();
        if (t != null)
        {
            var sel = L.T("Zaznaczone");
            var name = Short(TaskItem.Tags(t.Text, out var rest) is { Count: > 0 } ? rest : t.Text);
            list.Add(new(L.F("{0}: następny stan", name), sel, () => SetState(t, NextState(t)), L.T("Spacja"), Id: ""));
            list.Add(new(L.F("{0}: zrobione", name), sel, () => SetState(t, TaskState.Done), Id: ""));
            list.Add(t.IsHold ? new(L.F("{0}: wznów (koniec hold)", name), sel, () => SetState(t, WorkState(t)), "H", Id: "") : new(L.F("{0}: hold – wstrzymane", name), sel, () => SetState(t, TaskState.Hold), "H", Id: ""));
            list.Add(new(L.F("{0}: na dziś", name), sel, () => { _sel = (t.Id, DayKey(DateTime.Today)); Do(() => MoveToEnd(t, DayKey(DateTime.Today))); }, Id: ""));
            list.Add(new(L.F("{0}: na jutro", name), sel, () => { _sel = (t.Id, DayKey(DateTime.Today.AddDays(1))); Do(() => MoveToEnd(t, DayKey(DateTime.Today.AddDays(1)))); }, Id: ""));
            list.Add(new(L.F("{0}: do backlogu", name), sel, () => { _sel = null; Do(() => ToBacklog(t)); }, Id: ""));
            list.Add(new(L.F("{0}: edytuj", name), sel, () => EditSomewhere(t, null, null), "F2 / Enter", Id: ""));
            for (int p = 1; p <= 3; p++) { var pn = SmartAdd.PriorityName(p); list.Add(new(L.F("{0}: priorytet {1}", name, new string('!', p)), sel, () => SetPriority(t, pn), $"Shift+{p}", Id: "")); }
        }

        var go = L.T("Widok");
        list.Add(new(L.T("Dziś"), go, () => Today_Click(this, new RoutedEventArgs()), "T", Id: "today"));
        list.Add(new(L.T("Dzień"), go, () => SetView(ViewMode.Day), "1", Id: "view-day"));
        list.Add(new(L.T("Tygodnie: 1 tydzień"), go, () => SetView(ViewMode.Week1), "2", Id: "view-week1"));
        list.Add(new(L.T("Tygodnie: 2 tygodnie"), go, () => SetView(ViewMode.Week2), "3", Id: "view-week2"));
        list.Add(new(L.T("Tygodnie: miesiąc"), go, () => SetView(ViewMode.Month), "4", Id: "view-month"));
        if (IsWeeksView(_view))
        {
            list.Add(new(L.T("Tygodnie: przybliż"), go, () => ZoomWeeks(1), "+", Id: "zoom-in"));
            list.Add(new(L.T("Tygodnie: oddal"), go, () => ZoomWeeks(-1), "−", Id: "zoom-out"));
        }
        list.Add(new(L.T("Rok"), go, () => SetView(ViewMode.Year), "5", Id: "view-year"));
        list.Add(new("Timeline", go, () => SetView(ViewMode.Timeline), "6", Id: "view-timeline"));
        list.Add(new(L.T("Raport"), go, () => SetView(ViewMode.Report), "7", Id: "view-report"));
        list.Add(new(L.T("Poprzedni okres"), go, () => Step(-1), "←", Id: "prev"));
        list.Add(new(L.T("Następny okres"), go, () => Step(1), "→", Id: "next"));
        if (!IsSecond) list.Add(new(S.BoardMax ? L.T("Tablica w swoim rozmiarze") : L.T("Tablica na cały ekran"), go, ToggleMax, "F11", Id: "max"));

        var act = L.T("Akcje");
        list.Add(new(L.T("Nowe zadanie na dziś"), act, QuickAdd, Hint: L.T("albo wpisz jego tekst tutaj"), Id: "add"));
        list.Add(new(L.T("Dodaj spotkanie…"), act, () => AlarmWindow.Edit(Store, null, _sel is { } s ? ParseKey(s.Day) : DateTime.Today, meeting: true), Id: "meeting"));
        list.Add(new(L.T("Dodaj alarm…"), act, () => AlarmWindow.Edit(Store, null, _sel is { } s2 ? ParseKey(s2.Day) : DateTime.Today), Id: "alarm"));
        list.Add(new(L.T("Alarmy i spotkania"), act, () => Alarm_Click(this, new RoutedEventArgs()), Id: "alarms"));
        if (Overdue().Count > 0) list.Add(new(L.F("Przenieś niezrobione na dziś ({0})", Overdue().Count), act, () => RollOverdue(), Id: "overdue"));
        list.Add(new(L.T("Szukaj wszędzie…"), act, OpenSearch, "Ctrl+F", Id: "search"));
        list.Add(new("Backlog", act, () => TogglePanel(archive: false), "B", Id: "backlog"));
        list.Add(new(L.T("Archiwum"), act, () => TogglePanel(archive: true), "A", Id: "archive"));
        list.Add(new(L.T("Cofnij"), act, Undo, "Ctrl+Z", Id: "undo"));
        if (_view is not (ViewMode.Year or ViewMode.Timeline or ViewMode.Report))
            list.Add(new(L.T("Wyczyść zrobione → archiwum"), act, () => ClearDone_Click(this, new RoutedEventArgs()), Hint: L.T("z tego, co widać"), Id: "clear-done"));
        list.Add(new(L.T("Raport tygodniowy"), act, () => ShowReport(ReportDay(), month: false), "R", Id: "report-week"));
        list.Add(new(L.T("Raport miesięczny"), act, () => ShowReport(ReportDay(), month: true), Id: "report-month"));
        list.Add(new(L.T("Eksport do CSV / HTML"), act, () => ShowReport(ReportDay(), month: _view is ViewMode.Month or ViewMode.Year), Hint: L.T("w raporcie: przyciski CSV i HTML"), Id: "export"));
        list.Add(new(L.T("Synchronizuj teraz"), act, () => Sync_Click(this, new RoutedEventArgs()), Id: "sync"));
        list.Add(new(L.T("Importuj z Notion…"), act, () => App.Instance.ImportNotion(), Id: "import"));
        list.Add(new(L.T("Odśwież kalendarze"), act, () => App.Instance.RefreshCalendars(), Id: "calendars"));
        list.Add(new(L.T("Otwórz folder danych"), act, () => OpenUrl(Store.Folder), Id: "folder"));
        foreach (var a in S.Accounts.Where(a => a.Id != S.Layer))
        {
            var id = a.Id;
            list.Add(new(L.F("Przełącz konto: {0}", App.AccountName(id)), act, () => App.Instance.SwitchLayer(id), id == "work" ? "Ctrl+1" : "Ctrl+2", Id: "account-" + id));
        }
        list.Add(new(L.T("Ukryj tablicę"), act, () => App.Instance.SetBoardHidden(true), Id: "hide"));

        var set = L.T("Ustawienia");
        list.Add(new(L.T("Ustawienia"), set, () => App.Instance.ShowSettings(), Id: "settings"));
        foreach (var (key, title) in SettingsSections)
        {
            var k = key;
            list.Add(new(L.F("Ustawienia: {0}", L.T(title)), set, () => App.Instance.ShowSettings(k), Id: "settings-" + k));
        }
        foreach (var (theme, title) in new[] { ("light", "Jasny"), ("dark", "Glass"), ("studio", "Ciemny") })
        {
            if (S.Theme == theme) continue;
            var th = theme;
            list.Add(new(L.F("Motyw: {0}", L.T(title)), set, () => { S.Theme = th; SettingsStore.Save(S); App.Instance.Restart(); }, Hint: L.T("uruchomi TaskWall ponownie"), Id: "theme-" + th));
        }
        list.Add(new(S.Animations ? L.T("Wyłącz animacje") : L.T("Włącz animacje"), set, () => { S.Animations = !S.Animations; App.Instance.ApplySettings(); }, Id: "animations"));
        list.Add(new(S.BarCaptions ? L.T("Ukryj podpisy ikon paska") : L.T("Pokaż podpisy ikon paska"), set, () => { S.BarCaptions = !S.BarCaptions; App.Instance.ApplySettings(); }, Id: "captions"));

        var help = L.T("Pomoc");
        list.Add(new(L.T("Skróty i pomoc"), help, HelpWindow.ShowHelp, "F1", Id: "help"));
        list.Add(new(L.T("Pokaż skróty klawiszowe"), help, () => ShowHints(sticky: true), Hint: L.T("albo przytrzymaj Ctrl"), Id: "hints"));
        if (!IsSecond) list.Add(new(L.T("Pokaż przewodnik"), help, () => ShowWelcome(), Id: "welcome"));
        return list;
    }
}
