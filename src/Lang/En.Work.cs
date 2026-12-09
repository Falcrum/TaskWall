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
    };

    /// <summary>The bar and the dock (reliability, diagnostics).</summary>
    static readonly (string Pl, string En)[] WorkBar =
    {
        ("Diagnostyka docka…", "Dock diagnostics…"),
        ("Skopiowano raport docka do schowka ({0} działań) – wklej go tam, gdzie opisujesz problem.", "The dock's report is on the clipboard ({0} actions) – paste it where you describe the problem."),
        ("Nie udało się skopiować raportu do schowka – spróbuj jeszcze raz.", "Could not copy the report to the clipboard – try again."),
    };
}
