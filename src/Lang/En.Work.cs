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
    };

    /// <summary>Sync status indicator and save / sync messages.</summary>
    static readonly (string Pl, string En)[] WorkSync =
    {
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
    };

    /// <summary>The bar and the dock (reliability, diagnostics).</summary>
    static readonly (string Pl, string En)[] WorkBar =
    {
    };
}
