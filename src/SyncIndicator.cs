using System;
using System.Text;
using System.Windows.Threading;

namespace TaskWall;

/// <summary>
/// The logic behind the board's sync button (no visual of its own): the health level shown as the button's small dot
/// (green = synced – every other computer's file read recently, amber = waiting – a file not read yet, a file held, a fast clock,
/// the folder missing, red = the last save / sync failed), the health lines of its tool tip, and a watcher that raises
/// <see cref="Saved"/> after a local save so the board can flash "Zapisano · zsynchronizowano". Read-only: it never changes what the store does.
/// </summary>
sealed class SyncIndicator
{
    public enum Level { Ok, Waiting, Error }

    /// <summary>A file written this long ago and still not read counts as "waiting" (the cloud client may be slow, the next check is soon).</summary>
    static readonly TimeSpan Grace = TimeSpan.FromMinutes(3);

    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(4) };

    /// <summary>Raised from <see cref="Check"/> after a successful local save (throttled).</summary>
    public event Action? Saved;
    /// <summary>Raised on every check so the owner can repaint the button (a file may become "late" with no other event).</summary>
    public event Action? Tick;
    BoardStore? _seenStore;
    DateTime _seenSaved, _lastFlash = DateTime.MinValue;

    public void Start() { _timer.Tick += (_, _) => Check(); _timer.Start(); Check(); }
    public void Stop() => _timer.Stop();

    /// <summary>Looks at the current account's store for a finished local save.</summary>
    public void Check()
    {
        var store = App.Store;
        var level = LevelOf(store);
        // a local save finished since the last look: a brief "saved" message, at most once a minute so typing doesn't make it flicker
        if (store.LastSaved is { } saved && !ReferenceEquals(store, _seenStore)) { _seenStore = store; _seenSaved = saved; }
        else if (store.LastSaved is { } s2 && s2 > _seenSaved)
        {
            _seenSaved = s2;
            if (level == Level.Ok && DateTime.Now - _lastFlash > TimeSpan.FromMinutes(1)) { _lastFlash = DateTime.Now; Saved?.Invoke(); }
        }
        Tick?.Invoke();
    }

    public static Level LevelOf(BoardStore st)
    {
        if (st.LastError != null) return Level.Error;
        if (st.Offline != null || st.ClockAhead != null) return Level.Waiting;
        var now = DateTime.Now;
        foreach (var d in st.DeviceSyncs)
        {
            if (d.Problem != null) return Level.Waiting;
            // its file is newer than the last time anything was read from it
            if (d.FileTime is { } ft && now - ft > Grace && ft > (d.Read ?? DateTime.MinValue) && (d.Read != null || d.Merged != null)) return Level.Waiting;
            if (Silent(d, now)) return Level.Waiting;
        }
        if (DriveCheck.For(st.Folder) != null) return Level.Waiting; // another computer writes this account's data elsewhere
        return Level.Ok;
    }

    /// <summary>
    /// Another computer hasn't written into this folder for days: it most likely syncs into another folder (in December
    /// 2026 the work PC's account pointed at another Google Drive for four weeks and nothing came across – unnoticed).
    /// </summary>
    public static readonly TimeSpan SilentAfter = TimeSpan.FromDays(3);
    public static bool Silent(BoardStore.DeviceSync d, DateTime now) => d.FileTime is { } ft && now - ft > SilentAfter;

    static string Time(DateTime? t) => t is { } v ? (v.Date == DateTime.Today ? v.ToString("HH:mm:ss") : v.ToString("ddd d MMM HH:mm", L.Culture)) : "—";

    /// <summary>The health lines for the button's tool tip: state, last merge from each computer, a fast clock, conflicts.</summary>
    public static string Health(BoardStore st)
    {
        var sb = new StringBuilder(LevelOf(st) switch
        {
            Level.Ok => L.T("Zapisano i zsynchronizowano"),
            Level.Waiting => L.T("Synchronizacja czeka"),
            _ => L.T("Problem z zapisem / synchronizacją"),
        });
        foreach (var d in st.DeviceSyncs)
        {
            sb.Append('\n').Append(L.F("{0}: scalono {1}", d.Computer, Time(d.Merged ?? d.Read)));
            if (d.Merged != null && d.Changes != null) sb.Append(" (").Append(d.Changes).Append(')');
            if (d.Problem != null) sb.Append("  ⚠ ").Append(d.Problem);
            if (Silent(d, DateTime.Now) && d.FileTime is { } ft)
                sb.Append('\n').Append("  ⚠ ").Append(L.F("nic tu nie zapisał od {0} dni – sprawdź na nim folder konta (Ustawienia → Konta), może zapisuje gdzie indziej",
                    (int)(DateTime.Now - ft).TotalDays));
        }
        if (st.ClockAhead != null) sb.Append("\n⚠ ").Append(L.T("zegar innego komputera spieszy się"));
        if (st.Conflicts.Count > 0)
            sb.Append('\n').Append(L.F("Konflikty (obie wersje zachowane): {0}, ostatni {1}", st.Conflicts.Count, Time(st.Conflicts[^1].At)));
        return sb.ToString();
    }

    /// <summary>The brief message after a local save (the board's SyncText flash).</summary>
    public static string Flash() => L.F("Zapisano · zsynchronizowano {0}", DateTime.Now.ToString("HH:mm"));

    /// <summary>The brief message after a change from another computer came in.</summary>
    public static string FlashMerged() => L.F("Zsynchronizowano {0}", DateTime.Now.ToString("HH:mm"));
}
