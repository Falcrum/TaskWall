using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace TaskWall;

/// <summary>
/// The first-run guide: on the very first start (nothing on the board yet) four short cards over the board – what the
/// board is, adding a task, the views and Ctrl+K, the settings – each pointing at its part of the board (the rest dimmed),
/// with Dalej / Wstecz / Pomiń (Enter, ← →, Esc). Seen once (<see cref="AppSettings.WelcomeShown"/>); "Pokaż przewodnik"
/// in the ⋯ menu and the palette shows it again.
/// </summary>
public partial class BoardWindow
{
    Grid? _welcome;
    int _welcomeStep;

    /// <summary>At start: the guide for a new user; someone who already has tasks (an update) never sees it.</summary>
    void MaybeShowWelcome()
    {
        if (IsSecond || S.WelcomeShown || Dev.Has("--selftest")) return;
        if (Store.Data.Tasks.Count > 0 || Store.Data.Rules.Count > 0)
        {
            S.WelcomeShown = true; // an existing board: nothing to introduce
            SettingsStore.Save(S);
            return;
        }
        ShowWelcome();
    }

    (string Title, string Text, Func<FrameworkElement?> Target)[] WelcomeSteps() => new (string, string, Func<FrameworkElement?>)[]
    {
        (L.T("Witaj w TaskWall"),
            (App.Instance.ActiveHotkey.Length > 0 ? L.F("To tablica zadań na pulpicie: dni obok siebie, a w każdym zadania na ten dzień. Leży pod oknami – pokażesz ją skrótem {0} albo ikoną w zasobniku.", App.Instance.ActiveHotkey)
                : L.T("To tablica zadań na pulpicie: dni obok siebie, a w każdym zadania na ten dzień. Leży pod oknami – pokażesz ją ikoną w zasobniku."))
            + " " + L.T("Zadania bez daty czekają w backlogu (B)."),
            () => null),
        (L.T("Dodaj zadanie"),
            L.T("Kliknij „+ dodaj zadanie” pod dniem i wpisz, co masz zrobić – rozumie „jutro”, „pt”, „#kategoria”, „2h” i „!!”. Spacja na zadaniu zmienia jego stan (○ → ◐ → ✓); zadanie przeciągniesz na inny dzień albo do backlogu."),
            () => ContentHost),
        (L.T("Widoki i Ctrl+K"),
            L.T("Tu przełączasz widok: dzień, tydzień, 2 tygodnie, miesiąc, rok, timeline i raport (klawisze 1–7). Ctrl+K otwiera paletę komend – wpisz, co chcesz zrobić. Przytrzymaj Ctrl, a zobaczysz skróty."),
            () => ViewSwitch),
        (L.T("Ustawienia"),
            L.T("Koło zębate: motyw i wygląd, konta Praca i Prywatne, synchronizacja przez folder w chmurze, Notion i kalendarze Google, pasek z dockiem. F1 – wszystkie skróty; ten przewodnik wróci z menu ⋯."),
            () => SettingsButton),
    };

    /// <summary>The guide from its first card.</summary>
    public void ShowWelcome()
    {
        if (IsSecond) return;
        ClosePalette();
        HideHints();
        CloseWelcome(save: false);
        if (!IsWeekView) SetView(_lastWeekView); // the guide talks about the days
        _welcomeStep = 0;
        _welcome = new Grid { Background = Brushes.Transparent }; // takes the clicks: the board under it waits
        Grid.SetColumnSpan(_welcome, 2);
        Panel.SetZIndex(_welcome, 1100);
        BodyRoot.Children.Add(_welcome);
        _welcome.SizeChanged += (_, _) => { if (_welcome != null) DrawWelcome(animate: false); };
        Activate();
        DrawWelcome(animate: true);
    }

    void CloseWelcome(bool save)
    {
        if (save && !S.WelcomeShown) { S.WelcomeShown = true; SettingsStore.Save(S); }
        if (_welcome == null) return;
        BodyRoot.Children.Remove(_welcome);
        _welcome = null;
        Keyboard.ClearFocus();
    }

    void WelcomeGo(int step)
    {
        var steps = WelcomeSteps();
        if (step >= steps.Length) { CloseWelcome(save: true); return; }
        _welcomeStep = Math.Max(0, step);
        DrawWelcome(animate: true);
    }

    /// <summary>Keys while the guide is open (from the board's first key handler): nothing else on the board reacts.</summary>
    void WelcomeKey(KeyEventArgs e, Key key)
    {
        if (key == Key.Tab) return; // between the card's buttons
        e.Handled = true;
        switch (key)
        {
            case Key.Escape: CloseWelcome(save: true); break;
            case Key.Enter or Key.Space when Keyboard.FocusedElement is System.Windows.Controls.Primitives.ButtonBase fb && IsInside(fb, _welcome!):
                fb.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, fb)); // the button Tab went to
                break;
            case Key.Enter or Key.Right or Key.Space: WelcomeGo(_welcomeStep + 1); break;
            case Key.Left: if (_welcomeStep > 0) WelcomeGo(_welcomeStep - 1); break;
        }
    }

    void DrawWelcome(bool animate)
    {
        if (_welcome == null) return;
        var steps = WelcomeSteps();
        var (title, text, targetOf) = steps[_welcomeStep];
        _welcome.Children.Clear();
        double w = Math.Max(1, BodyRoot.ActualWidth), h = Math.Max(1, BodyRoot.ActualHeight);

        // the board dimmed, with a window cut round the part the card talks about
        Geometry scrim = new RectangleGeometry(new Rect(0, 0, w, h));
        Rect? hole = null;
        if (targetOf() is { IsVisible: true, ActualWidth: > 0 } target)
        {
            var tl = target.TranslatePoint(new Point(0, 0), BodyRoot);
            var r = new Rect(tl.X - 6, tl.Y - 5, target.ActualWidth + 12, target.ActualHeight + 10);
            r.Intersect(new Rect(0, 0, w, h));
            if (!r.IsEmpty)
            {
                hole = r;
                scrim = new CombinedGeometry(GeometryCombineMode.Exclude, scrim, new RectangleGeometry(r, 10, 10));
            }
        }
        _welcome.Children.Add(new Path { Data = scrim, Fill = B(Color.FromArgb(Th.Light ? (byte)0x50 : (byte)0x78, 0, 0, 0)), IsHitTestVisible = false });
        if (hole is { } hr)
        {
            var ring = new Border
            {
                Width = hr.Width, Height = hr.Height, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(2), BorderBrush = Res("AccentBrush"),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(hr.X, hr.Y, 0, 0), IsHitTestVisible = false,
            };
            _welcome.Children.Add(ring);
            if (animate && Anim.On) ring.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)));
        }

        // the card
        var dots = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        for (int i = 0; i < steps.Length; i++)
            dots.Children.Add(new Border
            {
                Width = i == _welcomeStep ? 16 : 6, Height = 6, CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 0, 5, 0),
                Background = i == _welcomeStep ? Res("AccentBrush") : B(Th.Ink(0x40)),
            });
        var counter = new TextBlock { Text = $"{_welcomeStep + 1} / {steps.Length}", FontSize = 10.5, Foreground = Res("FgFaint"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
        var top = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12), Children = { dots, counter } };
        var head = new TextBlock { Text = title, FontSize = 19, FontWeight = FontWeights.SemiBold, Foreground = Res("Fg"), Margin = new Thickness(0, 0, 0, 8) };
        var body = new TextBlock { Text = text, FontSize = 13, Foreground = Res("FgDim"), TextWrapping = TextWrapping.Wrap, LineHeight = 19 };

        bool last = _welcomeStep == steps.Length - 1;
        var skip = new Button { Content = L.T("Pomiń"), Style = (Style)Application.Current.Resources["LinkButton"], Focusable = true, IsTabStop = true, VerticalAlignment = VerticalAlignment.Center };
        skip.Click += (_, _) => CloseWelcome(save: true);
        var next = new Button { Content = last ? L.T("Zaczynamy") : L.T("Dalej"), Style = (Style)Application.Current.Resources["PrimaryButton"], IsDefault = true, Margin = new Thickness(8, 0, 0, 0) };
        next.Click += (_, _) => WelcomeGo(_welcomeStep + 1);
        var buttons = new DockPanel { Margin = new Thickness(0, 18, 0, 0), LastChildFill = false };
        DockPanel.SetDock(skip, Dock.Left);
        buttons.Children.Add(skip);
        DockPanel.SetDock(next, Dock.Right);
        buttons.Children.Add(next);
        if (_welcomeStep > 0)
        {
            var back = new Button { Content = L.T("Wstecz"), Style = (Style)Application.Current.Resources["SecondaryButton"] };
            back.Click += (_, _) => WelcomeGo(_welcomeStep - 1);
            DockPanel.SetDock(back, Dock.Right);
            buttons.Children.Add(back);
        }
        var stack = new StackPanel { Children = { top, head, body } };
        if (_welcomeStep == 2) // the palette's key, as it looks on the keyboard
        {
            var keys = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
            keys.Children.Add(KeyCaps.Make("Ctrl+K", 11));
            keys.Children.Add(new TextBlock { Text = L.T("paleta komend"), FontSize = 11.5, Foreground = Res("FgFaint"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 18, 0) });
            keys.Children.Add(KeyCaps.Make("F1", 11));
            keys.Children.Add(new TextBlock { Text = L.T("wszystkie skróty"), FontSize = 11.5, Foreground = Res("FgFaint"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) });
            stack.Children.Add(keys);
        }
        stack.Children.Add(buttons);
        var card = new Border
        {
            Width = 460, Padding = new Thickness(24, 20, 24, 18), CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1), Child = stack,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 40, ShadowDepth = 8, Opacity = 0.5, Color = Colors.Black },
        };
        card.SetResourceReference(Border.BackgroundProperty, "DialogBg");
        card.SetResourceReference(Border.BorderBrushProperty, "MenuBorder");
        // under a target at the top (the view switch, the gear), in the middle otherwise; never over the window cut
        double cardTop = hole is { } hc && hc.Bottom < h * 0.4 ? hc.Bottom + 18 : Math.Max(20, h * 0.22);
        if (hole is { } big && big.Height > h * 0.5) cardTop = Math.Max(20, big.Top + (big.Height - 260) / 2); // the days: the card on them, in the middle
        card.Margin = new Thickness(0, cardTop, 0, 0);
        if (hole is { } hx && hx.Bottom < h * 0.4) // next to its target horizontally too, within the board
        {
            double left = Math.Clamp(hx.Left + hx.Width / 2 - 230, 16, Math.Max(16, w - 476));
            card.HorizontalAlignment = HorizontalAlignment.Left;
            card.Margin = new Thickness(left, cardTop, 0, 0);
        }
        _welcome.Children.Add(card);
        if (animate && Anim.On) Anim.Enter(card, 0, 10, 240);
        Dispatcher.BeginInvoke(() => next.Focus(), System.Windows.Threading.DispatcherPriority.Input);
    }
}
