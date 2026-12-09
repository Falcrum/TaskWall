using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace TaskWall;

/// <summary>
/// Discoverability on the board: holding Ctrl (or Alt) for a moment shows small key caps under the top bar's buttons and
/// a card of the main shortcuts; letting go hides them (never while typing, never during Ctrl+click / Ctrl+wheel). And
/// the top bar for the keyboard: Tab goes through its buttons in order (with a visible focus ring), ← → move along it,
/// Enter / Space press the button, Esc leaves it. A click with the mouse still never takes the keyboard focus.
/// </summary>
public partial class BoardWindow
{
    readonly DispatcherTimer _hintTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    Grid? _hintLayer;
    bool _hintSticky;
    Button[] _toolbar = Array.Empty<Button>();
    bool _discoverabilityReady;

    /// <summary>Once per window (from SetupBarIcons): the hints, the keyboard top bar, the first-run guide.</summary>
    void InitDiscoverability()
    {
        if (_discoverabilityReady) return;
        _discoverabilityReady = true;
        _hintTimer.Tick += (_, _) => { _hintTimer.Stop(); if (HintModifierHeld() && CanShowHints()) ShowHints(sticky: false); };
        // registered before the board's own keys (OnKey): a focused top-bar button gets Enter / Space / ← → first
        PreviewKeyDown += HintKeyDown;
        PreviewKeyUp += HintKeyUp;
        PreviewMouseDown += (_, e) =>
        {
            _hintTimer.Stop();
            HideHints(); // Ctrl+click
            // back to the mouse: a click anywhere but the focused top-bar button lets go of the keyboard focus, so the
            // board's keys (Space, Enter, ← →) work on the tasks again instead of pressing / walking the top bar
            if (Keyboard.FocusedElement is Button fb && Array.IndexOf(_toolbar, fb) >= 0
                && !IsInside(e.OriginalSource as DependencyObject, fb))
                Keyboard.ClearFocus();
        };
        PreviewMouseWheel += (_, _) => { _hintTimer.Stop(); HideHints(); }; // Ctrl+wheel (zoom)
        Deactivated += (_, _) => { _hintTimer.Stop(); HideHints(); };
        SetupToolbarKeyboard();
        NameIconButtonsFromTips();
        Loaded += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            var open = Dev.Arg("--open");
            if (open == "welcome") ShowWelcome();
            else if (open == "hints") ShowHints(sticky: true);
            else MaybeShowWelcome();
        }, DispatcherPriority.ApplicationIdle);
    }

    static bool IsCtrlOrAlt(Key k) => k is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt;

    static bool HintModifierHeld() => Keyboard.Modifiers is ModifierKeys.Control or ModifierKeys.Alt;

    bool CanShowHints() =>
        IsActive && Keyboard.FocusedElement is not (TextBoxBase or PasswordBox)
        && Mouse.LeftButton == MouseButtonState.Released && Mouse.RightButton == MouseButtonState.Released
        && _palette?.IsVisible != true && _welcome == null;

    void HintKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (_welcome != null) { WelcomeKey(e, key); return; } // the first-run guide owns the keys while it's open
        if (IsCtrlOrAlt(key))
        {
            if (e.IsRepeat) return;
            // Ctrl alone (or Alt alone): wait a moment – a quick Ctrl+F / Ctrl+click never shows anything
            if (HintModifierHeld() && CanShowHints()) { _hintTimer.Stop(); _hintTimer.Start(); }
            else _hintTimer.Stop();
            return;
        }
        _hintTimer.Stop(); // another key: a shortcut being typed
        if (_hintLayer?.IsVisible == true && !_hintSticky) HideHints();
        else if (_hintSticky && key == Key.Escape) { e.Handled = true; HideHints(); return; }
        ToolbarKey(e, key);
    }

    void HintKeyUp(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (!IsCtrlOrAlt(key)) return;
        _hintTimer.Stop();
        if (_hintLayer?.IsVisible == true && !_hintSticky)
        {
            HideHints();
            if (key is Key.LeftAlt or Key.RightAlt) e.Handled = true; // letting go of Alt doesn't also go to the menu mode
        }
    }

    /// <summary>The key caps under the top bar and the card of the main shortcuts. Sticky (from the palette): until Esc / a click.</summary>
    void ShowHints(bool sticky)
    {
        HideHints();
        _hintSticky = sticky;
        var canvas = new Canvas { IsHitTestVisible = false };
        double lastRight = double.NegativeInfinity;
        foreach (var (b, keys) in ToolbarKeys())
        {
            if (!b.IsVisible || b.ActualWidth < 1) continue;
            var cap = KeyCaps.Make(keys, 9.5, strong: true);
            cap.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var at = b.TranslatePoint(new Point(b.ActualWidth / 2, b.ActualHeight), BodyRoot);
            double left = Math.Max(Math.Max(2, at.X - cap.DesiredSize.Width / 2), lastRight + 2); // never over the one before
            lastRight = left + cap.DesiredSize.Width;
            Canvas.SetLeft(cap, left);
            Canvas.SetTop(cap, at.Y + 1);
            canvas.Children.Add(cap);
        }

        // the card: two columns of key caps and what they do
        var grid = new Grid();
        var items = MainShortcuts();
        int half = (items.Length + 1) / 2;
        for (int c = 0; c < 2; c++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        }
        for (int r = 0; r < half; r++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int i = 0; i < items.Length; i++)
        {
            int col = i / half * 2, row = i % half;
            var cap = KeyCaps.Make(items[i].Keys, 10);
            cap.HorizontalAlignment = HorizontalAlignment.Right;
            cap.Margin = new Thickness(col == 0 ? 0 : 24, 2, 8, 2);
            Grid.SetRow(cap, row);
            Grid.SetColumn(cap, col);
            grid.Children.Add(cap);
            var what = new TextBlock { Text = items[i].What, FontSize = 11.5, Foreground = Res("FgDim"), VerticalAlignment = VerticalAlignment.Center, MaxWidth = 340, TextTrimming = TextTrimming.CharacterEllipsis };
            Grid.SetRow(what, row);
            Grid.SetColumn(what, col + 1);
            grid.Children.Add(what);
        }
        var head = new TextBlock
        {
            Text = L.Up(L.T("Skróty klawiszowe")), FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = Res("FgFaint"), Margin = new Thickness(0, 0, 0, 8),
        };
        var tail = new TextBlock
        {
            Text = sticky ? L.T("Esc albo kliknięcie zamyka · Ctrl+K: wszystkie akcje") : L.T("Puść klawisz, żeby schować · Ctrl+K: wszystkie akcje"),
            FontSize = 10.5, Foreground = Res("FgFaint"), Margin = new Thickness(0, 8, 0, 0),
        };
        var card = new Border
        {
            Child = new StackPanel { Children = { head, grid, tail } },
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 26),
            Padding = new Thickness(18, 12, 18, 12), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 28, ShadowDepth = 6, Opacity = 0.4, Color = Colors.Black },
        };
        card.SetResourceReference(Border.BackgroundProperty, "MenuBg");
        card.SetResourceReference(Border.BorderBrushProperty, "MenuBorder");

        _hintLayer = new Grid { IsHitTestVisible = false };
        _hintLayer.Children.Add(canvas);
        _hintLayer.Children.Add(card);
        Grid.SetColumnSpan(_hintLayer, 2);
        Panel.SetZIndex(_hintLayer, 900);
        BodyRoot.Children.Add(_hintLayer);
        if (Anim.On)
        {
            _hintLayer.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)));
            Anim.Enter(card, 0, 8, 180);
        }
    }

    void HideHints()
    {
        _hintSticky = false;
        if (_hintLayer == null) return;
        BodyRoot.Children.Remove(_hintLayer);
        _hintLayer = null;
    }

    /// <summary>The top bar's buttons with the key that does the same (the key caps shown while Ctrl is held).</summary>
    IEnumerable<(Button Button, string Keys)> ToolbarKeys() => new[]
    {
        (PrevButton, "←"), (NextButton, "→"), (TodayButton, "T"),
        (DayViewButton, "1"), (OneWeekButton, "2"), (WeekViewButton, "3"), (MonthViewButton, "4"), (YearButton, "5"), (TimelineButton, "6"), (ReportButton, "7"),
        (SearchButton, "Ctrl+F"), (BacklogButton, "B"), (ArchiveButton, "A"), (LayerButton, "Ctrl+1/2"), (MaxButton, "F11"),
    };

    // ---------- the top bar for the keyboard ----------

    void SetupToolbarKeyboard()
    {
        _toolbar = new[]
        {
            PrevButton, NextButton, TodayButton, DayViewButton, OneWeekButton, WeekViewButton, MonthViewButton, YearButton, TimelineButton, ReportButton,
            OverdueButton, SearchButton, BacklogButton, ArchiveButton, SyncButton, AlarmButton, LayerButton, MoreButton, SettingsButton, MaxButton, HideButton,
        };
        var ring = FocusRing();
        for (int i = 0; i < _toolbar.Length; i++)
        {
            var b = _toolbar[i];
            b.Focusable = true;
            b.IsTabStop = true;
            KeyboardNavigation.SetTabIndex(b, i + 1); // before everything else of the board, left to right
            b.FocusVisualStyle = ring;
            // a mouse click keeps the keyboard where it was (as before: the keys of the board keep working)
            b.PreviewMouseLeftButtonDown += (_, _) => { if (!b.IsKeyboardFocused) b.Focusable = false; };
            b.LostMouseCapture += (_, _) => Dispatcher.BeginInvoke(() => b.Focusable = true, DispatcherPriority.Input);
            b.MouseLeave += (_, _) => { if (Mouse.LeftButton == MouseButtonState.Released) b.Focusable = true; };
            // icon-only buttons are named for screen readers by their tool tip (when the XAML has no name)
            if (string.IsNullOrEmpty(AutomationProperties.GetName(b)) && b.ToolTip is string tip) AutomationProperties.SetName(b, tip);
            else if (L.En && AutomationProperties.GetName(b) is { Length: > 0 } name) AutomationProperties.SetName(b, L.T(name));
        }
        if (L.En) foreach (var c in new Control[] { DrawerLockButton, SearchBox, GlobalSearch }) if (AutomationProperties.GetName(c) is { Length: > 0 } n) AutomationProperties.SetName(c, L.T(n));
    }

    /// <summary>Keys while a top-bar button has the keyboard focus: Enter / Space press it, ← → move along, Esc leaves.</summary>
    void ToolbarKey(KeyEventArgs e, Key key)
    {
        if (Keyboard.FocusedElement is not Button b || Array.IndexOf(_toolbar, b) is var i && i < 0) return;
        if (Keyboard.Modifiers != ModifierKeys.None) return;
        switch (key)
        {
            case Key.Enter or Key.Space when _hover?.Row.IsMouseOver == true:
                // the mouse is on a task: the key is for the task (state / edit), the top bar lets go of the keyboard
                Keyboard.ClearFocus();
                break;
            case Key.Enter or Key.Space:
                e.Handled = true;
                b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, b));
                break;
            case Key.Left or Key.Right:
                e.Handled = true;
                int dir = key == Key.Left ? -1 : 1;
                for (int n = i + dir; n >= 0 && n < _toolbar.Length; n += dir)
                    if (_toolbar[n].IsVisible && _toolbar[n].IsEnabled) { _toolbar[n].Focus(); break; }
                break;
            case Key.Escape:
                e.Handled = true;
                Keyboard.ClearFocus();
                break;
            case Key.Up or Key.Down: // on to the tasks (the board picks one): the top bar lets go of the keyboard
                Keyboard.ClearFocus();
                break;
        }
    }

    static bool _namesFromTips;

    /// <summary>
    /// Icon-only buttons built in code inside the board (a row's archive / restore / delete glyphs, a subtask's ✕…) get their
    /// tool tip as the name screen readers read – WPF doesn't use the tool tip, so they'd read the private-use glyph.
    /// </summary>
    static void NameIconButtonsFromTips()
    {
        if (_namesFromTips) return;
        _namesFromTips = true;
        EventManager.RegisterClassHandler(typeof(Button), LoadedEvent, new RoutedEventHandler((s, _) =>
        {
            if (s is Button b && b.ToolTip is string tip && tip.Length > 0 && string.IsNullOrEmpty(AutomationProperties.GetName(b))
                && GetWindow(b) is BoardWindow)
                AutomationProperties.SetName(b, tip);
        }));
    }

    /// <summary>A rounded ring in the accent round a top-bar button focused with Tab.</summary>
    static Style FocusRing()
    {
        var rect = new FrameworkElementFactory(typeof(System.Windows.Shapes.Rectangle));
        rect.SetValue(System.Windows.Shapes.Shape.StrokeThicknessProperty, 1.5);
        rect.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "AccentBrush");
        rect.SetValue(System.Windows.Shapes.Rectangle.RadiusXProperty, 6.0);
        rect.SetValue(System.Windows.Shapes.Rectangle.RadiusYProperty, 6.0);
        rect.SetValue(FrameworkElement.MarginProperty, new Thickness(-1));
        rect.SetValue(UIElement.SnapsToDevicePixelsProperty, true);
        var style = new Style(typeof(Control));
        style.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(Control)) { VisualTree = rect }));
        return style;
    }
}

/// <summary>Shortcuts drawn as key caps: "Ctrl+F" → [Ctrl] [F], "F2 / Enter" → [F2] / [Enter].</summary>
static class KeyCaps
{
    public static FrameworkElement Make(string keys, double size = 10.5, bool strong = false)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        if (strong) { row.Children.Add(Cap(keys.Replace(" / ", "/"), size, true)); return row; } // a badge over the board: one narrow cap
        var alternatives = keys.Split(" / ");
        for (int a = 0; a < alternatives.Length; a++)
        {
            if (a > 0) row.Children.Add(Faint("/", size));
            var parts = alternatives[a] == "+" ? new[] { "+" } : alternatives[a].Split('+');
            for (int p = 0; p < parts.Length; p++)
            {
                if (p > 0) row.Children.Add(Faint("+", size));
                row.Children.Add(Cap(parts[p], size, strong));
            }
        }
        return row;
    }

    static TextBlock Faint(string text, double size) =>
        new() { Text = text, FontSize = size, Foreground = Ui.Res("FgFaint"), Margin = new Thickness(3, 0, 3, 0), VerticalAlignment = VerticalAlignment.Center };

    static Border Cap(string text, double size, bool strong)
    {
        var b = new Border
        {
            CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1, 1, 1, 1.6), Padding = new Thickness(5, 0, 5, 1),
            MinWidth = size * 1.9, VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = text, FontSize = size, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center,
                Foreground = Ui.Res(strong ? "Fg" : "FgDim"),
            },
        };
        // the theme's ink: light keys on the dark themes, dark ones on the light theme; strong (over the board) = solid
        b.Background = strong ? Ui.Res("MenuBg") : Ui.Brush(Th.Ink(0x14));
        b.BorderBrush = strong ? Ui.Res("AccentBrush") : Ui.Brush(Th.Ink(0x30));
        return b;
    }
}
