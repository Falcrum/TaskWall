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
/// Around the text: a header (the day, all notes, export, clear), a toolbar in groups that wraps by whole groups when the
/// panel is narrow (no overflow menu: what is rare lives in the right-click menu and on shortcuts), and a footer with the
/// counts and a quiet save mark. The list of every day's note is in NotesEditor.Browser.cs.
/// </summary>
public sealed partial class NotesEditor : DockPanel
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
    /// <summary>The footer's counts read the whole note: a moment after the last key, never on every key.</summary>
    readonly DispatcherTimer _statusTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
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
    /// <summary>Check boxes done / all and the words, in the footer.</summary>
    readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 10.5, TextTrimming = TextTrimming.CharacterEllipsis };
    /// <summary>The quiet save mark in the footer: a dot while typing, "✓ zapisano" (fading) once saved.</summary>
    readonly TextBlock _saved = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 10.5, Margin = new Thickness(10, 0, 0, 0) };
    bool _savedDot;
    readonly TextBlock _title = new() { FontSize = 11, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    /// <summary>The editor with its toolbar and footer; hidden while the list of all notes is shown in its place.</summary>
    readonly DockPanel _page = new();
    DateTime _day = DateTime.Today;
    Button? _numbersButton, _mdButton, _pagesButton;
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

        Children.Add(BuildHeader());
        _page.Children.Add(BuildToolbar());
        var footer = BuildFooter();
        SetDock(footer, Dock.Bottom);
        _page.Children.Add(footer);
        var area = new Grid();
        area.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        area.ColumnDefinitions.Add(new ColumnDefinition());
        _gutterHost.BorderBrush = Res("Line");
        _gutterHost.Child = _gutter;
        area.Children.Add(_gutterHost);
        foreach (var el in new UIElement[] { _box, _src, _marks, _fx }) Grid.SetColumn(el, 1);
        area.Children.Add(_box);
        area.Children.Add(_src);
        area.Children.Add(_marks);
        area.Children.Add(_fx);
        _box.PreviewMouseMove += (_, e) => UpdateHover(e.GetPosition(_box));
        _box.MouseLeave += (_, _) => HideHover();
        _page.Children.Add(area);
        var body = new Grid();
        body.Children.Add(_page);
        body.Children.Add(_browserHost);
        Children.Add(body);

        _box.TextChanged += (_, _) => Edited();
        _src.TextChanged += (_, _) => Edited();
        // the marks and numbers follow the text: scrolling, a new width (wrapping), the caret's line (the gutter's bright number)
        foreach (var tb in new System.Windows.Controls.Primitives.TextBoxBase[] { _box, _src }) tb.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => QueueMarks()));
        _src.SelectionChanged += (_, _) => { QueueMarks(); QueueState(); };
        _src.PreviewKeyDown += OnSrcKey;
        _src.PreviewTextInput += OnSrcText;
        area.SizeChanged += (_, _) => QueueMarks();
        _status.Foreground = Res("FgFaint");
        _saved.Foreground = Res("FgFaint");
        _save.Tick += (_, _) => { _save.Stop(); Flush(); };
        _statusTimer.Tick += (_, _) => { _statusTimer.Stop(); UpdateStatus(); };
        _box.PreviewKeyDown += OnKey;
        _box.PreviewTextInput += OnBoxText;
        // a closing mark formats what it closes – once the character is in: WPF puts typed text in later when keys come fast
        // (it queues them), so right here the line may not have it yet
        _box.AddHandler(TextInputEvent, new TextCompositionEventHandler((_, e) => { if (e.Text is "*" or "_" or "~" or "`" or ")") Dispatcher.BeginInvoke(InlineAuto, DispatcherPriority.Background); }), true);
        _box.PreviewMouseLeftButtonDown += OnBoxMouseDown;
        // over a check box the arrow, not the text's I-beam: the editor's own handler sets the I-beam first (handled), this one
        // (handledEventsToo) overrides it only while the pointer is on the box
        _box.AddHandler(Mouse.QueryCursorEvent, new QueryCursorEventHandler((_, e) =>
        {
            if (OverCheckBox(e.GetPosition(_box)) is not null) { e.Cursor = Cursors.Arrow; e.Handled = true; }
        }), true);
        _box.SelectionChanged += (_, _) => { KeepCaretAfterCheck(); QueueMarks(); QueueState(); };
        _box.AddHandler(Hyperlink.RequestNavigateEvent, new RequestNavigateEventHandler((_, e) =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); } catch { }
            e.Handled = true;
        }));
        DataObject.AddPastingHandler(_box, OnPaste);
        DataObject.AddCopyingHandler(_box, OnCopy);
        _box.LostKeyboardFocus += (_, _) => Flush();
        _src.LostKeyboardFocus += (_, _) => Flush();
        // the right button: the clipboard, undo / redo and the rarer commands with their keys (nothing hidden behind a "⋯")
        foreach (var tb in new Control[] { _box, _src })
        {
            tb.ContextMenu = new ContextMenu();
            tb.ContextMenuOpening += (_, _) => FillContextMenu(tb.ContextMenu);
        }
        SetMode(App.Settings.NotesSource, save: false);
    }

    /// <summary>Typed into (or loaded): the marks follow at once, the counts a moment later, the save after a pause.</summary>
    void Edited()
    {
        QueueMarks();
        QueueState();
        _statusTimer.Stop();
        _statusTimer.Start();
        if (_loading) return;
        _dirty = true;
        _save.Stop();
        _save.Start();
        if (!_savedDot) ShowSaveMark(false);
    }

    /// <summary>The day shown, in the header: "NOTATKI · 14 GRUDNIA · PONIEDZIAŁEK" (the day closes the list of all notes).</summary>
    public void ShowDay(DateTime date)
    {
        if (date.Date != _day && BrowserOpen) CloseBrowser(focusEditor: false);
        _day = date.Date;
        _shown = new WeakReference<NotesEditor>(this);
        var pl = BoardWindow.Pl;
        _title.Text = L.Up(L.T("Notatki")) + "  ·  " + L.Up(_day.ToString("d MMMM", pl)) + " · " + L.Up(pl.DateTimeFormat.GetDayName(_day.DayOfWeek));
        _title.ToolTip = _day.ToString("dddd, d MMMM yyyy", pl);
    }

    // ---------- header, toolbar, footer ----------

    /// <summary>The day and, on the right, the actions on the whole note: all notes, export, clear.</summary>
    FrameworkElement BuildHeader()
    {
        var head = new DockPanel { Margin = new Thickness(0, 0, -4, 4), LastChildFill = true };
        SetDock(head, Dock.Top);
        _title.Foreground = Res("FgDim");
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        SetDock(actions, Dock.Right);
        _pagesButton = Bar(Icon(14, Line(PagesIcon)), Tip(L.T("Wszystkie notatki"), "Ctrl+O", L.T("Dni z notatkami, od najnowszego – z wyszukiwaniem")), () => ToggleBrowser(), 24, 24);
        var export = Bar(Icon(14, Line(ExportIcon)), Tip(L.T("Eksportuj notatki"), null, L.T("Ten dzień albo wszystkie – do .md lub .txt")), () => { }, 24, 24);
        export.Click += (_, _) => { Flush(); ExportClicked?.Invoke(export); };
        var clear = Bar(Icon(14, Line(TrashIcon)), Tip(L.T("Wyczyść notatkę tego dnia"), null, L.T("Ctrl+Z cofa")), ClearAll, 24, 24);
        foreach (var b in new[] { _pagesButton, export, clear }) actions.Children.Add(b);
        head.Children.Add(actions);
        head.Children.Add(_title);
        return head;
    }

    /// <summary>
    /// The toolbar: groups by purpose – headings, text, lists, blocks, undo – each a fixed-size button with a tool tip that
    /// names its keys and its Markdown; the view switches (Markdown source, line numbers) on the right. A narrow panel wraps
    /// whole groups to a second row instead of hiding anything.
    /// </summary>
    FrameworkElement BuildToolbar()
    {
        var groups = new ToolFlow { Margin = new Thickness(-5, 0, -4, 6) };
        SetDock(groups, Dock.Top);
        StackPanel Group(params Button[] buttons)
        {
            var g = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 8, 0) };
            foreach (var b in buttons) g.Children.Add(b);
            groups.Children.Add(g);
            return g;
        }
        string again = L.T("Kliknij ponownie: zwykły tekst (Ctrl+0). Nagłówek 4: Ctrl+4.");
        Group(
            Tool(Text("H1"), Tip(L.T("Nagłówek 1"), "Ctrl+1", "# " + L.T("i spacja"), again), () => SetBlock("h1"), () => SrcPrefix("# "), "h1"),
            Tool(Text("H2"), Tip(L.T("Nagłówek 2"), "Ctrl+2", "## " + L.T("i spacja"), again), () => SetBlock("h2"), () => SrcPrefix("## "), "h2"),
            Tool(Text("H3"), Tip(L.T("Nagłówek 3"), "Ctrl+3", "### " + L.T("i spacja"), again), () => SetBlock("h3"), () => SrcPrefix("### "), "h3"));
        Group(
            Tool(Text("B", FontWeights.Bold), Tip(L.T("Pogrubienie"), "Ctrl+B", "**" + L.T("tekst") + "**"), () => EditingCommands.ToggleBold.Execute(null, _box), () => SrcWrap("**"), "bold"),
            Tool(Text("I", FontWeights.Normal, FontStyles.Italic, font: new FontFamily("Georgia")), Tip(L.T("Kursywa"), "Ctrl+I", "*" + L.T("tekst") + "*"), () => EditingCommands.ToggleItalic.Execute(null, _box), () => SrcWrap("*"), "italic"),
            Tool(Text("S", FontWeights.Normal, deco: TextDecorations.Strikethrough), Tip(L.T("Przekreślenie"), "Ctrl+Shift+S", "~~" + L.T("tekst") + "~~"), ToggleStrike, () => SrcWrap("~~"), "strike"),
            Tool(Icon(15, Line(CodeIcon)), Tip(L.T("Kod w tekście"), "Ctrl+E", "`" + L.T("tekst") + "`"), ToggleCode, () => SrcWrap("`"), "code"),
            Tool(Icon(15, Line(LinkIcon)), Tip(L.T("Link"), "Ctrl+K", "[" + L.T("tekst") + "](https://…)"), InsertLink, SrcLink, "link"));
        string lists = L.T("Enter: następny punkt, Enter na pustym kończy listę. Tab / Shift+Tab: wcięcie.");
        Group(
            Tool(Icon(15, Fill(BulletDots), Line(BulletLines)), Tip(L.T("Lista punktowana"), "Ctrl+Shift+8", "- " + L.T("i spacja"), lists), () => ToggleList("bullet"), () => SrcPrefix("- "), "bullet"),
            Tool(Icon(15, Line(NumberDigits, 1.4), Line(NumberLines)), Tip(L.T("Lista numerowana"), "Ctrl+Shift+7", "1. " + L.T("i spacja"), lists + " " + L.T("Zagnieżdżona numeruje 2.1, 2.2…")), () => ToggleList("number"), () => SrcPrefix("1. "), "number"),
            Tool(Icon(15, Line(CheckIcon)), Tip(L.T("Lista zadań"), "Ctrl+Shift+9", "[] " + L.T("i spacja"), L.T("Ctrl+Enter albo klik w pole: zaznacz.") + " " + lists), ToggleTodo, () => SrcPrefix("- [ ] "), "todo"));
        Group(
            Tool(Icon(15, Fill(QuoteBar), Line(QuoteLines)), Tip(L.T("Cytat"), null, "> " + L.T("i spacja")), () => SetBlock("quote"), () => SrcPrefix("> "), "quote"),
            Tool(Icon(15, Line(CodeBlockIcon)), Tip(L.T("Blok kodu"), null, "``` " + L.T("i Enter")), () => SetBlock("code"), SrcFence, "codeblock"),
            Tool(Icon(15, Line(DividerIcon, 2), Faint(Line(DividerFaint))), Tip(L.T("Linia oddzielająca"), null, "--- " + L.T("i Enter")), InsertDivider, () => SrcInsertLine("---")));
        Group(Tool(Icon(15, Line(UndoIcon)), Tip(L.T("Cofnij"), "Ctrl+Z", null, L.T("Ponów: Ctrl+Y")), () => { if (_box.CanUndo) _box.Undo(); }, () => { if (_src.CanUndo) _src.Undo(); }));
        // the view: how the note is shown, not what it says (the last group: at the right end of its row)
        var view = new StackPanel { Orientation = Orientation.Horizontal };
        _mdButton = Bar(Icon(17, Line(MarkdownIcon, 1.5)), Tip(L.T("Źródło Markdown"), "Ctrl+Shift+M", null,
            L.T("Włączone: notatka jako czysty tekst ze znakami Markdown. Wyłączone: tekst sformatowany – znaki formatują się od razu przy pisaniu.")), ToggleSource);
        _numbersButton = Bar(Icon(15, Line(NumbersIcon, 1.4), Line(NumbersRule)), Tip(L.T("Numery linii"), null, null, L.T("Numery w marginesie po lewej, jak w edytorze kodu.")), ToggleLineNumbers);
        view.Children.Add(_mdButton);
        view.Children.Add(_numbersButton);
        groups.Children.Add(view);
        UpdateNumbersButton();
        return groups;
    }

    /// <summary>
    /// The toolbar's rows: the groups left to right, a group that doesn't fit starts the next row (a group is never split);
    /// the last group (the view switches) sits at the right end of the row it lands on.
    /// </summary>
    sealed class ToolFlow : Panel
    {
        protected override Size MeasureOverride(Size available)
        {
            foreach (UIElement c in InternalChildren) c.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var rows = Rows(available.Width);
            double w = double.IsInfinity(available.Width) ? rows.Max(r => r.Width) : available.Width;
            return new Size(w, rows.Sum(r => r.Height));
        }

        protected override Size ArrangeOverride(Size final)
        {
            double y = 0;
            int last = InternalChildren.Count - 1;
            foreach (var row in Rows(final.Width))
            {
                double x = 0;
                for (int i = row.From; i < row.To; i++)
                {
                    var c = InternalChildren[i];
                    double cx = i == last ? Math.Max(x, final.Width - c.DesiredSize.Width) : x;
                    c.Arrange(new Rect(cx, y, c.DesiredSize.Width, c.DesiredSize.Height));
                    x = cx + c.DesiredSize.Width;
                }
                y += row.Height;
            }
            return final;
        }

        List<(int From, int To, double Width, double Height)> Rows(double width)
        {
            var rows = new List<(int, int, double, double)>();
            int from = 0;
            double x = 0, h = 0;
            for (int i = 0; i < InternalChildren.Count; i++)
            {
                var d = InternalChildren[i].DesiredSize;
                if (i > from && x + d.Width > width + 0.5) { rows.Add((from, i, x, h)); from = i; x = 0; h = 0; }
                x += d.Width;
                h = Math.Max(h, d.Height);
            }
            rows.Add((from, InternalChildren.Count, x, h));
            return rows;
        }
    }

    FrameworkElement BuildFooter()
    {
        var foot = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
        SetDock(_saved, Dock.Right);
        foot.Children.Add(_saved);
        foot.Children.Add(_status);
        _status.ToolTip = L.T("Pola wyboru zaznaczone / wszystkie i liczba słów. Alt+↑ / Alt+↓ przesuwa linię.");
        return foot;
    }

    /// <summary>A toolbar button: in the formatted mode <paramref name="rich"/>, in the Markdown mode <paramref name="source"/> (it writes the marks).
    /// <paramref name="state"/>: lights up while the caret is in that format.</summary>
    Button Tool(UIElement content, object tip, Action rich, Action source, string? state = null)
    {
        var b = Bar(content, tip, () =>
        {
            if (BrowserOpen) CloseBrowser(focusEditor: false);
            if (_source) { source(); _src.Focus(); }
            else { rich(); _box.Focus(); }
            QueueState();
        });
        if (state != null) _stateButtons.Add((b, state));
        return b;
    }

    static Button Bar(UIElement content, object tip, Action click, double width = 24, double height = 26)
    {
        var b = new Button
        {
            Style = (Style)Application.Current.Resources["IconButton"], Content = content, ToolTip = tip, Padding = new Thickness(0),
            Width = width, Height = height, Focusable = false, Margin = new Thickness(0, 0, 1, 0),
        };
        ToolTipService.SetInitialShowDelay(b, 450);
        ToolTipService.SetBetweenShowDelay(b, 150);
        System.Windows.Automation.AutomationProperties.SetName(b, tip is FrameworkElement { Tag: string name } ? name : tip as string ?? "");
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>A tool tip: the name, the keys as key caps and the Markdown that does the same, and a line of help.</summary>
    static FrameworkElement Tip(string title, string? keys, string? markdown, string? note = null)
    {
        var stack = new StackPanel { MaxWidth = 300, Tag = title };
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        if (keys != null)
        {
            var caps = KeyCaps.Make(keys, 9.5);
            caps.Margin = new Thickness(10, 0, 0, 0);
            caps.VerticalAlignment = VerticalAlignment.Center;
            head.Children.Add(caps);
        }
        stack.Children.Add(head);
        if (markdown != null)
            stack.Children.Add(new TextBlock { Text = markdown, FontFamily = Mono, FontSize = 11, Foreground = Res("FgDim"), Margin = new Thickness(0, 3, 0, 0) });
        if (note != null)
            stack.Children.Add(new TextBlock { Text = note, FontSize = 11, Foreground = Res("FgDim"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
        return stack;
    }

    static TextBlock Text(string text, FontWeight? weight = null, FontStyle? style = null, TextDecorationCollection? deco = null, FontFamily? font = null) => new()
    {
        Text = text, FontFamily = font ?? (FontFamily)Application.Current.Resources["UiFont"], FontSize = 12.5, FontWeight = weight ?? FontWeights.SemiBold,
        FontStyle = style ?? FontStyles.Normal, TextDecorations = deco, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
    };

    // the toolbar's icons: 24×24 paths, lines and fills in the button's colour (so hover / active recolour them), all one size
    const string CodeIcon = "M8,7.5 L3.5,12 L8,16.5 M16,7.5 L20.5,12 L16,16.5 M13.4,5.5 L10.6,18.5";
    const string LinkIcon = "M10.6,13.4 A3.6,3.6 0 0 0 15.7,13.4 L18.6,10.5 A3.6,3.6 0 0 0 13.5,5.4 L12.3,6.6 M13.4,10.6 A3.6,3.6 0 0 0 8.3,10.6 L5.4,13.5 A3.6,3.6 0 0 0 10.5,18.6 L11.7,17.4";
    const string BulletDots = "M3.4,6.5 a1.6,1.6 0 1 0 3.2,0 a1.6,1.6 0 1 0 -3.2,0 Z M3.4,12 a1.6,1.6 0 1 0 3.2,0 a1.6,1.6 0 1 0 -3.2,0 Z M3.4,17.5 a1.6,1.6 0 1 0 3.2,0 a1.6,1.6 0 1 0 -3.2,0 Z";
    const string BulletLines = "M10,6.5 H20.5 M10,12 H20.5 M10,17.5 H20.5";
    const string NumberDigits = "M3.6,5 L5.2,4 V9.6 M3.4,14.8 A1.6,1.6 0 1 1 6.2,16 L3.4,19.8 H6.8";
    const string NumberLines = "M10,6.8 H20.5 M10,17 H20.5";
    const string CheckIcon = "M6,4 H18 A2,2 0 0 1 20,6 V18 A2,2 0 0 1 18,20 H6 A2,2 0 0 1 4,18 V6 A2,2 0 0 1 6,4 Z M8,12.2 L10.8,15 L16.2,9.2";
    const string QuoteBar = "M4,5 H6.6 V19 H4 Z";
    const string QuoteLines = "M10.5,8 H20 M10.5,12 H20 M10.5,16 H16.5";
    const string CodeBlockIcon = "M5,4 H19 A2,2 0 0 1 21,6 V18 A2,2 0 0 1 19,20 H5 A2,2 0 0 1 3,18 V6 A2,2 0 0 1 5,4 Z M9.6,9.4 L7,12 L9.6,14.6 M14.4,9.4 L17,12 L14.4,14.6";
    const string DividerIcon = "M3,12 H21";
    const string DividerFaint = "M6,6.5 H18 M6,17.5 H18";
    const string UndoIcon = "M8.5,5.5 L4,10 L8.5,14.5 M4,10 H14.5 A5,5 0 0 1 14.5,20 H10.5";
    const string MarkdownIcon = "M4,5.5 H20 A1.8,1.8 0 0 1 21.8,7.3 V16.7 A1.8,1.8 0 0 1 20,18.5 H4 A1.8,1.8 0 0 1 2.2,16.7 V7.3 A1.8,1.8 0 0 1 4,5.5 Z M5.8,15 V9 L8.6,12.2 L11.4,9 V15 M16.4,9 V14.6 M14,12.4 L16.4,14.8 L18.8,12.4";
    const string NumbersIcon = "M3.4,5.2 L4.8,4.3 V9.6 M3.2,14.8 A1.5,1.5 0 1 1 5.8,15.9 L3.2,19.6 H6.4";
    const string NumbersRule = "M9.5,3 V21 M13,6.8 H21 M13,12 H18.5 M13,17.2 H21";
    const string PagesIcon = "M8,3.5 H15.5 L19.5,7.5 V17.5 A1.5,1.5 0 0 1 18,19 H8 A1.5,1.5 0 0 1 6.5,17.5 V5 A1.5,1.5 0 0 1 8,3.5 Z M15.5,3.5 V7.5 H19.5 M3.5,7.5 V19.5 A1.5,1.5 0 0 0 5,21 H15 M9.5,11.5 H16.5 M9.5,15 H14.5";
    const string ExportIcon = "M12,3.5 V14 M7.5,9.5 L12,14 L16.5,9.5 M4.5,15.5 V19 A1.5,1.5 0 0 0 6,20.5 H18 A1.5,1.5 0 0 0 19.5,19 V15.5";
    const string TrashIcon = "M4.5,6.5 H19.5 M9.5,6.5 V4.5 H14.5 V6.5 M6.5,6.5 L7.4,19 A1.5,1.5 0 0 0 8.9,20.5 H15.1 A1.5,1.5 0 0 0 16.6,19 L17.5,6.5 M10.2,10.5 V16.5 M13.8,10.5 V16.5";

    static System.Windows.Data.Binding ButtonFg() => new("Foreground") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Control), 1) };

    static System.Windows.Shapes.Path Line(string data, double width = 1.7)
    {
        var p = new System.Windows.Shapes.Path { Data = Geometry.Parse(data), StrokeThickness = width, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        p.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, ButtonFg());
        return p;
    }

    static System.Windows.Shapes.Path Fill(string data)
    {
        var p = new System.Windows.Shapes.Path { Data = Geometry.Parse(data) };
        p.SetBinding(System.Windows.Shapes.Shape.FillProperty, ButtonFg());
        return p;
    }

    static UIElement Faint(UIElement el) { el.Opacity = 0.45; return el; }

    static FrameworkElement Icon(double size, params UIElement[] parts)
    {
        var canvas = new Canvas { Width = 24, Height = 24 };
        foreach (var p in parts) canvas.Children.Add(p);
        return new Viewbox { Width = size, Height = size, Child = canvas, SnapsToDevicePixels = true, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    }

    // ---------- the toolbar follows the caret: B lights up inside bold text, H2 on a heading 2, the list button in a list ----------

    readonly List<(Button Button, string State)> _stateButtons = new();
    bool _stateQueued;

    void QueueState()
    {
        if (_stateQueued) return;
        _stateQueued = true;
        Dispatcher.BeginInvoke(UpdateState, DispatcherPriority.Background);
    }

    void UpdateState()
    {
        _stateQueued = false;
        var on = _source ? SourceState() : RichState();
        foreach (var (b, state) in _stateButtons) SetActive(b, on.Contains(state));
    }

    HashSet<string> RichState()
    {
        var on = new HashSet<string>();
        var sel = _box.Selection;
        var p = Current;
        var block = p?.Tag as string;
        if (p != null) { if (ListKind(p) is { } lk) on.Add(lk); else if (block == "code") on.Add("codeblock"); else if (block != null) on.Add(block); }
        if (block is not ("h1" or "h2" or "h3" or "h4" or "h5" or "h6") && sel.GetPropertyValue(TextElement.FontWeightProperty) is FontWeight w && w >= FontWeights.SemiBold) on.Add("bold");
        if (sel.GetPropertyValue(TextElement.FontStyleProperty) is FontStyle fs && fs == FontStyles.Italic) on.Add("italic");
        if (!(p != null && IsTodoChecked(p)) && sel.GetPropertyValue(Inline.TextDecorationsProperty) is TextDecorationCollection dc && dc.Any(d => d.Location == TextDecorationLocation.Strikethrough)) on.Add("strike");
        if (block != "code" && sel.GetPropertyValue(TextElement.FontFamilyProperty) is FontFamily f && f.Source == Mono.Source) on.Add("code");
        for (DependencyObject? d = sel.Start.Parent; d is TextElement te; d = te.Parent) if (d is Hyperlink) { on.Add("link"); break; }
        return on;
    }

    /// <summary>The Markdown mode: the caret's line tells the block (a heading, a list, a quote, inside a code fence).</summary>
    HashSet<string> SourceState()
    {
        var on = new HashSet<string>();
        var t = _src.Text;
        int caret = Math.Min(_src.CaretIndex, t.Length);
        int ls = caret == 0 ? 0 : t.LastIndexOf('\n', caret - 1) + 1;
        int le = t.IndexOf('\n', caret);
        var line = t[ls..(le < 0 ? t.Length : le)].TrimEnd('\r');
        int fences = 0; // the lines above that open or close a code block
        for (int pos = 0; pos < ls;)
        {
            int nl = t.IndexOf('\n', pos);
            if (nl < 0 || nl >= ls) nl = ls;
            if (t.AsSpan(pos, nl - pos).TrimStart().StartsWith("```")) fences++;
            pos = nl + 1;
        }
        Match m;
        if (fences % 2 == 1 && !line.TrimStart().StartsWith("```")) on.Add("codeblock");
        else if ((m = Heading.Match(line)).Success) on.Add("h" + m.Groups[1].Value.Length);
        else if (TodoLine.IsMatch(line)) on.Add("todo");
        else if ((m = ListLine.Match(line)).Success) on.Add(char.IsDigit(m.Groups[2].Value[0]) ? "number" : "bullet");
        else if (line.StartsWith('>')) on.Add("quote");
        return on;
    }

    /// <summary>A switch that is on: the accent's soft fill and the full text colour (off: the button's own look, its hover).</summary>
    static void SetActive(Button b, bool on)
    {
        if (b.Tag is bool was && was == on) return;
        b.Tag = on;
        if (on) { b.Background = (Brush)Application.Current.Resources["AccentSoft"]; b.Foreground = Res("Fg"); }
        else { b.ClearValue(Control.BackgroundProperty); b.ClearValue(Control.ForegroundProperty); }
    }

    // ---------- the right button's menu ----------

    void FillContextMenu(ContextMenu menu)
    {
        menu.Items.Clear();
        UIElement target = _source ? _src : _box;
        void Item(string header, string keys, Action act, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, InputGestureText = keys, IsEnabled = enabled };
            mi.Click += (_, _) => { act(); QueueState(); };
            menu.Items.Add(mi);
        }
        void Cmd(string header, string keys, RoutedUICommand cmd) =>
            menu.Items.Add(new MenuItem { Header = header, InputGestureText = keys, Command = cmd, CommandTarget = target });
        Cmd(L.T("Wytnij"), "Ctrl+X", ApplicationCommands.Cut);
        Cmd(L.T("Kopiuj"), "Ctrl+C", ApplicationCommands.Copy);
        Cmd(L.T("Wklej"), "Ctrl+V", ApplicationCommands.Paste);
        menu.Items.Add(new Separator());
        Item(L.T("Cofnij"), "Ctrl+Z", () => { if (_source) _src.Undo(); else _box.Undo(); }, _source ? _src.CanUndo : _box.CanUndo);
        Item(L.T("Ponów"), "Ctrl+Y", () => { if (_source) _src.Redo(); else _box.Redo(); }, _source ? _src.CanRedo : _box.CanRedo);
        menu.Items.Add(new Separator());
        Item(L.T("Nagłówek 4"), "Ctrl+4", () => { if (_source) SrcPrefix("#### "); else SetBlock("h4"); });
        Item(L.T("Zwykły tekst"), "Ctrl+0", () => { if (_source) SrcPrefix(""); else SetBlock(null); });
        Item(L.T("Usuń formatowanie"), "Ctrl+\\", ClearFormatting);
        menu.Items.Add(new Separator());
        Item(L.T("Wcięcie"), "Tab", () => { if (_source) SrcIndent(true); else Indent(+1); });
        Item(L.T("Mniejsze wcięcie"), "Shift+Tab", () => { if (_source) SrcIndent(false); else Indent(-1); });
        Item(L.T("Przesuń linie w górę"), "Alt+↑", () => { if (_source) SrcMoveLines(Key.Up); else MoveLines(-1); });
        Item(L.T("Przesuń linie w dół"), "Alt+↓", () => { if (_source) SrcMoveLines(Key.Down); else MoveLines(+1); });
    }

    /// <summary>Ctrl+\ (and the menu): the selection loses its bold, italic, strike, code and links.</summary>
    void ClearFormatting()
    {
        if (_source) { SrcStrip(); return; }
        _box.Selection.ClearAllProperties();
    }

    // ---------- the save mark ----------

    /// <summary>A dot while there is typing not saved yet; "✓ zapisano" once it is, fading to a whisper.</summary>
    void ShowSaveMark(bool saved)
    {
        _savedDot = !saved;
        _saved.BeginAnimation(OpacityProperty, null);
        if (!saved)
        {
            _saved.Text = "•";
            _saved.ToolTip = L.T("Zmiany zapiszą się za chwilę");
            _saved.Opacity = 0.8;
            return;
        }
        _saved.Text = "✓ " + L.T("zapisano");
        _saved.ToolTip = L.F("Zapisano o {0}", DateTime.Now.ToString("HH:mm:ss"));
        if (Anim.On) _saved.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(1, 0.45, TimeSpan.FromMilliseconds(1600)) { BeginTime = TimeSpan.FromMilliseconds(900) });
        else _saved.Opacity = 0.45;
    }

    void ClearSaveMark()
    {
        _savedDot = false;
        _saved.BeginAnimation(OpacityProperty, null);
        _saved.Text = "";
    }

    /// <summary>The source box gets new text without an undo step (Ctrl+Z never brings back another day's note).</summary>
    void SetSource(string text)
    {
        _src.IsUndoEnabled = false;
        _src.Text = text;
        _src.IsUndoEnabled = true;
    }

    /// <summary>The "MD" switch (Ctrl+Shift+M): formatted text ⇄ Markdown source.</summary>
    void ToggleSource()
    {
        if (BrowserOpen) CloseBrowser(focusEditor: false);
        SetMode(!_source, save: true);
        var to = _source ? (UIElement)_src : _box;
        to.Focus();
        Keyboard.Focus(to);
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
        if (_mdButton != null) SetActive(_mdButton, _source);
        QueueMarks();
        QueueState();
        UpdateStatus();
        if (save && App.Settings.NotesSource != source) { App.Settings.NotesSource = source; SettingsStore.Save(App.Settings); }
    }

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
        if (force) ClearSaveMark(); // another day: nothing of it was saved here yet
        _statusTimer.Stop();
        UpdateStatus();
    }

    /// <summary>Saves what was typed (nothing when nothing was: a note only shown is never written back).</summary>
    public void Flush()
    {
        if (_loading || !_dirty) return;
        _save.Stop();
        _dirty = false;
        var md = Markdown;
        ShowSaveMark(true);
        if (md == _last) return;
        var basis = _last;
        _last = md;
        Changed?.Invoke(md, basis);
    }

    void ClearAll()
    {
        if (BrowserOpen) CloseBrowser(focusEditor: false);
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
        if (SharedKey(mods, key)) { e.Handled = true; return; }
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

    /// <summary>The keys of both ways of writing: Ctrl+Shift+M (Markdown source), Ctrl+O (all notes), Ctrl+\ (clear the formatting).</summary>
    bool SharedKey(ModifierKeys mods, Key key)
    {
        if (mods == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.M) { ToggleSource(); return true; }
        if (mods == ModifierKeys.Control && key == Key.O) { OpenBrowser(); return true; }
        if (mods == ModifierKeys.Control && key == Key.Oem5) { ClearFormatting(); QueueState(); return true; }
        return false;
    }

    /// <summary>
    /// A mark typed over selected text formats it instead of replacing it: ` code, ~ strike, * or _ italic – and a second *
    /// on the italic selection makes it bold (as typing ** around it would).
    /// </summary>
    void OnBoxText(object sender, TextCompositionEventArgs e)
    {
        if (_box.Selection.IsEmpty || e.Text is not ("`" or "~" or "*" or "_")) return;
        e.Handled = true;
        var sel = _box.Selection;
        switch (e.Text)
        {
            case "`": ToggleCode(); break;
            case "~": ToggleStrike(); break;
            default:
                bool italic = sel.GetPropertyValue(TextElement.FontStyleProperty) is FontStyle fs && fs == FontStyles.Italic;
                bool bold = sel.GetPropertyValue(TextElement.FontWeightProperty) is FontWeight w && w >= FontWeights.SemiBold;
                _box.BeginChange();
                if (italic && !bold) { sel.ApplyPropertyValue(TextElement.FontStyleProperty, FontStyles.Normal); sel.ApplyPropertyValue(TextElement.FontWeightProperty, FontWeights.Bold); }
                else sel.ApplyPropertyValue(TextElement.FontStyleProperty, italic ? FontStyles.Normal : FontStyles.Italic);
                _box.EndChange();
                break;
        }
        QueueState();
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
        }).ToList();
        SrcReplaceLines(ls, le, lines, outLines);
    }

    void SrcIndent(bool more)
    {
        var (ls, le) = SrcLines();
        var lines = _src.Text[ls..le].Split('\n');
        SrcReplaceLines(ls, le, lines, lines.Select(l => more ? "  " + l : l.StartsWith("  ") ? l[2..] : l.TrimStart(' ')).ToList());
    }

    /// <summary>
    /// Lines rewritten (a mark, an indent): the caret stays by its text (it moves with the first line's change) – typing goes
    /// on where it was instead of over the whole lines; a selection keeps covering what it covered.
    /// </summary>
    void SrcReplaceLines(int ls, int le, IReadOnlyList<string> before, IReadOnlyList<string> after)
    {
        int s = _src.SelectionStart, len = _src.SelectionLength;
        SrcReplace(ls, le, string.Join("\n", after));
        int first = after[0].Length - before[0].Length;
        int all = after.Sum(l => l.Length) - before.Sum(l => l.Length);
        int start = Math.Max(ls, s + first);
        _src.Select(start, len == 0 ? 0 : Math.Max(0, s + len + all - start));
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
        if (_numbersButton != null) SetActive(_numbersButton, App.Settings.NotesLineNumbers);
    }

    /// <summary>The bullets by level: a darker shade and another shape the deeper it goes.</summary>
    static readonly string[] Bullets = { "•", "◦", "▪", "▫" };
    static readonly string[] BulletBrushes = { "Fg", "FgDim", "FgFaint", "FgFaint" };

    /// <summary>The marks and numbers drawn: kept between renders and reused (no new elements on every key).</summary>
    readonly List<TextBlock> _markPool = new(), _numberPool = new();
    int _marksUsed, _numbersUsed;

    static TextBlock Pooled(List<TextBlock> pool, Canvas canvas, ref int used)
    {
        if (used < pool.Count) { var t = pool[used++]; t.Visibility = Visibility.Visible; return t; }
        var n = new TextBlock();
        pool.Add(n);
        canvas.Children.Add(n);
        used++;
        return n;
    }

    static void HideRest(List<TextBlock> pool, int used)
    {
        for (int i = used; i < pool.Count; i++) if (pool[i].Visibility != Visibility.Collapsed) pool[i].Visibility = Visibility.Collapsed;
    }

    /// <summary>
    /// Draws the list marks next to their lines (a dot in the middle of its room, a number ending just before the text) and, when
    /// on, the line numbers in the gutter – only for the lines on screen: the first one is found by halving (the lines' tops
    /// grow down the note), the drawing stops below the bottom edge. In the Markdown mode the numbers are the source's lines.
    /// </summary>
    void RenderMarks()
    {
        _marksQueued = false;
        HideHover(); // the lines moved: the next mouse move shows it again
        _marksUsed = _numbersUsed = 0;
        try { DrawMarks(); }
        finally
        {
            HideRest(_markPool, _marksUsed);
            HideRest(_numberPool, _numbersUsed);
        }
    }

    void DrawMarks()
    {
        bool numbers = App.Settings.NotesLineNumbers;
        _gutterHost.Visibility = numbers ? Visibility.Visible : Visibility.Collapsed;
        if (_source) { if (numbers) SourceNumbers(); return; }
        if (_box.ActualHeight <= 0 || !_box.IsVisible) return;
        var blocks = _box.Document.Blocks.ToList();
        var paras = blocks.SelectMany(Paragraphs).ToList();
        if (paras.Count == 0) return;
        var lists = Lists(blocks);
        if (numbers) GutterWidth(paras.Count);
        var caretPara = Current;
        double fs = Base, height = _box.ActualHeight;
        static Rect At(Paragraph p) { try { return p.ContentStart.GetCharacterRect(LogicalDirection.Forward); } catch { return Rect.Empty; } }
        // the first line whose start is not above the top edge
        int lo = 0, hi = paras.Count - 1, first = 0;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            var r = At(paras[mid]);
            if (r.IsEmpty) { first = 0; break; } // not laid out: from the top
            if (r.Bottom < -4) lo = mid + 1;
            else { first = mid; hi = mid - 1; }
        }
        if (lo >= paras.Count) return; // every line above the top edge
        for (int i = first; i < paras.Count; i++)
        {
            var p = paras[i];
            var r = At(p);
            if (r.IsEmpty || r.Bottom < -4) continue;
            if (r.Top > height + 4) break;
            if (numbers) GutterNumber(i + 1, r, ReferenceEquals(p, caretPara));
            if (!lists.TryGetValue(p, out var item) || item.Kind == "todo") continue;
            bool bullet = item.Kind == "bullet";
            var mark = Pooled(_markPool, _marks, ref _marksUsed);
            mark.Text = bullet ? Bullets[item.Depth % Bullets.Length] : item.Label;
            mark.FontSize = bullet ? fs * (item.Depth % Bullets.Length == 0 ? 1.15 : 1.0) : fs * (item.Depth == 0 ? 1 : 0.94);
            mark.FontFamily = bullet ? Symbols : (FontFamily)Application.Current.Resources["UiFont"];
            mark.FontWeight = !bullet && item.Depth == 0 ? FontWeights.SemiBold : FontWeights.Normal;
            mark.Foreground = Res(bullet ? BulletBrushes[Math.Min(item.Depth, BulletBrushes.Length - 1)] : item.Depth == 0 ? "FgDim" : "FgFaint");
            mark.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var size = mark.DesiredSize;
            // a dot in the middle of the room before the text, a number ending just before it
            Canvas.SetLeft(mark, bullet ? r.Left - Step / 2 - size.Width / 2 : r.Left - 6 - size.Width);
            Canvas.SetTop(mark, r.Top + (r.Height - size.Height) / 2);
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
        var t = Pooled(_numberPool, _gutter, ref _numbersUsed);
        t.Text = number.ToString();
        t.FontFamily = Mono;
        t.FontSize = Base - 2;
        t.Foreground = Res(current ? "FgDim" : "FgFaint");
        t.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(t, _gutter.Width - 6 - t.DesiredSize.Width);
        Canvas.SetTop(t, r.Top + (r.Height - t.DesiredSize.Height) / 2);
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

    /// <summary>"✓ 2/5   słowa: 124" in the footer (a moment after the last key: it reads the whole note).</summary>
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
        var status = (todos > 0 ? $"✓ {done}/{todos}   " : "") + (words > 0 ? L.F("słowa: {0}", words) : "");
        if (_status.Text != status) _status.Text = status;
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

    /// <summary>
    /// The Markdown source takes the formatted mode's keys too (they write the marks): Ctrl+B / I / E, Ctrl+Shift+S, Ctrl+0–4,
    /// Ctrl+Shift+7 / 8 / 9, Ctrl+Enter (the line's box), Ctrl+\; Enter continues a list or quote (an empty item ends it),
    /// Tab / Shift+Tab move a list item in and out, Alt+↑ / ↓ move the lines.
    /// </summary>
    void OnSrcKey(object sender, KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        const ModifierKeys CtrlShift = ModifierKeys.Control | ModifierKeys.Shift;
        Action? act = null;
        if (SharedKey(mods, key)) { e.Handled = true; return; }
        if (mods == ModifierKeys.Alt && key is Key.Up or Key.Down) act = () => SrcMoveLines(key);
        else if (mods == CtrlShift && key is Key.D7 or Key.D8 or Key.D9 or Key.L or Key.N)
            act = () => SrcPrefix(key switch { Key.D7 or Key.N => "1. ", Key.D9 => "- [ ] ", _ => "- " });
        else if (mods == CtrlShift && key == Key.S) act = () => SrcWrap("~~");
        else if (mods == ModifierKeys.Control)
            act = key switch
            {
                Key.B => () => SrcWrap("**"),
                Key.I => () => SrcWrap("*"),
                Key.E => () => SrcWrap("`"),
                Key.D0 => () => SrcPrefix(""),
                Key.D1 or Key.D2 or Key.D3 or Key.D4 => () => SrcPrefix(new string('#', key - Key.D0) + " "),
                Key.Enter => SrcTick,
                _ => null,
            };
        else if (key == Key.Tab && mods is ModifierKeys.None or ModifierKeys.Shift && SrcIsItem()) act = () => SrcIndent(mods == ModifierKeys.None);
        else if (key == Key.Enter && mods == ModifierKeys.None) act = SrcEnter;
        if (act == null) return;
        e.Handled = true;
        act();
        QueueState();
    }

    /// <summary>A Markdown mark typed over selected source text wraps it (the selection stays: a second * makes **bold**).</summary>
    void OnSrcText(object sender, TextCompositionEventArgs e)
    {
        if (_src.SelectionLength == 0 || e.Text is not ("`" or "~" or "*" or "_")) return;
        e.Handled = true;
        var mark = e.Text == "~" ? "~~" : e.Text;
        int s = _src.SelectionStart;
        var sel = _src.SelectedText;
        SrcReplace(s, s + sel.Length, mark + sel + mark);
        _src.Select(s + mark.Length, sel.Length);
    }

    static readonly Regex SrcItemRe = new(@"^(\s*)([-*+] \[[ xX]\] |[-*+] |(\d{1,9})\. |> ?)(.*)$");

    /// <summary>
    /// Enter at the end of a source line (for the self-test too): the next line's mark – "- ", "2. ", "- [ ] ", "> " at the same
    /// indent; "" for an empty item (the list ends); null for a line that is not an item. <paramref name="body"/>: where the text starts.
    /// </summary>
    public static string? SrcContinuation(string line, out int body)
    {
        body = 0;
        var m = SrcItemRe.Match(line.TrimEnd('\r'));
        if (!m.Success) return null;
        body = m.Groups[4].Index;
        if (m.Groups[4].Value.Trim().Length == 0) return "";
        var mark = m.Groups[2].Value;
        if (m.Groups[3].Success) mark = (long.Parse(m.Groups[3].Value) + 1) + ". ";
        else if (mark.Contains('[')) mark = mark[0] + " [ ] ";
        else if (mark[0] == '>') mark = "> ";
        return m.Groups[1].Value + mark;
    }

    /// <summary>
    /// Enter in the source: a list item or quote goes on with the next mark (what was after the caret moves into the new item);
    /// on an empty item the mark goes – a nested one steps out a level first. Always a plain "\n" (no "\r" in the text).
    /// </summary>
    void SrcEnter()
    {
        var t = _src.Text;
        int s = _src.SelectionStart, len = _src.SelectionLength;
        int ls = s == 0 ? 0 : t.LastIndexOf('\n', s - 1) + 1;
        int le = t.IndexOf('\n', s + len);
        if (le < 0) le = t.Length;
        var next = SrcContinuation(t[ls..le], out int body);
        if (next == "" && len == 0 && s - ls >= body)
        {
            var line = t[ls..le];
            int indent = line.Length - line.TrimStart(' ').Length;
            if (indent >= 2) { SrcReplace(ls, ls + 2, "", Math.Max(0, s - ls - 2)); return; } // a level out
            SrcReplace(ls, le, "", 0); // the list ends here: a plain line
            return;
        }
        var add = "\n" + (next is { Length: > 0 } && s - ls >= body ? next : "");
        SrcReplace(s, s + len, add, add.Length);
    }

    bool SrcIsItem()
    {
        var (ls, le) = SrcLines();
        var first = _src.Text[ls..le].Split('\n')[0];
        return SrcContinuation(first, out _) != null && !first.TrimStart().StartsWith('>');
    }

    /// <summary>Ctrl+Enter in the source: the line's box ticked / unticked, or the line made a box.</summary>
    void SrcTick()
    {
        var (ls, le) = SrcLines();
        var line = _src.Text[ls..le].Split('\n')[0];
        var m = Regex.Match(line, @"^(\s*[-*+] \[)([ xX])\]");
        int caret = _src.CaretIndex;
        if (m.Success) { int at = ls + m.Groups[2].Index; SrcReplace(at, at + 1, m.Groups[2].Value == " " ? "x" : " "); _src.Select(caret, 0); }
        else SrcPrefix("- [ ] ");
    }

    /// <summary>Alt+↑ / Alt+↓ in the Markdown source: the selected lines swap with the line above / below.</summary>
    void SrcMoveLines(Key key)
    {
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
