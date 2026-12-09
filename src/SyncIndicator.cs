using System;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace TaskWall;

/// <summary>
/// A small dot in the board's top bar telling whether saving / syncing is healthy: green = synced (every other computer's file
/// read recently), amber = waiting (a file not read yet, a file held, a fast clock, the folder missing), red = the last
/// save / sync failed. The tool tip sums up the health record kept by <see cref="BoardStore"/>; a click opens Settings → Konta.
/// Read-only: it never changes what the store does.
/// </summary>
sealed class SyncIndicator : Button
{
    public enum Level { Ok, Waiting, Error }

    static readonly Color Green = Color.FromRgb(0x4C, 0xC3, 0x7A), Amber = Color.FromRgb(0xE8, 0xA2, 0x3A), Red = Color.FromRgb(0xF2, 0x6D, 0x6D);
    /// <summary>A file written this long ago and still not read counts as "waiting" (the cloud client may be slow, the next check is soon).</summary>
    static readonly TimeSpan Grace = TimeSpan.FromMinutes(3);

    readonly System.Windows.Shapes.Ellipse _dot = new() { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(4) };

    /// <summary>Raised from <see cref="Refresh"/> after a successful local save (throttled).</summary>
    public event Action? Saved;
    BoardStore? _seenStore;
    DateTime _seenSaved, _lastFlash = DateTime.MinValue;

    public SyncIndicator()
    {
        Style = (Style)Application.Current.Resources["IconButton"];
        Width = 20; Height = 20; Padding = new Thickness(0);
        Margin = new Thickness(8, 0, 0, 0);
        VerticalAlignment = VerticalAlignment.Center;
        Opacity = 0.9;
        Content = _dot;
        Click += (_, _) => App.Instance.ShowSettings("accounts");
        ToolTipOpening += (_, _) => ToolTip = Tip(App.Store);
        ToolTip = "";
        Loaded += (_, _) => { Refresh(); _timer.Start(); };
        Unloaded += (_, _) => _timer.Stop();
        _timer.Tick += (_, _) => Refresh();
    }

    /// <summary>Repaints the dot from the current account's store.</summary>
    public void Refresh()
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
        // the dot's shape differs by state as well, so the colour isn't the only signal
        _dot.Fill = Ui.Brush(level == Level.Ok ? Green : level == Level.Waiting ? Amber : Red);
        _dot.Width = _dot.Height = level == Level.Ok ? 7 : 9;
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
        }
        return Level.Ok;
    }

    static string Time(DateTime? t) => t is { } v ? (v.Date == DateTime.Today ? v.ToString("HH:mm:ss") : v.ToString("ddd d MMM HH:mm", L.Culture)) : "—";

    /// <summary>The summary: state, last save, last merge from each computer, conflicts, problems.</summary>
    public static string Tip(BoardStore st)
    {
        var level = LevelOf(st);
        var sb = new StringBuilder(level switch
        {
            Level.Ok => L.T("Zapisano i zsynchronizowano"),
            Level.Waiting => L.T("Synchronizacja czeka"),
            _ => L.T("Problem z zapisem / synchronizacją"),
        });
        sb.Append('\n').Append(L.F("Ostatni zapis: {0}", Time(st.LastSaved)));
        foreach (var d in st.DeviceSyncs)
        {
            sb.Append('\n').Append(L.F("{0}: scalono {1}", d.Computer, Time(d.Merged ?? d.Read)));
            if (d.Merged != null && d.Changes != null) sb.Append(" (").Append(d.Changes).Append(')');
            if (d.Problem != null) sb.Append("  ⚠ ").Append(d.Problem);
        }
        if (st.Offline != null) sb.Append("\n⚠ ").Append(L.F("Czekam na folder {0}", st.Offline));
        if (st.ClockAhead != null) sb.Append("\n⚠ ").Append(L.T("zegar innego komputera spieszy się"));
        if (st.Conflicts.Count > 0)
            sb.Append('\n').Append(L.F("Konflikty (obie wersje zachowane): {0}, ostatni {1}", st.Conflicts.Count, Time(st.Conflicts[^1].At)));
        if (st.LastError != null) sb.Append("\n⚠ ").Append(L.F("Ostatni błąd: {0}", st.LastError));
        sb.Append("\n\n").Append(L.T("Kliknij, żeby otworzyć Ustawienia → Konta"));
        return sb.ToString();
    }

    /// <summary>The brief message after a local save (the board's SyncText flash).</summary>
    public static string Flash() => L.F("Zapisano · zsynchronizowano {0}", DateTime.Now.ToString("HH:mm"));

    /// <summary>The brief message after a change from another computer came in.</summary>
    public static string FlashMerged() => L.F("Zsynchronizowano {0}", DateTime.Now.ToString("HH:mm"));
}
