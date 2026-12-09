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
    };

    /// <summary>The notes editor.</summary>
    static readonly (string Pl, string En)[] WorkNotes =
    {
    };

    /// <summary>Command palette, first-run guide, shortcut hints, accessibility.</summary>
    static readonly (string Pl, string En)[] WorkCommands =
    {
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
    };

    /// <summary>Sync status indicator and save / sync messages.</summary>
    static readonly (string Pl, string En)[] WorkSync =
    {
    };

    /// <summary>The bar and the dock (reliability, diagnostics).</summary>
    static readonly (string Pl, string En)[] WorkBar =
    {
    };
}
