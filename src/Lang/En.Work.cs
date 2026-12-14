namespace TaskWall;

static partial class L
{
    // Polish → English for work done in parallel: one table per area, so parallel changes never touch the same lines.
    // Each table may be merged into the main ones later.

    /// <summary>Motion, theme tokens, contrast, focus.</summary>
    static readonly (string Pl, string En)[] WorkMotion =
    {
    };

    /// <summary>The board's task rows, progress, motivation, drag.</summary>
    static readonly (string Pl, string En)[] WorkBoard =
    {
        ("Planowane godziny", "Planned hours"),
        ("czeka na innych", "waiting for others"),
        ("{0} – czeka na innych", "{0} – waiting for others"),
        ("W tym stanie od {0} dni roboczych", "In this state for {0} working days"),
        ("Wstrzymane od {0} dni roboczych.", "On hold for {0} working days."),
        ("{0} w tyg.", "{0} this week"),
        ("{0} dni z rzędu", "{0} days in a row"),
        ("Zrobione w tym tygodniu: {0}", "Done this week: {0}"),
        ("Dni z rzędu z czymś zrobionym: {0}", "Days in a row with something done: {0}"),
        ("Nic na dziś", "Nothing for today"),
        ("Wszystko zrobione – dobra robota", "All done – good job"),
        ("Wpisz np. „Raport 2h #art !!” albo przeciągnij zadanie z backlogu.", "Type e.g. “Report 2h #art !!” or drag a task from the backlog."),
        ("Zaplanowane {0} z {1} dnia pracy", "Planned {0} of a {1} working day"),
        ("przeładowany o {0}", "overloaded by {0}"),
        ("Zaplanowane {0} (dzień wolny)", "Planned {0} (day off)"),
        ("Pokaż wszystkie zadania tego dnia", "Show all of the day's tasks"),
        ("+{0} więcej", "+{0} more"),
        ("Zwiń listę", "Fold the list"),
        ("Tydzień {0}", "Week {0}"),
        ("Tygodnie {0}–{1}", "Weeks {0}–{1}"),
    };

    /// <summary>The notes editor.</summary>
    static readonly (string Pl, string En)[] WorkNotes =
    {
        // the day view's zoom and the marks of what is scrolled out of sight
        ("Cały dzień", "Whole day"),
        ("Pokaż godziny pracy na całą wysokość (reszta dnia nad i pod nimi, przewijana)", "Fit the working hours to the height (the rest of the day above and below them, scrolling)"),
        ("Pokaż cały dzień, 24 godziny na całą wysokość (np. przy pracy w nocy)", "Show the whole day, 24 hours in the full height (e.g. when working at night)"),
        ("Ctrl+kółko myszy: przybliż / oddal", "Ctrl+mouse wheel: zoom in / out"),
        ("↑ {0} wcześniej", "↑ {0} earlier"),
        ("↓ {0} później", "↓ {0} later"),
        ("Kliknij, żeby przewinąć", "Click to scroll there"),
    };

    /// <summary>Command palette, first-run guide, shortcut hints, accessibility.</summary>
    static readonly (string Pl, string En)[] WorkCommands =
    {
        // the command palette
        ("Paleta komend", "Command palette"),
        ("Wpisz komendę, datę („pt”, „12.11”, „T45”), zadanie do dodania albo czego szukać…", "Type a command, a date (\"fri\", \"12.11\", \"W45\"), a task to add or what to search for…"),
        ("wybór", "choose"),
        ("wykonaj", "run"),
        ("zamknij", "close"),
        ("przytrzymaj Ctrl na tablicy: skróty", "hold Ctrl on the board: shortcuts"),
        ("Ostatnio używane", "Recently used"),
        ("Pomoc", "Help"),
        ("Spacja", "Space"),
        ("Nowe zadanie na dziś", "New task for today"),
        ("albo wpisz jego tekst tutaj", "or type its text here"),
        ("Cofnij", "Undo"),
        ("z tego, co widać", "of what's on screen"),
        ("Eksport do CSV / HTML", "Export to CSV / HTML"),
        ("w raporcie: przyciski CSV i HTML", "in the report: the CSV and HTML buttons"),
        ("Przełącz konto: {0}", "Switch account: {0}"),
        ("Ustawienia: {0}", "Settings: {0}"),
        ("Motyw: {0}", "Theme: {0}"),
        ("uruchomi TaskWall ponownie", "restarts TaskWall"),
        ("Wyłącz animacje", "Turn animations off"),
        ("Włącz animacje", "Turn animations on"),
        ("Ukryj podpisy ikon paska", "Hide the top bar's captions"),
        ("Pokaż podpisy ikon paska", "Show the top bar's captions"),
        ("Pokaż skróty klawiszowe", "Show keyboard shortcuts"),
        ("albo przytrzymaj Ctrl", "or hold Ctrl"),
        ("Pokaż przewodnik", "Show the guide"),
        ("Paleta komend…  (Ctrl+K)", "Command palette…  (Ctrl+K)"),
        // the shortcut hints (Ctrl held)
        ("Paleta komend – wszystkie akcje", "Command palette – every action"),
        ("Szukaj wszędzie", "Search everywhere"),
        ("Widoki: dzień, tygodnie (2: 1 tydzień, 3: 2 tygodnie, 4: miesiąc), rok, timeline, raport", "Views: day, weeks (2: 1 week, 3: 2 weeks, 4: month), year, timeline, report"),
        ("Poprzedni / następny okres", "Previous / next period"),
        ("Backlog / archiwum", "Backlog / archive"),
        ("Wybierz zadanie", "Pick a task"),
        ("Przenieś wybrane zadanie o dzień", "Move the picked task by a day"),
        ("Następny stan zadania", "Task's next state"),
        ("Priorytet ! !! !!! (Shift+0: bez)", "Priority ! !! !!! (Shift+0: none)"),
        ("Edytuj zadanie", "Edit the task"),
        ("Wstrzymaj / wznów (hold)", "Hold / resume"),
        ("Usuń zadanie", "Delete the task"),
        ("Konto Praca / Prywatne", "Work / Private account"),
        ("Skróty klawiszowe", "Keyboard shortcuts"),
        ("Esc albo kliknięcie zamyka · Ctrl+K: wszystkie akcje", "Esc or a click closes · Ctrl+K: every action"),
        ("Puść klawisz, żeby schować · Ctrl+K: wszystkie akcje", "Let go of the key to hide · Ctrl+K: every action"),
        ("Przypnij panel", "Pin the panel"),
        // the first-run guide
        ("Witaj w TaskWall", "Welcome to TaskWall"),
        ("To tablica zadań na pulpicie: dni obok siebie, a w każdym zadania na ten dzień. Leży pod oknami – pokażesz ją skrótem {0} albo ikoną w zasobniku.", "A task board on your desktop: days side by side, each with its tasks. It lies under your windows – bring it up with {0} or the tray icon."),
        ("To tablica zadań na pulpicie: dni obok siebie, a w każdym zadania na ten dzień. Leży pod oknami – pokażesz ją ikoną w zasobniku.", "A task board on your desktop: days side by side, each with its tasks. It lies under your windows – bring it up with the tray icon."),
        ("Zadania bez daty czekają w backlogu (B).", "Tasks without a date wait in the backlog (B)."),
        ("Kliknij „+ dodaj zadanie” pod dniem i wpisz, co masz zrobić – rozumie „jutro”, „pt”, „#kategoria”, „2h” i „!!”. Spacja na zadaniu zmienia jego stan (○ → ◐ → ✓); zadanie przeciągniesz na inny dzień albo do backlogu.", "Click \"+ add task\" under a day and type what to do – it understands \"tomorrow\", \"fri\", \"#category\", \"2h\" and \"!!\". Space on a task changes its state (○ → ◐ → ✓); drag a task to another day or to the backlog."),
        ("Widoki i Ctrl+K", "Views and Ctrl+K"),
        ("Tu przełączasz widok: dzień, tydzień, 2 tygodnie, miesiąc, rok, timeline i raport (klawisze 1–7). Ctrl+K otwiera paletę komend – wpisz, co chcesz zrobić. Przytrzymaj Ctrl, a zobaczysz skróty.", "Switch the view here: day, week, 2 weeks, month, year, timeline and report (keys 1–7). Ctrl+K opens the command palette – type what you want to do. Hold Ctrl to see the shortcuts."),
        ("Koło zębate: motyw i wygląd, konta Praca i Prywatne, synchronizacja przez folder w chmurze, Notion i kalendarze Google, pasek z dockiem. F1 – wszystkie skróty; ten przewodnik wróci z menu ⋯.", "The gear: theme and look, the Work and Private accounts, sync through a cloud folder, Notion and Google calendars, the bar with a dock. F1 – every shortcut; this guide comes back from the ⋯ menu."),
        ("paleta komend", "command palette"),
        ("wszystkie skróty", "all shortcuts"),
        ("Pomiń", "Skip"),
        ("Zaczynamy", "Let's start"),
        // help: "Jak zacząć"
        ("Jak zacząć", "Getting started"),
        ("jutro Raport 14-16 !!", "tomorrow Report 2-4pm !!"),
        ("jutro, 14:00–16:00 (estymacja 2 h), średni priorytet", "tomorrow, 14:00–16:00 (2 h estimate), medium priority"),
        ("pt 2h Review #art", "fri 2h Review #art"),
        ("w piątek, 2 godziny, kategoria ART", "on Friday, 2 hours, category ART"),
        ("za 3 dni Telefon do banku", "in 3 days Call the bank"),
        ("za trzy dni, bez godziny", "in three days, no time"),
        ("Wpisz zadanie w polu „Dodaj” u góry dnia i naciśnij Enter. Dzień, godziny, estymację, priorytet i kategorię rozpoznasz po zwykłych słowach – nie trzeba klikać w żadne pola. Zadanie odhaczysz paskiem po lewej, przeniesiesz przeciągnięciem, a Ctrl+K otwiera paletę ze wszystkimi poleceniami. Poniżej pełna lista; przykłady:",
            "Type a task in the “Add” field at the top of a day and press Enter. The day, hours, estimate, priority and category are picked out of plain words – no fields to click. Tick a task with the bar on its left, move it by dragging, and Ctrl+K opens a palette with every command. The full list is below; examples:"),
        // report
        ("{0} z {1}", "{0} of {1}"),
        ("jeszcze nic nie odhaczono", "nothing ticked off yet"),
        ("(do dziś)", "(up to today)"),
        ("DŁUGO W JEDNYM STANIE – {0}+ DNI ({1})", "LONG IN ONE STATE – {0}+ DAYS ({1})"),
    };

    /// <summary>Settings search, basic / advanced.</summary>
    static readonly (string Pl, string En)[] WorkSettings =
    {
        ("Szukaj w ustawieniach…", "Search settings…"),
        ("Nic nie pasuje", "Nothing matches"),
        ("Pokaż ustawienia zaawansowane", "Show advanced settings"),
        ("Rzadko zmieniane ustawienia są ukryte; wyszukiwanie znajduje także je.", "Rarely changed settings are hidden; the search finds them too."),
        ("Synchronizacja komputerów", "Syncing computers"),
        ("Stan plików każdego komputera i ręczne scalenie wszystkiego od nowa.", "The state of each computer's file and a manual merge of everything from scratch."),
        // the list of sections, group headers, search results
        ("Sekcje ustawień", "Settings sections"),
        ("wybrana", "selected"),
        ("Pokaż w sekcji", "Show in section"),
        ("Nazwa konta i folder, w którym są jego dane.", "The account's name and the folder its data is in."),
        ("Na którym ekranie leży tablica.", "Which screen the board is on."),
        ("Wielkość tablicy i jej miejsce na ekranie.", "The board's size and its place on the screen."),
        ("Co dzieje się z zadaniami, gdy mijają dni.", "What happens to tasks as the days go by."),
        ("Oś godzin i notatnik widoku Dzień.", "The hour line and the notebook of the Day view."),
        ("Zadania bez daty i zakończone.", "Tasks without a date, and finished ones."),
        ("Motyw, kolor i charakter całego programu.", "The theme, colour and feel of the whole app."),
        ("Co widać pod szkłem tablicy.", "What shows under the board's glass."),
        ("Wygląd zadań i górnego paska tablicy.", "How tasks and the board's top bar look."),
        ("Pasek przez cały ekran zamiast paska zadań Windows.", "A full-width bar in place of the Windows taskbar."),
        ("Co pasek pokazuje obok godziny.", "What the bar shows next to the time."),
        ("Język, autostart i skrót do tablicy.", "Language, start with Windows and the board's shortcut."),
        ("Dźwięki i przypomnienia o zadaniach z godziną.", "Sounds and reminders for tasks with a time."),
        ("Wersja, instalacja i aktualizacje.", "Version, installation and updates."),
        ("Wszystko w jednym pliku – na inny komputer albo na wszelki wypadek.", "Everything in one file – for another computer, or just in case."),
        // weather in the day headers
        ("Prognoza pogody", "Weather forecast"),
        ("16 dni z Open-Meteo, bez konta – w nagłówkach dni i na pasku.", "16 days from Open-Meteo, no account – in the day headers and on the bar."),
        ("Podstawowa: symbol i temperatura maks. / min. Pełna: także opady i wiatr.", "Basic: the symbol and the max / min temperature. Full: rain and wind too."),
        ("Wyłączona", "Off"),
        ("Podstawowa", "Basic"),
        ("Pełna", "Full"),
        // Notion import (moved from the footer)
        ("Import z pliku Notion", "Import from a Notion file"),
        ("Jednorazowo, bez tokenu: zadania z eksportu Notion (CSV albo ZIP).", "Once, without a token: tasks from a Notion export (CSV or ZIP)."),
        ("Plik eksportu", "Export file"),
        // start view
        ("Co tablica pokazuje i od czego zaczyna.", "What the board shows and what it starts with."),
        ("Widok przy starcie", "View at start-up"),
        ("Widok, od którego tablica zaczyna po uruchomieniu programu.", "The view the board opens on when the app starts."),
        ("Ostatnio używany", "Last used"), // the views' names are in Common
    };

    /// <summary>Sync status indicator and save / sync messages.</summary>
    static readonly (string Pl, string En)[] WorkSync =
    {
        ("nic tu nie zapisał od {0} dni – sprawdź na nim folder konta (Ustawienia → Konta), może zapisuje gdzie indziej", "hasn't written here for {0} days – check the account's folder on it (Settings → Accounts), it may be saving elsewhere"),
        // the sync button's tip and the drive check
        ("Folder", "Folder"),
        ("Konto", "Account"),
        ("Ścieżka", "Path"),
        ("Dysk", "Drive"),
        ("Zadania", "Tasks"),
        ("Komputery", "Computers"),
        ("{0} (w archiwum {1})", "{0} ({1} archived)"),
        ("zapisał {0}", "wrote {0}"),
        ("scalono {0}", "merged {0}"),
        ("Ostatnio", "Lately"),
        ("Zapisano", "Saved"),
        ("Sprawdzono folder", "Folder checked"),
        ("Zmiany z innego komputera", "Changes from another computer"),
        ("Konflikty", "Conflicts"),
        ("{0} – obie wersje zachowane, ostatni {1}", "{0} – both versions kept, the last {1}"),
        ("Klik: synchronizuj teraz  ·  prawy przycisk: stan synchronizacji (Ustawienia → Konta)", "Click: sync now  ·  right click: sync state (Settings → Accounts)"),
        ("{0} zapisuje dane tego konta w innym folderze: {1} – ostatnio {2}. Ten komputer używa {3}. Ustaw na obu komputerach ten sam folder (Ustawienia → Konta).", "{0} saves this account's data in another folder: {1} – last {2}. This computer uses {3}. Set the same folder on both computers (Settings → Accounts)."),
        ("Folder {0} jest teraz na dysku konta {1}, a wcześniej był na {2} – zmieniły się litery dysków albo zalogowane konto. Sprawdź folder w Ustawienia → Konta.", "The folder {0} is now on the drive of {1}, before it was on {2} – the drive letters or the signed-in account changed. Check the folder in Settings → Accounts."),
        // updates from GitHub's releases
        ("Jest nowsza wersja {0} (GitHub).", "A newer version {0} is out (GitHub)."),
        ("Na GitHubie jest już wersja {0}, ale jeszcze bez instalatora (wydanie powstaje samo kilka minut po wysłaniu kodu).", "GitHub already has version {0}, but no installer for it yet (the release builds itself a few minutes after the code is pushed)."),
        ("GitHub: nie udało się sprawdzić ({0}).", "GitHub: couldn't check ({0})."),
        ("GitHub: najnowsze wydanie {0}.", "GitHub: latest release {0}."),
        ("GitHub: brak wydań.", "GitHub: no releases."),
        ("Pobrany plik nie jest instalatorem wersji {0}.", "The downloaded file is not the installer of version {0}."),
        ("Jest nowsza wersja TaskWall: {0} (masz {1}).\nInstalator jest na GitHubie ({2} MB).\n\nPobrać i zaktualizować teraz? Program uruchomi się ponownie, zadania i ustawienia zostają.", "A newer TaskWall is out: {0} (you have {1}).\nIts installer is on GitHub ({2} MB).\n\nDownload and update now? The app restarts; tasks and settings stay."),
        ("Pobieram wersję {0}…", "Downloading version {0}…"),
        ("Pobieranie aktualizacji nie powiodło się.", "Downloading the update failed."),
        ("Nie udało się pobrać aktualizacji:", "Couldn't download the update:"),
        ("Zapisano i zsynchronizowano", "Saved and synced"),
        ("Synchronizacja czeka", "Sync is waiting"),
        ("Problem z zapisem / synchronizacją", "Problem saving / syncing"),
        ("Ostatni zapis: {0}", "Last saved: {0}"),
        ("{0}: scalono {1}", "{0}: merged {1}"),
        ("Czekam na folder {0}", "Waiting for the folder {0}"),
        ("zegar innego komputera spieszy się", "another computer's clock is fast"),
        ("Konflikty (obie wersje zachowane): {0}, ostatni {1}", "Conflicts (both versions kept): {0}, last {1}"),
        ("Kliknij, żeby otworzyć Ustawienia → Konta", "Click to open Settings → Accounts"),
        ("Zapisano · zsynchronizowano {0}", "Saved · synced {0}"),
        ("Zsynchronizowano {0}", "Synced {0}"),
        ("Prawy przycisk: Stan synchronizacji… (Ustawienia → Konta)", "Right-click: Sync status… (Settings → Accounts)"),
        ("Stan synchronizacji…", "Sync status…"),
        ("Przypnij panel – zostaje otwarty", "Pin the panel – it stays open"),
        ("Zamknij panel", "Close panel"),
        ("{0} z {1} zrobione", "{0} of {1} done"),
        ("Zrobione {0} z {1} zadań w grupie", "{0} of {1} tasks in the group done"),
    };

    /// <summary>The bar and the dock (reliability, diagnostics).</summary>
    static readonly (string Pl, string En)[] WorkBar =
    {
        ("Diagnostyka docka…", "Dock diagnostics…"),
        ("Skopiowano raport docka do schowka ({0} działań) – wklej go tam, gdzie opisujesz problem.", "The dock's report is on the clipboard ({0} actions) – paste it where you describe the problem."),
        ("Nie udało się skopiować raportu do schowka – spróbuj jeszcze raz.", "Could not copy the report to the clipboard – try again."),
    };
}
