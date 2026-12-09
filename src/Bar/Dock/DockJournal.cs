using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace TaskWall;

/// <summary>
/// The dock's journal: the last 60 things done from it (a click, Win+n, a preview's or a stack's tile, a start, a file dropped)
/// – what the click decided (up, down, the previews, a start), the window in front before and a moment after, the way the window
/// came up, whether it did, and errors. Kept in memory only; the bar's right button → "Diagnostyka docka…" copies it as a readable
/// report for when a click once more brought nothing up. Programs appear by their file's name and window class only – never a
/// window's title (what is open in them is nobody's business).
/// </summary>
static class DockJournal
{
    const int Size = 60;
    /// <summary>The check after the action, and the second one after a retry (or for a desktop switching over).</summary>
    const int CheckMs = 300, RecheckMs = 900;

    static readonly RingBuffer<DockAction> Actions = new(Size);

    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsHungAppWindow(IntPtr h);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] static extern bool SystemParametersInfo(uint action, uint param, out uint value, uint winIni);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("advapi32.dll")] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll")] static extern bool GetTokenInformation(IntPtr token, int cls, out int value, int size, out int returned);

    /// <summary>A new line: what started it, the icon, what was decided; the window in front at the press and the one the toggle judged by.</summary>
    public static DockAction Begin(string source, string icon, int windows, string decision, IntPtr before, IntPtr judged)
    {
        var a = new DockAction
        {
            At = DateTime.Now, Source = source, Icon = icon, Windows = windows, Decision = decision,
            Before = Who(before), Judged = judged == before ? "" : Who(judged),
        };
        Actions.Add(a);
        _seq++;
        return a;
    }

    /// <summary>Counts the actions begun: a retry only while no newer one came (a second click that put the window down must not be undone).</summary>
    static long _seq;

    /// <summary>Something that happened around the dock (Explorer restarted, the bar hidden or back, a click that came to nothing).</summary>
    public static void Note(string text) => Actions.Add(new DockAction { At = DateTime.Now, Source = text, Note = true });

    /// <summary>
    /// <paramref name="h"/> brought up with the journal's line: the way it took, then a look 300 ms later. Not up and nothing else
    /// happened meanwhile (the bar or the window in front before still in front – the user didn't go elsewhere): the last resort once
    /// more, and a second look. Still not up: a line in the log too.
    /// </summary>
    public static void Up(DockAction a, IntPtr h)
    {
        a.Target = State(h);
        long seq = _seq;
        IntPtr fgAfter = IntPtr.Zero;
        try
        {
            a.Path = WindowActions.Activate(h);
            fgAfter = Native.GetForegroundWindow();
        }
        catch (Exception ex) { a.Error = ex.GetType().Name + ": " + ex.Message; Log.Error("dock activate", ex); }
        Later(CheckMs, () =>
        {
            if (Check(a, () => WindowActions.IsUp(h))) return;
            // a newer click came before the look (a double click: up, then down again) – not a failure, and nothing to retry
            if (seq != _seq) { a.Ok = null; a.Path += " (a newer action followed before the check)"; return; }
            var fg = Native.GetForegroundWindow();
            bool untouched = fg == IntPtr.Zero || fg == fgAfter || DockView.Passing(fg);
            if (!untouched || !IsWindow(h)) { Failed(a, h); return; }
            try { a.Path += " + " + WindowActions.Retry(h); }
            catch (Exception ex) { a.Error = ex.GetType().Name + ": " + ex.Message; }
            Later(RecheckMs, () => { if (!Check(a, () => WindowActions.IsUp(h))) Failed(a, h); });
        });
    }

    /// <summary>The line's outcome looked at <paramref name="ms"/> later: the window in front then, and whether it went as asked.</summary>
    public static void Verify(DockAction a, Func<bool> ok, int ms = CheckMs)
    {
        long seq = _seq;
        Later(ms, () =>
        {
            if (Check(a, ok)) return;
            if (seq != _seq) { a.Ok = null; a.Path += " (a newer action followed before the check)"; return; }
            Log.Error("dock: " + a.Format());
        });
    }

    static bool Check(DockAction a, Func<bool> ok)
    {
        a.After = Who(Native.GetForegroundWindow());
        try { a.Ok = ok(); }
        catch (Exception ex) { a.Ok = false; a.Error = ex.GetType().Name + ": " + ex.Message; }
        return a.Ok == true;
    }

    static void Failed(DockAction a, IntPtr h)
    {
        a.Ok = false;
        a.Target = State(h); // as it is now (a minimised window that stayed minimised, an elevated one)
        Log.Error("dock: the window didn't come up – " + a.Format());
    }

    static void Later(int ms, Action act)
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            try { act(); }
            catch (Exception ex) { Log.Error("dock journal", ex); }
        };
        t.Start();
    }

    // ---------- what a window is, without its title ----------

    /// <summary>A window by its program's file and its class (and a short handle to tell two apart) – never its title.</summary>
    public static string Who(IntPtr h)
    {
        if (h == IntPtr.Zero) return "nothing";
        if (!IsWindow(h)) return $"gone #{h.ToInt64():X}";
        Native.GetWindowThreadProcessId(h, out var pid);
        if (pid == (uint)Environment.ProcessId)
        {
            var root = System.Windows.Interop.HwndSource.FromHwnd(h)?.RootVisual;
            return "TaskWall " + (root switch { BarWindow => "bar", BarPanel => "panel", WindowPreview => "previews", null => "window", _ => root.GetType().Name });
        }
        var exe = TaskList.ExeOf(pid) is { } path ? Path.GetFileName(path) : "pid " + pid;
        return $"{exe} ({Native.ClassName(h)}) #{h.ToInt64():X}" + (TaskList.IsIconic(h) ? " minimised" : "");
    }

    /// <summary>What the window is like for coming up: minimised, maximised, on another desktop, not responding, elevated.</summary>
    public static string State(IntPtr h)
    {
        if (h == IntPtr.Zero || !IsWindow(h)) return "gone";
        var s = new List<string>();
        if (TaskList.IsIconic(h)) s.Add("minimised");
        else if (TaskList.IsZoomed(h)) s.Add("maximised");
        if (!Native.IsWindowVisible(h)) s.Add("hidden");
        if (TaskList.Cloaked(h)) s.Add("other desktop / cloaked");
        if (IsHungAppWindow(h)) s.Add("not responding");
        Native.GetWindowThreadProcessId(h, out var pid);
        switch (Elevated(pid))
        {
            case true: s.Add("elevated"); break;
            case null: s.Add("elevation unknown"); break;
        }
        if (GetSystemMetrics(80 /* SM_CMONITORS */) > 1) s.Add("monitor " + MonitorNumber(h));
        return s.Count == 0 ? "normal" : string.Join(", ", s);
    }

    /// <summary>The monitor's handle: which screen the window is on, to compare with the other lines (and the bars').</summary>
    static string MonitorNumber(IntPtr h) => $"#{BarWindow.MonitorOf(h).ToInt64():X}";

    /// <summary>The process runs as administrator (true), not (false), or it can't be told (null: its token can't be opened from here – usually elevated).</summary>
    static bool? Elevated(uint pid)
    {
        var p = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (p == IntPtr.Zero) return null;
        try
        {
            if (!OpenProcessToken(p, 0x8 /* TOKEN_QUERY */, out var token)) return null;
            try { return GetTokenInformation(token, 20 /* TokenElevation */, out int elevated, 4, out _) ? elevated != 0 : null; }
            finally { CloseHandle(token); }
        }
        finally { CloseHandle(p); }
    }

    // ---------- the report ----------

    /// <summary>The report: TaskWall, Windows, the settings that bear on the dock, then the journal.</summary>
    public static string Report()
    {
        static string YesNo(bool b) => b ? "yes" : "no";
        var s = App.Settings;
        SystemParametersInfo(0x2000 /* SPI_GETFOREGROUNDLOCKTIMEOUT */, 0, out uint lockMs, 0);
        var header = new List<string>
        {
            $"TaskWall {Installer.Version} – dock diagnostics, {DateTime.Now:yyyy-MM-dd HH:mm:ss}",
            $"Windows {Environment.OSVersion.Version}, TaskWall elevated: {YesNo(Environment.IsPrivilegedProcess)}, monitors: {GetSystemMetrics(80)}, foreground lock timeout: {lockMs} ms",
            $"Settings: dock {YesNo(s.Dock)}, thin dock {YesNo(s.DockThin)}, a bar on every monitor {YesNo(s.BarAllMonitors)}, Win+1…9 {YesNo(s.DockWinKeys)}, stacks open on hover {YesNo(s.StackHover)}, magnify {s.DockMagnify}, animations {YesNo(Anim.On)}, pins {s.DockPins.Count}",
            $"In front now: {Who(Native.GetForegroundWindow())}",
        };
        return DockAction.Report(header, Actions.Items(), Actions.Total);
    }

    public static int Count => Actions.Count;

    /// <summary>
    /// The report copied to the clipboard and a short word where the pointer is (the bar's menu, "Diagnostyka docka…"). The clipboard
    /// may be held by another program for a moment: tried a few times.
    /// </summary>
    public static void CopyReport(FrameworkElement at)
    {
        string text = Report();
        bool copied = false;
        for (int i = 0; i < 5 && !copied; i++)
        {
            try { Clipboard.SetText(text); copied = true; }
            catch (ExternalException ex) // CLIPBRD_E_CANT_OPEN: another program holds it
            {
                if (i == 4) Log.Error("dock report: clipboard", ex);
                System.Threading.Thread.Sleep(40);
            }
        }
        var tip = new ToolTip
        {
            Content = copied ? L.F("Skopiowano raport docka do schowka ({0} działań) – wklej go tam, gdzie opisujesz problem.", Count)
                : L.T("Nie udało się skopiować raportu do schowka – spróbuj jeszcze raz."),
            PlacementTarget = at,
            Placement = PlacementMode.MousePoint,
            StaysOpen = true,
        };
        tip.IsOpen = true;
        var close = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(copied ? 2600 : 3500) };
        close.Tick += (_, _) => { close.Stop(); tip.IsOpen = false; };
        close.Start();
    }
}
