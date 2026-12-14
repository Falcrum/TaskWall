using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TaskWall;

public partial class BoardWindow
{
    /// <summary>--open sync-tip: the sync button's tip shown without hovering (for screenshots).</summary>
    public void DevSyncTip()
    {
        UpdateSyncIcon();
        if (SyncButton.ToolTip is ToolTip tt) { tt.PlacementTarget = SyncButton; tt.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom; tt.StaysOpen = true; tt.IsOpen = true; }
    }

    static readonly Color TipRed = Color.FromRgb(0xF2, 0x6D, 0x6D), TipAmber = Color.FromRgb(0xE8, 0xA2, 0x3A);

    /// <summary>
    /// The sync button's tip, in parts: the state with its colour, the warnings (each in its own tinted box), then
    /// Folder, Komputery, Ostatnio, Konflikty and Notion as short labelled sections, and what a click does.
    /// </summary>
    FrameworkElement SyncTip(BoardStore st, NotionLink notion, SyncIndicator.Level level, bool error)
    {
        var root = new StackPanel { MaxWidth = 470, Margin = new Thickness(2) };
        string T(DateTime? t) => t is { } v ? (v.Date == DateTime.Today ? v.ToString("HH:mm:ss") : v.ToString("ddd d MMM HH:mm", Pl)) : "—";
        string Ago(DateTime t)
        {
            var d = DateTime.Now - t;
            return d.TotalMinutes < 1 ? L.T("przed chwilą") : d.TotalHours < 1 ? L.F("{0} min temu", (int)d.TotalMinutes)
                : d.TotalDays < 1 ? L.F("{0} h temu", (int)d.TotalHours) : t.ToString("ddd d MMM HH:mm", Pl);
        }
        TextBlock Text(string s, string brush = "Fg", double size = 12, FontWeight? weight = null) => new()
        {
            Text = s, Foreground = Res(brush), FontSize = size, FontWeight = weight ?? FontWeights.Normal, TextWrapping = TextWrapping.Wrap,
        };
        void Section(string title)
        {
            var t = Text(title.ToUpper(L.Culture), "FgFaint", 10, FontWeights.SemiBold);
            t.Margin = new Thickness(0, 12, 0, 4);
            root.Children.Add(t);
        }
        Grid? pairs = null;
        void Pair(string label, string value, string valueBrush = "Fg")
        {
            if (pairs == null)
            {
                pairs = new Grid();
                pairs.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                pairs.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                root.Children.Add(pairs);
            }
            int row = pairs.RowDefinitions.Count;
            pairs.RowDefinitions.Add(new RowDefinition());
            var l = Text(label, "FgDim");
            l.Margin = new Thickness(0, 1, 14, 1);
            var v = Text(value, valueBrush);
            v.Margin = new Thickness(0, 1, 0, 1);
            Grid.SetRow(l, row); Grid.SetRow(v, row); Grid.SetColumn(v, 1);
            pairs.Children.Add(l); pairs.Children.Add(v);
        }
        void EndPairs() => pairs = null;

        // ----- the state -----
        bool red = level == SyncIndicator.Level.Error || (error && st.Offline == null);
        bool amber = !red && (level == SyncIndicator.Level.Waiting || st.Offline != null);
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(new System.Windows.Shapes.Ellipse
        {
            Width = 9, Height = 9, Margin = new Thickness(0, 1, 8, 0), VerticalAlignment = VerticalAlignment.Center,
            Fill = B(red ? TipRed : amber ? TipAmber : TaskMarks.DoneGreen),
        });
        head.Children.Add(Text(red ? L.T("Problem z zapisem / synchronizacją") : amber ? L.T("Synchronizacja czeka") : L.T("Zapisano i zsynchronizowano"),
            "Fg", 13.5, FontWeights.SemiBold));
        root.Children.Add(head);

        // ----- what needs attention, most important first -----
        var warnings = new List<(string Text, bool Red)>();
        if (st.LastError != null) warnings.Add((st.LastError, true));
        if (DriveCheck.For(st.Folder) is { } drive) warnings.Add((drive.Warning, false));
        if (st.Offline != null) warnings.Add((L.F("Czekam na folder {0} – do tego czasu tablica pracuje na kopii z tego komputera; zmiany trafią do folderu, gdy się pojawi.", st.Offline), false));
        foreach (var d in st.DeviceSyncs)
        {
            if (d.Problem != null) warnings.Add((d.Computer + ": " + d.Problem, false));
            if (SyncIndicator.Silent(d, DateTime.Now) && d.FileTime is { } ft)
                warnings.Add((d.Computer + ": " + L.F("nic tu nie zapisał od {0} dni – sprawdź na nim folder konta (Ustawienia → Konta), może zapisuje gdzie indziej", (int)(DateTime.Now - ft).TotalDays), false));
        }
        if (st.ClockAhead != null) warnings.Add((L.T("zegar innego komputera spieszy się"), false));
        foreach (var (text, isRed) in warnings)
        {
            var c = isRed ? TipRed : TipAmber;
            var box = new Border
            {
                Background = B(Color.FromArgb(0x24, c.R, c.G, c.B)), BorderBrush = B(c), BorderThickness = new Thickness(3, 0, 0, 0),
                CornerRadius = new CornerRadius(4), Padding = new Thickness(9, 6, 9, 6), Margin = new Thickness(0, 8, 0, 0),
            };
            var tb = Text("⚠  " + text, "Fg", 12);
            box.Child = tb;
            root.Children.Add(box);
        }

        // ----- where the data lives -----
        Section(L.T("Folder"));
        Pair(L.T("Konto"), App.AccountName(S.Layer));
        Pair(L.T("Ścieżka"), st.Folder ?? "—");
        if (DriveCheck.AccountOf(st.Folder ?? "") is { } who) Pair(L.T("Dysk"), who);
        else if (SettingsStore.DriveLabel(st.Folder ?? "") is { Length: > 0 } label) Pair(L.T("Dysk"), label);
        Pair(L.T("Zadania"), L.F("{0} (w archiwum {1})", st.Data.Tasks.Count(t => !t.Archived), st.Data.Tasks.Count(t => t.Archived)));
        EndPairs();

        // ----- the computers: when each wrote, when its changes came in -----
        var devices = st.Devices();
        if (devices.Count > 0)
        {
            Section(L.T("Komputery"));
            var merged = st.DeviceSyncs.ToDictionary(d => d.Computer, StringComparer.OrdinalIgnoreCase);
            foreach (var (computer, written) in devices)
            {
                bool me = computer == BoardStore.Machine;
                var line = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 1, 0, 1) };
                line.Inlines.Add(new System.Windows.Documents.Run(computer) { FontWeight = FontWeights.SemiBold, Foreground = Res("Fg") });
                if (me) line.Inlines.Add(new System.Windows.Documents.Run("  " + L.T("ten")) { Foreground = Res("AccentBrush"), FontSize = 10.5 });
                bool silent = DateTime.Now - written > SyncIndicator.SilentAfter;
                line.Inlines.Add(new System.Windows.Documents.Run("   " + L.F("zapisał {0}", Ago(written)))
                    { Foreground = silent && !me ? B(TipAmber) : Res("FgDim") });
                if (!me && merged.TryGetValue(computer, out var ds) && (ds.Merged ?? ds.Read) is { } m)
                    line.Inlines.Add(new System.Windows.Documents.Run("  ·  " + L.F("scalono {0}", T(m)) + (ds.Changes != null ? " (" + ds.Changes + ")" : ""))
                        { Foreground = Res("FgDim") });
                root.Children.Add(line);
            }
        }

        // ----- the last moments -----
        Section(L.T("Ostatnio"));
        Pair(L.T("Zapisano"), T(st.LastSaved));
        Pair(L.T("Sprawdzono folder"), T(st.LastCheck));
        Pair(L.T("Zmiany z innego komputera"), T(st.LastExternalChange));
        if (st.Conflicts.Count > 0)
            Pair(L.T("Konflikty"), L.F("{0} – obie wersje zachowane, ostatni {1}", st.Conflicts.Count, T(st.Conflicts[^1].At)), "FgDim");
        EndPairs();

        if (notion.Configured)
        {
            Section("Notion");
            var n = Text(notion.LastResult ?? "—", notion.LastResult?.Contains(L.T("błąd")) == true ? "Fg" : "FgDim");
            root.Children.Add(n);
        }

        var foot = Text(L.T("Klik: synchronizuj teraz  ·  prawy przycisk: stan synchronizacji (Ustawienia → Konta)"), "FgFaint", 10.5);
        foot.Margin = new Thickness(0, 12, 0, 0);
        root.Children.Add(foot);
        return root;
    }
}
