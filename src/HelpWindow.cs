using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace TaskWall;

/// <summary>Every smart-add command and shortcut in one place (⋯ → Komendy i skróty, F1).</summary>
public sealed class HelpWindow : DarkWindow
{
    static HelpWindow? _open;

    const string StartSection = "Jak zacząć";

    static readonly (string Section, (string Example, string What)[] Rows)[] Sections =
    {
        (StartSection, new[]
        {
            ("jutro Raport 14-16 !!", "jutro, 14:00–16:00 (estymacja 2 h), średni priorytet"),
            ("pt 2h Review #art", "w piątek, 2 godziny, kategoria ART"),
            ("za 3 dni Telefon do banku", "za trzy dni, bez godziny"),
        }),
        ("Nowe zadanie – sprytne dodawanie", new[]
        {
            ("jutro · pojutrze · dziś", "dzień (na początku albo na końcu tekstu)"),
            ("pt · w pt · piątek", "najbliższy taki dzień tygodnia"),
            ("za 3 dni · za tydzień", "za tyle dni"),
            ("14.10 · 14.10.2026", "konkretna data"),
            ("tomorrow · fri · in 3 days · next week", "to samo po angielsku"),
            ("2h · 1,5h · 30 min · 1h 30m", "estymacja (czas pracy)"),
            ("14-16 · 9:30–11 · od 14 do 16", "godziny od–do (bez estymacji liczy się z nich)"),
            ("o 10 · 10:30 · at 10", "godzina rozpoczęcia"),
            ("!!! · !! · !", "priorytet: wysoki · średni · niski"),
            ("3d", "zadanie wielodniowe: 3 dni robocze od jego dnia"),
            ("12h · 2d", "estymacja ponad 8 h: zadanie planuje się na kolejne dni robocze (8 h dziennie)"),
            ("#art · [ART]", "kategoria (klik w etykietę pod polem robi to samo)"),
            ("@FoA", "projekt zadania (nazwy z Ustawienia → Połączenia; zadania z Notion mają projekt swojej bazy)"),
            ("[Meeting] 14-15:30 Sprint", "spotkanie zamiast zadania (okno spotkania: klik w Meeting)"),
            ("Przykład: jutro Raport 14-16 !! #art", "jutro, 14:00–16:00 (2h), średni priorytet, kategoria ART"),
        }),
        ("Alarm i spotkanie", new[]
        {
            ("15:30 · 9 · o 7 · at 7 · 7pm", "godzina alarmu"),
            ("za 20 min · za 2 h · in 20 min", "alarm za tyle czasu"),
            ("14-15:30 · do: 1h · 90 min", "spotkanie od–do albo czas trwania"),
        }),
        ("Skróty klawiszowe", new[]
        {
            ("Ctrl+Shift+Spacja", "tablica na wierzch + nowe zadanie na dziś (Esc chowa); zmienisz w Ustawienia → Ogólne"),
            ("Ctrl+1 · Ctrl+2", "konto Praca · Prywatne"),
            ("← → · PgUp PgDn", "poprzedni / następny okres"),
            ("T · Home", "dziś"),
            ("1 2 3 4 5 6 7", "widok: dzień · tygodnie (2: 1 tydzień, 3: 2 tygodnie, 4: miesiąc) · rok · timeline · raport"),
            ("+ − · Ctrl+kółko myszy", "widok tygodni: przybliż / oddal – 1 tydzień ↔ 2 tygodnie ↔ miesiąc (Ctrl+kółko nad dniami)"),
            ("B · A", "backlog · archiwum"),
            ("R", "widok raportu: tydzień (z widoku miesiąca i roku: miesiąc) – liczby, zadania wg projektów, sortowanie, zapis HTML i CSV"),
            ("Ctrl+F", "szukaj wszędzie"),
            ("Ctrl+K", "paleta poleceń: widok, data („pt”, „T45”), nowe zadanie, szukanie, akcje zaznaczonego zadania"),
            ("↑ ↓ · ← →", "zaznacz zadanie i chodź po dniach (Spacja, Shift+1…3, F2, Enter działają na zaznaczonym); Ctrl+← → przenosi je o dzień; Esc odznacza"),
            ("F11", "tablica na cały ekran pod paskiem i z powrotem"),
            ("Alt+↑ ↓ · Alt+Shift+↑ ↓", "widok dnia: ↑ ↓ zaznacza blok (zadanie, przerwę), Alt+↑ ↓ przesuwa go o kwadrans (kolejne zadania robią miejsce), Alt+Shift+↑ ↓ skraca / wydłuża; przy przeciąganiu Alt: bez przesuwania kolejnych"),
            ("Ctrl+Z", "cofnij"),
            ("Spacja (kursor na zadaniu)", "następny stan: ○ do zrobienia → ◐ w trakcie → ✓ zrobione"),
            ("Shift+1 · 2 · 3 · 0 (kursor na zadaniu)", "priorytet: niski · średni · wysoki · brak"),
            ("H (kursor na zadaniu)", "hold – wstrzymane (czeka na innych) i z powrotem"),
            ("F2 · Delete (kursor na zadaniu)", "edytuj · usuń do kosza (30 dni)"),
            ("Enter · Esc", "dodaj i następne · zamknij pole"),
            ("Esc", "zamknij panel / wróć do tygodnia / schowaj tablicę"),
            ("F1", "ta lista"),
        }),
        ("Mysz", new[]
        {
            ("klik w pasek po lewej", "stan: szary pusty do zrobienia → pomarańczowy ¼ w trakcie → fioletowy ½ review → turkusowy ¾ testy → zielony pełny zrobione (Shift+klik: od razu zrobione). Po prawej dwa cienkie paski: priorytet (czerwony wysoki, bursztynowy średni, szary niski) i kolor projektu. W trakcie i review same przechodzą na kolejne dni robocze"),
            ("klik w tekst", "edycja (zadanie z Notion: otwiera stronę)"),
            ("prawy przycisk na zadaniu", "menu: estymacja, priorytet, kategoria, powtarzanie, podzadania, archiwum"),
            ("prawy przycisk na dniu", "oznaczenia dni, powtarzane oznaczenia, alarm"),
            ("przeciągnij", "na dzień, w liście, na BACKLOG lub ARCHIWUM; z Ctrl = kopia"),
            ("przeciągnij do krawędzi", "przytrzymaj zadanie przy lewej / prawej krawędzi: poprzedni / następny okres"),
            ("Shift + przeciągnij", "rozciągnij zadanie do tego dnia (w przód: planowany koniec, w tył: początek)"),
            ("środkowy przycisk", "archiwizuj zadanie"),
            ("↷ 2/3", "zadanie wielodniowe: dzień 2 z 3 (przerywane kółko = dzień zaplanowany; klik = idź do aktywnego dnia)"),
            ("ikona w zasobniku", "lewy: karta Dziś · prawy: menu"),
        }),
    };

    HelpWindow()
    {
        Title = L.T("Komendy i skróty");
        Width = 720;
        Height = System.Math.Min(760, SystemParameters.WorkArea.Height - 40); // never taller than the screen (a cut-off top hid the first rows)
        ResizeMode = ResizeMode.CanResize;
        Topmost = true;
        var p = new StackPanel { Margin = new Thickness(22, 16, 22, 20) };
        foreach (var (section, rows) in Sections)
        {
            var head = Label(L.Up(L.T(section)), 11.5, "FgDim", FontWeights.Bold);
            head.Margin = new Thickness(0, 14, 0, 6);
            p.Children.Add(head);
            if (section == StartSection)
            {
                var intro = Label(L.T("Wpisz zadanie w polu „Dodaj” u góry dnia i naciśnij Enter. Dzień, godziny, estymację, priorytet i kategorię rozpoznasz po zwykłych słowach – nie trzeba klikać w żadne pola. Zadanie odhaczysz paskiem po lewej, przeniesiesz przeciągnięciem, a Ctrl+K otwiera paletę ze wszystkimi poleceniami. Poniżej pełna lista; przykłady:"), 12.5, "Fg");
                intro.Margin = new Thickness(0, 0, 0, 6);
                p.Children.Add(intro);
            }
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            int r = 0;
            foreach (var (example, what) in rows)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var ex = new TextBlock
                {
                    Text = L.T(example), FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12, Foreground = Ui.Res("AccentBrush"),
                    TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 12, 3),
                };
                var wt = Label(L.T(what), 12.5, "Fg");
                wt.Margin = new Thickness(0, 3, 0, 3);
                Grid.SetRow(ex, r); Grid.SetRow(wt, r); Grid.SetColumn(wt, 1);
                grid.Children.Add(ex);
                grid.Children.Add(wt);
                r++;
            }
            p.Children.Add(grid);
        }
        var scroll = new ScrollViewer { Content = p, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Content = scroll;
        ContentRendered += (_, _) => scroll.ScrollToTop(); // always opens at "Jak zacząć"
        PreviewKeyDown += (_, e) => { if (e.Key is Key.Escape or Key.F1) Close(); };
        Closed += (_, _) => _open = null;
    }

    public static void ShowHelp()
    {
        GlassWindow.EndOverlays();
        if (_open == null) { _open = new HelpWindow(); _open.Show(); }
        _open.Activate();
    }
}
