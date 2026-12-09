using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace TaskWall;

/// <summary>
/// The command palette (Ctrl+K): a glass panel in the middle of the board with a search field and every board action
/// (the list in BoardWindow.Keys.cs) – matched loosely ("ustwienia", "2t", "zrob" find "Ustawienia", "2 tygodnie",
/// "zrobione"; Polish letters with or without their marks), the shortcut on the right as key caps, ↑ ↓ Enter Esc. Empty,
/// it lists the last used actions first. The text itself can also be a date to go to, a task to add or a search.
/// </summary>
public partial class BoardWindow
{
    Grid? _palette;          // the dimmed layer over the board with the panel on it
    Border? _palettePanel;
    TextBox? _paletteBox;
    TextBlock? _palettePlaceholder;
    StackPanel? _paletteList;
    ScrollViewer? _paletteScroll;
    List<Command> _shown = new();
    readonly List<Border> _paletteRows = new();
    int _paletteIndex;

    /// <summary>Dev runs (--open palette=text): a task picked with ↓, the palette open with that text in it.</summary>
    public void DevPalette(string text)
    {
        Arrow(Key.Down, false);
        Arrow(Key.Down, false);
        OpenPalette();
        bool run = text.StartsWith("run:");
        _paletteBox!.Text = run ? text[4..] : text;
        if (run && _shown.Count > 0) RunPalette(_shown[0]); // "run:na jutro" – the first match, done
    }

    public void OpenPalette()
    {
        HideHints();
        if (_palette == null) BuildPalette();
        _palettePanel!.Margin = new Thickness(0, Math.Max(40, BodyRoot.ActualHeight * 0.12), 0, 0);
        _palette!.Visibility = Visibility.Visible;
        _paletteBox!.Text = "";
        FillPalette();
        if (Anim.On)
        {
            _palette.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));
            Anim.Enter(_palettePanel, 0, -10, 200);
        }
        Activate();
        Dispatcher.BeginInvoke(() => { _paletteBox.Focus(); Keyboard.Focus(_paletteBox); }, System.Windows.Threading.DispatcherPriority.Input);
    }

    void BuildPalette()
    {
        _paletteBox = new TextBox
        {
            FontSize = 15.5, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Foreground = Res("Fg"), CaretBrush = Res("Fg"),
            Padding = new Thickness(0, 4, 2, 4), VerticalContentAlignment = VerticalAlignment.Center,
        };
        System.Windows.Automation.AutomationProperties.SetName(_paletteBox, L.T("Paleta komend"));
        _palettePlaceholder = new TextBlock
        {
            Text = L.T("Wpisz komendę, datę („pt”, „12.11”, „T45”), zadanie do dodania albo czego szukać…"),
            FontSize = 15.5, Foreground = Res("FgFaint"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 0, 0),
            IsHitTestVisible = false, TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var icon = Icons.Search(17);
        icon.Margin = new Thickness(0, 0, 10, 0);
        icon.Opacity = 0.7;
        icon.VerticalAlignment = VerticalAlignment.Center;
        var field = new Grid();
        field.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        field.ColumnDefinitions.Add(new ColumnDefinition());
        field.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        field.Children.Add(icon);
        Grid.SetColumn(_palettePlaceholder, 1);
        Grid.SetColumn(_paletteBox, 1);
        field.Children.Add(_palettePlaceholder);
        field.Children.Add(_paletteBox);
        var esc = KeyCaps.Make("Esc", 10);
        esc.VerticalAlignment = VerticalAlignment.Center;
        esc.Margin = new Thickness(10, 0, 0, 0);
        Grid.SetColumn(esc, 2);
        field.Children.Add(esc);

        _paletteList = new StackPanel();
        _paletteScroll = new ScrollViewer
        {
            Content = _paletteList, MaxHeight = 420, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false,
        };
        var footer = new WrapPanel { Margin = new Thickness(2, 8, 0, 0) };
        void Foot(string keys, string what)
        {
            var cap = KeyCaps.Make(keys, 9.5);
            cap.VerticalAlignment = VerticalAlignment.Center;
            footer.Children.Add(cap);
            footer.Children.Add(new TextBlock { Text = what, FontSize = 10.5, Foreground = Res("FgFaint"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 14, 0) });
        }
        Foot("↑ ↓", L.T("wybór"));
        Foot("Enter", L.T("wykonaj"));
        Foot("Esc", L.T("zamknij"));
        footer.Children.Add(new TextBlock { Text = L.T("przytrzymaj Ctrl na tablicy: skróty"), FontSize = 10.5, Foreground = Res("FgFaint"), VerticalAlignment = VerticalAlignment.Center });

        var stack = new StackPanel();
        stack.Children.Add(field);
        stack.Children.Add(new Border { Height = 1, Background = Res("Line"), Margin = new Thickness(-16, 8, -16, 6) });
        stack.Children.Add(_paletteScroll);
        stack.Children.Add(new Border { Height = 1, Background = Res("Line"), Margin = new Thickness(-16, 6, -16, 0) });
        stack.Children.Add(footer);
        _palettePanel = new Border
        {
            Width = 640, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
            Padding = new Thickness(16, 12, 16, 10), CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1), Child = stack,
            Effect = new DropShadowEffect { BlurRadius = 36, ShadowDepth = 8, Opacity = 0.45, Color = Colors.Black },
        };
        _palettePanel.SetResourceReference(Border.BackgroundProperty, "MenuBg");
        _palettePanel.SetResourceReference(Border.BorderBrushProperty, "MenuBorder");

        // the board dimmed a little behind it; a click there closes the palette
        _palette = new Grid { Background = B(Color.FromArgb(Th.Light ? (byte)0x1C : (byte)0x30, 0, 0, 0)), Visibility = Visibility.Collapsed };
        _palette.Children.Add(_palettePanel);
        _palette.MouseLeftButtonDown += (_, e) => { if (ReferenceEquals(e.OriginalSource, _palette)) { e.Handled = true; ClosePalette(); } };
        Grid.SetColumnSpan(_palette, 2);
        Panel.SetZIndex(_palette, 1000);
        BodyRoot.Children.Add(_palette);
        _paletteBox.TextChanged += (_, _) => FillPalette();
        _paletteBox.PreviewKeyDown += PaletteKey;
        _paletteBox.LostKeyboardFocus += (_, e) => { if (e.NewFocus is not DependencyObject f || !IsInside(f, _palette)) ClosePalette(); };
    }

    void ClosePalette()
    {
        if (_palette == null || _palette.Visibility != Visibility.Visible) return;
        _palette.BeginAnimation(OpacityProperty, null);
        _palette.Visibility = Visibility.Collapsed;
    }

    void PaletteKey(object sender, KeyEventArgs e)
    {
        int n = _shown.Count;
        switch (e.Key)
        {
            case Key.Escape: e.Handled = true; ClosePalette(); break;
            case Key.Down or Key.Tab when n > 0 && Keyboard.Modifiers != ModifierKeys.Shift: e.Handled = true; MovePalette((_paletteIndex + 1) % n); break;
            case Key.Up when n > 0: e.Handled = true; MovePalette((_paletteIndex + n - 1) % n); break;
            case Key.Tab when n > 0: e.Handled = true; MovePalette((_paletteIndex + n - 1) % n); break; // Shift+Tab
            case Key.PageDown when n > 0: e.Handled = true; MovePalette(Math.Min(n - 1, _paletteIndex + 8)); break;
            case Key.PageUp when n > 0: e.Handled = true; MovePalette(Math.Max(0, _paletteIndex - 8)); break;
            case Key.Enter: e.Handled = true; if (_paletteIndex < n) RunPalette(_shown[_paletteIndex]); break;
        }
    }

    void MovePalette(int index)
    {
        _paletteIndex = index;
        MarkPalette();
        if (_paletteIndex < _paletteRows.Count) _paletteRows[_paletteIndex].BringIntoView();
    }

    void RunPalette(Command c)
    {
        ClosePalette();
        Remember(c);
        Dispatcher.BeginInvoke(() =>
        {
            try { c.Run(); } catch (Exception ex) { Log.Error("palette " + c.Title, ex); }
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    /// <summary>The last used actions (on this computer) come first in the empty palette.</summary>
    static void Remember(Command c)
    {
        if (c.Key.Length == 0) return;
        var recent = S.PaletteRecent ??= new List<string>();
        recent.Remove(c.Key);
        recent.Insert(0, c.Key);
        if (recent.Count > 8) recent.RemoveRange(8, recent.Count - 8);
        SettingsStore.Save(S);
    }

    void FillPalette()
    {
        var q = _paletteBox!.Text.Trim();
        _palettePlaceholder!.Visibility = _paletteBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var all = PaletteCommands();
        var groups = new List<(string? Header, List<Command> Items)>();
        if (q.Length == 0)
        {
            // the last used first, then everything by its group
            var byKey = all.Where(c => c.Key.Length > 0).GroupBy(c => c.Key).ToDictionary(g => g.Key, g => g.First());
            var recent = (S.PaletteRecent ?? new List<string>()).Select(k => byKey.GetValueOrDefault(k)).OfType<Command>().Take(5).ToList();
            if (recent.Count > 0) groups.Add((L.T("Ostatnio używane"), recent));
            foreach (var g in all.GroupBy(c => c.Group)) groups.Add((g.Key, g.ToList()));
        }
        else
        {
            var recent = S.PaletteRecent ?? new List<string>();
            var found = all.Select(c => (c, score: PaletteSearch.Score(c.Title, q) is var s && s >= 0 ? s : PaletteSearch.Score(c.Title + " " + c.Group + " " + c.Keys, q) is var s2 && s2 >= 0 ? Math.Max(1, s2 - 25) : -1))
                .Where(x => x.score >= 0)
                // better match first; equal ones: the more recently used first, then the list's order
                .OrderByDescending(x => x.score).ThenBy(x => recent.IndexOf(x.c.Key) is var r && r >= 0 ? r : int.MaxValue)
                .Select(x => x.c).Take(30).ToList();
            // what the text itself can be: a date to go to, a task to add, a search
            if (WeekOrDay(q) is { } day)
                found.Insert(0, new Command(L.F("Pokaż {0}", day.ToString("dddd d MMMM yyyy", Pl)), L.T("Przejdź"), () => { _sel = null; JumpTo(day); }, Id: ""));
            var target = _sel?.Day ?? (IsWeekView ? DayKey(_view == ViewMode.Day ? _dayDate : DateTime.Today) : DayKey(DateTime.Today));
            found.Add(new Command(L.F("Dodaj zadanie: {0}", q), L.T("Dodaj"), () =>
            {
                if (AddChange(q, target, out _) is { } change) Do(change);
            }, Hint: L.F("na {0} (albo dzień z tekstu: „jutro”, „pt”)", ParseKey(target).ToString("ddd d MMM", Pl)), Id: ""));
            found.Add(new Command(L.F("Szukaj: {0}", q), L.T("Szukaj"), () => ShowSearch(q), Id: ""));
            groups.Add((null, found));
        }

        _shown = new List<Command>();
        _paletteRows.Clear();
        _paletteIndex = 0;
        _paletteList!.Children.Clear();
        foreach (var (header, items) in groups)
        {
            if (header != null)
                _paletteList.Children.Add(new TextBlock
                {
                    Text = L.Up(header), FontSize = 9.5, FontWeight = FontWeights.SemiBold, Foreground = Res("FgFaint"),
                    Margin = new Thickness(8, _paletteList.Children.Count == 0 ? 2 : 10, 0, 3),
                });
            foreach (var c in items)
            {
                var row = PaletteRow(c, q.Length > 0);
                _shown.Add(c);
                _paletteRows.Add(row);
                _paletteList.Children.Add(row);
            }
        }
        if (_shown.Count == 0) _paletteList.Children.Add(new TextBlock { Text = L.T("Nic nie pasuje."), Foreground = Res("FgFaint"), Margin = new Thickness(8, 4, 0, 4) });
        MarkPalette();
        _paletteScroll?.ScrollToTop();
    }

    Border PaletteRow(Command c, bool showGroup)
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new TextBlock { FontSize = 13, Foreground = Res("Fg"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        title.Inlines.Add(new System.Windows.Documents.Run(c.Title));
        if (c.Hint != null) title.Inlines.Add(new System.Windows.Documents.Run("   " + c.Hint) { Foreground = Res("FgFaint"), FontSize = 11 });
        row.Children.Add(title);
        if (showGroup) // searching: the group tells where a match comes from
        {
            var group = new TextBlock { Text = L.Up(c.Group), FontSize = 9, FontWeight = FontWeights.SemiBold, Foreground = Res("FgFaint"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
            Grid.SetColumn(group, 1);
            row.Children.Add(group);
        }
        if (c.Keys != null)
        {
            var keys = KeyCaps.Make(c.Keys, 10);
            keys.VerticalAlignment = VerticalAlignment.Center;
            keys.Margin = new Thickness(12, 0, 0, 0);
            Grid.SetColumn(keys, 2);
            row.Children.Add(keys);
        }
        var item = new Border { Child = row, Padding = new Thickness(8, 5, 8, 5), CornerRadius = new CornerRadius(7), Cursor = Cursors.Hand, Background = Brushes.Transparent, MinHeight = 30 };
        item.MouseLeftButtonUp += (_, e) => { e.Handled = true; RunPalette(c); };
        item.MouseEnter += (_, _) => { if (_shown.IndexOf(c) is var i && i >= 0 && i != _paletteIndex) { _paletteIndex = i; MarkPalette(); } };
        return item;
    }

    void MarkPalette()
    {
        for (int i = 0; i < _paletteRows.Count; i++)
        {
            var b = _paletteRows[i];
            bool on = i == _paletteIndex;
            b.Background = on ? AccentTint(0x38) : Brushes.Transparent;
            b.BorderBrush = on ? AccentTint(0x70) : null;
            b.BorderThickness = new Thickness(on ? 1 : 0);
            b.Padding = new Thickness(on ? 7 : 8, on ? 4 : 5, on ? 7 : 8, on ? 4 : 5); // the frame takes the padding's place
        }
    }

    /// <summary>The accent colour at an alpha (the selected row of the palette, a focused toolbar button).</summary>
    static Brush AccentTint(byte alpha) => Res("AccentBrush") is SolidColorBrush a ? B(Color.FromArgb(alpha, a.Color.R, a.Color.G, a.Color.B)) : B(Th.Ink(0x24));
}

/// <summary>
/// The palette's loose matching: every word typed is found in the title – as it stands (best at the start of the title or
/// of a word), as the initials of its words ("2t" → "2 tygodnie") or as its letters in order with a few gaps
/// ("ustwnia" → "ustawienia"); no case, Polish letters with or without their marks ("zrob" → "Zrobione").
/// </summary>
static class PaletteSearch
{
    /// <summary>Lower case without the marks: "Zażółć gęślą jaźń" → "zazolc gesla jazn" (ł has none in Unicode: by hand).</summary>
    public static string Fold(string s)
    {
        var d = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (var ch in d)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
            sb.Append(ch is 'ł' or 'Ł' ? 'l' : char.ToLowerInvariant(ch));
        }
        return sb.ToString();
    }

    /// <summary>How well the query matches the text: -1 = not at all, higher = better (0 for an empty query).</summary>
    public static int Score(string text, string query)
    {
        var t = Fold(text);
        int total = 0;
        foreach (var w in Fold(query).Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            int s = Word(t, w);
            if (s < 0) return -1;
            total += s;
        }
        return total;
    }

    static int Word(string t, string w)
    {
        int i = t.IndexOf(w, StringComparison.Ordinal);
        if (i == 0) return 100 + w.Length;
        if (i > 0) return (char.IsLetterOrDigit(t[i - 1]) ? 50 : 80) + w.Length;
        if (Initials(t, w)) return 45;
        if (w.Length < 3) return -1; // one or two letters scattered over the title: too loose
        // the letters in order; every jump over other letters costs, too many and it's no match
        int pos = -1, gaps = 0;
        foreach (var ch in w)
        {
            int n = t.IndexOf(ch, pos + 1);
            if (n < 0) return -1;
            if (pos >= 0 && n > pos + 1) gaps++;
            pos = n;
        }
        return gaps > Math.Max(1, w.Length / 2) ? -1 : Math.Max(1, 30 - gaps * 5);
    }

    /// <summary>Each letter typed starts a word of the text, in order ("2t" → "2 tygodnie", "po" → "Poprzedni okres").</summary>
    static bool Initials(string t, string w)
    {
        if (w.Length < 2) return false;
        int k = 0;
        for (int i = 0; i < t.Length && k < w.Length; i++)
            if (char.IsLetterOrDigit(t[i]) && (i == 0 || !char.IsLetterOrDigit(t[i - 1])) && t[i] == w[k]) k++;
        return k == w.Length;
    }

    /// <summary>Self-test cases (Dev --selftest).</summary>
    public static IEnumerable<(string Name, bool Ok)> SelfTest()
    {
        yield return ("palette: Polish letters folded (ł too)", Fold("Zażółć gęślą jaźń ŁÓDŹ") == "zazolc gesla jazn lodz");
        yield return ("palette: without the marks ('miesiac', 'wyglad', 'zrob')", Score("Miesiąc", "miesiac") > 0 && Score("Ustawienia: Wygląd", "wyglad") > 0 && Score("Zrobione", "zrob") > 0);
        yield return ("palette: with the marks typed too", Score("Wyłącz animacje", "wyłącz anim") > 0 && Score("Wylacz animacje", "wyłącz") > 0);
        yield return ("palette: initials ('2t' → 2 tygodnie) and a typo-like gap ('ustwnia' → Ustawienia)", Score("2 tygodnie", "2t") > 0 && Score("Ustawienia", "ustwnia") > 0);
        yield return ("palette: no match ('xyz', two scattered letters)", Score("Archiwum", "xyz") < 0 && Score("Raport", "ro") < 0);
        yield return ("palette: the start of the title beats the middle ('rok': Rok over Pokaż rok…)", Score("Rok", "rok") > Score("Pokaż rok", "rok") && Score("Pokaż rok", "rok") > Score("Wyrok", "rok"));
        yield return ("palette: every word must match ('ust wyg' yes, 'ust xyz' no)", Score("Ustawienia: Wygląd", "ust wyg") > 0 && Score("Ustawienia: Wygląd", "ust xyz") < 0);
    }
}
