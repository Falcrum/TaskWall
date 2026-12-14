namespace TaskWall;

/// <summary>What a click on a bar's Start button does.</summary>
public enum StartClick { Open, Close, None }

/// <summary>The pure part of the bars' Start buttons (tested on its own).</summary>
public static class StartLogic
{
    /// <summary>How long after Start left the front a click on a Start button still counts as the click that closed it (ms).</summary>
    public const double ClosedByClickMs = 500;

    /// <summary>
    /// A click on the Start button of the bar on <paramref name="here"/>. Start in front (<paramref name="open"/>) or closed by
    /// this very click (it took the focus a moment ago): on this bar's monitor the click only closes it, like the taskbar's
    /// button; on another monitor (<paramref name="openOn"/>, 0 when not known) it opens Start here instead.
    /// </summary>
    public static StartClick Click(bool open, double msSinceClosed, long openOn, long here)
    {
        bool elsewhere = openOn != 0 && here != 0 && openOn != here;
        if (open) return elsewhere ? StartClick.Open : StartClick.Close;
        if (msSinceClosed < ClosedByClickMs) return elsewhere ? StartClick.Open : StartClick.None;
        return StartClick.Open;
    }
}
