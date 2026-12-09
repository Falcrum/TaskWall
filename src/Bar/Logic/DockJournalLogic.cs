using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace TaskWall;

/// <summary>The last <c>capacity</c> things put in, the oldest first; older ones fall out.</summary>
public sealed class RingBuffer<T>
{
    readonly T[] _items;
    int _next, _count;

    public RingBuffer(int capacity) => _items = new T[Math.Max(1, capacity)];

    public int Capacity => _items.Length;
    public int Count => _count;
    /// <summary>Everything ever put in (the ones fallen out too).</summary>
    public long Total { get; private set; }

    public void Add(T item)
    {
        _items[_next] = item;
        _next = (_next + 1) % _items.Length;
        if (_count < _items.Length) _count++;
        Total++;
    }

    public List<T> Items()
    {
        var list = new List<T>(_count);
        int start = (_next - _count + _items.Length) % _items.Length;
        for (int i = 0; i < _count; i++) list.Add(_items[(start + i) % _items.Length]);
        return list;
    }

    public void Clear() { Array.Clear(_items); _next = _count = 0; }
}

/// <summary>A press on a dock icon: a click, or the start of a drag (reordering, into a stack).</summary>
public static class DockGesture
{
    /// <summary>Further than this (DIP) the press is a drag, whatever the time.</summary>
    public const double FarDrag = 24;
    /// <summary>The least move that can be a drag – once the button has been held a moment.</summary>
    public const double NearDrag = 6;
    /// <summary>Held this long (ms), a short move starts a drag too; quicker, it is a click made while the pointer still glided.</summary>
    public const double HoldMs = 160;

    /// <summary>
    /// The press became a drag: a long way, or a short way with the button held a moment. A quick click while the pointer still
    /// glided along the dock (a few pixels between down and up) used to start a drag, and the click was lost – nothing came up.
    /// </summary>
    public static bool StartsDrag(double dx, double heldMs) =>
        Math.Abs(dx) > FarDrag || Math.Abs(dx) > NearDrag && heldMs >= HoldMs;

    /// <summary>Let go within this time (ms) of the press, a drag that changed nothing can still be the click.</summary>
    public const double ClickMs = 700;

    /// <summary>A drag let go that changed nothing (no new order, not into a stack), a short way from the press and soon after it: a click after all.</summary>
    public static bool DragIsClick(bool changed, double dx, double heldMs) =>
        !changed && Math.Abs(dx) <= FarDrag && heldMs < ClickMs;
}

/// <summary>One line of the dock's journal: what was asked, what the click decided, and how it turned out.</summary>
public sealed class DockAction
{
    public DateTime At { get; init; }
    /// <summary>What started it: a click, Win+n, a preview's tile, a stack's tile, a middle click, a dropped file…</summary>
    public string Source { get; init; } = "";
    /// <summary>The program's name as the dock shows it (never a window's title).</summary>
    public string Icon { get; init; } = "";
    public int Windows { get; init; }
    /// <summary>up, down, previews, launch, stack, search, none…</summary>
    public string Decision { get; set; } = "";
    /// <summary>The window in front at the press, and the one the toggle judged by when that differs (the bar took the click).</summary>
    public string Before { get; init; } = "";
    public string Judged { get; init; } = "";
    /// <summary>What the target window was like: minimised, maximised, on another desktop, not responding, elevated.</summary>
    public string Target { get; set; } = "";
    /// <summary>The way it took (SetForegroundWindow, Alt released, the input borrowed, SwitchToThisWindow, a retry).</summary>
    public string Path { get; set; } = "";
    /// <summary>The window in front ~300 ms after.</summary>
    public string After { get; set; } = "";
    /// <summary>null: not checked (yet).</summary>
    public bool? Ok { get; set; }
    public string Error { get; set; } = "";
    /// <summary>Not an action but something that happened around the dock (Explorer restarted, the bar hidden for a full-screen program).</summary>
    public bool Note { get; init; }

    /// <summary>One readable line (two when there was an error).</summary>
    public string Format()
    {
        var sb = new StringBuilder();
        sb.Append(At.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)).Append("  ");
        sb.Append(Note ? "--  " : Ok switch { true => "OK  ", false => "FAIL", null => "?   " }).Append("  ");
        sb.Append(Source);
        if (Icon.Length > 0) sb.Append(" «").Append(Icon).Append('»');
        if (Windows > 0) sb.Append(" (").Append(Windows).Append(Windows == 1 ? " window)" : " windows)");
        if (Decision.Length > 0) sb.Append(" → ").Append(Decision);
        if (Target.Length > 0) sb.Append(" [").Append(Target).Append(']');
        if (Path.Length > 0) sb.Append(" via ").Append(Path);
        if (Before.Length > 0) sb.Append(" | front before: ").Append(Before);
        if (Judged.Length > 0 && Judged != Before) sb.Append(" (judged by: ").Append(Judged).Append(')');
        if (After.Length > 0) sb.Append(" | after: ").Append(After);
        if (Error.Length > 0) sb.Append("\n            error: ").Append(Error);
        return sb.ToString();
    }

    /// <summary>The report: a header, then the actions, the newest last.</summary>
    public static string Report(IEnumerable<string> header, IEnumerable<DockAction> actions, long total)
    {
        var sb = new StringBuilder();
        foreach (var h in header) sb.AppendLine(h);
        var list = actions.ToList();
        sb.AppendLine();
        sb.AppendLine($"Dock actions: the last {list.Count} of {total} (oldest first), failed: {list.Count(a => !a.Note && a.Ok == false)}");
        foreach (var a in list) sb.AppendLine(a.Format());
        if (list.Count == 0) sb.AppendLine("(none yet)");
        return sb.ToString();
    }
}
