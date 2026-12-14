using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace TaskWall;

/// <summary>
/// All notes (Ctrl+O, the pages button in the notes' header): every day with a note, newest first and grouped by month – the
/// day, its first line as the title, a preview and the boxes ticked – in the editor's place. A search field filters as it is
/// typed (every word, Polish letters with or without their marks, the date too: "grudnia", "pon"), ↑ ↓ Enter Esc, a click
/// opens the day (the board goes there; another account's note switches the account). Another account with notes shows as
/// a second chip next to the current one.
/// </summary>
public sealed partial class NotesEditor
{
    readonly Border _browserHost = new() { Visibility = Visibility.Collapsed };
    TextBox? _find;
    TextBlock? _findHint, _browserCount;
    StackPanel? _list;
    ScrollViewer? _listScroll;
    WrapPanel? _layers;
    readonly List<(Border Row, NoteEntry Entry)> _rows = new();
    List<NoteEntry> _entries = new();
    string _browseLayer = "";
    int _rowIndex;
    const int MaxRows = 200;

    /// <summary>The editor on screen (the dev switch opens its list).</summary>
    static WeakReference<NotesEditor>? _shown;

    public bool BrowserOpen => _browserHost.Visibility == Visibility.Visible;

    /// <summary>A day's note in the list: the title (its first line without the marks), the rest as one line, and the folded text searched.</summary>
    public sealed record NoteEntry(string Layer, DateTime Day, string Title, string Body, string Folded, string Search, int Todos, int Done);

    static readonly Regex SrcMarks = new(@"^\s*(#{1,6}\s+|[-*+]\s+\[[ xX]\]\s?|[-*+]\s+|\d+\.\s+|>\s?)");

    /// <summary>A note → its entry (static: the self-test checks it). The title is the first line with text, as plain words.</summary>
    public static NoteEntry Entry(string layer, DateTime day, string md)
    {
        var lines = new List<string>();
        bool code = false;
        foreach (var raw in (md ?? "").Replace("\r", "").Split('\n'))
        {
            if (raw.TrimStart().StartsWith("```")) { code = !code; continue; }
            if (!code && Regex.IsMatch(raw.Trim(), @"^(-{3,}|\*{3,}|_{3,})$")) continue;
            var line = code ? raw.Trim() : StripInline(SrcMarks.Replace(raw, "")).Trim();
            if (line.Length > 0) lines.Add(line);
        }
        var title = lines.Count > 0 ? lines[0] : "";
        if (title.Length > 120) title = title[..120];
        var body = string.Join("  ·  ", lines.Skip(1));
        if (body.Length > 600) body = body[..600];
        int todos = 0, done = 0;
        foreach (Match m in TodoLineMulti.Matches(md ?? "")) { todos++; if (m.Groups[1].Value is "x" or "X") done++; }
        var folded = FoldKeep(title + "\n" + body);
        var c = L.Culture;
        var date = $"{day:yyyy-MM-dd} {day.Day}.{day.Month:00} {day.ToString("d MMMM yyyy", c)} {c.DateTimeFormat.GetDayName(day.DayOfWeek)} {c.DateTimeFormat.MonthNames[day.Month - 1]}";
        return new NoteEntry(layer, day.Date, title, body, folded, folded + "\n" + PaletteSearch.Fold(date), todos, done);
    }

    /// <summary>Lower case without the marks, letter by letter (the positions stay those of the text: the matches can be lit).</summary>
    static string FoldKeep(string s)
    {
        var a = s.ToCharArray();
        for (int i = 0; i < a.Length; i++)
        {
            char ch = a[i];
            if (ch < 128) { a[i] = char.ToLowerInvariant(ch); continue; }
            var f = PaletteSearch.Fold(ch.ToString());
            a[i] = f.Length > 0 ? f[0] : ch;
        }
        return new string(a);
    }

    // ---------- open / close ----------

    void ToggleBrowser()
    {
        if (BrowserOpen) CloseBrowser();
        else OpenBrowser();
    }

    public void OpenBrowser()
    {
        Flush(); // what was just typed is in the list too
        if (_find == null) BuildBrowser();
        _browseLayer = App.Settings.Layer;
        LoadEntries();
        _find!.Text = "";
        Fill();
        _page.Visibility = Visibility.Collapsed;
        _browserHost.Visibility = Visibility.Visible;
        if (_pagesButton != null) SetActive(_pagesButton, true);
        if (Anim.On) Anim.Enter(_browserHost, 0, 6, 160);
        Dispatcher.BeginInvoke(() => { _find.Focus(); Keyboard.Focus(_find); }, DispatcherPriority.Input);
    }

    void CloseBrowser(bool focusEditor = true)
    {
        if (!BrowserOpen) return;
        _browserHost.Visibility = Visibility.Collapsed;
        _page.Visibility = Visibility.Visible;
        if (_pagesButton != null) SetActive(_pagesButton, false);
        QueueMarks();
        if (focusEditor) FocusEditor(atEnd: false);
    }

    void FocusEditor(bool atEnd)
    {
        Dispatcher.BeginInvoke(() =>
        {
            UIElement to = _source ? _src : _box;
            if (atEnd)
            {
                if (_source) _src.CaretIndex = _src.Text.Length;
                else _box.CaretPosition = _box.Document.ContentEnd;
            }
            to.Focus();
            Keyboard.Focus(to);
        }, DispatcherPriority.Background); // after the day's note is in
    }

    /// <summary>Opens a day's note: the board goes to that day (switching the account first when the note is another one's).</summary>
    void OpenEntry(NoteEntry e)
    {
        CloseBrowser(focusEditor: false);
        if (e.Layer != App.Settings.Layer) App.Instance.SwitchLayer(e.Layer);
        if (Window.GetWindow(this) is BoardWindow board) board.JumpTo(e.Day);
        else App.Board?.JumpTo(e.Day);
        FocusEditor(atEnd: true);
    }

    void LoadEntries()
    {
        _entries = new List<NoteEntry>();
        foreach (var (layer, store) in App.OpenStores())
            foreach (var (key, note) in store.Data.Notes ?? new())
            {
                if ((note?.Text ?? "").Trim().Length == 0) continue;
                if (!DateTime.TryParseExact(key, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) continue;
                _entries.Add(Entry(layer, day, note!.Text));
            }
        _entries.Sort((a, b) => b.Day.CompareTo(a.Day));
    }

    // ---------- the view ----------

    void BuildBrowser()
    {
        _find = new TextBox
        {
            FontSize = 13, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Foreground = Res("Fg"), CaretBrush = Res("Fg"),
            SelectionBrush = Res("AccentBrush"), Padding = new Thickness(0, 3, 2, 3), VerticalContentAlignment = VerticalAlignment.Center,
        };
        System.Windows.Automation.AutomationProperties.SetName(_find, L.T("Szukaj w notatkach"));
        _findHint = new TextBlock
        {
            Text = L.T("Szukaj w notatkach…"), FontSize = 13, Foreground = Res("FgFaint"), VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0, 0, 0), IsHitTestVisible = false, TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var icon = Icon(14, Line(SearchIcon, 1.9));
        if (icon is Viewbox { Child: Canvas { Children: [System.Windows.Shapes.Path ip] } }) ip.Stroke = Res("FgFaint");
        icon.Margin = new Thickness(0, 0, 8, 0);
        var esc = KeyCaps.Make("Esc", 9.5);
        esc.VerticalAlignment = VerticalAlignment.Center;
        esc.Margin = new Thickness(8, 0, 0, 0);
        var field = new Grid();
        field.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        field.ColumnDefinitions.Add(new ColumnDefinition());
        field.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        field.Children.Add(icon);
        Grid.SetColumn(_findHint, 1);
        Grid.SetColumn(_find, 1);
        Grid.SetColumn(esc, 2);
        field.Children.Add(_findHint);
        field.Children.Add(_find);
        field.Children.Add(esc);
        var fieldBox = new Border
        {
            Child = field, CornerRadius = new CornerRadius(7), Padding = new Thickness(9, 3, 7, 3), BorderThickness = new Thickness(1),
            Background = Ui.Brush(Th.Ink(0x0A)), BorderBrush = Ui.Brush(Th.Ink(0x1C)),
        };
        _find.GotKeyboardFocus += (_, _) => fieldBox.BorderBrush = Tint(0x90);
        _find.LostKeyboardFocus += (_, _) => fieldBox.BorderBrush = Ui.Brush(Th.Ink(0x1C));

        _layers = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        _list = new StackPanel { Margin = new Thickness(0, 0, 4, 0) };
        _listScroll = new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };

        var footer = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        _browserCount = new TextBlock { FontSize = 10.5, Foreground = Res("FgFaint"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        SetDock(_browserCount, Dock.Right);
        footer.Children.Add(_browserCount);
        var keys = new WrapPanel();
        void Foot(string k, string what)
        {
            var cap = KeyCaps.Make(k, 9);
            cap.VerticalAlignment = VerticalAlignment.Center;
            keys.Children.Add(cap);
            keys.Children.Add(new TextBlock { Text = what, FontSize = 10.5, Foreground = Res("FgFaint"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 10, 0) });
        }
        Foot("↑ ↓", L.T("wybór"));
        Foot("Enter", L.T("otwórz"));
        Foot("Esc", L.T("wróć"));
        footer.Children.Add(keys);

        var dock = new DockPanel();
        var top = new StackPanel();
        top.Children.Add(fieldBox);
        top.Children.Add(_layers);
        top.Children.Add(new Border { Height = 1, Background = Res("Line"), Margin = new Thickness(0, 8, 0, 4) });
        SetDock(top, Dock.Top);
        dock.Children.Add(top);
        var bottom = new StackPanel();
        bottom.Children.Add(new Border { Height = 1, Background = Res("Line"), Margin = new Thickness(0, 4, 0, 0) });
        bottom.Children.Add(footer);
        SetDock(bottom, Dock.Bottom);
        dock.Children.Add(bottom);
        dock.Children.Add(_listScroll);
        _browserHost.Child = dock;

        _find.TextChanged += (_, _) => Fill();
        _find.PreviewKeyDown += BrowserKey;
    }

    const string SearchIcon = "M10.5,4 a6.5,6.5 0 1 0 0.01,0 Z M15.3,15.3 L21,21";

    static Brush Tint(byte alpha) => Res("AccentBrush") is SolidColorBrush a ? Ui.Brush(Color.FromArgb(alpha, a.Color.R, a.Color.G, a.Color.B)) : Res("Hover");

    void BrowserKey(object sender, KeyEventArgs e)
    {
        int n = _rows.Count;
        var mods = Keyboard.Modifiers;
        switch (e.Key)
        {
            case Key.Escape: e.Handled = true; CloseBrowser(); break;
            case Key.O when mods == ModifierKeys.Control: e.Handled = true; CloseBrowser(); break;
            case Key.Down when n > 0: e.Handled = true; MoveRow(Math.Min(n - 1, _rowIndex + 1)); break;
            case Key.Up when n > 0: e.Handled = true; MoveRow(Math.Max(0, _rowIndex - 1)); break;
            case Key.PageDown when n > 0: e.Handled = true; MoveRow(Math.Min(n - 1, _rowIndex + 6)); break;
            case Key.PageUp when n > 0: e.Handled = true; MoveRow(Math.Max(0, _rowIndex - 6)); break;
            case Key.Enter: e.Handled = true; if (_rowIndex < n) OpenEntry(_rows[_rowIndex].Entry); break;
        }
    }

    void MoveRow(int index)
    {
        _rowIndex = index;
        MarkRows();
        if (_rowIndex < _rows.Count) _rows[_rowIndex].Row.BringIntoView();
    }

    void MarkRows()
    {
        for (int i = 0; i < _rows.Count; i++)
        {
            var b = _rows[i].Row;
            bool on = i == _rowIndex;
            b.Background = on ? Tint(0x30) : Brushes.Transparent;
            b.BorderBrush = on ? Tint(0x68) : Brushes.Transparent;
        }
    }

    /// <summary>The list for the search text and the account chosen: newest first, a header for each month.</summary>
    void Fill()
    {
        if (_find == null || _list == null || _layers == null) return;
        var q = _find.Text.Trim();
        _findHint!.Visibility = _find.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var words = PaletteSearch.Fold(q).Split(' ', StringSplitOptions.RemoveEmptyEntries);

        // the accounts with notes (the current one always): chips with their counts, when there is more than one
        _layers.Children.Clear();
        var layers = App.OpenStores().Select(s => s.Layer).Where(l => l == App.Settings.Layer || _entries.Any(e => e.Layer == l)).ToList();
        if (!layers.Contains(_browseLayer)) _browseLayer = App.Settings.Layer;
        _layers.Visibility = layers.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var layer in layers)
        {
            int count = _entries.Count(e => e.Layer == layer && Matches(e, words));
            bool on = layer == _browseLayer;
            var chip = new Button
            {
                Style = (Style)Application.Current.Resources["IconButton"], Focusable = false, Padding = new Thickness(9, 2, 9, 3), Margin = new Thickness(0, 0, 6, 0),
                // the icon button's font is the icon font: the name in the text font
                Content = new TextBlock { FontSize = 11, FontFamily = (FontFamily)Application.Current.Resources["UiFont"], Inlines = { new Run(App.AccountName(layer)) { FontWeight = FontWeights.SemiBold }, new Run("  " + count) { Foreground = Res("FgFaint") } } },
                ToolTip = layer == App.Settings.Layer ? L.T("Notatki tego konta") : L.F("Notatki konta „{0}” – otwarcie przełącza konto", App.AccountName(layer)),
            };
            SetActive(chip, on);
            var target = layer;
            chip.Click += (_, _) => { _browseLayer = target; Fill(); _find.Focus(); };
            _layers.Children.Add(chip);
        }

        var shown = _entries.Where(e => e.Layer == _browseLayer && Matches(e, words)).ToList();
        _list.Children.Clear();
        _rows.Clear();
        _rowIndex = 0;
        int month = -1;
        foreach (var e in shown.Take(MaxRows))
        {
            int m = e.Day.Year * 12 + e.Day.Month;
            if (m != month)
            {
                month = m;
                _list.Children.Add(new TextBlock
                {
                    Text = L.Up(L.Culture.DateTimeFormat.MonthNames[e.Day.Month - 1] + " " + e.Day.Year), FontSize = 9.5, FontWeight = FontWeights.SemiBold,
                    Foreground = Res("FgFaint"), Margin = new Thickness(8, _list.Children.Count == 0 ? 2 : 12, 0, 3),
                });
            }
            var row = Row(e, words);
            _rows.Add((row, e));
            _list.Children.Add(row);
        }
        if (shown.Count > MaxRows)
            _list.Children.Add(new TextBlock { Text = L.F("…i {0} starszych – zawęź wyszukiwanie", shown.Count - MaxRows), FontSize = 11, Foreground = Res("FgFaint"), Margin = new Thickness(8, 8, 0, 4) });
        if (shown.Count == 0)
            _list.Children.Add(new TextBlock
            {
                Text = q.Length > 0 ? L.F("Nic nie pasuje do „{0}”.", q) : L.T("Nie ma jeszcze notatek. Każdy dzień, w którym coś zapiszesz, pojawi się tutaj."),
                FontSize = 12, Foreground = Res("FgFaint"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 8, 8, 4),
            });
        int total = _entries.Count(e => e.Layer == _browseLayer);
        _browserCount!.Text = q.Length > 0 ? L.F("{0} z {1}", shown.Count, total) : L.F("dni z notatkami: {0}", total);
        MarkRows();
        _listScroll?.ScrollToTop();
    }

    static bool Matches(NoteEntry e, string[] words) => words.All(w => e.Search.Contains(w, StringComparison.Ordinal));

    Border Row(NoteEntry e, string[] words)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bool today = e.Day == DateTime.Today;
        bool open = e.Day == _day && e.Layer == App.Settings.Layer;
        // the day as on the board's headers: the number, the day's short name under it
        var date = new StackPanel { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 0, 0) };
        date.Children.Add(new TextBlock { Text = e.Day.Day.ToString(), FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = today ? Res("AccentBrush") : Res("Fg"), HorizontalAlignment = HorizontalAlignment.Center });
        date.Children.Add(new TextBlock { Text = L.Up(L.Culture.DateTimeFormat.GetAbbreviatedDayName(e.Day.DayOfWeek).TrimEnd('.')), FontSize = 9, FontWeight = FontWeights.SemiBold, Foreground = Res("FgFaint"), HorizontalAlignment = HorizontalAlignment.Center });
        grid.Children.Add(date);

        var text = new StackPanel { Margin = new Thickness(6, 0, 0, 0) };
        Grid.SetColumn(text, 1);
        var title = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Res("Fg"), TextTrimming = TextTrimming.CharacterEllipsis };
        Lit(title, e.Title, 0, e.Folded, 0, words);
        text.Children.Add(title);
        if (e.Body.Length > 0)
        {
            // searching: the preview starts near the first match in the text below the title
            int bodyAt = e.Title.Length + 1, from = int.MaxValue;
            foreach (var w in words)
                if (e.Folded.IndexOf(w, bodyAt, StringComparison.Ordinal) is var i && i >= 0) from = Math.Min(from, i - bodyAt);
            if (from == int.MaxValue || from <= 40) from = 0;
            else { from -= 30; int sp = e.Body.IndexOf(' ', from); if (sp > 0 && sp < from + 12) from = sp + 1; }
            var preview = new TextBlock { FontSize = 11.5, Foreground = Res("FgDim"), TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0) };
            preview.MaxHeight = preview.FontSize * 1.34 * 2 + 1; // two lines
            if (from > 0) preview.Inlines.Add(new Run("…"));
            Lit(preview, e.Body, from, e.Folded, bodyAt + from, words);
            text.Children.Add(preview);
        }
        grid.Children.Add(text);

        var side = new StackPanel { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(8, 2, 0, 0) };
        Grid.SetColumn(side, 2);
        if (open || today)
            side.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(6), Padding = new Thickness(6, 0, 6, 1), HorizontalAlignment = HorizontalAlignment.Right, Background = Tint(open ? (byte)0x40 : (byte)0x20),
                Child = new TextBlock { Text = open ? L.T("otwarta") : L.T("dziś"), FontSize = 9.5, FontWeight = FontWeights.SemiBold, Foreground = Res("Fg") },
            });
        if (e.Todos > 0)
            side.Children.Add(new TextBlock { Text = $"✓ {e.Done}/{e.Todos}", FontSize = 10.5, Foreground = Res(e.Done == e.Todos ? "AccentBrush" : "FgFaint"), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 3, 0, 0) });
        grid.Children.Add(side);

        var row = new Border
        {
            Child = grid, Padding = new Thickness(6, 5, 8, 6), CornerRadius = new CornerRadius(7), Cursor = Cursors.Hand, Background = Brushes.Transparent,
            BorderThickness = new Thickness(1), BorderBrush = Brushes.Transparent, Margin = new Thickness(0, 0, 0, 1),
            ToolTip = e.Day.ToString("dddd, d MMMM yyyy", L.Culture),
        };
        ToolTipService.SetInitialShowDelay(row, 700);
        System.Windows.Automation.AutomationProperties.SetName(row, e.Day.ToString("yyyy-MM-dd") + " " + e.Title);
        row.MouseLeftButtonUp += (_, ev) => { ev.Handled = true; OpenEntry(e); };
        row.MouseEnter += (_, _) => { int i = _rows.FindIndex(r => ReferenceEquals(r.Row, row)); if (i >= 0 && i != _rowIndex) { _rowIndex = i; MarkRows(); } };
        return row;
    }

    /// <summary>A piece of the text with the searched words lit in the accent (found in the folded copy, at the same positions).</summary>
    static void Lit(TextBlock tb, string text, int textAt, string folded, int foldedAt, string[] words)
    {
        int length = text.Length - textAt;
        var lit = new bool[length];
        foreach (var w in words)
            for (int i = folded.IndexOf(w, foldedAt, StringComparison.Ordinal); i >= 0 && i < foldedAt + length; i = folded.IndexOf(w, i + 1, StringComparison.Ordinal))
                for (int k = i; k < i + w.Length && k < foldedAt + length; k++) lit[k - foldedAt] = true;
        for (int i = 0; i < length;)
        {
            int j = i;
            while (j < length && lit[j] == lit[i]) j++;
            var piece = text.Substring(textAt + i, j - i);
            tb.Inlines.Add(lit[i] ? new Run(piece) { Foreground = Res("AccentBrush"), FontWeight = FontWeights.Bold } : new Run(piece));
            i = j;
        }
    }

    // ---------- dev ----------

    /// <summary>Dev runs (--open notes-browser): the list of all notes on the editor on screen.</summary>
    public static void DevBrowser()
    {
        if (_shown != null && _shown.TryGetTarget(out var e)) e.OpenBrowser();
    }

    /// <summary>
    /// Dev runs (--open notes-type --keys …): types into the editor on screen through WPF's own input events – key down (the
    /// editor's handlers and its commands) and text input (WPF's own typing, queued as with fast keys) – so no window has to be
    /// in front. Plain characters, {ENTER} {TAB} {BS} {LEFT} {RIGHT} {UP} {DOWN} {HOME} {END}, {RICH} / {SRC} (the way of writing),
    /// {STATE} (writes the lit toolbar buttons, the note and the selection). Returns the Markdown and the states.
    /// </summary>
    public static string DevType(string keys)
    {
        if (_shown == null || !_shown.TryGetTarget(out var ed)) return "no editor";
        var log = new StringBuilder();
        void Pump() => ed.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle); // what WPF queued runs, as between real keys
        for (int i = 0; i < keys.Length; i++)
        {
            UIElement target = ed._source ? ed._src : ed._box;
            if (!ed.BrowserOpen && !target.IsKeyboardFocusWithin) Keyboard.Focus(target); // the board leaves the keys of a focused editor alone
            var src = PresentationSource.FromVisual(target);
            Key? key = null;
            string? text = null;
            if (keys[i] == '{' && keys.IndexOf('}', i) is var j && j > i + 1)
            {
                var name = keys[(i + 1)..j];
                i = j;
                if (name is "RICH" or "SRC") { if (ed._source != (name == "SRC")) ed.ToggleSource(); Pump(); continue; }
                if (name == "BROWSE") { ed.OpenBrowser(); Pump(); continue; }
                if (name.StartsWith("FIND:")) { ed._find!.Text = name[5..]; Pump(); log.AppendLine("found: " + string.Join(", ", ed._rows.Select(r => r.Entry.Day.ToString("MM-dd") + " " + r.Entry.Title))); continue; }
                if (name is "NEXT" or "PICK" or "ESC")
                {
                    var key2 = name switch { "NEXT" => Key.Down, "PICK" => Key.Enter, _ => Key.Escape };
                    ed._find!.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(ed._find)!, Environment.TickCount, key2) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                    Pump();
                    continue;
                }
                if (name.StartsWith("BTN:") && ed._stateButtons.FirstOrDefault(b => b.State == name[4..]).Button is { } btn)
                { btn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, btn)); Pump(); continue; }
                if (name == "STATE") { Pump(); log.Append("state: ").Append(string.Join(",", ed._stateButtons.Where(b => b.Button.Tag is true).Select(b => b.State))).Append("  |  ").Append(ed.Markdown.Replace("\n", " ⏎ ")).Append("  | sel '").Append(ed._source ? ed._src.SelectedText : ed._box.Selection.Text).AppendLine("'"); continue; }
                key = name switch
                {
                    "ENTER" => Key.Enter, "TAB" => Key.Tab, "BS" => Key.Back, "LEFT" => Key.Left, "RIGHT" => Key.Right,
                    "UP" => Key.Up, "DOWN" => Key.Down, "HOME" => Key.Home, "END" => Key.End, _ => null,
                };
                if (key == null) text = name;
            }
            else
            {
                text = keys[i].ToString();
                if (keys[i] == ' ') key = Key.Space;
            }
            if (key is { } k && src != null)
            {
                var down = new KeyEventArgs(Keyboard.PrimaryDevice, src, Environment.TickCount, k) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                target.RaiseEvent(down);
                if (!down.Handled)
                {
                    var d2 = new KeyEventArgs(Keyboard.PrimaryDevice, src, Environment.TickCount, k) { RoutedEvent = Keyboard.KeyDownEvent };
                    target.RaiseEvent(d2);
                }
                if (down.Handled || k == Key.Space) text = null; // taken by the editor (a space that made a list) – or WPF's own space command typed it
            }
            if (text != null)
            {
                var comp = new TextComposition(InputManager.Current, target, text);
                var pre = new TextCompositionEventArgs(Keyboard.PrimaryDevice, comp) { RoutedEvent = TextCompositionManager.PreviewTextInputEvent };
                target.RaiseEvent(pre);
                if (!pre.Handled) target.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, comp) { RoutedEvent = TextCompositionManager.TextInputEvent });
            }
            Pump();
        }
        Pump();
        return ed.Markdown + "\n----\n" + log;
    }
}
