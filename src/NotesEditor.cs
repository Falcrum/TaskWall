using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Navigation;
using System.Windows.Threading;

namespace TaskWall;

/// <summary>
/// The day's notebook (next to the day view's timeline), kept as Markdown (it syncs as plain text and stays readable).
/// Two ways to write, like Typora: formatted (the Markdown marks turn into formatting as they are typed – "# ", "- ",
/// "1. ", "[] ", "> ", "---" / "```" + Enter, **bold**, *italic*, ~~strike~~, `code`, [text](url); pasted Markdown is
/// formatted too) and the plain Markdown source. Headings 1–6, bold / italic / strike / code, links, bullet and numbered
/// lists, check boxes, quotes, code blocks and dividers.
/// Check boxes are characters (☐ / ☑) at the start of the line – click them; Backspace and Ctrl+Z treat them as text
/// (no controls inside the text: those broke deleting and undo).
/// Lists are plain paragraphs with a kind (Tag: "bullet", "number", "todo") and a level (<see cref="DepthProperty"/>), indented
/// by their margin; their marks are drawn on a layer over the text (<see cref="RenderMarks"/>): a dot that gets lighter and
/// changes shape with the level, numbers that carry their parents' ("2.1", "2.1.3"). The same pass draws the line numbers in the
/// gutter on the left (a button in the toolbar, like a code editor). WPF's own List was dropped: it could not number "2.1", put
/// a paragraph's full spacing between items and kept check boxes out of the nesting.
/// </summary>
public sealed class NotesEditor : DockPanel
{
    readonly RichTextBox _box = new()
    {
        Background = Brushes.Transparent, BorderThickness = new Thickness(0), AcceptsTab = true, AcceptsReturn = true, IsDocumentEnabled = true,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 4, 4, 4), UndoLimit = 300,
    };
    readonly TextBox _src = new()
    {
        Background = Brushes.Transparent, BorderThickness = new Thickness(0), AcceptsTab = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 4, 4, 4), UndoLimit = 300, Visibility = Visibility.Collapsed,
    };
    readonly DispatcherTimer _save = new() { Interval = TimeSpan.FromMilliseconds(700) };
    readonly List<(Button Button, bool Source)> _modeButtons = new();
    readonly TextBlock _hint = new();
    bool _loading;
    bool _source;
    string _last = "";
    static double Base => App.Settings.FontSize;
    /// <summary>One level of a list: the room for its mark, and how far a nested item moves in.</summary>
    static double Step => Math.Round(Base * 1.7);
    const int MaxDepth = 6;

    /// <summary>A list item's level (0 = not nested). An attached value: kept by Ctrl+Z like the margin it sets.</summary>
    public static readonly DependencyProperty DepthProperty = DependencyProperty.RegisterAttached("Depth", typeof(int), typeof(NotesEditor), new PropertyMetadata(0));
    static int DepthOf(Paragraph p) => (int)p.GetValue(DepthProperty);

    /// <summary>The marks of the lists (over the text) and the line numbers (the gutter), drawn after each change, scroll and resize.</summary>
    readonly Canvas _marks = new() { IsHitTestVisible = false, ClipToBounds = true };
    /// <summary>Short effects over the text (the tick's pop, the check box's hover); not cleared by <see cref="RenderMarks"/>.</summary>
    readonly Canvas _fx = new() { IsHitTestVisible = false, ClipToBounds = true };
    Border? _hover;
    readonly Canvas _gutter = new() { ClipToBounds = true };
    readonly Border _gutterHost = new() { Margin = new Thickness(0, 0, 8, 0), BorderThickness = new Thickness(0, 0, 1, 0) };
    /// <summary>Check boxes done / all and the words, at the end of the toolbar.</summary>
    readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 4, 0), FontSize = 11 };
    Button? _numbersButton;
    bool _marksQueued;
    static readonly FontFamily Mono = new("Cascadia Mono, Consolas, Courier New");
    static readonly FontFamily Symbols = new("Segoe UI Symbol");
    const string Unchecked = "☐", Checked = "☑";

    /// <summary>
    /// The text changed (Markdown), a moment after the last key; with the text it was typed over (what was loaded or
    /// saved last), so the store can tell when another computer's version came in meanwhile.
    /// </summary>
    public event Action<string, string>? Changed;
    /// <summary>Typed into since the last load / save (only then is the text saved, and a newer stored one waits).</summary>
    bool _dirty;
    /// <summary>The export button (the day view knows the other days' notes).</summary>
    public event Action<FrameworkElement>? ExportClicked;
    public bool Editing => _box.IsKeyboardFocusWithin || _src.IsKeyboardFocusWithin;
    public string Markdown => _source ? _src.Text.Replace("\r", "") : Serialize();

    static Brush Res(string key) => (Brush)Application.Current.Resources[key];

    public NotesEditor()
    {
        _box.Foreground = Res("Fg");
        _box.CaretBrush = Res("Fg");
        _box.SelectionBrush = Res("AccentBrush");
        _box.Document.PagePadding = new Thickness(0);
        _box.Document.FontFamily = (FontFamily)Application.Current.Resources["UiFont"];
        _box.Document.FontSize = Base;
        _src.Foreground = Res("Fg");
        _src.CaretBrush = Res("Fg");
        _src.SelectionBrush = Res("AccentBrush");
        _src.FontFamily = Mono;
        _src.FontSize = Base - 0.5;

        Children.Add(BuildToolbar());
        var area = new Grid();
        area.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        area.ColumnDefinitions.Add(new ColumnDefinition());
        _gutterHost.BorderBrush = Res("Line");
        _gutterHost.Child = _gutter;
        area.Children.Add(_gutterHost);
        foreach (var el in new UIElement[] { _box, _src, _marks, _fx, _hint }) Grid.SetColumn(el, 1);
        area.Children.Add(_box);
        area.Children.Add(_src);
        area.Children.Add(_marks);
        area.Children.Add(_fx);
        _box.PreviewMouseMove += (_, e) => UpdateHover(e.GetPosition(_box));
        _box.MouseLeave += (_, _) => HideHover();
        _hint.Text = L.T("Pisz tutaj…  # nagłówek, - lista, [] pole wyboru, **pogrubienie**");
        _hint.Foreground = Res("FgFaint");
        _hint.FontSize = Base - 0.5;
        _hint.Margin = new Thickness(2, 6, 0, 0);
        _hint.IsHitTestVisible = false;
        _hint.TextWrapping = TextWrapping.Wrap;
        area.Children.Add(_hint);
        Children.Add(area);

        _box.TextChanged += (_, _) => { UpdateHint(); QueueMarks(); if (!_loading) { _dirty = true; _save.Stop(); _save.Start(); } };
        _src.TextChanged += (_, _) => { UpdateHint(); QueueMarks(); if (!_loading) { _dirty = true; _save.Stop(); _save.Start(); } };
        // the marks and numbers follow the text: scrolling, a new width (wrapping), the caret's line (the gutter's bright number)
        foreach (var tb in new System.Windows.Controls.Primitives.TextBoxBase[] { _box, _src }) tb.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => QueueMarks()));
        _src.SelectionChanged += (_, _) => QueueMarks();
        _src.PreviewKeyDown += OnSrcKey;
        area.SizeChanged += (_, _) => QueueMarks();
        _status.Foreground = Res("FgFaint");
        _save.Tick += (_, _) => { _save.Stop(); Flush(); };
        _box.PreviewKeyDown += OnKey;
        _box.AddHandler(TextInputEvent, new TextCompositionEventHandler((_, e) => { if (e.Text is "*" or "_" or "~" or "`" or ")") InlineAuto(); }), true);
        _box.PreviewMouseLeftButtonDown += OnBoxMouseDown;
        // over a check box the arrow, not the text's I-beam: the editor's own handler sets the I-beam first (handled), this one
        // (handledEventsToo) overrides it only while the pointer is on the box
        _box.AddHandler(Mouse.QueryCursorEvent, new QueryCursorEventHandler((_, e) =>
        {
            if (OverCheckBox(e.GetPosition(_box)) is not null) { e.Cursor = Cursors.Arrow; e.Handled = true; }
        }), true);
        _box.SelectionChanged += (_, _) => { KeepCaretAfterCheck(); QueueMarks(); };
        _box.AddHandler(Hyperlink.RequestNavigateEvent, new RequestNavigateEventHandler((_, e) =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); } catch { }
            e.Handled = true;
        }));
        DataObject.AddPastingHandler(_box, OnPaste);
        DataObject.AddCopyingHandler(_box, OnCopy);
        _box.LostKeyboardFocus += (_, _) => Flush();
        _src.LostKeyboardFocus += (_, _) => Flush();
        SetMode(App.Settings.NotesSource, save: false);
    }

    // ---------- toolbar: every feature has a button; in the Markdown mode the buttons write the marks ----------

    // One row, always: what doesn't fit the width goes into the "⋯" menu at its end, the rarely used first (the rank: the
    // higher, the sooner it goes); bold, the lists, the check box and undo (rank 0) always stay. Measured from the width
    // there is, not at fixed breakpoints.
    readonly FitRow _bar = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6), ClipToBounds = true };

    /// <summary>A row that asks for no width of its own: it takes the width it is given (the toolbar then fits itself into it).</summary>
    sealed class FitRow : StackPanel
    {
        protected override Size MeasureOverride(Size constraint) => new(0, base.MeasureOverride(constraint).Height);
    }
    /// <summary>The toolbar's items in order: a button (its glyph and tip for the menu), a separator (Button null) or the status.</summary>
    readonly List<(FrameworkElement El, Button? Button, string Glyph, string Tip, int Rank)> _tools = new();
    readonly Dictionary<FrameworkElement, double> _toolWidth = new();
    Button? _more;
    double _fitWidth = -1;
    string _fitStatus = "";

    FrameworkElement BuildToolbar()
    {
        var bar = _bar;
        SetDock(bar, Dock.Top);
        // the ranks: what goes into the "⋯" menu first (higher sooner)
        var ranks = new Dictionary<string, int>
        {
            ["↷"] = 30, ["🗑"] = 29, ["⤓"] = 28, ["H4"] = 27, ["H3"] = 26, ["¶"] = 25, ["#"] = 24, ["MD"] = 23, ["Aa"] = 22, ["H2"] = 21, ["H1"] = 20,
            ["—"] = 18, ["{ }"] = 17, ["❝"] = 16, ["Tx"] = 15, ["</>"] = 14, ["S"] = 13, ["⇤"] = 12, ["⇥"] = 11, ["🔗"] = 10, ["I"] = 9,
        };
        Button Tool(string text, string tip, Action rich, Action? source, FontWeight? weight = null, FontStyle? style = null, TextDecorationCollection? deco = null, FontFamily? font = null, double size = 12)
        {
            var tb = new TextBlock { Text = text, FontFamily = font ?? (FontFamily)Application.Current.Resources["UiFont"], FontSize = size, FontWeight = weight ?? FontWeights.SemiBold, FontStyle = style ?? FontStyles.Normal, TextDecorations = deco };
            var b = new Button { Style = (Style)Application.Current.Resources["IconButton"], Content = tb, ToolTip = tip, Padding = new Thickness(6, 2, 6, 3), Focusable = false, MinWidth = 24 };
            ToolTipService.SetInitialShowDelay(b, 350);
            b.Click += (_, _) =>
            {
                if (_source) { (source ?? (() => { }))(); _src.Focus(); }
                else { rich(); _box.Focus(); }
            };
            bar.Children.Add(b);
            _tools.Add((b, b, text, tip, ranks.TryGetValue(text, out var r) ? r : 0));
            return b;
        }
        void Sep()
        {
            var sep = new Border { Width = 1, Height = 14, Margin = new Thickness(4, 0, 4, 0), Background = Res("Line"), VerticalAlignment = VerticalAlignment.Center };
            bar.Children.Add(sep);
            _tools.Add((sep, null, "", "", -1));
        }

        // the two ways of writing
        foreach (var (label, tip, src) in new[] { ("Aa", L.T("Tekst sformatowany (znaki Markdown od razu formatują tekst)"), false), ("MD", L.T("Źródło Markdown (czysty tekst ze znakami)"), true) })
        {
            var b = Tool(label, tip, () => { }, null, FontWeights.Bold, size: 11);
            b.Click += (_, _) => SetMode(src, save: true);
            _modeButtons.Add((b, src));
        }
        _numbersButton = Tool("#", L.T("Numery linii (jak w edytorze kodu)"), () => { }, null, FontWeights.SemiBold, size: 12);
        _numbersButton.Click += (_, _) => ToggleLineNumbers();
        UpdateNumbersButton();
        Sep();
        Tool("H1", L.T("Nagłówek 1  (# spacja, Ctrl+1)"), () => SetBlock("h1"), () => SrcPrefix("# "));
        Tool("H2", L.T("Nagłówek 2  (## spacja, Ctrl+2)"), () => SetBlock("h2"), () => SrcPrefix("## "));
        Tool("H3", L.T("Nagłówek 3  (### spacja, Ctrl+3)"), () => SetBlock("h3"), () => SrcPrefix("### "));
        Tool("H4", L.T("Nagłówek 4  (#### spacja)"), () => SetBlock("h4"), () => SrcPrefix("#### "));
        Tool("¶", L.T("Zwykły tekst  (Ctrl+0)"), () => SetBlock(null), () => SrcPrefix(""));
        Sep();
        Tool("B", L.T("Pogrubienie  (Ctrl+B, **tekst**)"), () => EditingCommands.ToggleBold.Execute(null, _box), () => SrcWrap("**"), FontWeights.Bold);
        Tool("I", L.T("Kursywa  (Ctrl+I, *tekst*)"), () => EditingCommands.ToggleItalic.Execute(null, _box), () => SrcWrap("*"), FontWeights.Normal, FontStyles.Italic);
        Tool("S", L.T("Przekreślenie  (Ctrl+Shift+S, ~~tekst~~)"), ToggleStrike, () => SrcWrap("~~"), FontWeights.Normal, null, TextDecorations.Strikethrough);
        Tool("</>", L.T("Kod w tekście  (Ctrl+E, `tekst`)"), ToggleCode, () => SrcWrap("`"), FontWeights.Normal, null, null, Mono, 11);
        Tool("🔗", L.T("Link  (Ctrl+K, [tekst](https://…))"), InsertLink, SrcLink, FontWeights.Normal, font: Symbols, size: 11);
        Tool("Tx", L.T("Usuń formatowanie zaznaczenia"), () => _box.Selection.ClearAllProperties(), SrcStrip, FontWeights.Normal, null, TextDecorations.Strikethrough, size: 11);
        Sep();
        Tool("•", L.T("Lista  (- spacja, Ctrl+Shift+8)"), () => ToggleList("bullet"), () => SrcPrefix("- "));
        Tool("1.", L.T("Lista numerowana  (1. spacja, Ctrl+Shift+7) – zagnieżdżona numeruje 2.1, 2.2 …"), () => ToggleList("number"), () => SrcPrefix("1. "));
        Tool(Unchecked, L.T("Pole wyboru  ([] spacja, Ctrl+Shift+9; klik w pole albo Ctrl+Enter zaznacza)"), ToggleTodo, () => SrcPrefix("- [ ] "), FontWeights.Normal, font: Symbols, size: 13);
        Tool("⇥", L.T("Wcięcie listy  (Tab)"), () => Indent(+1), () => SrcIndent(true), FontWeights.Normal, font: Symbols);
        Tool("⇤", L.T("Mniejsze wcięcie  (Shift+Tab)"), () => Indent(-1), () => SrcIndent(false), FontWeights.Normal, font: Symbols);
        Sep();
        Tool("❝", L.T("Cytat  (> spacja)"), () => SetBlock("quote"), () => SrcPrefix("> "), FontWeights.Normal, font: Symbols);
        Tool("{ }", L.T("Blok kodu  (``` + Enter)"), () => SetBlock("code"), () => SrcFence(), FontWeights.Normal, font: Mono, size: 11);
        Tool("—", L.T("Linia oddzielająca  (--- + Enter)"), InsertDivider, () => SrcInsertLine("---"), FontWeights.Normal);
        Sep();
        Tool("↶", L.T("Cofnij  (Ctrl+Z)"), () => { if (_box.CanUndo) _box.Undo(); }, () => { if (_src.CanUndo) _src.Undo(); }, FontWeights.Normal, font: Symbols);
        Tool("↷", L.T("Ponów  (Ctrl+Y)"), () => { if (_box.CanRedo) _box.Redo(); }, () => { if (_src.CanRedo) _src.Redo(); }, FontWeights.Normal, font: Symbols);
        Sep();
        var export = Tool("⤓", L.T("Eksportuj notatki do .md / .txt"), () => { }, null, FontWeights.Normal, font: Symbols);
        export.Click += (_, _) => ExportClicked?.Invoke(export);
        Tool("🗑", L.T("Wyczyść notatkę tego dnia (Ctrl+Z cofa)"), ClearAll, ClearAll, FontWeights.Normal, font: Symbols, size: 11);
        _status.ToolTip = L.T("Pola wyboru zaznaczone / wszystkie i liczba słów. Alt+↑ / Alt+↓ przesuwa linię.");
        bar.Children.Add(_status);
        _tools.Add((_status, null, "", "", 19)); // the counts go before the headings
        _more = new Button { Style = (Style)Application.Current.Resources["IconButton"], Content = new TextBlock { Text = "⋯", FontFamily = (FontFamily)Application.Current.Resources["UiFont"], FontSize = 13, FontWeight = FontWeights.Bold }, ToolTip = L.T("Więcej narzędzi"), Padding = new Thickness(6, 2, 6, 3), Focusable = false, MinWidth = 24, Visibility = Visibility.Collapsed };
        ToolTipService.SetInitialShowDelay(_more, 350);
        _more.Click += (_, _) => OverflowMenu();
        bar.Children.Add(_more);
        bar.SizeChanged += (_, e) => { if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 0.5) FitToolbar(); };
        return bar;
    }

    /// <summary>
    /// Fits the toolbar into one row: from the highest rank down, items go into the "⋯" menu until the rest (and the
    /// "⋯" itself) fit the width; a separator shows only between two groups that both still have a button.
    /// </summary>
    void FitToolbar()
    {
        double width = _bar.ActualWidth;
        if (width <= 0 || _more == null) return;
        _fitWidth = width;
        _fitStatus = _status.Text;
        double Natural(FrameworkElement el)
        {
            // measured while shown (the status anew each time: its text changes); a hidden one keeps its last width
            if (el == _status || !_toolWidth.ContainsKey(el))
            {
                var was = el.Visibility;
                el.Visibility = Visibility.Visible;
                el.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                _toolWidth[el] = el.DesiredSize.Width;
                el.Visibility = was;
            }
            return _toolWidth[el];
        }
        var hidden = new HashSet<FrameworkElement>();
        // which separators show, and the width of all that shows
        double Layout(bool apply)
        {
            double total = 0;
            bool before = false; // a button shown since the last separator shown (or the start)
            for (int i = 0; i < _tools.Count; i++)
            {
                var (el, button, _, _, rank) = _tools[i];
                bool show;
                if (rank == -1)
                {
                    // between two groups with a button still shown each
                    bool after = false;
                    for (int k = i + 1; k < _tools.Count && _tools[k].Rank != -1; k++) if (_tools[k].Button != null && !hidden.Contains(_tools[k].El)) { after = true; break; }
                    show = before && after;
                    if (show) before = false;
                }
                else
                {
                    show = !hidden.Contains(el);
                    if (show && button != null) before = true;
                }
                if (show) total += Natural(el) + el.Margin.Left + el.Margin.Right;
                if (apply) el.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            }
            return total;
        }
        double more = Natural(_more) + 2;
        if (Layout(false) > width)
            foreach (var (el, _, _, _, rank) in _tools.Where(t => t.Rank > 0).OrderByDescending(t => t.Rank))
            {
                hidden.Add(el);
                if (Layout(false) + more <= width) break;
            }
        Layout(true);
        _more.Visibility = hidden.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The "⋯" menu: the toolbar's hidden buttons in their order (a click does what the button does), and the counts.</summary>
    void OverflowMenu()
    {
        if (_more == null) return;
        var menu = new ContextMenu { PlacementTarget = _more, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        bool sepDue = false;
        foreach (var (el, button, glyph, tip, rank) in _tools)
        {
            if (rank == -1) { sepDue = menu.Items.Count > 0; continue; }
            if (button == null || el.Visibility == Visibility.Visible) continue;
            if (sepDue) { menu.Items.Add(new Separator()); sepDue = false; }
            var head = new DockPanel();
            var g = new TextBlock { Text = glyph, Width = 30, FontWeight = FontWeights.SemiBold };
            if (button.Content is TextBlock bt) { g.FontFamily = bt.FontFamily; g.FontStyle = bt.FontStyle; g.TextDecorations = bt.TextDecorations; }
            head.Children.Add(g);
            head.Children.Add(new TextBlock { Text = tip });
            var mi = new MenuItem { Header = head };
            // a switch shows whether it is on: the way of writing, the line numbers
            if (_modeButtons.FirstOrDefault(m => m.Button == button) is { Button: not null } mode) mi.IsChecked = mode.Source == _source;
            else if (button == _numbersButton) mi.IsChecked = App.Settings.NotesLineNumbers;
            var target = button;
            mi.Click += (_, _) => target.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, target));
            menu.Items.Add(mi);
        }
        if (_status.Visibility != Visibility.Visible && _status.Text.Length > 0)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem { Header = _status.Text, IsEnabled = false });
        }
        menu.IsOpen = true;
    }

    /// <summary>The source box gets new text without an undo step (Ctrl+Z never brings back another day's note).</summary>
    void SetSource(string text)
    {
        _src.IsUndoEnabled = false;
        _src.Text = text;
        _src.IsUndoEnabled = true;
    }

    void SetMode(bool source, bool save)
    {
        if (save) Flush(); // what was just typed is saved before the other way of writing takes over
        if (source != _source)
        {
            if (source)
            {
                _loading = true;
                SetSource(Serialize());
                _loading = false;
            }
            else Load(_src.Text.Replace("\r", ""), force: true);
            _source = source;
        }
        _box.Visibility = _source ? Visibility.Collapsed : Visibility.Visible;
        _src.Visibility = _source ? Visibility.Visible : Visibility.Collapsed;
        if (save) Anim.Enter(_source ? _src : _box, 0, 4, 200); // a soft change of the way of writing
        foreach (var (b, src) in _modeButtons)
        {
            b.Background = src == _source ? (Brush)Application.Current.Resources["AccentSoft"] : Brushes.Transparent;
            if (b.Content is TextBlock t) t.Foreground = src == _source ? Res("Fg") : Res("FgDim");
        }
        UpdateHint();
        QueueMarks();
        if (save && App.Settings.NotesSource != source) { App.Settings.NotesSource = source; SettingsStore.Save(App.Settings); }
    }

    void UpdateHint() => _hint.Visibility = (_source ? _src.Text.Length == 0
        : _box.Document.Blocks.Count <= 1 && _box.Document.Blocks.FirstBlock is Paragraph { Tag: null } fp && new TextRange(fp.ContentStart, fp.ContentEnd).IsEmpty)
        ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>
    /// Shows a note (Markdown). A newer text from another computer comes in even while the editor has the focus (the
    /// caret stays where it was); only while there is typing not saved yet it waits – that save then keeps both
    /// versions (see <see cref="BoardStore.SetNote"/>) and the result comes back here.
    /// </summary>
    public void Load(string markdown, bool force = false)
    {
        if (!force && (markdown == _last || _dirty)) return;
        bool keepCaret = !force && Editing;
        int caret = keepCaret ? (_source ? _src.CaretIndex : _box.Document.ContentStart.GetOffsetToPosition(_box.CaretPosition)) : 0;
        _loading = true;
        try
        {
            if (_source) SetSource(markdown);
            _box.IsUndoEnabled = false; // a fresh note: Ctrl+Z never undoes it into the previous day's text
            _box.Document.Blocks.Clear();
            foreach (var b in Parse(markdown)) _box.Document.Blocks.Add(b);
            if (_box.Document.Blocks.Count == 0) _box.Document.Blocks.Add(new Paragraph());
            _box.IsUndoEnabled = true;
            _last = markdown;
            _dirty = false;
            _save.Stop();
            if (keepCaret)
            {
                if (_source) _src.CaretIndex = Math.Min(caret, _src.Text.Length);
                else _box.CaretPosition = _box.Document.ContentStart.GetPositionAtOffset(caret)?.GetInsertionPosition(LogicalDirection.Forward) ?? _box.Document.ContentEnd;
            }
        }
        finally { _loading = false; }
        UpdateHint();
    }

    /// <summary>Saves what was typed (nothing when nothing was: a note only shown is never written back).</summary>
    public void Flush()
    {
        if (_loading || !_dirty) return;
        _save.Stop();
        _dirty = false;
        var md = Markdown;
        if (md == _last) return;
        var basis = _last;
        _last = md;
        Changed?.Invoke(md, basis);
    }

    void ClearAll()
    {
        if (Markdown.Trim().Length == 0) return;
        if (MessageBox.Show(L.T("Wyczyścić całą notatkę z tego dnia?\nCtrl+Z cofa."), "TaskWall", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        if (_source) { _src.SelectAll(); _src.SelectedText = ""; _src.Focus(); }
        else
        {
            _box.BeginChange();
            new TextRange(_box.Document.ContentStart, _box.Document.ContentEnd).Text = "";
            foreach (var p in _box.Document.Blocks.OfType<Paragraph>()) StyleBlock(p, null);
            _box.EndChange();
            _box.Focus();
        }
        Flush();
    }

    // ---------- blocks ----------

    Paragraph? Current => _box.CaretPosition.Paragraph;

    static void StyleBlock(Paragraph p, string? kind)
    {
        p.Tag = kind;
        if (kind is not ("bullet" or "number" or "todo")) p.ClearValue(DepthProperty);
        p.ClearValue(Block.FontSizeProperty);
        p.ClearValue(Block.FontWeightProperty);
        p.ClearValue(Block.ForegroundProperty);
        p.ClearValue(Block.BorderThicknessProperty);
        p.ClearValue(Block.BorderBrushProperty);
        p.ClearValue(Block.PaddingProperty);
        p.ClearValue(Block.BackgroundProperty);
        p.ClearValue(TextElement.FontFamilyProperty);
        p.ClearValue(TextElement.FontStyleProperty);
        p.Margin = new Thickness(0, 2, 0, 2);
        switch (kind)
        {
            case "h1": p.FontSize = Base * 1.6; p.FontWeight = FontWeights.Bold; p.Margin = new Thickness(0, 10, 0, 4); break;
            case "h2": p.FontSize = Base * 1.32; p.FontWeight = FontWeights.Bold; p.Margin = new Thickness(0, 8, 0, 3); break;
            case "h3": p.FontSize = Base * 1.12; p.FontWeight = FontWeights.SemiBold; p.Margin = new Thickness(0, 6, 0, 2); break;
            case "h4": case "h5": case "h6":
                p.FontSize = Base * (kind == "h4" ? 1.02 : 0.95); p.FontWeight = FontWeights.SemiBold; p.Margin = new Thickness(0, 5, 0, 1);
                if (kind == "h6") p.Foreground = Res("FgDim");
                break;
            case "quote":
                p.BorderBrush = Res("AccentBrush"); p.BorderThickness = new Thickness(2.5, 0, 0, 0); p.Padding = new Thickness(10, 1, 0, 1);
                p.Foreground = Res("FgDim"); break;
            case "hr": p.BorderBrush = Res("Line"); p.BorderThickness = new Thickness(0, 0, 0, 1); p.Margin = new Thickness(0, 6, 0, 8); p.FontSize = 2; break;
            case "bullet": case "number": case "todo": ListLayout(p, kind, DepthOf(p)); break;
            case "code":
                p.FontFamily = Mono; p.FontSize = Base - 1; p.Background = new SolidColorBrush(Th.Ink(0x12)); p.Padding = new Thickness(8, 1, 8, 1);
                p.Margin = new Thickness(0); break;
        }
    }

    /// <summary>
    /// A list item's indent: the room for its mark and one step per level (a check box is its own mark, written in the line, so
    /// its line starts where a dot's would); tight spacing between items.
    /// </summary>
    static void ListLayout(Paragraph p, string kind, int depth)
    {
        depth = Math.Clamp(depth, 0, MaxDepth);
        if (DepthOf(p) != depth) p.SetValue(DepthProperty, depth);
        p.Margin = new Thickness(Step * (depth + (kind == "todo" ? 0 : 1)), 1, 0, 1);
    }

    /// <summary>A paragraph made a list item of this kind at this level.</summary>
    static void StyleList(Paragraph p, string kind, int depth)
    {
        p.SetValue(DepthProperty, Math.Clamp(depth, 0, MaxDepth));
        StyleBlock(p, kind);
    }

    /// <summary>"bullet", "number", "todo" – or null for a paragraph that is not a list item.</summary>
    static string? ListKind(Paragraph p) => IsTodo(p) ? "todo" : p.Tag as string is "bullet" or "number" ? (string)p.Tag : null;

    /// <summary>The paragraphs the selection touches (the caret's one when nothing is selected), in order.</summary>
    List<Paragraph> SelectedParagraphs()
    {
        var list = new List<Paragraph>();
        var start = _box.Selection.Start.Paragraph;
        var end = _box.Selection.End.Paragraph;
        if (start == null) return list;
        if (end == null || ReferenceEquals(start, end)) { list.Add(start); return list; }
        // a selection that ends at the very start of a line does not take that line
        if (_box.Selection.End.CompareTo(end.ContentStart) <= 0 && end.PreviousBlock is Paragraph before) end = before;
        for (Block? b = start; b != null; b = b.NextBlock)
        {
            if (b is Paragraph p) list.Add(p);
            if (ReferenceEquals(b, end)) break;
        }
        return list;
    }

    /// <summary>The toolbar's list buttons (and Ctrl+Shift+7 / 8 / 9): the lines become items of this kind – or plain again when all already are.</summary>
    void ToggleList(string kind)
    {
        var paras = SelectedParagraphs();
        if (paras.Count == 0) return;
        bool all = paras.All(p => ListKind(p) == kind);
        _box.BeginChange();
        foreach (var p in paras)
        {
            if (p.Tag is "code" or "hr") continue;
            int depth = ListKind(p) != null ? DepthOf(p) : 0;
            if (IsTodo(p)) RemoveCheck(p);
            if (all) { StyleBlock(p, null); continue; }
            if (kind == "todo") { StyleBlock(p, null); p.SetValue(DepthProperty, depth); MakeTodo(p, false); }
            else StyleList(p, kind, depth);
        }
        _box.EndChange();
        if (kind == "todo" && !all && Current is { } cur && IsTodo(cur)) KeepCaretAfterCheck();
    }

    /// <summary>Tab / Shift+Tab (and the toolbar's ⇥ ⇤) on list items: one level in or out. False when no list item is selected.</summary>
    bool Indent(int delta)
    {
        var items = SelectedParagraphs().Where(p => ListKind(p) != null).ToList();
        if (items.Count == 0) return false;
        _box.BeginChange();
        foreach (var p in items) StyleList(p, ListKind(p)!, DepthOf(p) + delta);
        _box.EndChange();
        return true;
    }

    /// <summary>Alt+↑ / Alt+↓: the selected lines swap places with the line above / below (one Ctrl+Z step).</summary>
    void MoveLines(int dir)
    {
        var paras = SelectedParagraphs();
        if (paras.Count == 0 || paras[0].Parent is not FlowDocument doc || paras[^1].Parent != doc) return;
        _box.BeginChange();
        if (dir < 0 && paras[0].PreviousBlock is { } prev) { doc.Blocks.Remove(prev); doc.Blocks.InsertAfter(paras[^1], prev); }
        else if (dir > 0 && paras[^1].NextBlock is { } next) { doc.Blocks.Remove(next); doc.Blocks.InsertBefore(paras[0], next); }
        _box.EndChange();
    }

    void SetBlock(string? kind)
    {
        if (Current is not { } p) return;
        _box.BeginChange();
        if (IsTodo(p)) RemoveCheck(p);
        StyleBlock(p, p.Tag as string == kind ? null : kind);
        _box.EndChange();
    }

    void InsertDivider()
    {
        if (Current is not { } p || p.Parent is not FlowDocument doc) return;
        _box.BeginChange();
        var hr = new Paragraph();
        StyleBlock(hr, "hr");
        var after = new Paragraph();
        StyleBlock(after, null);
        doc.Blocks.InsertAfter(p, hr);
        doc.Blocks.InsertAfter(hr, after);
        _box.EndChange();
        _box.CaretPosition = after.ContentStart;
    }

    void ToggleStrike()
    {
        var sel = _box.Selection;
        var cur = sel.GetPropertyValue(Inline.TextDecorationsProperty);
        bool on = cur is TextDecorationCollection c && c.Any(d => d.Location == TextDecorationLocation.Strikethrough);
        sel.ApplyPropertyValue(Inline.TextDecorationsProperty, on ? new TextDecorationCollection() : TextDecorations.Strikethrough);
    }

    void ToggleCode()
    {
        var sel = _box.Selection;
        bool on = sel.GetPropertyValue(TextElement.FontFamilyProperty) is FontFamily f && f.Source == Mono.Source;
        sel.ApplyPropertyValue(TextElement.FontFamilyProperty, on ? _box.Document.FontFamily : Mono);
        sel.ApplyPropertyValue(TextElement.BackgroundProperty, on ? null : new SolidColorBrush(Th.Ink(0x18)));
    }

    void InsertLink()
    {
        var sel = _box.Selection;
        var url = AskWindow.Ask(L.T("Link"), L.T("Adres (URL):"), "https://");
        if (string.IsNullOrWhiteSpace(url)) return;
        url = url.Trim();
        _box.BeginChange();
        if (sel.IsEmpty)
        {
            var run = new Run(url, sel.Start);
            var link = MakeLink(run.ContentStart, run.ContentEnd, url);
            _box.CaretPosition = link.ElementEnd;
        }
        else MakeLink(sel.Start, sel.End, url);
        _box.EndChange();
    }

    // ---------- inline Markdown as it is typed: **bold**, *italic*, ~~strike~~, `code`, [text](url) ----------

    static readonly (Regex Re, string Kind)[] InlineRules =
    {
        (new(@"\[([^\]]+)\]\(([^)\s]+)\)$"), "link"),
        (new(@"`([^`]+)`$"), "code"),
        (new(@"\*\*([^*\s](?:[^*]*[^*\s])?)\*\*$"), "bold"),
        (new(@"__([^_\s](?:[^_]*[^_\s])?)__$"), "bold"),
        (new(@"~~([^~\s](?:[^~]*[^~\s])?)~~$"), "strike"),
        (new(@"(?<![*\w])\*([^*\s](?:[^*]*[^*\s])?)\*$"), "italic"),
        (new(@"(?<![_\w])_([^_\s](?:[^_]*[^_\s])?)_$"), "italic"),
    };

    /// <summary>The text of the caret's line up to the caret (across differently formatted pieces).</summary>
    string LineBeforeCaret(out TextPointer lineStart)
    {
        var caret = _box.CaretPosition;
        lineStart = caret.Paragraph?.ContentStart ?? caret.GetLineStartPosition(0) ?? caret;
        return new TextRange(lineStart, caret).Text;
    }

    /// <summary>The position <paramref name="chars"/> characters before the caret (counting text only).</summary>
    TextPointer? Back(int chars)
    {
        var p = _box.CaretPosition;
        while (chars > 0 && p != null)
        {
            var ctx = p.GetPointerContext(LogicalDirection.Backward);
            if (ctx == TextPointerContext.Text)
            {
                int n = Math.Min(chars, p.GetTextRunLength(LogicalDirection.Backward));
                p = p.GetPositionAtOffset(-n);
                chars -= n;
            }
            else if (ctx == TextPointerContext.None) return null;
            else p = p.GetNextContextPosition(LogicalDirection.Backward);
        }
        return p;
    }

    void InlineAuto()
    {
        var caret = _box.CaretPosition;
        if (caret.Paragraph is { Tag: "code" }) return;
        var before = LineBeforeCaret(out _);
        before = before[(before.LastIndexOfAny(new[] { '\r', '\n' }) + 1)..]; // never across a Shift+Enter line break
        foreach (var (re, kind) in InlineRules)
        {
            var m = re.Match(before);
            if (!m.Success) continue;
            if (Back(m.Length) is not { } start) return;
            _box.BeginChange();
            var range = new TextRange(start, caret);
            range.Text = m.Groups[1].Value;
            switch (kind)
            {
                case "bold": range.ApplyPropertyValue(TextElement.FontWeightProperty, FontWeights.Bold); break;
                case "italic": range.ApplyPropertyValue(TextElement.FontStyleProperty, FontStyles.Italic); break;
                case "strike": range.ApplyPropertyValue(Inline.TextDecorationsProperty, TextDecorations.Strikethrough); break;
                case "code":
                    range.ApplyPropertyValue(TextElement.FontFamilyProperty, Mono);
                    range.ApplyPropertyValue(TextElement.BackgroundProperty, new SolidColorBrush(Th.Ink(0x18)));
                    break;
                case "link":
                    var link = MakeLink(range.Start, range.End, m.Groups[2].Value);
                    _box.EndChange();
                    _box.CaretPosition = link.ElementEnd;
                    return;
            }
            // what is typed next is plain again: an empty plain piece right after it, the caret in it
            var plain = new Run("", range.End)
            {
                FontWeight = caret.Paragraph?.FontWeight ?? FontWeights.Normal, FontStyle = FontStyles.Normal,
                TextDecorations = new TextDecorationCollection(), FontFamily = _box.Document.FontFamily, Background = null,
            };
            _box.EndChange();
            _box.CaretPosition = plain.ContentStart;
            _box.Selection.Select(plain.ContentStart, plain.ContentStart);
            _box.Selection.ApplyPropertyValue(TextElement.FontWeightProperty, caret.Paragraph?.FontWeight ?? FontWeights.Normal);
            _box.Selection.ApplyPropertyValue(TextElement.FontStyleProperty, FontStyles.Normal);
            _box.Selection.ApplyPropertyValue(Inline.TextDecorationsProperty, new TextDecorationCollection());
            _box.Selection.ApplyPropertyValue(TextElement.FontFamilyProperty, _box.Document.FontFamily);
            _box.Selection.ApplyPropertyValue(TextElement.BackgroundProperty, null);
            return;
        }
    }

    static Hyperlink MakeLink(TextPointer from, TextPointer to, string url) => Link(new Hyperlink(from, to), url);

    static Hyperlink Link(Hyperlink link, string url)
    {
        link.Foreground = Res("AccentBrush");
        link.Cursor = Cursors.Hand;
        link.ToolTip = url;
        link.Tag = url;
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri)) link.NavigateUri = uri;
        return link;
    }

    // ---------- check boxes: "☐" / "☑" at the start of the line ----------

    static bool IsCheck(string? s) => s is Unchecked or Checked;

    static bool IsTodo(Paragraph p) => p.Inlines.FirstInline is Run r && IsCheck(r.Text);

    static bool IsTodoChecked(Paragraph p) => p.Inlines.FirstInline is Run { Text: Checked };

    static Run CheckRun(bool done) => new(done ? Checked : Unchecked)
    {
        FontFamily = Symbols, FontWeight = FontWeights.Normal, FontStyle = FontStyles.Normal,
        Foreground = done ? Res("AccentBrush") : Res("FgDim"), TextDecorations = new TextDecorationCollection(),
    };

    void ToggleTodo() => ToggleList("todo");

    static void MakeTodo(Paragraph p, bool done)
    {
        if (IsTodo(p)) return;
        p.Tag = "todo";
        ListLayout(p, "todo", DepthOf(p));
        var check = CheckRun(done);
        var gap = new Run(" ");
        if (p.Inlines.FirstInline is { } first) { p.Inlines.InsertBefore(first, check); p.Inlines.InsertAfter(check, gap); }
        else { p.Inlines.Add(check); p.Inlines.Add(gap); }
        DimTodo(p, done);
    }

    static void SetCheck(Paragraph p, bool done)
    {
        if (p.Inlines.FirstInline is not Run r || !IsCheck(r.Text)) return;
        r.Text = done ? Checked : Unchecked;
        r.Foreground = done ? Res("AccentBrush") : Res("FgDim");
        DimTodo(p, done);
    }

    static void DimTodo(Paragraph p, bool done)
    {
        foreach (var run in Runs(p.Inlines).Skip(1))
        {
            run.TextDecorations = done ? TextDecorations.Strikethrough : new TextDecorationCollection();
            if (done) run.Foreground = Res("FgFaint"); else run.ClearValue(TextElement.ForegroundProperty);
        }
    }

    static void RemoveCheck(Paragraph p)
    {
        if (!IsTodo(p)) return;
        DimTodo(p, false);
        p.Inlines.Remove(p.Inlines.FirstInline);
        if (p.Inlines.FirstInline is Run g && g.Text.StartsWith(' ')) { if (g.Text.Length == 1) p.Inlines.Remove(g); else g.Text = g.Text[1..]; }
        p.Tag = null;
    }

    /// <summary>The to-do line whose "☐" / "☑" is under the point (in the editor's coordinates), or null when the point isn't on a box.</summary>
    Paragraph? OverCheckBox(Point at)
    {
        var pos = _box.GetPositionFromPoint(at, false);
        if (pos?.Paragraph is not { } p || !IsTodo(p)) return null;
        return new TextRange(p.ContentStart, pos).Text.Length > 1 ? null : p; // past the box: the line's text
    }

    /// <summary>A click on "☐" / "☑" ticks it.</summary>
    void OnBoxMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (OverCheckBox(e.GetPosition(_box)) is not { } p) return;
        e.Handled = true;
        Tick(p);
    }

    /// <summary>Ticks / unticks a line's box (click, Ctrl+Enter): the Markdown changes at once, the look follows with a short animation.</summary>
    void Tick(Paragraph p)
    {
        bool done = !IsTodoChecked(p);
        _box.BeginChange();
        SetCheck(p, done);
        if (Anim.On) FadeTodo(p, done);
        _box.EndChange();
        Flush();
        if (Anim.On) PopTick(p, done);
    }

    static Color? ColorOf(Brush b) => b is SolidColorBrush s ? s.Color : null;

    static SolidColorBrush Fading(Color from, Color to, int ms, Action? completed = null)
    {
        var br = new SolidColorBrush(from);
        var an = new System.Windows.Media.Animation.ColorAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new System.Windows.Media.Animation.QuadraticEase() };
        if (completed != null) an.Completed += (_, _) => completed();
        br.BeginAnimation(SolidColorBrush.ColorProperty, an);
        return br;
    }

    /// <summary>
    /// The line's text moves to its new look over ~200 ms: the colour fades between the normal and the faint one, a ticked line's
    /// strike-through fades in (its pen's colour). The final state is what <see cref="SetCheck"/> already set (the Markdown never depends on it).
    /// </summary>
    static void FadeTodo(Paragraph p, bool done)
    {
        if (ColorOf(Res("Fg")) is not { } fg || ColorOf(Res("FgFaint")) is not { } faint) return;
        int ms = done ? 220 : 140;
        foreach (var run in Runs(p.Inlines).Skip(1))
        {
            // The colour the run inherits when it has no local one: a link's accent, otherwise the editor's text colour.
            var own = run.Parent is Hyperlink h && ColorOf(h.Foreground) is { } hc ? hc : fg;
            if (done) run.Foreground = Fading(own, faint, ms);
            else
            {
                var r = run;
                // Unticked: once the fade ends the run inherits again (links keep their accent), unless it was ticked again meanwhile.
                run.Foreground = Fading(faint, own, ms, () => { if (r.Parent != null && !IsTodoChecked(p)) r.ClearValue(TextElement.ForegroundProperty); });
            }
            if (!done) continue;
            var line = new TextDecoration(TextDecorationLocation.Strikethrough, new Pen(Fading(Color.FromArgb(0, faint.R, faint.G, faint.B), faint, ms), 1), 0, TextDecorationUnit.FontRecommended, TextDecorationUnit.FontRecommended);
            run.TextDecorations = new TextDecorationCollection { line };
        }
    }

    /// <summary>The box position in the editor's coordinates (its glyph's rectangle), or null when it isn't laid out.</summary>
    Rect? GlyphRect(Paragraph p)
    {
        try
        {
            var r = p.ContentStart.GetCharacterRect(LogicalDirection.Forward);
            if (r.IsEmpty) return null;
            double w = p.Inlines.FirstInline is Run first && first.ContentEnd.GetCharacterRect(LogicalDirection.Backward) is { IsEmpty: false } e && e.Left > r.Left ? e.Left - r.Left : r.Height;
            return new Rect(r.Left, r.Top, w, r.Height);
        }
        catch { return null; }
    }

    /// <summary>A tick: an accent circle pops over the box (0.6 → 1.4, fading out) and a small ✓ is drawn in it; an untick: a quick faint ring shrinks.</summary>
    void PopTick(Paragraph p, bool done)
    {
        if (GlyphRect(p) is not { } g) return;
        double d = Math.Max(g.Width, g.Height) * 1.05;
        double cx = g.Left + g.Width / 2, cy = g.Top + g.Height / 2;
        var holder = new Canvas { Width = d, Height = d, IsHitTestVisible = false, RenderTransformOrigin = new Point(0.5, 0.5) };
        var scale = new ScaleTransform(done ? 0.6 : 1.4, done ? 0.6 : 1.4);
        holder.RenderTransform = scale;
        if (done)
        {
            holder.Children.Add(new System.Windows.Shapes.Ellipse { Width = d, Height = d, Fill = Res("AccentBrush"), Opacity = 0.85 });
            holder.Children.Add(new System.Windows.Shapes.Polyline
            {
                Points = new PointCollection { new Point(d * 0.27, d * 0.52), new Point(d * 0.44, d * 0.68), new Point(d * 0.74, d * 0.33) },
                Stroke = Brushes.White, StrokeThickness = Math.Max(1.6, d * 0.11), StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
            });
        }
        else holder.Children.Add(new System.Windows.Shapes.Ellipse { Width = d, Height = d, Stroke = Res("FgDim"), StrokeThickness = 1.5 });
        Canvas.SetLeft(holder, cx - d / 2);
        Canvas.SetTop(holder, cy - d / 2);
        _fx.Children.Add(holder);
        int ms = done ? 250 : 140;
        var dur = TimeSpan.FromMilliseconds(ms);
        var ease = new System.Windows.Media.Animation.QuadraticEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
        var s = new System.Windows.Media.Animation.DoubleAnimation(done ? 1.4 : 0.6, dur) { EasingFunction = ease };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, s);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, s);
        var fade = new System.Windows.Media.Animation.DoubleAnimation(1, 0, dur) { BeginTime = TimeSpan.FromMilliseconds(done ? 60 : 0) };
        fade.Completed += (_, _) => _fx.Children.Remove(holder);
        holder.BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>Over a check box: a soft accent background and the glyph a step brighter, so it looks clickable.</summary>
    void UpdateHover(Point at)
    {
        if (_source || OverCheckBox(at) is not { } p || GlyphRect(p) is not { } g) { HideHover(); return; }
        bool done = IsTodoChecked(p);
        if (_hover == null)
        {
            _hover = new Border { CornerRadius = new CornerRadius(4), IsHitTestVisible = false, Opacity = 0, Child = new TextBlock { FontFamily = Symbols, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
            _fx.Children.Insert(0, _hover);
        }
        var tb = (TextBlock)_hover.Child;
        tb.Text = done ? Checked : Unchecked;
        tb.FontSize = Base;
        tb.Foreground = done ? Res("AccentBrush") : Res("Fg");
        _hover.Background = (Brush)Application.Current.Resources["AccentSoft"];
        _hover.Width = g.Width + 2;
        _hover.Height = g.Height;
        Canvas.SetLeft(_hover, g.Left - 1);
        Canvas.SetTop(_hover, g.Top);
        if (_hover.Opacity < 1 && !_hoverOn) { _hoverOn = true; if (Anim.On) _hover.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(1, TimeSpan.FromMilliseconds(90))); else _hover.Opacity = 1; }
    }

    bool _hoverOn;

    void HideHover()
    {
        if (_hover == null || !_hoverOn) return;
        _hoverOn = false;
        _hover.BeginAnimation(OpacityProperty, null);
        _hover.Opacity = 0;
    }

    /// <summary>The caret never sits before or inside the box (typing there would go in front of it).</summary>
    void KeepCaretAfterCheck()
    {
        if (_box.Selection.IsEmpty && Current is { Tag: "hr" } line && line.Parent is FlowDocument)
        {
            if (line.NextBlock is { } next) _box.CaretPosition = next.ContentStart.GetInsertionPosition(LogicalDirection.Forward); // a list, a paragraph …
            else { var below = new Paragraph(); StyleBlock(below, null); ((FlowDocument)line.Parent).Blocks.InsertAfter(line, below); _box.CaretPosition = below.ContentStart; }
            return;
        }
        if (!_box.Selection.IsEmpty || Current is not { } p || !IsTodo(p)) return;
        var caret = _box.CaretPosition;
        if (new TextRange(p.ContentStart, caret).Text.Length >= 2) return;
        var after = p.ContentStart.GetPositionAtOffset(0);
        for (int i = 0; i < 2 && after != null; i++) after = after.GetNextInsertionPosition(LogicalDirection.Forward);
        if (after != null && after.Paragraph == p && after.CompareTo(caret) != 0) _box.CaretPosition = after;
    }

    // ---------- keys ----------

    void OnKey(object sender, KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        // lists: Ctrl+Shift+7 / 8 / 9 (as in Google Docs); WPF's own list keys (Ctrl+Shift+L / N) do the same here
        if (mods == (ModifierKeys.Control | ModifierKeys.Shift) && key is Key.D7 or Key.D8 or Key.D9 or Key.L or Key.N)
        {
            e.Handled = true;
            ToggleList(key switch { Key.D7 or Key.N => "number", Key.D9 => "todo", _ => "bullet" });
            return;
        }
        if (key == Key.Tab && mods is ModifierKeys.None or ModifierKeys.Shift && Indent(mods == ModifierKeys.Shift ? -1 : +1)) { e.Handled = true; return; }
        if (mods == ModifierKeys.Alt && key is Key.Up or Key.Down) { e.Handled = true; MoveLines(key == Key.Up ? -1 : +1); return; }
        // Ctrl+Enter ticks the line's box (or makes the line one)
        if (key == Key.Enter && mods == ModifierKeys.Control)
        {
            e.Handled = true;
            if (Current is { } tp && IsTodo(tp)) Tick(tp);
            else ToggleList("todo");
            return;
        }
        if (e.Key == Key.S && mods == (ModifierKeys.Control | ModifierKeys.Shift)) { e.Handled = true; ToggleStrike(); return; }
        if (e.Key == Key.E && mods == ModifierKeys.Control) { e.Handled = true; ToggleCode(); return; }
        if (e.Key == Key.K && mods == ModifierKeys.Control) { e.Handled = true; InsertLink(); return; }
        if (mods == ModifierKeys.Control && e.Key is Key.D0 or Key.D1 or Key.D2 or Key.D3 or Key.D4)
        {
            e.Handled = true;
            SetBlock(e.Key switch { Key.D1 => "h1", Key.D2 => "h2", Key.D3 => "h3", Key.D4 => "h4", _ => null });
            return;
        }
        if (e.Key == Key.Space && mods == ModifierKeys.None && BlockAuto()) { e.Handled = true; return; }
        if (e.Key == Key.Back && mods == ModifierKeys.None && Backspace()) { e.Handled = true; return; }
        if (e.Key == Key.Enter && mods == ModifierKeys.None && Enter()) e.Handled = true;
    }

    /// <summary>Space after "# " … "###### ", "- " "* " "+ ", "1. ", "[] " "[x] ", "> " at the start of a line (spaces before a list mark: its level).</summary>
    bool BlockAuto()
    {
        if (Current is not { } p || p.Parent is not FlowDocument || p.Tag as string is "code" or "bullet" or "number" || IsTodo(p)) return false;
        var typed = new TextRange(p.ContentStart, _box.CaretPosition).Text;
        var before = typed.TrimStart(' ', '\t');
        int depth = (typed.Length - before.Length) / 2;
        string? kind = before switch
        {
            "#" => "h1", "##" => "h2", "###" => "h3", "####" => "h4", "#####" => "h5", "######" => "h6", ">" => "quote",
            "-" or "*" or "+" => "bullet", "[]" or "[ ]" => "todo", "[x]" or "[X]" => "done",
            _ => Regex.IsMatch(before, @"^\d+\.$") ? "number" : null,
        };
        if (kind == null || depth > 0 && kind is not ("bullet" or "number" or "todo" or "done")) return false;
        _box.BeginChange();
        new TextRange(p.ContentStart, _box.CaretPosition).Text = "";
        if (kind is "bullet" or "number") StyleList(p, kind, depth);
        else if (kind is "todo" or "done") { StyleBlock(p, null); p.SetValue(DepthProperty, Math.Min(depth, MaxDepth)); MakeTodo(p, kind == "done"); _box.CaretPosition = p.ContentEnd; }
        else StyleBlock(p, kind);
        _box.EndChange();
        return true;
    }

    /// <summary>Backspace at the start of a formatted line makes it plain first (the box, a heading, a quote, code).</summary>
    bool Backspace()
    {
        if (!_box.Selection.IsEmpty || Current is not { } p || p.Parent is not FlowDocument) return false;
        int at = new TextRange(p.ContentStart, _box.CaretPosition).Text.Length;
        if (ListKind(p) is { } lk && DepthOf(p) > 0 && at <= (lk == "todo" ? 2 : 0)) { _box.BeginChange(); StyleList(p, lk, DepthOf(p) - 1); _box.EndChange(); return true; }
        if (IsTodo(p) && at <= 2) { _box.BeginChange(); RemoveCheck(p); StyleBlock(p, null); _box.EndChange(); _box.CaretPosition = p.ContentStart; return true; }
        if (at == 0 && p.Tag is string) { _box.BeginChange(); StyleBlock(p, null); _box.EndChange(); return true; }
        if (at == 0 && p.PreviousBlock is Paragraph { Tag: "hr" } hr && p.Parent is FlowDocument doc) { _box.BeginChange(); doc.Blocks.Remove(hr); _box.EndChange(); return true; }
        return false;
    }

    bool Enter()
    {
        if (Current is not { } cur) return false;
        var kind = cur.Tag as string;
        bool todo = IsTodo(cur);
        var text = new TextRange(cur.ContentStart, cur.ContentEnd).Text.Trim();
        if (todo && (text == Unchecked || text == Checked)) // an empty box steps out a level, then ends the list
        {
            _box.BeginChange();
            if (DepthOf(cur) > 0) StyleList(cur, "todo", DepthOf(cur) - 1);
            else { RemoveCheck(cur); StyleBlock(cur, null); }
            _box.EndChange();
            return true;
        }
        if (kind is "bullet" or "number")
        {
            int depth = DepthOf(cur);
            _box.BeginChange();
            if (text.Length == 0) { if (depth > 0) StyleList(cur, kind, depth - 1); else StyleBlock(cur, null); _box.EndChange(); return true; }
            if (!_box.Selection.IsEmpty) _box.Selection.Text = "";
            _box.CaretPosition = _box.CaretPosition.InsertParagraphBreak();
            if (Current is { } item && !ReferenceEquals(item, cur)) StyleList(item, kind, depth);
            _box.EndChange();
            _box.Selection.ApplyPropertyValue(Inline.TextDecorationsProperty, new TextDecorationCollection());
            return true;
        }
        if (kind == "code" && text.Length == 0) { _box.BeginChange(); StyleBlock(cur, null); _box.EndChange(); return true; } // … and the code block
        if (kind != "code" && !todo && cur.Parent is FlowDocument doc && (Regex.IsMatch(text, @"^(-{3,}|\*{3,}|_{3,})$") || text.StartsWith("```")))
        {
            bool code = text.StartsWith("```");
            _box.BeginChange();
            new TextRange(cur.ContentStart, cur.ContentEnd).Text = "";
            if (code) { StyleBlock(cur, "code"); _box.EndChange(); return true; }
            StyleBlock(cur, "hr");
            var next = new Paragraph();
            StyleBlock(next, null);
            doc.Blocks.InsertAfter(cur, next);
            _box.EndChange();
            _box.CaretPosition = next.ContentStart;
            return true;
        }
        // a plain line: the box's own Enter; only no strike-through / underline carried into the new line
        if (!todo && kind is not ("h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "quote" or "hr" or "code"))
        {
            Dispatcher.BeginInvoke(() => _box.Selection.ApplyPropertyValue(Inline.TextDecorationsProperty, new TextDecorationCollection()), DispatcherPriority.Input);
            return false;
        }
        // the split and how the new line looks in one change, so one Ctrl+Z takes the whole Enter back:
        // a heading is followed by plain text, a check box line by another (unticked) one, code by code
        _box.BeginChange();
        if (!_box.Selection.IsEmpty) _box.Selection.Text = "";
        _box.CaretPosition = _box.CaretPosition.InsertParagraphBreak();
        var np = Current;
        if (np != null && !ReferenceEquals(np, cur))
        {
            if (todo)
            {
                StyleBlock(np, null);
                np.SetValue(DepthProperty, DepthOf(cur)); // the new box at the same level
                if (IsTodo(np)) RemoveCheck(np); // split in front of the box
                DimTodo(np, false);
                foreach (var r in Runs(np.Inlines)) { r.ClearValue(TextElement.ForegroundProperty); r.TextDecorations = new TextDecorationCollection(); }
                MakeTodo(np, false);
                if (!IsTodo(cur) && new TextRange(cur.ContentStart, cur.ContentEnd).Text.Trim().Length == 0) StyleBlock(cur, null);
            }
            else if (kind == "code") StyleBlock(np, "code");
            else StyleBlock(np, null);
        }
        _box.EndChange();
        if (np != null && todo && np.Inlines.FirstInline?.NextInline is Run gapRun) _box.CaretPosition = gapRun.ContentEnd; // after the box and its gap
        else _box.Selection.ApplyPropertyValue(Inline.TextDecorationsProperty, new TextDecorationCollection());
        return true;
    }

    /// <summary>The self-test: Enter at the end of a check box line, then one undo – the note is back as it was.</summary>
    public static (string AfterEnter, string AfterUndo) EnterUndoTest(string start)
    {
        var e = new NotesEditor();
        // undo only works in a box that is on screen: an invisible window far off it
        var host = new Window { Content = e, Width = 400, Height = 200, Left = -30000, Top = -30000, ShowInTaskbar = false, ShowActivated = false, WindowStyle = WindowStyle.None };
        host.Show();
        try { return EnterUndoRun(e, start); } finally { host.Close(); }
    }

    static (string, string) EnterUndoRun(NotesEditor e, string start)
    {
        e.SetMode(false, save: false);
        e.Load(start, force: true);
        e._box.IsUndoEnabled = true;
        e._box.UndoLimit = 50;
        e._box.CaretPosition = e._box.Document.Blocks.LastBlock.ContentEnd;
        if (!e.Enter()) return ("Enter not handled", "");
        e._box.BeginChange();
        e._box.CaretPosition.InsertTextInRun("x");
        e._box.EndChange();
        var after = e.Serialize();
        e._box.Undo(); // the "x"
        e._box.Undo(); // the Enter, as one step
        return (after, e.Serialize());
    }

    // ---------- pasting Markdown: formatted like typed ----------

    static readonly Regex LooksLikeMd = new(@"(^|\n)\s*(#{1,6}\s|[-*+]\s|\d+\.\s|>\s|```|-{3,}\s*($|\n))|\*\*[^*]+\*\*|~~[^~]+~~|`[^`]+`|\[[^\]]+\]\([^)]+\)", RegexOptions.Compiled);

    void OnPaste(object sender, DataObjectPastingEventArgs e)
    {
        if (!e.DataObject.GetDataPresent(DataFormats.UnicodeText)) return;
        var text = (e.DataObject.GetData(DataFormats.UnicodeText) as string ?? "").Replace("\r", "");
        if (!LooksLikeMd.IsMatch(text))
        {
            if (e.DataObject.GetFormats().Any(f => f != DataFormats.UnicodeText && f != DataFormats.Text && f != DataFormats.OemText)) e.DataObject = new DataObject(DataFormats.UnicodeText, text);
            return;
        }
        e.CancelCommand();
        InsertMarkdown(text);
    }

    /// <summary>Puts Markdown in at the caret: the note is rebuilt around it (one Ctrl+Z step), the caret after it.</summary>
    void InsertMarkdown(string md)
    {
        const string Mark = "⁣⁣";
        _box.BeginChange();
        _box.Selection.Text = Mark;
        var whole = Serialize();
        int i = whole.IndexOf(Mark, StringComparison.Ordinal);
        if (i < 0) { _box.Selection.Text = md; _box.EndChange(); return; }
        // a pasted block starts on its own line
        bool lineStart = i == 0 || whole[i - 1] == '\n';
        var merged = whole[..i] + (lineStart || !md.Contains('\n') ? "" : "\n") + md + Mark + whole[(i + Mark.Length)..];
        _box.Document.Blocks.Clear();
        foreach (var b in Parse(merged)) _box.Document.Blocks.Add(b);
        TextPointer? caret = null;
        foreach (var run in AllRuns(_box.Document))
        {
            int at = run.Text.IndexOf(Mark, StringComparison.Ordinal);
            if (at < 0) continue;
            var s = run.ContentStart.GetPositionAtOffset(at)!;
            var end = s.GetPositionAtOffset(Mark.Length)!;
            new TextRange(s, end).Text = "";
            caret = s;
            break;
        }
        _box.EndChange();
        if (caret != null) _box.CaretPosition = caret;
        Flush();
    }

    static IEnumerable<Run> AllRuns(FlowDocument doc)
    {
        IEnumerable<Run> Of(Block b) => b switch
        {
            Paragraph p => Runs(p.Inlines),
            List l => l.ListItems.SelectMany(li => li.Blocks).SelectMany(Of),
            Section s => s.Blocks.SelectMany(Of),
            _ => Enumerable.Empty<Run>(),
        };
        return doc.Blocks.ToList().SelectMany(Of).ToList();
    }

    // ---------- the Markdown mode's buttons: they write the marks ----------

    (int Start, int End) SrcLines()
    {
        var t = _src.Text;
        int s = _src.SelectionStart, e = s + _src.SelectionLength;
        int ls = s == 0 ? 0 : t.LastIndexOf('\n', Math.Max(0, s - 1)) + 1;
        if (s > 0 && t[s - 1] == '\n') ls = s;
        int le = t.IndexOf('\n', Math.Max(e - (e > s && t[e - 1] == '\n' ? 1 : 0), 0));
        return (ls, le < 0 ? t.Length : le);
    }

    void SrcReplace(int start, int end, string with, int caretFromStart = -1)
    {
        _src.Select(start, end - start);
        _src.SelectedText = with;
        if (caretFromStart >= 0) { _src.Select(start + caretFromStart, 0); }
    }

    void SrcWrap(string mark)
    {
        var sel = _src.SelectedText;
        int s = _src.SelectionStart;
        if (sel.Length >= 2 * mark.Length && sel.StartsWith(mark) && sel.EndsWith(mark)) { SrcReplace(s, s + sel.Length, sel[mark.Length..^mark.Length]); return; }
        SrcReplace(s, s + sel.Length, mark + sel + mark, sel.Length == 0 ? mark.Length : -1);
    }

    static readonly Regex SrcPrefixRe = new(@"^(\s*)(#{1,6}\s|[-*+]\s\[[ xX]\]\s|[-*+]\s|\d+\.\s|>\s)?");

    void SrcPrefix(string prefix)
    {
        var (ls, le) = SrcLines();
        var lines = _src.Text[ls..le].Split('\n');
        // the same mark on every selected line again = take it off
        bool all = prefix.Length > 0 && lines.All(l => SrcPrefixRe.Match(l).Groups[2].Value == prefix);
        int n = 1;
        var outLines = lines.Select(l =>
        {
            var m = SrcPrefixRe.Match(l);
            var rest = l[m.Length..];
            var p = all ? "" : prefix == "1. " ? $"{n++}. " : prefix;
            return m.Groups[1].Value + p + rest;
        });
        SrcReplace(ls, le, string.Join("\n", outLines));
    }

    void SrcIndent(bool more)
    {
        var (ls, le) = SrcLines();
        var lines = _src.Text[ls..le].Split('\n').Select(l => more ? "  " + l : l.StartsWith("  ") ? l[2..] : l.TrimStart(' '));
        SrcReplace(ls, le, string.Join("\n", lines));
    }

    void SrcInsertLine(string line)
    {
        var (_, le) = SrcLines();
        SrcReplace(le, le, (le > 0 ? "\n" : "") + line + "\n", line.Length + (le > 0 ? 2 : 1));
    }

    void SrcFence()
    {
        var sel = _src.SelectedText;
        var (ls, le) = SrcLines();
        if (sel.Length == 0) { SrcReplace(le, le, (le > 0 ? "\n" : "") + "```\n\n```", le > 0 ? 5 : 4); return; }
        SrcReplace(ls, le, "```\n" + _src.Text[ls..le] + "\n```");
    }

    void SrcLink()
    {
        var url = AskWindow.Ask(L.T("Link"), L.T("Adres (URL):"), "https://");
        if (string.IsNullOrWhiteSpace(url)) return;
        var sel = _src.SelectedText;
        int s = _src.SelectionStart;
        SrcReplace(s, s + sel.Length, $"[{(sel.Length > 0 ? sel : url.Trim())}]({url.Trim()})");
    }

    void SrcStrip()
    {
        var sel = _src.SelectedText;
        if (sel.Length == 0) return;
        int s = _src.SelectionStart;
        SrcReplace(s, s + sel.Length, StripInline(sel));
    }

    // ---------- Markdown out ----------

    string Serialize()
    {
        var sb = new StringBuilder();
        bool code = false;
        var lists = Lists(_box.Document.Blocks);
        foreach (var b in _box.Document.Blocks)
        {
            bool isCode = b is Paragraph { Tag: "code" };
            if (isCode != code) { sb.Append("```\n"); code = isCode; }
            if (isCode) sb.Append(new TextRange(b.ContentStart, b.ContentEnd).Text).Append('\n');
            else if (b is Paragraph lp && lists.TryGetValue(lp, out var item))
                sb.Append(item.Indent).Append(item.Kind switch
                {
                    "todo" => (IsTodoChecked(lp) ? "- [x] " : "- [ ] ") + Inlines(lp.Inlines, skipFirst: true).TrimStart(),
                    "number" => item.N + ". " + Inlines(lp.Inlines),
                    _ => "- " + Inlines(lp.Inlines),
                }).Append('\n');
            else Write(sb, b, 0);
        }
        if (code) sb.Append("```\n");
        return sb.ToString().TrimEnd('\n', '\r', ' ');
    }

    /// <summary>A list item: its kind, level, own number, the number shown ("2.1"), and the Markdown indent before its mark.</summary>
    readonly record struct ListItemInfo(string Kind, int Depth, int N, string Label, string Indent);

    /// <summary>
    /// Numbers and indents of the list items, in order: each level counts on until a line that is not a list item (or a
    /// shallower item, or another kind at the same level) starts it again; a numbered item under numbered parents shows their
    /// numbers too. The Markdown indent of a level is the width of its parent's mark ("- " 2, "1. " 3), as Markdown wants it.
    /// </summary>
    static Dictionary<Paragraph, ListItemInfo> Lists(IEnumerable<Block> blocks)
    {
        var result = new Dictionary<Paragraph, ListItemInfo>();
        int n = MaxDepth + 1;
        var counters = new int[n];
        var kinds = new string?[n];
        var widths = new int[n];
        void Reset(int from) { for (int k = from; k < n; k++) { counters[k] = 0; kinds[k] = null; widths[k] = 0; } }
        foreach (var b in blocks)
        {
            if (b is not Paragraph p || ListKind(p) is not { } kind) { Reset(0); continue; }
            int d = Math.Clamp(DepthOf(p), 0, MaxDepth);
            Reset(d + 1);
            if (kinds[d] != kind) { counters[d] = 0; kinds[d] = kind; }
            counters[d]++;
            widths[d] = kind == "number" ? $"{counters[d]}. ".Length : 2;
            var indent = new StringBuilder();
            for (int k = 0; k < d; k++) indent.Append(' ', widths[k] > 0 ? widths[k] : 2);
            string label = "";
            if (kind == "number")
            {
                int top = d;
                while (top > 0 && kinds[top - 1] == "number" && counters[top - 1] > 0) top--;
                label = top == d ? counters[d] + "." : string.Join(".", counters[top..(d + 1)]);
            }
            result[p] = new ListItemInfo(kind, d, counters[d], label, indent.ToString());
        }
        return result;
    }

    static void Write(StringBuilder sb, Block b, int depth)
    {
        switch (b)
        {
            case Paragraph p when IsTodo(p):
                sb.Append(IsTodoChecked(p) ? "- [x] " : "- [ ] ").Append(Inlines(p.Inlines, skipFirst: true).TrimStart()).Append('\n');
                break;
            case Paragraph p:
                var kind = p.Tag as string;
                var text = Inlines(p.Inlines);
                sb.Append(kind switch
                {
                    "h1" => "# " + text, "h2" => "## " + text, "h3" => "### " + text, "h4" => "#### " + text, "h5" => "##### " + text, "h6" => "###### " + text,
                    "quote" => "> " + text, "hr" => text.Trim().Length > 0 ? "---\n" + text : "---",
                    _ => text,
                }).Append('\n');
                break;
            case List list:
                int n = list.StartIndex;
                foreach (var item in list.ListItems)
                {
                    bool first = true;
                    foreach (var inner in item.Blocks)
                    {
                        if (inner is List nested) { Write(sb, nested, depth + 1); continue; }
                        var marker = list.MarkerStyle == TextMarkerStyle.Decimal ? $"{n}. " : "- ";
                        sb.Append(new string(' ', depth * 2)).Append(first ? marker : new string(' ', marker.Length));
                        sb.Append(inner is Paragraph ip ? Inlines(ip.Inlines) : "").Append('\n');
                        first = false;
                    }
                    n++;
                }
                break;
            case Section s:
                foreach (var inner in s.Blocks) Write(sb, inner, depth);
                break;
        }
    }

    static string Inlines(InlineCollection inlines, bool skipFirst = false)
    {
        var sb = new StringBuilder();
        foreach (var i in inlines.Skip(skipFirst ? 1 : 0))
        {
            switch (i)
            {
                case Hyperlink h: sb.Append('[').Append(Inlines(h.Inlines)).Append("](").Append(h.Tag as string ?? h.NavigateUri?.OriginalString ?? "").Append(')'); break;
                case Span s: sb.Append(Inlines(s.Inlines)); break;
                case Run r: sb.Append(Format(r)); break;
                case LineBreak: sb.Append("  \n"); break; // Markdown's hard break
            }
        }
        return sb.ToString().Replace("****", "").Replace("~~~~", "").Replace("``", "");
    }

    static string Format(Run run)
    {
        var t = run.Text;
        if (t.Length == 0) return "";
        var para = FindParagraph(run);
        if (run.FontFamily?.Source == Mono.Source && para is not { Tag: "code" }) return "`" + t + "`";
        bool bold = run.FontWeight >= FontWeights.SemiBold && para is not { Tag: "h1" or "h2" or "h3" or "h4" or "h5" or "h6" };
        bool italic = run.FontStyle == FontStyles.Italic;
        bool strike = run.TextDecorations?.Any(d => d.Location == TextDecorationLocation.Strikethrough) == true && !(para != null && IsTodoChecked(para));
        // markers hug the words: "**word** " – spaces stay outside
        var lead = t[..(t.Length - t.TrimStart().Length)];
        var trail = t[t.TrimEnd().Length..];
        var core = t.Trim();
        if (core.Length == 0) return t;
        if (strike) core = "~~" + core + "~~";
        if (italic) core = "*" + core + "*";
        if (bold) core = "**" + core + "**";
        return lead + core + trail;
    }

    static Paragraph? FindParagraph(TextElement el)
    {
        for (DependencyObject? d = el; d != null; d = (d as TextElement)?.Parent) if (d is Paragraph p) return p;
        return null;
    }

    static IEnumerable<Run> Runs(InlineCollection inlines)
    {
        foreach (var i in inlines.ToList())
        {
            if (i is Run r) yield return r;
            else if (i is Span s) foreach (var x in Runs(s.Inlines)) yield return x;
        }
    }

    // ---------- Markdown in ----------

    static readonly Regex ListLine = new(@"^(\s*)([-*+]|\d+\.)\s+(.*)$");
    static readonly Regex TodoLine = new(@"^(\s*)[-*+]\s+\[( |x|X)\]\s?(.*)$");
    static readonly Regex Heading = new(@"^(#{1,6})\s+(.*)$");

    IEnumerable<Block> Parse(string md)
    {
        var blocks = new List<Block>();
        var indents = new List<int>(); // the open levels' indents (2, 3 or 4 spaces a level – any works)
        int Level(string lead)
        {
            int indent = lead.Replace("\t", "    ").Length;
            while (indents.Count > 0 && indents[^1] >= indent) indents.RemoveAt(indents.Count - 1);
            indents.Add(indent);
            return Math.Min(indents.Count - 1, MaxDepth);
        }
        bool code = false;
        foreach (var raw in (md ?? "").Replace("\r", "").Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.TrimStart().StartsWith("```")) { code = !code; indents.Clear(); continue; }
            if (code)
            {
                var cp = new Paragraph(new Run(raw));
                StyleBlock(cp, "code");
                blocks.Add(cp);
                continue;
            }
            Match m;
            if ((m = TodoLine.Match(line)).Success)
            {
                var p = new Paragraph();
                AddInlines(p, m.Groups[3].Value);
                StyleBlock(p, null);
                p.SetValue(DepthProperty, Level(m.Groups[1].Value));
                MakeTodo(p, m.Groups[2].Value is "x" or "X");
                blocks.Add(p);
                continue;
            }
            if (Regex.IsMatch(line.Trim(), @"^(-{3,}|\*{3,}|_{3,})$"))
            {
                indents.Clear();
                var hr = new Paragraph();
                StyleBlock(hr, "hr");
                blocks.Add(hr);
                continue;
            }
            if ((m = ListLine.Match(line)).Success)
            {
                var ip = new Paragraph();
                AddInlines(ip, m.Groups[3].Value);
                StyleList(ip, char.IsDigit(m.Groups[2].Value[0]) ? "number" : "bullet", Level(m.Groups[1].Value));
                blocks.Add(ip);
                continue;
            }
            indents.Clear();
            var para = new Paragraph();
            string? kind = null;
            var body = line;
            if ((m = Heading.Match(line)).Success) { kind = "h" + m.Groups[1].Value.Length; body = m.Groups[2].Value; }
            else if (line.StartsWith("> ")) { kind = "quote"; body = line[2..]; }
            else if (line == ">") { kind = "quote"; body = ""; }
            AddInlines(para, body);
            StyleBlock(para, kind);
            blocks.Add(para);
        }
        // a note ending in a list / code keeps a plain line after it to type into
        if (blocks.LastOrDefault() is Paragraph { Tag: "code" }) { var tail = new Paragraph(); StyleBlock(tail, null); blocks.Add(tail); }
        return blocks;
    }

    static readonly Regex InlineFormat = new(@"\[([^\]]+)\]\(([^)\s]+)\)|`([^`]+)`|\*\*(.+?)\*\*|__(.+?)__|~~(.+?)~~|(?<![*\w])\*([^*\s](?:[^*]*?[^*\s])?)\*(?!\*)|(?<![_\w])_([^_\s](?:[^_]*?[^_\s])?)_(?!\w)"); // "2 * 3 * 4" stays as it is

    static void AddInlines(Paragraph p, string text)
    {
        int at = 0;
        foreach (Match m in InlineFormat.Matches(text))
        {
            if (m.Index > at) p.Inlines.Add(new Run(text[at..m.Index]));
            if (m.Groups[1].Success) p.Inlines.Add(Link(new Hyperlink(new Run(m.Groups[1].Value)), m.Groups[2].Value));
            else if (m.Groups[3].Success) p.Inlines.Add(new Run(m.Groups[3].Value) { FontFamily = Mono, Background = new SolidColorBrush(Th.Ink(0x18)) });
            else if (m.Groups[4].Success || m.Groups[5].Success) p.Inlines.Add(new Run(m.Groups[4].Success ? m.Groups[4].Value : m.Groups[5].Value) { FontWeight = FontWeights.Bold });
            else if (m.Groups[6].Success) p.Inlines.Add(new Run(m.Groups[6].Value) { TextDecorations = TextDecorations.Strikethrough });
            else p.Inlines.Add(new Run(m.Groups[7].Success ? m.Groups[7].Value : m.Groups[8].Value) { FontStyle = FontStyles.Italic });
            at = m.Index + m.Length;
        }
        if (at < text.Length) p.Inlines.Add(new Run(text[at..]));
    }

    static string StripInline(string s) => InlineFormat.Replace(s, m =>
        m.Groups[1].Success ? $"{m.Groups[1].Value} ({m.Groups[2].Value})"
        : Enumerable.Range(3, 6).Select(i => m.Groups[i]).First(g => g.Success).Value);

    /// <summary>Markdown → plain text (for the .txt export): no marks, lists and boxes as characters.</summary>
    public static string ToPlain(string md)
    {
        var sb = new StringBuilder();
        bool code = false;
        foreach (var raw in (md ?? "").Replace("\r", "").Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.TrimStart().StartsWith("```")) { code = !code; continue; }
            if (code) { sb.Append("    ").Append(raw).Append('\n'); continue; }
            Match m;
            if ((m = Heading.Match(line)).Success)
            {
                var h = StripInline(m.Groups[2].Value);
                sb.Append(m.Groups[1].Value.Length == 1 ? h.ToUpperInvariant() : h).Append('\n');
                if (m.Groups[1].Value.Length <= 2) sb.Append(new string(m.Groups[1].Value.Length == 1 ? '=' : '-', Math.Max(3, h.Length))).Append('\n');
                continue;
            }
            if (Regex.IsMatch(line.Trim(), @"^(-{3,}|\*{3,}|_{3,})$")) { sb.Append(new string('─', 24)).Append('\n'); continue; }
            if ((m = TodoLine.Match(line)).Success) { sb.Append(m.Groups[1].Value).Append(m.Groups[2].Value is "x" or "X" ? "☑ " : "☐ ").Append(StripInline(m.Groups[3].Value)).Append('\n'); continue; }
            if ((m = ListLine.Match(line)).Success) { sb.Append(m.Groups[1].Value).Append(char.IsDigit(m.Groups[2].Value[0]) ? m.Groups[2].Value + " " : "• ").Append(StripInline(m.Groups[3].Value)).Append('\n'); continue; }
            if (line.StartsWith("> ")) { sb.Append("│ ").Append(StripInline(line[2..])).Append('\n'); continue; }
            sb.Append(StripInline(line)).Append('\n');
        }
        return sb.ToString().TrimEnd('\n');
    }

    // ---------- the list marks and the line numbers ----------

    void QueueMarks()
    {
        if (_marksQueued) return;
        _marksQueued = true;
        Dispatcher.BeginInvoke(RenderMarks, DispatcherPriority.Loaded); // after the layout: the lines are where they will be drawn
    }

    void ToggleLineNumbers()
    {
        App.Settings.NotesLineNumbers = !App.Settings.NotesLineNumbers;
        SettingsStore.Save(App.Settings);
        UpdateNumbersButton();
        QueueMarks();
    }

    void UpdateNumbersButton()
    {
        if (_numbersButton == null) return;
        bool on = App.Settings.NotesLineNumbers;
        _numbersButton.Background = on ? (Brush)Application.Current.Resources["AccentSoft"] : Brushes.Transparent;
        if (_numbersButton.Content is TextBlock t) t.Foreground = on ? Res("Fg") : Res("FgDim");
    }

    /// <summary>The bullets by level: a darker shade and another shape the deeper it goes.</summary>
    static readonly string[] Bullets = { "•", "◦", "▪", "▫" };
    static readonly string[] BulletBrushes = { "Fg", "FgDim", "FgFaint", "FgFaint" };

    /// <summary>
    /// Draws the list marks next to their lines (a dot in the middle of its room, a number ending just before the text) and, when
    /// on, the line numbers in the gutter – only for the lines on screen. In the Markdown mode the numbers are the source's lines.
    /// </summary>
    void RenderMarks()
    {
        _marksQueued = false;
        HideHover(); // the lines moved: the next mouse move shows it again
        _marks.Children.Clear();
        _gutter.Children.Clear();
        bool numbers = App.Settings.NotesLineNumbers;
        _gutterHost.Visibility = numbers ? Visibility.Visible : Visibility.Collapsed;
        UpdateStatus();
        if (_source) { if (numbers) SourceNumbers(); return; }
        if (_box.ActualHeight <= 0) return;
        var blocks = _box.Document.Blocks.ToList();
        var lists = Lists(blocks);
        var paras = blocks.SelectMany(Paragraphs).ToList();
        if (numbers) GutterWidth(paras.Count);
        var caretPara = Current;
        double fs = Base, height = _box.ActualHeight;
        int line = 0;
        foreach (var p in paras)
        {
            line++;
            Rect r;
            try { r = p.ContentStart.GetCharacterRect(LogicalDirection.Forward); } catch { continue; }
            if (r.IsEmpty || r.Bottom < -4 || r.Top > height + 4) continue;
            if (numbers) GutterNumber(line, r, ReferenceEquals(p, caretPara));
            if (!lists.TryGetValue(p, out var item) || item.Kind == "todo") continue;
            bool bullet = item.Kind == "bullet";
            var mark = new TextBlock
            {
                Text = bullet ? Bullets[item.Depth % Bullets.Length] : item.Label,
                FontSize = bullet ? fs * (item.Depth % Bullets.Length == 0 ? 1.15 : 1.0) : fs * (item.Depth == 0 ? 1 : 0.94),
                FontFamily = bullet ? Symbols : (FontFamily)Application.Current.Resources["UiFont"],
                FontWeight = !bullet && item.Depth == 0 ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = Res(bullet ? BulletBrushes[Math.Min(item.Depth, BulletBrushes.Length - 1)] : item.Depth == 0 ? "FgDim" : "FgFaint"),
            };
            mark.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var size = mark.DesiredSize;
            // a dot in the middle of the room before the text, a number ending just before it
            Canvas.SetLeft(mark, bullet ? r.Left - Step / 2 - size.Width / 2 : r.Left - 6 - size.Width);
            Canvas.SetTop(mark, r.Top + (r.Height - size.Height) / 2);
            _marks.Children.Add(mark);
        }
    }

    /// <summary>A note's paragraphs in order (a list made by an older version: its items' paragraphs).</summary>
    static IEnumerable<Paragraph> Paragraphs(Block b) => b switch
    {
        Paragraph p => new[] { p },
        List l => l.ListItems.SelectMany(li => li.Blocks).SelectMany(Paragraphs),
        Section s => s.Blocks.SelectMany(Paragraphs),
        _ => Enumerable.Empty<Paragraph>(),
    };

    void GutterWidth(int lines)
    {
        int digits = Math.Max(2, lines.ToString().Length);
        _gutter.Width = Math.Ceiling(digits * Base * 0.62 + 10);
    }

    void GutterNumber(int number, Rect r, bool current)
    {
        var t = new TextBlock { Text = number.ToString(), FontFamily = Mono, FontSize = Base - 2, Foreground = Res(current ? "FgDim" : "FgFaint") };
        t.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(t, _gutter.Width - 6 - t.DesiredSize.Width);
        Canvas.SetTop(t, r.Top + (r.Height - t.DesiredSize.Height) / 2);
        _gutter.Children.Add(t);
    }

    /// <summary>The Markdown mode's line numbers: one per line of the source (a wrapped line keeps its one number).</summary>
    void SourceNumbers()
    {
        var text = _src.Text;
        GutterWidth(text.Count(c => c == '\n') + 1);
        int first = _src.GetFirstVisibleLineIndex(), last = _src.GetLastVisibleLineIndex();
        if (first < 0 || last < first) return;
        int caretLine = text[..Math.Min(_src.CaretIndex, text.Length)].Count(c => c == '\n') + 1;
        int idx0 = _src.GetCharacterIndexFromLineIndex(first);
        int logical = text[..Math.Max(0, Math.Min(idx0, text.Length))].Count(c => c == '\n') + 1;
        for (int vl = first; vl <= last; vl++)
        {
            int idx = _src.GetCharacterIndexFromLineIndex(vl);
            if (idx < 0) break;
            bool starts = idx == 0 || idx <= text.Length && text[idx - 1] == '\n';
            if (vl > first && starts) logical++;
            if (!starts) continue;
            var r = _src.GetRectFromCharacterIndex(Math.Min(idx, text.Length));
            if (!r.IsEmpty) GutterNumber(logical, r, logical == caretLine);
        }
    }

    static readonly Regex Word = new(@"[\p{L}\p{N}]+", RegexOptions.Compiled);

    /// <summary>"☑ 2/5 · słowa: 124" at the end of the toolbar.</summary>
    void UpdateStatus()
    {
        int todos = 0, done = 0;
        string text;
        if (_source)
        {
            text = _src.Text;
            foreach (Match m in TodoLineMulti.Matches(text)) { todos++; if (m.Groups[1].Value is "x" or "X") done++; }
        }
        else
        {
            text = new TextRange(_box.Document.ContentStart, _box.Document.ContentEnd).Text;
            foreach (var p in _box.Document.Blocks.SelectMany(Paragraphs)) if (IsTodo(p)) { todos++; if (IsTodoChecked(p)) done++; }
        }
        int words = Word.Matches(text).Count;
        _status.Text = (todos > 0 ? $"✓ {done}/{todos}   " : "") + (words > 0 ? L.F("słowa: {0}", words) : "");
        if (_status.Text.Length != _fitStatus.Length && _fitWidth > 0) FitToolbar(); // longer counts may push a button into "⋯"
    }

    static readonly Regex TodoLineMulti = new(@"^\s*[-*+]\s+\[( |x|X)\]", RegexOptions.Multiline | RegexOptions.Compiled);

    // ---------- copying: list items, levels and formatting go along as Markdown ----------

    /// <summary>
    /// Copying more than one line (or a whole list item) puts the Markdown of those lines on the clipboard: pasted here it is
    /// formatted again (list kinds, levels, boxes, bold …), pasted elsewhere it is readable text with its marks.
    /// </summary>
    void OnCopy(object sender, DataObjectCopyingEventArgs e)
    {
        if (e.IsDragDrop || _box.Selection.IsEmpty) return;
        var paras = SelectedParagraphs();
        if (paras.Count == 0) return;
        bool whole(Paragraph p) => _box.Selection.Start.CompareTo(p.ContentStart) <= 0 && _box.Selection.End.CompareTo(p.ContentEnd) >= 0;
        if (paras.Count == 1 && !(whole(paras[0]) && ListKind(paras[0]) != null)) return; // a piece of one line: as usual
        var lists = Lists(_box.Document.Blocks);
        int minDepth = paras.Where(lists.ContainsKey).Select(p => lists[p].Depth).DefaultIfEmpty(0).Min();
        var sb = new StringBuilder();
        foreach (var p in paras)
        {
            string body = whole(p) ? (IsTodo(p) ? Inlines(p.Inlines, skipFirst: true).TrimStart() : Inlines(p.Inlines))
                : new TextRange(Max(p.ContentStart, _box.Selection.Start), Min(p.ContentEnd, _box.Selection.End)).Text.TrimStart(Unchecked[0], Checked[0], ' ');
            bool startsHere = _box.Selection.Start.CompareTo(p.ContentStart) <= 0 || ReferenceEquals(p, paras[0]) && IsTodo(p) && new TextRange(p.ContentStart, _box.Selection.Start).Text.Length <= 2;
            if (lists.TryGetValue(p, out var item) && startsHere)
            {
                sb.Append(new string(' ', Math.Max(0, item.Depth - minDepth) * 2));
                sb.Append(item.Kind switch { "todo" => IsTodoChecked(p) ? "- [x] " : "- [ ] ", "number" => item.N + ". ", _ => "- " });
            }
            else if (p.Tag is string k && whole(p))
                sb.Append(k switch { "h1" => "# ", "h2" => "## ", "h3" => "### ", "h4" => "#### ", "h5" => "##### ", "h6" => "###### ", "quote" => "> ", _ => "" });
            sb.Append(body).Append('\n');
        }
        e.DataObject.SetData(DataFormats.UnicodeText, sb.ToString().TrimEnd('\n'));
    }

    static TextPointer Max(TextPointer a, TextPointer b) => a.CompareTo(b) >= 0 ? a : b;
    static TextPointer Min(TextPointer a, TextPointer b) => a.CompareTo(b) <= 0 ? a : b;

    // ---------- the Markdown mode's keys ----------

    /// <summary>Alt+↑ / Alt+↓ in the Markdown source: the selected lines swap with the line above / below.</summary>
    void OnSrcKey(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (Keyboard.Modifiers != ModifierKeys.Alt || key is not (Key.Up or Key.Down)) return;
        e.Handled = true;
        var t = _src.Text.Replace("\r", "");
        var (ls, le) = SrcLines();
        int selStart = _src.SelectionStart, selLen = _src.SelectionLength;
        if (key == Key.Up)
        {
            if (ls == 0) return;
            int ps = t.LastIndexOf('\n', Math.Max(0, ls - 2)) + 1;
            if (ls - 1 == 0 || t[ls - 1] != '\n') return;
            if (ps > ls - 1) ps = 0;
            var above = t[ps..(ls - 1)];
            SrcReplace(ps, le, t[ls..le] + "\n" + above);
            _src.Select(selStart - above.Length - 1, selLen);
        }
        else
        {
            if (le >= t.Length) return;
            int ne = t.IndexOf('\n', le + 1);
            if (ne < 0) ne = t.Length;
            var below = t[(le + 1)..ne];
            SrcReplace(ls, ne, below + "\n" + t[ls..le]);
            _src.Select(selStart + below.Length + 1, selLen);
        }
    }

    // ---------- self-test hooks (no UI shown) ----------

    /// <summary>The numbers the numbered items show (for the self-test): "1.,1.1,2.,2.1,3.".</summary>
    public static string LabelsTest(string md)
    {
        var e = new NotesEditor();
        e.Load(md, force: true);
        return string.Join(",", Lists(e._box.Document.Blocks).Values.Where(i => i.Kind == "number").Select(i => i.Label));
    }

    /// <summary>Round trip for the self-test.</summary>
    public static string RoundTrip(string md)
    {
        var e = new NotesEditor();
        e.Load(md, force: true);
        return e.Serialize();
    }

    /// <summary>
    /// Types into an empty note as a person would (space / Backspace / the box click run their handlers; "\b" = Backspace,
    /// "\t" = click the line's box) and returns the Markdown – for the self-test.
    /// </summary>
    public static string TypeTest(string keys, string start = "")
    {
        var e = new NotesEditor();
        e.SetMode(false, save: false);
        e.Load(start, force: true);
        e._box.CaretPosition = e._box.Document.ContentEnd;
        foreach (var ch in keys)
        {
            if (ch == ' ' && e.BlockAuto()) continue;
            if (ch == '\b')
            {
                if (e.Backspace()) continue;
                var c0 = e._box.CaretPosition;
                if (e.Back(1) is { } b0) { new TextRange(b0, c0).Text = ""; }
                continue;
            }
            if (ch == '\u0002') { if (e.Current is { } hp) e._box.CaretPosition = hp.ContentStart; e.KeepCaretAfterCheck(); continue; } // Home
            if (ch == '\t') { if (e.Current is { } tp && IsTodo(tp)) SetCheck(tp, !IsTodoChecked(tp)); continue; }
            if (ch == '\u0003') { e.Indent(+1); continue; } // Tab
            if (ch == '\u0004') { e.Indent(-1); continue; } // Shift+Tab
            if (ch == '\n') { if (!e.Enter()) { e._box.CaretPosition = e._box.CaretPosition.InsertParagraphBreak(); } continue; }
            var caret = e._box.CaretPosition;
            caret.InsertTextInRun(ch.ToString());
            e._box.CaretPosition = caret.GetPositionAtOffset(1, LogicalDirection.Forward) ?? caret;
            if (ch is '*' or '_' or '~' or '`' or ')') e.InlineAuto();
        }
        return e.Serialize();
    }
}
