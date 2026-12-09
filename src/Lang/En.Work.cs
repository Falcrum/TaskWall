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
    };
}
