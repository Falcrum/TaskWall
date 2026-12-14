using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Windows.Media.Imaging;

namespace TaskWall;

/// <summary>
/// Developer switches (not needed for normal use):
///   --data &lt;folder&gt;     use this data folder for this run only
///   --topmost            keep windows above everything (for screenshots)
///   --open settings | --open import=&lt;file&gt;
///   --open notes | notes-numbers | notes-browser (the list of all notes) | notes-type --keys "…" (typed into the notes,
///                        result in &lt;data&gt;\notes-type.txt – see NotesEditor.DevType)
///   --shot &lt;dir&gt; [--exit] capture every app window to PNG after start-up
/// </summary>
static class Dev
{
    static readonly string[] Args = Environment.GetCommandLineArgs();

    public static string? Arg(string name)
    {
        int i = Array.IndexOf(Args, name);
        return i >= 0 && i + 1 < Args.Length ? Args[i + 1] : null;
    }

    public static bool Has(string name) => Args.Contains(name);

    public static void AfterStartup()
    {
        if (Arg("--ics") is { } ics)
            CalendarService.AddTestEvents(Ics.Parse(File.ReadAllText(ics), "Test", "events", DateTime.Today.AddYears(-1), DateTime.Today.AddYears(1)));

        var open = Arg("--open");
        if (open == "settings") App.Instance.ShowSettings();
        else if (open?.StartsWith("settings:") == true && int.TryParse(open["settings:".Length..].Split('@')[0], out var sec))
        {
            // settings:4@600 – the section open and scrolled 600 px down (screenshots of a long section)
            double down = open.Contains('@') && double.TryParse(open[(open.IndexOf('@') + 1)..], out var dv) ? dv : 0;
            App.Instance.ShowSettings();
            App.Current.Dispatcher.BeginInvoke(() =>
            {
                var sw = App.Current.Windows.OfType<SettingsWindow>().FirstOrDefault();
                sw?.OpenSection(sec);
                if (down > 0) App.Current.Dispatcher.BeginInvoke(() => sw?.Scroller.ScrollToVerticalOffset(down), DispatcherPriority.ApplicationIdle);
            }, DispatcherPriority.ApplicationIdle);
        }
        else if (open?.StartsWith("settings-search=") == true)
        {
            // settings-search=wzor – the settings window with that text typed into its search field
            App.Instance.ShowSettings();
            App.Current.Dispatcher.BeginInvoke(() => App.Current.Windows.OfType<SettingsWindow>().FirstOrDefault()?.SetSearch(open["settings-search=".Length..]), DispatcherPriority.ApplicationIdle);
        }
        else if (open == "archive") App.Current.Dispatcher.BeginInvoke(() => App.Board?.ShowArchive(), DispatcherPriority.ApplicationIdle);
        else if (open == "private") App.Instance.SwitchLayer("private");
        else if (open == "add") App.Current.Dispatcher.BeginInvoke(() => App.Board?.QuickAdd(), DispatcherPriority.ApplicationIdle);
        else if (open == "today") App.Current.Dispatcher.BeginInvoke(() => App.Instance.ToggleToday(), DispatcherPriority.ApplicationIdle);
        else if (open == "month") App.Current.Dispatcher.BeginInvoke(() => App.Board?.ShowMonth(), DispatcherPriority.ApplicationIdle);
        else if (open?.StartsWith("search=") == true) App.Current.Dispatcher.BeginInvoke(() => App.Board?.ShowSearch(open["search=".Length..]), DispatcherPriority.ApplicationIdle);
        else if (open == "year") App.Board?.ShowYear();
        else if (open == "cycle") { int step = 0; var ct = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) }; ct.Tick += (_, _) => { if (step++ >= 8) { ct.Stop(); return; } if (step % 2 == 1) { if (step % 4 == 1) App.Board?.ShowMonth(); else App.Board?.ShowYear(); } else App.Board?.ShowDay(); }; ct.Start(); } // with --perf: month, day, year, day … in turn
        else if (open == "meeting") App.Current.Dispatcher.BeginInvoke(() => AlarmWindow.Edit(App.Store, null, DateTime.Today, meeting: true, title: "Sprint planning"), DispatcherPriority.ApplicationIdle);
        else if (open == "help") App.Current.Dispatcher.BeginInvoke(HelpWindow.ShowHelp, DispatcherPriority.ApplicationIdle);
        else if (open == "day") App.Current.Dispatcher.BeginInvoke(() => App.Board?.ShowDay(), DispatcherPriority.ApplicationIdle);
        else if (open is "notes" or "notes-numbers") App.Current.Dispatcher.BeginInvoke(() => App.Board?.DevNotes(
            "## Lista\n1. Test\n   1. Text\n   2. Text\n2. Test2\n   1. Text\n      1. Głębiej\n3. Test3\n- [ ] Test\n  - [x] Text\n    - [ ] Głębiej\n- [ ] Test2\n\n- Test\n  - Text\n    - Głębiej\n      - Najgłębiej\n- Test2\n\nZwykły **tekst** z `kodem` i [linkiem](https://example.com).",
            open == "notes-numbers"), DispatcherPriority.ApplicationIdle);
        else if (open == "notes-type") // the day view, then --keys typed into its notes (WPF's input events, see NotesEditor.DevType): <data>\notes-type.txt
            App.Current.Dispatcher.BeginInvoke(() =>
            {
                App.Board?.ShowDay();
                var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                t.Tick += (_, _) =>
                {
                    t.Stop();
                    var result = NotesEditor.DevType(Arg("--keys") ?? "");
                    if (Arg("--data") is { } dir) File.WriteAllText(Path.Combine(dir, "notes-type.txt"), result);
                };
                t.Start();
            }, DispatcherPriority.ApplicationIdle);
        else if (open == "notes-browser") // the day view with the list of all notes open (a dev data folder without notes gets a few)
            App.Current.Dispatcher.BeginInvoke(() =>
            {
                if (Arg("--data") != null && (App.Store.Data.Notes ?? new()).Count == 0)
                {
                    App.Store.SetNote(Days.Key(DateTime.Today), "# Plan dnia\n- [x] Przegląd PR\n- [ ] Spotkanie z zespołem\n\nPamiętać o **raporcie**.");
                    App.Store.SetNote(Days.Key(DateTime.Today.AddDays(-1)), "Retro sprintu\n1. Co poszło dobrze\n2. Co poprawić\n   1. Szybsze review");
                    App.Store.SetNote(Days.Key(DateTime.Today.AddDays(-6)), "## Zakupy\n- mleko\n- chleb\n- kawa ziarnista");
                    App.Store.SetNote(Days.Key(DateTime.Today.AddDays(-40)), "Pomysły na **prezenty** dla rodziny: książka, gra planszowa, `kubek`.");
                }
                App.Board?.ShowDay();
                var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
                t.Tick += (_, _) => { t.Stop(); NotesEditor.DevBrowser(); };
                t.Start();
            }, DispatcherPriority.ApplicationIdle);
        else if (open == "repeat-mark") App.Current.Dispatcher.BeginInvoke(() => RepeatWindow.ForMark(App.Store, null, DateTime.Today, "HO"), DispatcherPriority.ApplicationIdle);
        else if (open == "alarm") App.Current.Dispatcher.BeginInvoke(() => AlarmWindow.Edit(App.Store, null, DateTime.Today.AddDays(1)), DispatcherPriority.ApplicationIdle);
        else if (open == "ring-soon") // a real alarm for the next full minute (goes through the timer)
            App.Current.Dispatcher.BeginInvoke(() =>
            {
                var at = DateTime.Now.AddMinutes(1);
                App.Store.AddAlarm(new Alarm { Text = "Test alarmu", Day = at.ToString("yyyy-MM-dd"), Time = at.ToString("HH:mm") });
                AlarmService.Reschedule();
            }, DispatcherPriority.ApplicationIdle);
        else if (open == "ring")App.Current.Dispatcher.BeginInvoke(() => AlarmToast.Ring(new Alarm { Text = "Telefon do Ani w sprawie budżetu", Day = DateTime.Today.ToString("yyyy-MM-dd"), Time = DateTime.Now.ToString("HH:mm") }, App.Settings.Layer, DateTime.Now.AddMinutes(-7)), DispatcherPriority.ApplicationIdle);
        else if (open == "menu") { var mt = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) }; mt.Tick += (_, _) => { mt.Stop(); App.Board?.DevOpenMenu?.Invoke(); }; mt.Start(); }
        else if (open == "report-month") App.Current.Dispatcher.BeginInvoke(() => App.Board?.ShowReport(DateTime.Today, month: true), DispatcherPriority.ApplicationIdle);
        else if (open == "summary") App.Current.Dispatcher.BeginInvoke(() => App.Board?.ShowReport(DateTime.Today, month: false), DispatcherPriority.ApplicationIdle);
        else if (open == "expand") App.Current.Dispatcher.BeginInvoke(() => App.Board?.DevExpandAll(), DispatcherPriority.ApplicationIdle);
        else if (open == "hang") { var ht = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) }; ht.Tick += (_, _) => { ht.Stop(); using var w = Watchdog.Step("a test hang (--open hang)"); System.Threading.Thread.Sleep(3500); }; ht.Start(); } // the watchdog notices it
        else if (open == "hang-op") { var ht = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) }; ht.Tick += (_, _) => { ht.Stop(); System.Threading.Thread.Sleep(3500); }; ht.Start(); } // a hang outside the named steps: the watchdog names the timer
        else if (open == "timeline") App.Current.Dispatcher.BeginInvoke(() => App.Board?.ShowTimeline(), DispatcherPriority.ApplicationIdle);
        else if (open == "sync-tip") { var st = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) }; st.Tick += (_, _) => { st.Stop(); App.Board?.DevSyncTip(); }; st.Start(); }
        else if (open == "drawer") App.Current.Dispatcher.BeginInvoke(() => App.Board?.RevealBacklog(), DispatcherPriority.ApplicationIdle);
        else if (open?.StartsWith("palette") == true) App.Current.Dispatcher.BeginInvoke(() => App.Board?.DevPalette(open.Length > 8 ? open[8..] : ""), DispatcherPriority.ApplicationIdle);
        else if (open == "dock-hover") { var dt = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) }; dt.Tick += (_, _) => { dt.Stop(); App.Bar?.DevHover(); }; dt.Start(); }
        else if (open == "dock-preview") { var dp = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) }; dp.Tick += (_, _) => { dp.Stop(); App.Bar?.DevPreview(); }; dp.Start(); }
        else if (open == "indicators") App.Current.Dispatcher.BeginInvoke(() => { var outs = Volume.Outputs(); Log.Error($"dev outputs (can switch: {Volume.CanSwitch()}): {outs.Devices.Count}, default {outs.Devices.FirstOrDefault(d => d.Id == outs.Default)?.Name}: " + string.Join(" | ", outs.Devices.Select(d => d.Name))); var n = Network.Read(); Log.Error($"dev indicators: volume {Volume.Level:0.00} muted {Volume.Muted} device \"{Volume.DeviceName}\"; network {n.Kind} internet {n.Internet} signal {n.Signal} speed {n.SpeedBps}"); }, DispatcherPriority.ApplicationIdle);
        else if (open == "badges") { AppBadges.Start(); var bt = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) }; bt.Tick += (_, _) => { bt.Stop(); Log.Error("dev badges: " + AppBadges.Dump()); }; bt.Start(); }
        else if (open == "stack") { var st = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) }; st.Tick += (_, _) => { st.Stop(); App.Bar?.DevStack(); }; st.Start(); }
        else if (open?.StartsWith("search:") == true) { var words = open["search:".Length..]; var sr = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) }; sr.Tick += (_, _) => { sr.Stop(); App.Bar?.DevSearch(words); }; sr.Start(); }
        else if (open == "panels") { var pt = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) }; pt.Tick += (_, _) => { pt.Stop(); App.Bar?.DevPanels(); }; pt.Start(); }
        else if (open == "tray") { var tt = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) }; tt.Tick += (_, _) => { tt.Stop(); App.Bar?.OpenTrayOverflow(); }; tt.Start(); } // the full-width bar's tray chevron
        else if (open == "calendar") App.Current.Dispatcher.BeginInvoke(() => App.ActiveCalendar?.Toggle(true), DispatcherPriority.ApplicationIdle);
        else if (open?.StartsWith("import=") == true)
            App.Current.Dispatcher.BeginInvoke(() => App.Instance.ImportNotion(open["import=".Length..]));

        var shotDir = Arg("--shot");
        if (shotDir == null) return;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(double.TryParse(Arg("--shot-delay"), out var sd) ? sd : 2.5) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Directory.CreateDirectory(shotDir);
            int n = 0;
            // open menus / pop-ups of this app only (never the whole screen)
            foreach (var src in PresentationSource.CurrentSources.OfType<HwndSource>().Where(s => s.RootVisual is FrameworkElement { Parent: System.Windows.Controls.Primitives.Popup } || s.RootVisual?.GetType().Name == "PopupRoot"))
                if (GetWindowRect(src.Handle, out var pr) && pr.Right - pr.Left > 2) SaveScreen(pr.Left, pr.Top, pr.Right - pr.Left, pr.Bottom - pr.Top, Path.Combine(shotDir, $"0-popup-{++n}.png"));
            foreach (Window w in Application.Current.Windows)
            {
                if (!w.IsVisible) continue;
                var hwnd = new WindowInteropHelper(w).Handle;
                if (!GetWindowRect(hwnd, out var r) || r.Right - r.Left < 2) continue;
                SaveScreen(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, Path.Combine(shotDir, $"{++n}-{w.GetType().Name}.png"));
            }
            if (Has("--exit")) Application.Current.Shutdown();
        };
        timer.Start();
    }

    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int rop);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);

    static void SaveScreen(int x, int y, int w, int h, string file)
    {
        var screen = GetDC(IntPtr.Zero);
        var mem = CreateCompatibleDC(screen);
        var bmp = CreateCompatibleBitmap(screen, w, h);
        var old = SelectObject(mem, bmp);
        BitBlt(mem, 0, 0, w, h, screen, x, y, 0x00CC0020 /* SRCCOPY */);
        SelectObject(mem, old);
        var src = Imaging.CreateBitmapSourceFromHBitmap(bmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(src));
        using (var fs = File.Create(file)) enc.Save(fs);
        DeleteObject(bmp);
        DeleteDC(mem);
        ReleaseDC(IntPtr.Zero, screen);
    }

    static bool Do(Action a) { a(); return true; }

    /// <summary>--selftest &lt;file&gt;: exercises the data layer in a temp folder and writes PASS/FAIL lines.</summary>
    public static void SelfTest(string outFile)
    {
        var log = new System.Collections.Generic.List<string>();
        void Check(string name, bool ok, string? got = null) => log.Add($"{(ok ? "PASS" : "FAIL")}  {name}" + (ok || got == null ? "" : $"   (got: {got})"));
        // the tests write and delete files in the --data folder: never in real data (a cloud folder) or without --data
        if (Arg("--data") is not { } testData || SettingsStore.IsOnGoogleDrive(Path.GetFullPath(testData)))
        {
            File.WriteAllText(outFile, "REFUSED  the self-test runs only with --data pointing at a local test folder (e.g. .dev\\data)");
            return;
        }
        var dir = Path.Combine(Path.GetTempPath(), "deskwall-selftest-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            // day marks: newer wins
            var a = new BoardData(); a.Days["2026-10-06"] = new DayInfo { Mark = "HO", Modified = new DateTime(2026, 1, 1) };
            var b = new BoardData(); b.Days["2026-10-06"] = new DayInfo { Mark = "BŚU", Modified = new DateTime(2026, 1, 2) };
            Check("day marks merge (newer wins)", BoardStore.Merge(a, b).Days["2026-10-06"].Mark == "BŚU" && BoardStore.Merge(b, a).Days["2026-10-06"].Mark == "BŚU");
            {
                // a Notion page placed by hand on one PC (12:00–17:30), imported later on another that had never seen it (backlog):
                // the hand placement wins both ways, the later import's Notion status stays; also for copies made before the fix
                DateTime T(int h, int m) => new(2026, 12, 14, h, m, 0, DateTimeKind.Utc);
                TaskItem Make(DateTime created, string? day, string? time, string? end, string status, DateTime stamp, bool fixedImport)
                {
                    var t = new TaskItem { Id = "notion-x", Text = "Fog", NotionId = "x", Status = status, Day = day, Time = time, End = end, Created = created, Modified = stamp };
                    t.Sync = new TaskSync { At = TaskParts.Keys.ToDictionary(k => k, _ => stamp) };
                    t.Sync.At["*"] = stamp;
                    if (fixedImport) t.StampAsImported("notion");
                    return t;
                }
                var work = Make(T(9, 35), "2026-12-14", "12:00", "17:30", "Do zrobienia", T(12, 18), false);
                foreach (bool fixedImport in new[] { false, true })
                {
                    var home = Make(T(17, 25), null, null, null, "W toku", T(17, 25), fixedImport);
                    var m1 = TaskParts.Merge(work, home, home, out _); var m2 = TaskParts.Merge(home, work, home, out _);
                    Check($"a later Notion import yields to a hand placement elsewhere ({(fixedImport ? "stamped as imported" : "older copy")})",
                        m1.Day == "2026-12-14" && m1.Time == "12:00" && m1.End == "17:30" && m1.Status == "W toku" && m2.Time == "12:00" && m2.Status == "W toku",
                        $"{m1.Day} {m1.Time}-{m1.End} {m1.Status} / {m2.Time} {m2.Status}");
                }
            }
            // the week's lanes: the screenshot case – a task Mon–Wed, two Wed–Fri, one Tue–Fri; on Thursday the Mon–Wed
            // lane is free for the day's own tasks; a lane only for 2+ days; done folds only on the day it was finished
            var wk = new[] { "26", "27", "28", "29", "30" }.Select(d => "2026-10-" + d).ToArray();
            var laneMap = DayLayout.Lanes(new[]
            {
                new DayLayout.Span("long", wk[1..5], 0), new DayLayout.Span("blood", wk[0..3], 1),
                new DayLayout.Span("woda", wk[2..5], 2), new DayLayout.Span("wodospady", wk[2..5], 3), new DayLayout.Span("one", wk[3..4], 4),
            });
            var thursday = new[] { "long", "woda", "wodospady" }.Select(id => laneMap[id]);
            var doneOnWed = new TaskItem { Day = wk[2], Done = true, WorkedDays = new() { wk[0], wk[1] } };
            Check("lanes: one line per multi-day task across the week, a free lane where one ended, none for a single day; folding only on the day it was done",
                laneMap.Count == 4 && laneMap["long"] == 0 && laneMap["blood"] == 1 && laneMap.Values.Distinct().Count() == 4
                && DayLayout.FreeLanes(thursday).SequenceEqual(new[] { 1 }) && DayLayout.FreeLanes(new[] { 0, 1 }).Count == 0 && DayLayout.FreeLanes(Array.Empty<int>()).Count == 0
                && DayLayout.Folds(doneOnWed, wk[2], true) && !DayLayout.Folds(doneOnWed, wk[1], true) && !DayLayout.Folds(doneOnWed, wk[2], false),
                string.Join(",", laneMap.Select(kv => kv.Key + "=" + kv.Value)));
            // hold: on top of the state (review stays under it), carried on to the next working day as held days, counted
            // apart in the cycle, a click releases it back to review; Notion's "On hold" / "Blocked" mean it
            var held = new TaskItem { Text = "h", Day = "2026-10-05", Started = true, Review = true, Hold = true };
            held.NoteState("2026-10-05");
            held.Stretch(new DateTime(2026, 10, 7), d => true);
            var heldCycle = new TaskItem { Text = "c", Day = "2026-10-08", Done = true, Started = true, WorkedDays = new() { "2026-10-05", "2026-10-06", "2026-10-07" },
                DayStates = new() { ["2026-10-05"] = "started", ["2026-10-06"] = "hold", ["2026-10-07"] = "hold", ["2026-10-08"] = "done" } };
            var hc = Insights.Cycles(new[] { heldCycle }, new DateTime(2026, 10, 5), new DateTime(2026, 10, 11));
            Check("hold: a state on top of review (released back to review), carried on as held days, counted apart, Notion's On hold / Blocked",
                held.State == "hold" && held.WorkState == "review" && BoardWindow.NextState(held) == BoardWindow.TaskState.Review
                && held.Day == "2026-10-07" && held.DayStates!["2026-10-05"] == "hold" && held.DayStates["2026-10-06"] == "hold"
                && Insights.DaysOnHold(held) == 3 && Insights.DaysInState(held) == 0
                && hc.Count == 1 && hc[0].Hold == 2 && hc[0].Started == 2 /* its first day and the day it was finished */
                && NotionSync.LooksOnHold("On hold") && NotionSync.LooksOnHold("Blocked") && NotionSync.LooksOnHold("Wstrzymane") && !NotionSync.LooksOnHold("In progress") && !NotionSync.LooksOnHold("Householding"),
                $"{held.State} {held.Day} {string.Join(",", held.DayStates ?? new())} {Insights.DaysOnHold(held)} {(hc.Count > 0 ? hc[0].ToString() : "")}");
            // the history: days in one state, a finished task's way through the states, measured time against the estimate
            var stuckT = new TaskItem { Text = "x", Day = "2026-10-08", Started = true, Review = true, WorkedDays = new() { "2026-10-05", "2026-10-06", "2026-10-07" },
                DayStates = new() { ["2026-10-05"] = "started", ["2026-10-06"] = "review", ["2026-10-07"] = "review" } };
            var cycT = new TaskItem { Text = "y #art", NotionSource = "P", Day = "2026-10-07", Done = true, Started = true, Review = true, WorkedDays = new() { "2026-10-05", "2026-10-06" },
                DayStates = new() { ["2026-10-05"] = "started", ["2026-10-06"] = "review", ["2026-10-07"] = "done" } };
            var cycles = Insights.Cycles(new[] { stuckT, cycT }, new DateTime(2026, 10, 5), new DateTime(2026, 10, 11));
            var shaders = Enumerable.Range(0, 3).Select(i => new TaskItem { Text = $"[Shader] s{i}", Done = true, Estimate = 2, TrackedMinutes = 168 }).ToList();
            var ratios = Insights.EstimateRatios(shaders.Append(new TaskItem { Text = "[Art] z", Done = true, Estimate = 1, TrackedMinutes = 60 }));
            Check("insights: 3 days in review = stuck; a finished task's days per state; #shader takes 1.4× its estimate (a category with 1 task: none)",
                Insights.DaysInState(stuckT) == 3 && Insights.IsStuck(stuckT) && cycles.Count == 1 && cycles[0] is { Days: 3, Started: 1, Review: 2, Tests: 0 }
                && ratios.Count == 1 && ratios[0].Tag == "SHADER" && Math.Abs(ratios[0].Factor - 1.4) < 0.001,
                $"{Insights.DaysInState(stuckT)} {cycles.Count} {(cycles.Count > 0 ? cycles[0].ToString() : "")} {ratios.Count}");
            // one computer marks the day, the other drags its working hours (each later than the other's file): both stay
            var da = new BoardData(); da.Days["2026-10-07"] = new DayInfo { Mark = "HO", Modified = new DateTime(2026, 1, 3), MarkAt = new DateTime(2026, 1, 3), HoursAt = new DateTime(2026, 1, 1), OvertimeAt = new DateTime(2026, 1, 1) };
            var db = new BoardData(); db.Days["2026-10-07"] = new DayInfo { WorkStart = "10:00", WorkEnd = "18:00", Modified = new DateTime(2026, 1, 2), MarkAt = new DateTime(2026, 1, 1), HoursAt = new DateTime(2026, 1, 2), OvertimeAt = new DateTime(2026, 1, 1) };
            var dm1 = BoardStore.Merge(da, db).Days["2026-10-07"]; var dm2 = BoardStore.Merge(db, da).Days["2026-10-07"];
            Check("day merge per part: a mark from one computer and working hours from the other both stay",
                dm1.Mark == "HO" && dm1.WorkStart == "10:00" && dm2.Mark == "HO" && dm2.WorkEnd == "18:00", $"{dm1.Mark} {dm1.WorkStart} / {dm2.Mark} {dm2.WorkStart}");

            var store = new BoardStore();
            store.Open(dir);
            var t = new TaskItem { Text = "test", Day = "2026-10-07" };
            store.Add(t);
            var remoteOld = BoardStore.Merge(new BoardData(), store.Data); // other PC still has the task

            // archive + restore
            store.Archive(t);
            Check("archived task stays stored but hidden", store.Data.Tasks.Count == 1 && store.Data.Tasks[0].Archived);
            store.Unarchive(t);
            Check("unarchive brings task back", !store.Data.Tasks[0].Archived);
            Check("other PC still holding the task keeps one copy", BoardStore.Merge(store.Data, remoteOld).Tasks.Count == 1);

            // legacy trash (v1-v3) becomes archived tasks
            var legacy = new BoardData { Trash = new() { new TrashEntry { Task = new TaskItem { Id = "old1", Text = "z kosza" }, Deleted = DateTime.UtcNow.AddDays(-1) } } };
            legacy.Deleted["old1"] = DateTime.UtcNow.AddDays(-1);
            File.WriteAllText(Path.Combine(dir, "board-legacy.json"), System.Text.Json.JsonSerializer.Serialize(legacy, Json.Options));
            var legacyStore = new BoardStore();
            legacyStore.Open(dir); // conflict-copy merge path reads + migrates it
            Check("legacy trash migrated to archive", legacyStore.Data.Tasks.Any(x => x.Id == "old1" && x.Archived));
            legacyStore.Data.Tasks.RemoveAll(x => x.Id == "old1");

            // recurring series
            var rule = new RecurringRule { Text = "Planowanie sprintu", Pattern = "weekly", Start = "2026-10-05" };
            store.AddRule(rule);
            Check("weekly rule occurs on Mondays only", rule.Occurs(new DateTime(2026, 10, 12)) && !rule.Occurs(new DateTime(2026, 10, 13)) && !rule.Occurs(new DateTime(2026, 9, 28)));
            var v = store.VirtualTasks(new DateTime(2026, 10, 12)).ToList();
            Check("virtual occurrence generated", v.Count == 1 && v[0].IsVirtual && v[0].Text == "Planowanie sprintu");
            var real = store.Materialize(v[0]);
            real.Done = true;
            Check("materialized occurrence replaces the virtual one", !store.VirtualTasks(new DateTime(2026, 10, 12)).Any() && store.Data.Tasks.Contains(real));
            real.Day = "2026-10-13"; // moved to Tuesday: Monday must not get a second copy
            Check("moved occurrence does not reappear", !store.VirtualTasks(new DateTime(2026, 10, 12)).Any());
            rule.Skips.Add("2026-10-19");
            Check("skipped occurrence hidden", !store.VirtualTasks(new DateTime(2026, 10, 19)).Any() && store.VirtualTasks(new DateTime(2026, 10, 26)).Any());
            var wd = new RecurringRule { Pattern = "weekdays", Start = "2026-10-01" };
            var mo = new RecurringRule { Pattern = "monthly", Start = "2026-01-31" };
            var bi = new RecurringRule { Pattern = "biweekly", Start = "2026-10-05" };
            Check("weekdays / monthly (31 → 28 Feb) / biweekly",
                wd.Occurs(new DateTime(2026, 10, 9)) && !wd.Occurs(new DateTime(2026, 10, 10))
                && mo.Occurs(new DateTime(2026, 2, 28)) && mo.Occurs(new DateTime(2026, 3, 31))
                && bi.Occurs(new DateTime(2026, 10, 19)) && !bi.Occurs(new DateTime(2026, 10, 12)));
            var rA = new BoardData { Rules = { new RecurringRule { Id = "r", Text = "A", Modified = new DateTime(2026, 1, 1) } } };
            var rB = new BoardData { Rules = { new RecurringRule { Id = "r", Text = "B", Modified = new DateTime(2026, 1, 2) } } };
            Check("rules merge (newer wins)", BoardStore.Merge(rA, rB).Rules.Single().Text == "B");
            store.Data.Rules.Clear();
            store.Data.Tasks.RemoveAll(x => x.RuleId != null);

            // review fixes
            var live = new TaskItem { Id = "L", Text = "lokalne", Modified = new DateTime(2026, 1, 1) };
            var mine = new BoardData { Tasks = { live } };
            var theirs = new BoardData { Tasks = { new TaskItem { Id = "L", Text = "zdalne", Modified = new DateTime(2026, 1, 2) } } };
            var mergedLive = BoardStore.Merge(mine, theirs);
            Check("merge keeps the local instance (UI references stay valid)", ReferenceEquals(mergedLive.Tasks.Single(), live) && live.Text == "zdalne");
            var occRule = new RecurringRule { Text = "Standup", Pattern = "daily", Start = "2026-10-01" };
            store.AddRule(occRule);
            var occ = store.Materialize(store.VirtualTasks(new DateTime(2026, 10, 2)).Single());
            Check("materialized id is deterministic", occ.Id == $"r:{occRule.Id}:2026-10-02");
            store.Remove(occ);
            Check("deleting an occurrence does not bring the virtual one back", !store.VirtualTasks(new DateTime(2026, 10, 2)).Any());
            store.Data.Rules.Clear();
            File.WriteAllText(Path.Combine(dir, "board — kopia.json"), "{\"Tasks\":[{\"Id\":\"zzz\",\"Text\":\"kopia\"}]}");
            var copyStore = new BoardStore();
            copyStore.Open(dir);
            Check("a user's own 'board — kopia.json' is not treated as a conflict copy", File.Exists(Path.Combine(dir, "board — kopia.json")) && !copyStore.Data.Tasks.Any(x => x.Id == "zzz"));
            var stamp = DateTime.UtcNow.AddMinutes(5); // another PC's clock is ahead
            var skewed = new TaskItem { Modified = stamp };
            skewed.Touch();
            Check("timestamps never go backwards (clock skew)", skewed.Modified > stamp);
            var lastWorkday = "BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nUID:x\r\nDTSTART:20261030T090000Z\r\nDTEND:20261030T093000Z\r\nRRULE:FREQ=MONTHLY;BYDAY=MO,TU,WE,TH,FR;BYSETPOS=-1;COUNT=3\r\n"
                            + "SUMMARY:Raport\r\nBEGIN:VALARM\r\nACTION:DISPLAY\r\nSUMMARY:alarm\r\nDURATION:PT15M\r\nEND:VALARM\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n";
            var lw = Ics.Parse(lastWorkday, "t", "events", new DateTime(2026, 1, 1), new DateTime(2027, 12, 31)).OrderBy(e => e.Start).ToList();
            Check("iCal: BYSETPOS=-1 (last working day) + VALARM ignored",
                lw.Count == 3 && lw.All(e => e.Title == "Raport") && lw[1].Start.Date == new DateTime(2026, 11, 30) && lw[2].Start.Date == new DateTime(2026, 12, 31));
            Check("hours: 1:30", NotionImport.ParseHours("1:30") == 1.5);
            foreach (var (pname, pok) in PaletteSearch.SelfTest()) Check(pname, pok); // the command palette's matching

            // smart add (Wednesday 7 Oct 2026 as "today")
            var wed = new DateTime(2026, 10, 7);
            var cats = Category.DefaultsFor("work");
            var sa = SmartAdd.Parse("jutro Review enviro #art 2h", cats, wed);
            Check("smart add: jutro + #art + 2h", sa.Day == wed.AddDays(1) && sa.Text == "[ART] Review enviro" && sa.Estimate == 2);
            var sb = SmartAdd.Parse("Build na piątek pt", cats, wed);
            Check("smart add: weekday at the end, not in the middle", sb.Day == new DateTime(2026, 10, 9) && sb.Text == "Build na piątek");
            var sc = SmartAdd.Parse("12.10 Sprint planning 1,5h #meeting", cats, wed);
            Check("smart add: date dd.MM + 1,5h + existing category spelling", sc.Day == new DateTime(2026, 10, 12) && sc.Estimate == 1.5 && sc.Text == "[Meeting] Sprint planning");
            var sd = SmartAdd.Parse("za 3 dni oddać raport 30 min", cats, wed);
            Check("smart add: za 3 dni + 30 min", sd.Day == wed.AddDays(3) && sd.Estimate == 0.5 && sd.Text == "oddać raport");
            var se = SmartAdd.Parse("jutro", cats, wed);
            Check("smart add: a lone date word stays a task", se.Day == null && se.Text == "jutro");
            var sf = SmartAdd.Parse("Review enviro on fri 2 hours #art", cats, wed);
            Check("smart add (en): on fri + 2 hours + #art", sf.Day == new DateTime(2026, 10, 9) && sf.Estimate == 2 && sf.Text == "[ART] Review enviro");
            var sg = SmartAdd.Parse("in 3 days send report 30 mins", cats, wed);
            var sh = SmartAdd.Parse("next week planning", cats, wed);
            Check("smart add (en): in 3 days + 30 mins / next week = Monday", sg.Day == wed.AddDays(3) && sg.Estimate == 0.5 && sg.Text == "send report"
                && sh.Day == new DateTime(2026, 10, 12) && sh.Text == "planning" && SmartAdd.ParseDay("tomorrow", wed) == wed.AddDays(1));

            // alarms
            var noon = new DateTime(2026, 10, 7, 12, 0, 30); // Wednesday
            var once = new Alarm { Text = "telefon", Day = "2026-10-07", Time = "12:00", Armed = noon.AddHours(-2) };
            Check("alarm: rings at its minute, then not again", AlarmService.Due(once, noon) == noon.Date.AddHours(12)
                && AlarmService.Due(new Alarm { Day = "2026-10-07", Time = "12:00", Armed = noon.AddHours(-2), Rang = "2026-10-07 12:00" }, noon) == null);
            Check("alarm: set after its time doesn't ring as missed, set during the same minute does",
                AlarmService.Due(new Alarm { Day = "2026-10-07", Time = "11:00", Armed = noon.AddMinutes(-30) }, noon) == null
                && AlarmService.Due(new Alarm { Day = "2026-10-07", Time = "12:00", Armed = noon }, noon) != null);
            Check("alarm: missed by > 12 h is dropped", AlarmService.Due(once, noon.AddHours(13)) == null && AlarmService.Due(once, noon.AddHours(11)) != null);
            var weekdays = new Alarm { Day = "2026-10-01", Time = "08:30", Repeat = "weekdays", Armed = new DateTime(2026, 10, 1) };
            Check("alarm: weekdays skip the weekend", weekdays.Next(new DateTime(2026, 10, 9, 9, 0, 0)) == new DateTime(2026, 10, 12, 8, 30, 0));
            Check("alarm: time parsing", AlarmService.ParseTime("15:30").Time == new TimeSpan(15, 30, 0) && AlarmService.ParseTime("930").Time == new TimeSpan(9, 30, 0)
                && AlarmService.ParseTime("o 7").Time == new TimeSpan(7, 0, 0) && AlarmService.ParseTime("za 20 min").Delay == TimeSpan.FromMinutes(20)
                && AlarmService.ParseTime("za 2 h").Delay == TimeSpan.FromHours(2) && AlarmService.ParseTime("25:00").Time == null);
            var alA = new Alarm { Id = "al", Text = "A", Day = "2026-10-07", Time = "12:00", Modified = new DateTime(2026, 10, 1), Rang = "2026-10-07 12:00" };
            var alB = new Alarm { Id = "al", Text = "B", Day = "2026-10-07", Time = "12:00", Modified = new DateTime(2026, 10, 2) };
            var alMerged = BoardStore.Merge(new BoardData { Alarms = { alA } }, new BoardData { Alarms = { alB } }).Alarms.Single();
            Check("alarm: merge keeps the newer edit and 'already rang'", alMerged.Text == "B" && alMerged.Rang == "2026-10-07 12:00");
            Check("smart day: jutro / 14.10", SmartAdd.ParseDay("jutro", wed) == wed.AddDays(1) && SmartAdd.ParseDay("14.10", wed) == new DateTime(2026, 10, 14) && SmartAdd.ParseDay("xyz", wed) == null);

            // series: every 2 weeks on Mon+Fri within a period, every 3 days, yearly
            var twoWeeks = new RecurringRule { Pattern = "weekly", Interval = 2, Weekdays = new() { 1, 5 }, Start = "2026-10-05", End = "2026-11-06" };
            Check("series: every 2 weeks Mon+Fri, until a day", twoWeeks.Occurs(new DateTime(2026, 10, 5)) && twoWeeks.Occurs(new DateTime(2026, 10, 9))
                && !twoWeeks.Occurs(new DateTime(2026, 10, 12)) && twoWeeks.Occurs(new DateTime(2026, 10, 19)) && !twoWeeks.Occurs(new DateTime(2026, 11, 16)) && !twoWeeks.Occurs(new DateTime(2026, 10, 6)));
            var every3 = new RecurringRule { Pattern = "daily", Interval = 3, Start = "2026-10-01" };
            var yearly = new RecurringRule { Pattern = "yearly", Start = "2024-02-29" };
            Check("series: every 3 days / yearly (29 Feb → 28 Feb)", every3.Occurs(new DateTime(2026, 10, 4)) && !every3.Occurs(new DateTime(2026, 10, 5))
                && yearly.Occurs(new DateTime(2026, 2, 28)) && !yearly.Occurs(new DateTime(2026, 3, 1)));
            var markStore = new BoardStore("work");
            markStore.Open(Path.Combine(dir, "marks"));
            markStore.AddMarkRule(new RecurringRule { Text = "HO", Pattern = "weekly", Weekdays = new() { 5 }, Start = "2026-10-02" });
            markStore.SetDayMark("2026-10-16", null);
            markStore.SetDayMark("2026-10-21", "BŚU");
            Check("repeating mark + removed by hand on one day + a mark by hand", markStore.DayMark("2026-10-09") == "HO" && markStore.DayMark("2026-10-16") == null
                && markStore.DayMark("2026-10-21") == "BŚU" && markStore.DayMark("2026-10-22") == null);
            Check("private account starts without HO/BŚU", new BoardStore("private").MarkTypes.Count == 0 && markStore.MarkTypes.Any(m => m.Code == "ZD"));
            Check("meeting: 14-15:30 / o 10 + 30 min / 9:30–10",
                AlarmService.ParseMeeting("14-15:30 Sprint", null, out var ms1, out var me1, out var mr1) && ms1 == new TimeSpan(14, 0, 0) && me1 == new TimeSpan(15, 30, 0) && mr1 == "Sprint"
                && AlarmService.ParseMeeting("Daily o 10", 0.5, out var ms2, out var me2, out var mr2) && ms2 == new TimeSpan(10, 0, 0) && me2 == new TimeSpan(10, 30, 0) && mr2 == "Daily"
                && AlarmService.ParseMeeting("Review 9:30–10", null, out var ms3, out var me3, out _) && ms3 == new TimeSpan(9, 30, 0) && me3 == new TimeSpan(10, 0, 0)
                && !AlarmService.ParseMeeting("Sprint planning", null, out _, out _, out _));
            Check("meeting / alarm (en): from 10 to 11:30 / at 10 + 30 min / in 20 min / at 7 / 7pm / 2 hours",
                AlarmService.ParseMeeting("Sprint from 10 to 11:30", null, out var es1, out var ee1, out var er1) && es1 == new TimeSpan(10, 0, 0) && ee1 == new TimeSpan(11, 30, 0) && er1 == "Sprint"
                && AlarmService.ParseMeeting("Daily at 10", 0.5, out var es2, out var ee2, out var er2) && es2 == new TimeSpan(10, 0, 0) && ee2 == new TimeSpan(10, 30, 0) && er2 == "Daily"
                && AlarmService.ParseTime("in 20 min").Delay == TimeSpan.FromMinutes(20) && AlarmService.ParseTime("in 2 hours").Delay == TimeSpan.FromHours(2)
                && AlarmService.ParseTime("at 7").Time == new TimeSpan(7, 0, 0) && AlarmService.ParseTime("7pm").Time == new TimeSpan(19, 0, 0)
                && AlarmService.ParseDuration("45 mins") == TimeSpan.FromMinutes(45) && AlarmService.ParseDuration("2 hours") == TimeSpan.FromHours(2));
            var meet = new Alarm { Kind = "meeting", Day = "2026-10-07", Time = "10:00", End = "11:30", Remind = 10, Armed = noon.AddHours(-5) };
            Check("meeting: reminder 10 min before, 1,5 h counted", AlarmService.Due(meet, new DateTime(2026, 10, 7, 9, 50, 20)) == new DateTime(2026, 10, 7, 9, 50, 0)
                && meet.Hours == 1.5 && AlarmService.Due(new Alarm { Kind = "meeting", Day = "2026-10-07", Time = "10:00", Armed = noon.AddHours(-5) }, noon) == null);
            // flashing of a ringing item: its occurrence only, alarm 10 min, meeting to its end (≥ 10 min, ≤ 2 h), off when acknowledged
            var ring = new DateTime(2026, 10, 7, 9, 50, 0);
            var nightMeet = new Alarm { Kind = "meeting", Day = "2026-10-07", Time = "00:05", End = "00:20", Remind = 15, Repeat = "daily" };
            var longMeet = new Alarm { Kind = "meeting", Day = "2026-10-07", Time = "10:00", End = "17:00", Remind = 10 };
            AlarmFlash.Start(once, noon.Date.AddHours(12), noon);
            AlarmFlash.Start(meet, ring, ring);
            Check("flash: the ringing occurrence until acknowledged; alarm 10 min, meeting to its end, a long one ≤ 2 h, a reminder the evening before",
                AlarmFlash.IsOn(once.Id, noon.Date, noon.AddMinutes(9)) && !AlarmFlash.IsOn(once.Id, noon.Date, noon.AddMinutes(11))
                && !AlarmFlash.IsOn(once.Id, noon.Date.AddDays(1), noon) && AlarmFlash.IsOn(meet.Id, ring.Date, ring.AddMinutes(99))
                && !AlarmFlash.IsOn(meet.Id, ring.Date, ring.AddMinutes(101)) && !AlarmFlash.IsOn("x", ring.Date, ring)
                && AlarmFlash.Plan(longMeet, ring, ring).Until == ring.AddHours(2)
                && AlarmFlash.Plan(nightMeet, new DateTime(2026, 10, 7, 23, 50, 0), new DateTime(2026, 10, 7, 23, 50, 0)) == (new DateTime(2026, 10, 8), new DateTime(2026, 10, 8, 0, 20, 0))
                && AlarmFlash.Plan(new Alarm { Kind = "meeting", Day = "2026-10-07", Time = "10:00", End = "10:05", Remind = 0 }, ring.AddMinutes(10), ring.AddMinutes(10)).Until == ring.AddMinutes(20)
                && ((Func<bool>)(() => { AlarmFlash.Stop(meet.Id); return !AlarmFlash.IsOn(meet.Id, ring.Date, ring); }))());
            AlarmFlash.Reset();
            Check("dropped Notion title: '(9+)', ' | Notion', tag at the end → front",
                ExternalDrop.CleanTitle("(9+) Woda w Tuathan | Notion") == "Woda w Tuathan" && ExternalDrop.KnownTags("[vfx] Woda") == "[VFX] Woda" && ExternalDrop.KnownTags("Woda #art") == "[ART] Woda");

            // Notion API sync (offline: a page as the API returns it)
            const string pageJson = """
            {"object":"page","id":"1111aaaa-2222-bbbb-3333-cccc4444dddd","url":"https://www.notion.so/Woda-1111aaaa2222bbbb3333cccc4444dddd","in_trash":false,
             "properties":{"Name":{"id":"title","type":"title","title":[{"plain_text":"[vfx] Woda"},{"plain_text":" w Tuathan"}]},
               "Status":{"id":"s","type":"status","status":{"name":"W trakcie"}},
               "Priorytet":{"id":"p","type":"select","select":{"name":"Wysoki"}},
               "Estymacja":{"id":"e","type":"number","number":2.5},
               "Osoba":{"id":"o","type":"people","people":[{"object":"user","id":"me-1"}]}}}
            """;
            using (var pj = System.Text.Json.JsonDocument.Parse(pageJson))
            {
                var page = NotionSync.ParsePage(pj.RootElement)!;
                Check("notion: page parsed (title parts, status, priority, estimate, people)", page.Title == "[vfx] Woda w Tuathan" && page.Status == "W trakcie"
                    && page.Priority == "Wysoki" && page.Estimate == 2.5 && page.People.Single() == "me-1" && page.Id == "1111aaaa2222bbbb3333cccc4444dddd");
                var ns = new BoardStore("work");
                ns.Open(Path.Combine(dir, "notion"));
                var nlink = new NotionLink { OnlyMine = true };
                var r1 = NotionSync.Apply(ns, nlink, new() { page, page with { Id = "x2", Title = "Cudze", People = new() { "other" } }, page with { Id = "x3", Title = "Stare", Status = "Done" } }, "me-1");
                var nt = ns.Data.Tasks.Single();
                Check("notion: only mine, done skipped, added to backlog with link", r1.Added == 1 && nt.IsBacklog && nt.Text == "[VFX] Woda w Tuathan" && nt.Url!.Contains("1111aaaa"));
                nt.Text = "[VFX] Woda w Tuathan";
                nt.Day = "2026-10-15"; // planned on a day: done in Notion ticks it there
                var r2 = NotionSync.Apply(ns, nlink, new() { page with { Title = "[vfx] Woda w Tuathan v2", Status = "Done" } }, "me-1");
                Check("notion: rename followed, done in Notion ticks the task", r2.Updated == 1 && nt.Text == "[VFX] Woda w Tuathan v2" && nt.Done && ns.Data.Tasks.Count == 1);
                var stale = NotionSync.Apply(ns, new NotionLink(), new() { page with { Id = "s1", Title = "Do sprzątnięcia" } }, "me-1");
                NotionSync.Apply(ns, new NotionLink(), new() { page with { Id = "s1", Title = "Do sprzątnięcia", Status = "Done" } }, "me-1");
                Check("notion: an untouched backlog task whose status is no longer read leaves the backlog", stale.Added == 1 && ns.Data.Tasks.All(t => t.NotionId != "s1"));
                var foa = new NotionLink { Name = "FoA" };
                NotionSync.Apply(ns, foa, new() { page with { Id = "f1", Title = "Fryzury" } }, "me-1");
                NotionSync.Apply(ns, new NotionLink { Name = "Tuathan" }, new() { page with { Title = "[vfx] Woda w Tuathan v2", Status = "Done" } }, "me-1");
                Check("notion: two databases – each task marked with its database's name",
                    ns.Data.Tasks.Single(t => t.NotionId == "f1").NotionSource == "FoA" && nt.NotionSource == "Tuathan" && ns.Data.Tasks.Count == 2);
                const string qaJson = """
                {"object":"page","id":"5555aaaa-2222-bbbb-3333-cccc4444dddd","url":"https://www.notion.so/y","properties":{
                  "QA Status":{"type":"status","status":{"name":"Do poprawy"}},
                  "Status":{"type":"status","status":{"name":"Do poprawki"}},
                  "Dział":{"type":"multi_select","multi_select":[{"name":"VFX"},{"name":"PM"}]},
                  "Name":{"type":"title","title":[{"plain_text":"Mryganie"}]}}}
                """;
                using var qa = System.Text.Json.JsonDocument.Parse(qaJson);
                var qaPage = NotionSync.ParsePage(qa.RootElement)!;
                Check("notion: the task's own \"Status\" wins over \"QA Status\"; multi-select values read", qaPage.Status == "Do poprawki" && qaPage.Values["dział"].Contains("PM"));
                Check("notion: extra conditions (Dział != PM / Dział = VFX)", Condition.Parse("Dział != PM") is { } c1 && !c1.Matches(qaPage) && Condition.Parse("dział = vfx")!.Matches(qaPage) && Condition.Parse("bez znaku") == null);
                var only = new NotionLink { Name = "FoA", ReadStatuses = new() { "Not started", "Do poprawki" }, Conditions = new() { "Dział != PM" } };
                var before = ns.Data.Tasks.Count;
                NotionSync.Apply(ns, only, new() { qaPage, page with { Id = "r2", Title = "Testowane", Status = "Tested" }, page with { Id = "r3", Title = "Nowe", Status = "Not started" } }, "me-1");
                Check("notion: only the chosen statuses, pages failing a condition left out", ns.Data.Tasks.Count == before + 1 && ns.Data.Tasks.Any(t => t.NotionId == "r3"));
                // the producers renamed the statuses: the view's filter still names a removed one, the chosen ones follow by id
                var viewFlt = System.Text.Json.Nodes.JsonNode.Parse("""{"and":[{"property":"Przypisanie","people":{"contains":"me"}},{"or":[{"property":"status","status":{"equals":"W toku"}},{"property":"status","status":{"equals":"Zaakceptowany"}}]}]}""")!;
                var goneOptions = new System.Collections.Generic.List<string>();
                var (pruned, pc) = NotionSync.Prune(viewFlt, (_, o) => o != "Zaakceptowany", goneOptions);
                var onlyGone = NotionSync.Prune(System.Text.Json.Nodes.JsonNode.Parse("""{"and":[{"property":"Przypisanie","people":{"contains":"me"}},{"property":"status","status":{"equals":"Zaakceptowany"}}]}""")!, (_, o) => o != "Zaakceptowany", new());
                Check("notion: a view filter naming a removed status loses only that condition (nothing left to match = refused)",
                    pc == null && goneOptions.SequenceEqual(new[] { "Zaakceptowany" }) && pruned!.ToJsonString() == """{"and":[{"property":"Przypisanie","people":{"contains":"me"}},{"property":"status","status":{"equals":"W toku"}}]}"""
                    && onlyGone.Constant == false);
                var oddShape = NotionSync.Prune(System.Text.Json.Nodes.JsonNode.Parse("""{"or":[{"property_id":"%3Ab","status":{"is_any_of":["W toku","Zaakceptowany"]}},{"property":"status","type":"status","status":{"value":{"does_not_equal":"Zaakceptowany"}}}]}""")!, (_, o) => o != "Zaakceptowany", new());
                Check("notion: a removed status is found in any shape of a condition (property id, a list of options, nested)",
                    oddShape.Constant == true && NotionSync.Prune(System.Text.Json.Nodes.JsonNode.Parse("""{"property_id":"%3Ab","status":{"is_any_of":["W toku","Zaakceptowany"]}}""")!, (_, o) => o != "Zaakceptowany", new()).Node!.ToJsonString() == """{"property_id":"%3Ab","status":{"is_any_of":["W toku"]}}""");
                var renamedLink = new NotionLink
                {
                    KnownStatuses = new() { "Not started", "In progress", "Accepted", "Done" }, ReadStatuses = new() { "Not started", "In progress", "Accepted" },
                    StatusIds = new() { ["a"] = "Not started", ["b"] = "In progress", ["x"] = "Accepted", ["c"] = "Done" },
                };
                var notes = NotionSync.Adapt(renamedLink, new NotionSync.Statuses(new() { "Do zrobienia", "W toku", "Do testów", "Zarchiwizowany", "Done" },
                    new() { ["a"] = "Do zrobienia", ["b"] = "W toku", ["d"] = "Do testów", ["e"] = "Zarchiwizowany", ["c"] = "Done" },
                    new() { ["Do zrobienia"] = 0, ["W toku"] = 1, ["Do testów"] = 1, ["Zarchiwizowany"] = 2, ["Done"] = 2 }));
                var lostLink = new NotionLink { ReadStatuses = new() { "Accepted" } }; // nothing known from before: no status counts as new
                NotionSync.Adapt(lostLink, new NotionSync.Statuses(new() { "Do zrobienia", "Done" }, null, null));
                Check("notion: renamed statuses stay chosen, a new one is read (a complete one not), a removed one goes; none left = the default",
                    renamedLink.ReadStatuses!.SequenceEqual(new[] { "Do zrobienia", "W toku", "Do testów" }) && notes.Count == 5 && lostLink.ReadStatuses == null);
                var grouped = new NotionLink { Name = "Grupy", StatusGroups = new() { ["Robię"] = 1, ["Odebrane"] = 2 } };
                NotionSync.Apply(ns, grouped, new() { page with { Id = "g1", Title = "Grupa", Status = "Robię" } }, "me-1");
                bool groupStarted = ns.Data.Tasks.FirstOrDefault(t => t.NotionId == "g1")?.IsStarted == true;
                NotionSync.Apply(ns, grouped, new() { page with { Id = "g1", Title = "Grupa", Status = "Odebrane" } }, "me-1", viewFiltered: true);
                Check("notion: a status whose name says nothing follows Notion's group (In progress → started, Complete → done)",
                    groupStarted && ns.Data.Tasks.FirstOrDefault(t => t.NotionId == "g1")?.Done == true && NotionSync.LooksInProgress("W toku"));
                var atProject = SmartAdd.Parse("@foa Fryzury napisz do jan@firma.pl", cats, wed, projects: new[] { "FoA", "Tuathan" });
                Check("smart add: @project (any case) sets the project, an e-mail address stays", atProject.Project == "FoA" && atProject.Text == "Fryzury napisz do jan@firma.pl"
                    && SmartAdd.Parse("@Nieznany x", cats, wed, projects: new[] { "FoA" }).Project == null);
                NotionSync.Apply(ns, only, new() { page with { Id = "r3", Title = "Nowe", Status = "Not started" } }, "me-1", complete: true);
                NotionSync.Apply(ns, only, new(), "me-1", complete: true);
                Check("notion: an untouched backlog task that left the database's result leaves the backlog", ns.Data.Tasks.All(t => t.NotionId != "r3"));
                var accMore = new AppSettings();
                accMore.AccountFor("work").Notion.Name = "Tuathan";
                accMore.AccountFor("work").NotionMore.Add(new NotionLink { Name = "FoA", Database = "https://app.notion.com/p/f73d59ddd8c6820bac8881f84305953a?v=225d59ddd8c68311a21888a852cdc8c6" });
                Check("notion: a second database link is recognised", NotionImport.ExtractId(accMore.AccountFor("work").NotionMore[0].Database) != null
                    && NotionSync.ViewId(accMore.AccountFor("work").NotionMore[0].Database) == "225d59ddd8c68311a21888a852cdc8c6");
            }
            Check("notion: view id from 'Copy link to view'", NotionSync.ViewId("https://www.notion.so/team/1111aaaa2222bbbb3333cccc4444dddd?v=aaaabbbbccccddddeeeeffff00001111&pvs=4") == "aaaabbbbccccddddeeeeffff00001111"
                && NotionSync.ViewId("https://www.notion.so/team/1111aaaa2222bbbb3333cccc4444dddd") == null);
            var clearStore = new BoardStore("work");
            clearStore.Open(Path.Combine(dir, "clear"));
            clearStore.Add(new TaskItem { Text = "a", Day = "2026-10-08" });
            clearStore.Add(new TaskItem { Text = "b" });
            clearStore.AddRule(new RecurringRule { Text = "c", Pattern = "daily", Start = "2026-10-01" });
            clearStore.AddAlarm(new Alarm { Text = "x", Day = "2026-10-08" });
            clearStore.AddAlarm(new Alarm { Kind = "meeting", Text = "m", Day = "2026-10-08" });
            clearStore.ClearTasks();
            clearStore.ClearAlarms(meetings: true);
            Check("clear: tasks + series gone (tombstoned), meetings gone, alarms kept",
                clearStore.Data.Tasks.Count == 0 && clearStore.Data.Deleted.Count == 2 && !clearStore.VirtualTasks(new DateTime(2026, 10, 9)).Any()
                && clearStore.Alarms.Count() == 1 && !clearStore.Alarms.Single().IsMeeting);
            // task hours, priority, "continued", checklist progress
            var st = SmartAdd.Parse("jutro Raport 14-16 !! #art", cats, wed);
            Check("smart add: hours 14-16 (= 2h estimate), !! priority, category, day",
                st.Day == wed.AddDays(1) && st.Time == new TimeSpan(14, 0, 0) && st.End == new TimeSpan(16, 0, 0) && st.Estimate == 2 && st.Priority == SmartAdd.PriorityName(2) && st.Text == "[ART] Raport");
            var st2 = SmartAdd.Parse("Odcinki 3-4 o 9:30 !!!", cats, wed);
            Check("smart add: a bare '3-4' stays text, 'o 9:30' is the start, !!! high",
                st2.Text == "Odcinki 3-4" && st2.Time == new TimeSpan(9, 30, 0) && st2.End == null && st2.Priority == SmartAdd.PriorityName(3));
            Check("smart add: a meeting keeps its own times", SmartAdd.Parse("[Meeting] 14-15 Sprint", cats, wed).Text.Contains("14-15"));
            var notStarted = new TaskItem { Text = "zwykłe", Day = "2026-10-05" };
            notStarted.NoteMove("2026-10-05", "2026-10-06", "2026-10-08");
            Check("not started (○): moving it on leaves no '↷' days", notStarted.WorkedDays == null);
            Check("estimates: 15min / 1.5h / 1h30 / 2d / 3 dni / bare 2 = hours; 2 days shown as 2d",
                BoardWindow.ParseEstimate("15min") == 0.25 && BoardWindow.ParseEstimate("1,5h") == 1.5 && BoardWindow.ParseEstimate("1h30") == 1.5
                && BoardWindow.ParseEstimate("2d") == 16 && BoardWindow.ParseEstimate("3 dni") == 24 && BoardWindow.ParseEstimate("2") == 2
                && BoardWindow.ParseEstimate("abc") == null && BoardWindow.Est(16) == L.F("{0}d", 2) && BoardWindow.Est(0.5) == "30min" && BoardWindow.Est(8) == "8h");
            Check("cloud folder: Google Drive paths recognised whatever the letter / language",
                SettingsStore.IsGoogleDrivePath(@"H:\Mój dysk\TaskWall") && SettingsStore.IsGoogleDrivePath(@"G:\My Drive\TaskWall") && !SettingsStore.IsGoogleDrivePath(@"D:\Dane\TaskWall"));
            var dupA = new BoardData { Tasks = { new TaskItem { Id = "a1", Text = "N", NotionId = "p1", Modified = new DateTime(2026, 10, 1) } } };
            var dupB = new BoardData { Tasks = { new TaskItem { Id = "b1", Text = "N", NotionId = "p1", Modified = new DateTime(2026, 10, 2) } } };
            var dupM = BoardStore.Merge(dupA, dupB);
            Check("merge: one Notion page imported on two PCs stays one task (tombstone for the other)",
                dupM.Tasks.Count == 1 && dupM.Tasks[0].Id == "b1" && dupM.Deleted.ContainsKey("a1"));
            var futureJson = """{"Tasks":[{"Id":"f1","Text":"x","FutureField":{"a":1}}],"FutureTop":5}""";
            var future = System.Text.Json.JsonSerializer.Deserialize<BoardData>(futureJson, Json.Options)!;
            var back = System.Text.Json.JsonSerializer.Serialize(future, Json.Options);
            Check("fields of a newer version survive a save by this one", back.Contains("FutureField") && back.Contains("FutureTop"));
            if (Arg("--data") is { } devData) { File.Delete(Path.Combine(devData, SharedSettings.FileName)); foreach (var sfile in Directory.Exists(Path.Combine(devData, "devices")) ? Directory.GetFiles(Path.Combine(devData, "devices"), "settings-*.json") : Array.Empty<string>()) File.Delete(sfile); } // a fresh start for the shared-settings test
            var pc1 = new AppSettings { Theme = "light", UiScale = 2, Weather = new WeatherSettings { City = "Testowo", Enabled = true } };
            pc1.AccountFor("work").Name = "Biuro";
            pc1.AccountFor("work").Notion.Database = "https://notion.so/db";
            SharedSettings.Push(pc1);
            var pc2 = new AppSettings { UiScale = 1.1 };
            pc2.AccountFor("work").Notion.TokenProtected = "secret";
            var changed = SharedSettings.Pull(pc2);
            Check("shared settings: theme, weather, account name, Notion link come over; screen size and token stay local",
                pc2.Theme == "light" && pc2.Weather.City == "Testowo" && pc2.AccountFor("work").Name == "Biuro" && pc2.AccountFor("work").Notion.Database == "https://notion.so/db"
                && pc2.UiScale == 1.1 && pc2.AccountFor("work").Notion.TokenProtected == "secret" && changed.Length > 0 && SharedSettings.Pull(pc2).Length == 0);
            // three-way: a change made on PC2 while PC1 also changed something else – both survive
            pc2.Theme = "dark";                       // changed on PC2 (not pushed yet: e.g. the drive was away)
            pc1.Weather.City = "Nowe Miasto";         // changed on PC1 and pushed
            SharedSettings.Push(pc1);
            SharedSettings.Pull(pc2);
            Check("shared settings: a change from the other PC comes in, an unpushed local change stays",
                pc2.Weather.City == "Nowe Miasto" && pc2.Theme == "dark" && pc2.SharedHash == null);
            if (Arg("--data") is { } devData2) { File.Delete(Path.Combine(devData2, SharedSettings.FileName)); foreach (var sfile2 in Directory.Exists(Path.Combine(devData2, "devices")) ? Directory.GetFiles(Path.Combine(devData2, "devices"), "settings-*.json") : Array.Empty<string>()) File.Delete(sfile2); }
            Check("estimate over 8 h plans the next workdays: 12h from Fri 9 Oct → Mon 12 Oct, 2d → 2 days, 8h → one day",
                BoardWindow.AutoPlanEnd("2026-10-09", 12) == "2026-10-12" && BoardWindow.AutoPlanEnd("2026-10-13", 16) == "2026-10-14" && BoardWindow.AutoPlanEnd("2026-10-13", 8) == null);
            var auto = new TaskItem { Day = "2026-10-13", Estimate = 24 };
            BoardWindow.ApplyAutoPlan(auto, auto.Day, null);
            var autoA = auto.PlanEnd;
            auto.Estimate = 4; BoardWindow.ApplyAutoPlan(auto, auto.Day, 24);
            var hand = new TaskItem { Day = "2026-10-13", Estimate = 4, PlanEnd = "2026-10-20" };
            hand.Estimate = 16; BoardWindow.ApplyAutoPlan(hand, hand.Day, 4);
            Check("auto plan follows the estimate, a hand-picked end stays", autoA == "2026-10-15" && auto.PlanEnd == null && hand.PlanEnd == "2026-10-20");
            Check("progress: in progress = a quarter", new TaskItem { Started = true }.Progress == 0.25 && new TaskItem().Progress == 0);
            var binDir = Path.Combine(Path.GetTempPath(), "taskwall-bin-" + Guid.NewGuid().ToString("N"));
            var binStore = new BoardStore("work");
            binStore.Open(binDir);
            var gone = new TaskItem { Text = "do kosza", Day = "2026-10-13" };
            binStore.Add(gone);
            binStore.Discard(gone);
            bool inBin = binStore.BinItems.Count() == 1 && binStore.Find(gone.Id) == null;
            var otherPc = BoardStore.Merge(new BoardData { Tasks = { } }, binStore.Data);
            binStore.RestoreFromBin(binStore.BinItems.First());
            var afterRestore = BoardStore.Merge(otherPc, binStore.Data);
            Check("bin: delete keeps a copy, restore brings it back (also after a merge with a PC that still has it in the bin)",
                inBin && otherPc.Bin!.Count == 1 && binStore.Find(gone.Id) != null && afterRestore.Tasks.Any(t => t.Id == gone.Id) && afterRestore.Bin is not { Count: > 0 });
            var undoBin = new TaskItem { Text = "cofnij przywrócenie", Day = "2026-10-13" };
            binStore.Add(undoBin);
            binStore.Discard(undoBin);
            binStore.Checkpoint();
            binStore.RestoreFromBin(binStore.BinItems.Single(e => e.Task.Id == undoBin.Id));
            binStore.Undo();
            Check("bin: Ctrl+Z after restoring puts the task back into the bin", binStore.Find(undoBin.Id) == null && binStore.BinItems.Any(e => e.Task.Id == undoBin.Id));
            binStore.EmptyBin();
            Check("bin: emptied entries stay hidden", !binStore.BinItems.Any());
            try { Directory.Delete(binDir, true); } catch { }
            var fixDir = Path.Combine(Path.GetTempPath(), "taskwall-fix-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(fixDir, "backup"));
            File.WriteAllText(Path.Combine(fixDir, BoardStore.FileName), "{}");
            Check("data folder: the backup sub-folder picked by mistake points back to the data folder",
                SettingsStore.DataFolderFix(Path.Combine(fixDir, "backup")) == fixDir && SettingsStore.DataFolderFix(fixDir) == null);
            try { Directory.Delete(fixDir, true); } catch { }
            var wxMm = WeatherService.Parse("""{"daily":{"time":["2026-10-14"],"weather_code":[61],"temperature_2m_max":[12],"temperature_2m_min":[7],"precipitation_probability_max":[88],"precipitation_sum":[3.2],"wind_speed_10m_max":[20]}}""");
            Check("weather: rain amount in mm read", wxMm.Values.Single().Mm == 3.2 && wxMm.Values.Single().Rain == 88);
            var repDir = Path.Combine(Path.GetTempPath(), "taskwall-report-" + Guid.NewGuid().ToString("N"));
            var repStore = new BoardStore("work");
            repStore.Open(repDir);
            repStore.Add(new TaskItem { Text = "[ART] Skały", Day = "2026-10-13", Done = true, Estimate = 2 });
            repStore.Add(new TaskItem { Text = "Woda <b>", Day = "2026-10-14", Estimate = 16 });
            var rep = Report.Build(repStore, "work", new DateTime(2026, 10, 12), new DateTime(2026, 10, 18), month: false);
            var html = rep.Html();
            Check("report: numbers, categories, HTML (escaped) and CSV",
                rep.Tasks == 2 && rep.Done == 1 && rep.DoneHours == 2 && rep.Categories.Any(c => c.Name == "ART" && c.Done == 1)
                && html.Contains("<html") && html.Contains("Woda &lt;b&gt;") && !html.Contains("Woda <b>") && rep.Csv().Contains("2026-10-13"));
            if (Arg("--selftest") is { } stOut) File.WriteAllText(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(stOut))!, "report-sample.html"),
                Report.Build(App.Store ?? repStore, "work", BoardWindow.Monday(DateTime.Today), BoardWindow.Monday(DateTime.Today).AddDays(6), month: false).Html());
            try { Directory.Delete(repDir, true); } catch { }
            var dailyOff = new Alarm { Kind = "meeting", Text = "Daily", Day = "2026-11-09", Time = "10:00", End = "10:15", Repeat = "weekdays", SkipDaysOff = true };
            var leaveBefore = DaysOff.Leave;
            DaysOff.Leave = d => d == new DateTime(2026, 11, 12);
            Check("days off: a repeating meeting skips a public holiday (11 Nov) and a BŚU day, not a normal day",
                dailyOff.Occurs(new DateTime(2026, 11, 10)) && !dailyOff.Occurs(new DateTime(2026, 11, 11)) && !dailyOff.Occurs(new DateTime(2026, 11, 12)) && new Alarm { Day = "2026-11-09", Time = "10:00", Repeat = "weekdays" }.Occurs(new DateTime(2026, 11, 12)));
            DaysOff.Leave = leaveBefore;
            const string noteMd = "# Plan\n\nTekst **gruby**, *kursywa* i ~~skreślony~~\n- jeden\n- dwa\n  - pod\n1. pierwszy\n2. drugi\n- [ ] zrobić\n- [x] zrobione\n> cytat\n---\nkoniec";
            var noteBack = NotesEditor.RoundTrip(noteMd);
            if (Arg("--selftest") is { } stOut2) File.WriteAllText(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(stOut2))!, "note-roundtrip.txt"), noteBack);
            Check("notes: headings, bold / italic / strike, lists (nested, numbered), check boxes, quote and divider survive a round trip", noteBack == noteMd);
            const string noteMd2 = "#### Mniejszy\nZobacz [Notion](https://notion.so/x) i `kod`, __też__ _kursywa_\n```\nvar a = 1;\n  **nie formatuj**\n```\n+ plus\n***\nkoniec";
            const string noteMd2Back = "#### Mniejszy\nZobacz [Notion](https://notion.so/x) i `kod`, **też** *kursywa*\n```\nvar a = 1;\n  **nie formatuj**\n```\n- plus\n---\nkoniec";
            var noteBack2 = NotesEditor.RoundTrip(noteMd2);
            if (Arg("--selftest") is { } stOut3) File.WriteAllText(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(stOut3))!, "note-roundtrip2.txt"), noteBack2);
            Check("notes: heading 4, links, inline code, __bold__ / _italic_, code blocks (kept as typed), + lists and *** dividers", noteBack2 == noteMd2Back);
            var typed = new[]
            {
                NotesEditor.TypeTest("# Plan"), NotesEditor.TypeTest("a **b** c"), NotesEditor.TypeTest("x *i* ~~s~~ `k`"),
                NotesEditor.TypeTest("[] zrobić"), NotesEditor.TypeTest("[] zrobić\t"), NotesEditor.TypeTest("\u0002\b", "- [ ] zrobić"),
                NotesEditor.TypeTest("\b\b", "# Tytuł"), NotesEditor.TypeTest("[x] gotowe"),
            };
            if (Arg("--selftest") is { } stOut4) File.WriteAllText(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(stOut4))!, "note-typed.txt"), string.Join("\n---\n", typed));
            Check("notes: Markdown marks format while typing (# , **, *, ~~, `, [] , [x] ), a click ticks the box, Backspace takes the box / heading off",
                typed[0] == "# Plan" && typed[1] == "a **b** c" && typed[2] == "x *i* ~~s~~ `k`" && typed[3] == "- [ ] zrobić" && typed[4] == "- [x] zrobić"
                && typed[5] == "zrobić" && typed[6] == "# Tyt" && typed[7] == "- [x] gotowe");
            var (enterAfter, enterUndo) = NotesEditor.EnterUndoTest("- [ ] zrobić");
            Check("notes: Enter on a check box line gives a new box, and one Ctrl+Z takes it back whole",
                enterAfter == "- [ ] zrobić\n- [ ] x" && enterUndo == "- [ ] zrobić", $"{enterAfter} | {enterUndo}");
            const string nested = "1. Test\n   1. Text\n2. Test2\n   1. Text\n   2. Więcej\n3. Test3\n- [ ] Test\n  - [x] Text\n- [ ] Test2\n\n- Test\n  - Text\n    - Głębiej\n- Test2";
            var nestedBack = NotesEditor.RoundTrip(nested);
            Check("notes: nested numbered lists, check boxes and bullets keep their levels through a round trip", nestedBack == nested, nestedBack.Replace("\n", " | "));
            var labels = NotesEditor.LabelsTest(nested);
            Check("notes: a numbered item under a numbered one shows its parent's number (2.1, 2.2)", labels == "1.,1.1,2.,2.1,2.2,3.", labels);
            var typedLists = new[] { NotesEditor.TypeTest("- a\n\u0003b\n\u0004c"), NotesEditor.TypeTest("1. a\n\u0003b\n\nc"), NotesEditor.TypeTest("[] a\n\u0003b") };
            Check("notes: Enter continues a list at its level, Tab / Shift+Tab move an item in and out, an empty item steps out",
                typedLists[0] == "- a\n  - b\n- c" && typedLists[1] == "1. a\n   1. b\n2. c" && typedLists[2] == "- [ ] a\n  - [ ] b", string.Join(" || ", typedLists).Replace("\n", " | "));
            string Cont(string line) => NotesEditor.SrcContinuation(line, out _) ?? "null";
            var conts = new[] { Cont("- a"), Cont("  3. b"), Cont("- [x] c"), Cont("* d"), Cont("> e"), Cont("- "), Cont("1. "), Cont("zwykły"), Cont("1.5 kg"), Cont("-5 stopni") };
            Check("notes (source): Enter continues a list / box / quote with the next mark, an empty item ends it, plain lines stay plain",
                conts.SequenceEqual(new[] { "- ", "  4. ", "- [ ] ", "* ", "> ", "", "", "null", "null", "null" }), string.Join(" | ", conts));
            var entry = NotesEditor.Entry("work", new DateTime(2026, 12, 14), "## **Plan** sprintu\n- [x] Przegląd\n- [ ] Retro z `zespołem`\n\n---\nKoniec");
            Check("notes list: the first line without its marks is the title, the rest the preview, the boxes counted, the date searchable",
                entry.Title == "Plan sprintu" && entry.Body == "Przegląd  ·  Retro z zespołem  ·  Koniec" && entry.Todos == 2 && entry.Done == 1
                && entry.Search.Contains("zespolem") && entry.Search.Contains(L.En ? "december" : "grudnia"), $"{entry.Title} | {entry.Body} | {entry.Todos}/{entry.Done}");
            Check("notes: plain-text export without marks", NotesEditor.ToPlain("# Plan\n- [x] **zrobione**\n- lista\n[a](https://b.c)") == "PLAN\n====\n☑ zrobione\n• lista\na (https://b.c)");
            var whDir = Path.Combine(Path.GetTempPath(), "taskwall-wh-" + Guid.NewGuid().ToString("N"));
            var whStore = new BoardStore("work");
            whStore.Open(whDir);
            whStore.SetDayMark("2026-10-21", "BŚU");
            whStore.SetWorkHours("2026-10-21", "08:00", "15:30");
            whStore.SetNote("2026-10-21", "- [ ] test");
            Check("day: own working hours keep the day mark, the defaults elsewhere, the note is kept",
                whStore.WorkHours("2026-10-21", "09:00", "17:00") == ("08:00", "15:30") && whStore.DayMark("2026-10-21") == "BŚU"
                && whStore.WorkHours("2026-10-22", "09:00", "17:00") == ("09:00", "17:00") && whStore.Note("2026-10-21") == "- [ ] test");
            var tr1 = new TaskItem { Text = "a", Day = "2026-10-21" };
            var tr2 = new TaskItem { Text = "b", Day = "2026-10-21" };
            whStore.Add(tr1); whStore.Add(tr2);
            whStore.StartTracking(tr1);
            tr1.TrackStart = DateTime.UtcNow.AddMinutes(-30);
            whStore.StartTracking(tr2);
            Check("timer: one runs at a time – starting another stops and adds the time; the task is in progress", !tr1.IsTracking && tr1.TrackedMinutes is > 29 and < 31 && tr2.IsTracking && tr2.IsStarted);
            whStore.Archive(tr2);
            Check("timer: archiving a task stops its timer", !tr2.IsTracking);
            whStore.Checkpoint();
            whStore.SetDayMark("2026-10-21", "HO");
            whStore.Undo();
            Check("undo of a day mark keeps the day's own working hours", whStore.DayMark("2026-10-21") == "BŚU" && whStore.WorkHours("2026-10-21", "09:00", "17:00") == ("08:00", "15:30"));
            // the same tasks in a different order on two computers: nothing to rewrite
            whStore.SaveNow();
            var reordered = System.Text.Json.JsonSerializer.Deserialize<BoardData>(File.ReadAllText(Path.Combine(whDir, BoardStore.FileName)), Json.Options)!;
            reordered.Tasks.Reverse();
            File.WriteAllText(Path.Combine(whDir, BoardStore.FileName), System.Text.Json.JsonSerializer.Serialize(reordered, Json.Options));
            var fileBefore = File.ReadAllText(Path.Combine(whDir, BoardStore.FileName));
            whStore.SaveNow();
            Check("sync: the same content in another order is not written again (no ping-pong between PCs)", File.ReadAllText(Path.Combine(whDir, BoardStore.FileName)) == fileBefore);
            try { Directory.Delete(whDir, true); } catch { }
            var rv = new TaskItem { Text = "r", Day = "2026-10-19", Started = true, Review = true, Time = "10:00", End = "12:00" };
            var fri = new TaskItem { Text = "f", Day = "2026-10-16", Started = true };
            var doneT = new TaskItem { Text = "d", Day = "2026-10-19", Started = true, Done = true };
            bool Wd(DateTime d) => d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday);
            Check("stretch: a task in review carries on to today, each working day in its history as review; weekends skipped; done stops",
                rv.Stretch(new DateTime(2026, 10, 22), Wd) && rv.Day == "2026-10-22" && rv.Time == null && rv.End == null && rv.WorkedDays!.SequenceEqual(new[] { "2026-10-19", "2026-10-20", "2026-10-21" })
                && rv.DayStates!.Values.All(v => v == "review")
                && fri.Stretch(new DateTime(2026, 10, 19), Wd) && fri.WorkedDays!.SequenceEqual(new[] { "2026-10-16" }) && fri.DayStates!["2026-10-16"] == "started"
                && !doneT.Stretch(new DateTime(2026, 10, 22), Wd) && doneT.Day == "2026-10-19");
            var cyc = new TaskItem { Text = "c" };
            var seen = new System.Collections.Generic.List<BoardWindow.TaskState>();
            for (int i = 0; i < 5; i++)
            {
                var next = BoardWindow.NextState(cyc);
                seen.Add(next);
                cyc.Done = next == BoardWindow.TaskState.Done;
                cyc.Started = next is BoardWindow.TaskState.Started or BoardWindow.TaskState.Review or BoardWindow.TaskState.Tests ? true : cyc.Done ? cyc.Started : null;
                cyc.Review = next == BoardWindow.TaskState.Review ? true : null;
                cyc.Testing = next == BoardWindow.TaskState.Tests ? true : null;
            }
            Check("states: a click goes to do → in progress → review → tests → done → to do; the bar fills ¼ / ½ / ¾ / full",
                seen.SequenceEqual(new[] { BoardWindow.TaskState.Started, BoardWindow.TaskState.Review, BoardWindow.TaskState.Tests, BoardWindow.TaskState.Done, BoardWindow.TaskState.Todo })
                && new TaskItem { Started = true, Review = true }.Progress == 0.5 && new TaskItem { Started = true, Testing = true }.Progress == 0.75
                && TaskMarks.Fill("started") == 0.25 && TaskMarks.Fill("tests") == 0.75 && new TaskItem { Started = true, Review = true, Testing = true }.State == "tests");
            var hist = new TaskItem { Text = "h", Day = "2026-10-19", Started = true };
            hist.NoteState("2026-10-19");
            hist.Stretch(new DateTime(2026, 10, 20), Wd);
            hist.Review = true; hist.NoteState("2026-10-20");
            hist.Stretch(new DateTime(2026, 10, 22), Wd);
            Check("history: in progress stays on its days, review from the day it became review on",
                hist.DayStates!["2026-10-19"] == "started" && hist.DayStates["2026-10-20"] == "review" && hist.DayStates["2026-10-21"] == "review" && hist.Day == "2026-10-22");
            // a click forgotten yesterday: in progress Mon–Wed (Thursday today), it went to review on Wednesday
            var mr = new TaskItem { Text = "mr", Day = "2026-10-22", Started = true, WorkedDays = new() { "2026-10-19", "2026-10-20", "2026-10-21" },
                DayStates = new() { ["2026-10-19"] = "started", ["2026-10-20"] = "started", ["2026-10-21"] = "started" } };
            mr.SetStateSince("2026-10-21", "review", "2026-10-22", Wd);
            Check("past state: 'review since yesterday' rewrites the history from that day on (earlier days kept), the task is in review now",
                mr.State == "review" && mr.DayStates!["2026-10-19"] == "started" && mr.DayStates["2026-10-20"] == "started" && mr.DayStates["2026-10-21"] == "review"
                && mr.DayStates["2026-10-22"] == "review" && Insights.History(mr).Select(h => h.State).SequenceEqual(new[] { "started", "started", "review", "review" })
                && Insights.DaysInState(mr) == 2,
                string.Join(",", mr.DayStates ?? new()));
            // started on Friday without a click: the days since join the history (the weekend stays off), like "Rozpoczęte…"
            var late = new TaskItem { Text = "late", Day = "2026-10-21" };
            late.SetStateSince("2026-10-16", "started", "2026-10-21", Wd);
            Check("past state: 'in progress since Friday' adds the workdays from then to its history (weekend skipped)",
                late.IsStarted && late.WorkedDays!.SequenceEqual(new[] { "2026-10-16", "2026-10-19", "2026-10-20" })
                && late.DayStates!.Where(kv => kv.Key != "2026-10-21").All(kv => kv.Value == "started"),
                string.Join(",", late.WorkedDays ?? new()));
            // finished on Tuesday, ticked only on Thursday: the task goes back to Tuesday, done; Wednesday leaves its history
            var fin = new TaskItem { Text = "fin", Day = "2026-10-22", Started = true, Review = true, Time = "10:00", WorkedDays = new() { "2026-10-19", "2026-10-20", "2026-10-21" },
                DayStates = new() { ["2026-10-19"] = "started", ["2026-10-20"] = "review", ["2026-10-21"] = "review" } };
            fin.SetStateSince("2026-10-20", "done", "2026-10-22", Wd);
            Check("past state: 'done since Tuesday' puts the task on Tuesday, done, with only Monday before it",
                fin.Done && fin.Day == "2026-10-20" && fin.Time == null && fin.WorkedDays!.SequenceEqual(new[] { "2026-10-19" })
                && !fin.DayStates!.ContainsKey("2026-10-21") && Insights.History(fin).Count == 2,
                $"{fin.Day} {string.Join(",", fin.WorkedDays ?? new())}");
            // one earlier day only: Tuesday was tests, the rest stays; "Bez pracy" takes a day out of the history
            var one = new TaskItem { Text = "one", Day = "2026-10-22", Started = true, WorkedDays = new() { "2026-10-19", "2026-10-20", "2026-10-21" },
                DayStates = new() { ["2026-10-19"] = "started", ["2026-10-20"] = "started", ["2026-10-21"] = "started" } };
            one.SetDayState("2026-10-20", "tests", "2026-10-22");
            one.SetDayState("2026-10-19", "todo", "2026-10-22");
            Check("past state: one earlier day set alone (tests on Tuesday), another taken out of the history; the task's own state unchanged",
                one.State == "started" && one.DayStates!["2026-10-20"] == "tests" && one.DayStates["2026-10-21"] == "started"
                && one.WorkedDays!.SequenceEqual(new[] { "2026-10-20", "2026-10-21" }) && !one.DayStates.ContainsKey("2026-10-19"));
            // undo: the whole correction is one step
            var undoStore = new BoardStore("work");
            var ut = new TaskItem { Text = "u", Day = DateTime.Today.ToString("yyyy-MM-dd"), Started = true };
            undoStore.Add(ut);
            undoStore.Checkpoint();
            ut.SetStateSince(DateTime.Today.AddDays(-1).ToString("yyyy-MM-dd"), "review", DateTime.Today.ToString("yyyy-MM-dd"), _ => true);
            undoStore.Changed(ut);
            undoStore.Undo();
            var undone = undoStore.Find(ut.Id);
            Check("past state: Ctrl+Z puts the task and its history back as they were",
                undone != null && undone.State == "started" && undone.WorkedDays == null && undone.DayStates is null or { Count: 0 },
                $"{undone?.State} {string.Join(",", undone?.WorkedDays ?? new())}");
            var night = new Alarm { Kind = "meeting", Day = "2026-10-21", Time = "23:00", End = "02:00" };
            Check("meetings over midnight end the next day (23:00–02:00 = 3 h)", night.Hours == 3 && night.EndAt(new DateTime(2026, 10, 21)) == new DateTime(2026, 10, 22, 2, 0, 0));

            var mtw = new Alarm { Kind = "meeting", Text = "Stand-up", Day = "2026-10-19", Time = "09:30", End = "09:45", Repeat = "days:1,2,3" };
            Check("repeat on chosen weekdays: Mon–Wed every week, not Thursday, label 'Pn, Wt, Śr'",
                mtw.Occurs(new DateTime(2026, 10, 19)) && mtw.Occurs(new DateTime(2026, 10, 21)) && !mtw.Occurs(new DateTime(2026, 10, 22)) && mtw.Occurs(new DateTime(2026, 10, 27))
                && (L.En || mtw.RepeatLabel == "Pn, Wt, Śr"));
            var wkStore = new BoardStore("work");
            var onSunday = new TaskItem { Text = "w", Day = "2026-10-25", Started = true, WorkedDays = new() { "2026-10-22", "2026-10-23", "2026-10-24" } };
            wkStore.Add(onSunday);
            wkStore.StretchActive(new DateTime(2026, 10, 25)); // a Sunday without overtime
            var stillFriday = new TaskItem { Text = "f2", Day = "2026-10-23", Started = true };
            wkStore.Add(stillFriday);
            wkStore.StretchActive(new DateTime(2026, 10, 24)); // Saturday: nothing carries
            Check("weekends: a task carried onto Sunday goes back to Friday (Saturday leaves its history); nothing carries onto a day off",
                onSunday.Day == "2026-10-23" && onSunday.WorkedDays!.SequenceEqual(new[] { "2026-10-22" }) && stillFriday.Day == "2026-10-23");
            wkStore.SetOvertime("2026-10-24", new[] { (TimeSpan.FromHours(10), TimeSpan.FromHours(12)) });
            wkStore.StretchActive(new DateTime(2026, 10, 24));
            Check("weekends: with overtime on Saturday the task carries onto it", stillFriday.Day == "2026-10-24");
            var lvStore = new BoardStore("work");
            foreach (var day in new[] { "2025-03-03", "2025-03-04", "2025-03-08" }) lvStore.SetDayMark(day, "BŚU"); // 8 Mar 2025 is a Saturday
            var lvType = new MarkType { Code = "BŚU", Allowance = 21, CarryOver = 3, CarryYear = 2025 };
            Check("leave: working days only; days left from earlier years carry on (3 + 21 − 2 = 22 into 2026)",
                lvStore.LeaveDays("BŚU", 2025).Used == 2 && lvStore.CarryInto(lvType, 2025) == 3 && lvStore.CarryInto(lvType, 2026) == 22 && lvStore.CarryInto(lvType, 2024) == 0);
            var cdStore = new BoardStore("work");
            cdStore.SetCompanyDay("2026-11-10", "Wolne za 15 sierpnia");
            var companyBefore = DaysOff.Company;
            DaysOff.Company = d => cdStore.CompanyDay(d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
            bool cdOff = DaysOff.Is(new DateTime(2026, 11, 10)) && DaysOff.Name(new DateTime(2026, 11, 10)) == "Wolne za 15 sierpnia" && !DaysOff.Is(new DateTime(2026, 11, 9));
            var other = new BoardData();
            cdStore.SetCompanyDay("2026-11-10", null); // removed here …
            var merged2 = BoardStore.Merge(other, cdStore.Data); // … and the removal wins over an older copy
            Check("company days off: a named day off like a holiday, removable, merged between computers",
                cdOff && cdStore.CompanyDay("2026-11-10") == null && merged2.CompanyDays!["2026-11-10"].Label == "");
            DaysOff.Company = companyBefore;
            var mkStore = new BoardStore("work");
            mkStore.Data.Marks = new() { new MarkType { Code = "HO", Label = "Home Office", Color = "#3BB8C9" }, new MarkType { Code = "BŚU", Label = "Brak Świadczenia Usług", Color = "#A47CF0" } };
            mkStore.FillMissing(null);
            var bsu = mkStore.MarkTypes.First(m => m.Code == "BŚU");
            bsu.Color = "#123456"; mkStore.FillMissing(null); // a second time changes nothing (a colour set by hand stays)
            Check("day marks: BŚU gets its new colour and 27 days, sick leave (ZL, 33 days) is added – once",
                bsu.Color == "#123456" && bsu.Allowance == 27 && mkStore.MarkTypes.Count(m => m.Code == "ZL") == 1 && mkStore.MarkTypes.First(m => m.Code == "ZL").Allowance == 33);
            var otDir = Path.Combine(Path.GetTempPath(), "tw-ot-" + Guid.NewGuid().ToString("N")[..6]);
            var otStore = new BoardStore("work");
            otStore.Open(otDir);
            otStore.SetWorkHours("2026-10-21", "08:00", "16:00");
            otStore.SetOvertime("2026-10-21", new[] { (TimeSpan.FromHours(20), TimeSpan.FromHours(22)), (TimeSpan.FromHours(21), TimeSpan.FromHours(23)) });
            otStore.SetDayMark("2026-10-21", "HO");
            Check("overtime: overlapping periods join, a day mark keeps them, the report counts their hours",
                otStore.Overtime("2026-10-21").Count == 1 && otStore.OvertimeHours("2026-10-21") == 3 && otStore.WorkHours("2026-10-21", "09:00", "17:00") == ("08:00", "16:00")
                && Report.Build(otStore, "work", new DateTime(2026, 10, 19), new DateTime(2026, 10, 25), month: false).Overtime == 3);
            // AFK breaks: overlapping ones join, the report counts them, undo takes one back; the end of work set by hand stays
            otStore.SetBreaks("2026-10-21", new[] { new Break(TimeSpan.FromHours(12), TimeSpan.FromHours(12.5)), new Break(TimeSpan.FromHours(12.25), TimeSpan.FromHours(13)), new Break(TimeSpan.FromHours(12.5), TimeSpan.FromHours(12.75), "private") });
            otStore.Checkpoint(); // as the day view does before each change
            otStore.SetBreaks("2026-10-21", otStore.Breaks("2026-10-21").Append(new Break(TimeSpan.FromHours(15), TimeSpan.FromHours(15.25), "lunch")));
            bool afkJoined = otStore.Breaks("2026-10-21").Count == 3 && otStore.BreakHours("2026-10-21") == 1.5 && otStore.Breaks("2026-10-21").Count(b => b.Kind == "lunch") == 1
                && Report.Build(otStore, "work", new DateTime(2026, 10, 19), new DateTime(2026, 10, 25), month: false).Afk == 1.5;
            otStore.Undo();
            bool afkUndone = otStore.Breaks("2026-10-21").Count == 2 && otStore.BreakHours("2026-10-21") == 1.25;
            // the default lunch: on a working day without breaks of its own, not on a Sunday, not on a day whose breaks were all removed
            var lunchWas = App.Settings.Lunch;
            App.Settings.Lunch = "12:00-12:30";
            otStore.SetBreaks("2026-10-20", Array.Empty<Break>());
            bool lunch = otStore.Breaks("2026-10-22").SingleOrDefault()?.Kind == "lunch" && otStore.Breaks("2026-10-25").Count == 0 && otStore.Breaks("2026-10-20").Count == 0;
            otStore.ResetBreaks("2026-10-20");
            lunch &= otStore.Breaks("2026-10-20").Count == 1;
            App.Settings.Lunch = lunchWas;
            otStore.SetWorkHours("2026-10-21", "08:00", "15:00", endSet: true);
            otStore.SetWorkHours("2026-10-21", "07:00", "15:00");
            bool endKept = otStore.EndSet("2026-10-21") && otStore.WorkHours("2026-10-21", "09:00", "17:00") == ("07:00", "15:00");
            otStore.SetWorkHours("2026-10-21", null, null);
            Check("breaks: overlapping ones of one kind join (AFK, lunch, private), the report counts them, undo takes the last back; the default lunch on working days only, a day can remove it; an end set by hand stays",
                afkJoined && afkUndone && endKept && lunch && !otStore.EndSet("2026-10-21"), $"{afkJoined} {afkUndone} {endKept} {lunch}");
            var dayA = new DayInfo { Afk = new() { "10:00-10:30" }, AfkAt = new DateTime(2026, 10, 1), WorkStart = "08:00", WorkEnd = "16:00", HoursAt = new DateTime(2026, 10, 2) };
            var dayB = new DayInfo { Afk = new() { "11:00-11:15" }, AfkAt = new DateTime(2026, 10, 3), WorkStart = "09:00", WorkEnd = "17:00", HoursAt = new DateTime(2026, 10, 1) };
            var mergedDay = DayInfo.Merge(dayA, dayB);
            Check("AFK: two computers – the breaks from the newer edit of the breaks, the hours from the newer edit of the hours",
                mergedDay.Afk?.SequenceEqual(new[] { "11:00-11:15" }) == true && mergedDay.WorkStart == "08:00");
            try { Directory.Delete(otDir, true); } catch { }

            // ----- two computers on one cloud folder: each works on its own copy of the drive, and the drive copies the
            // files over like Google Drive does – per file, the newer one wins (that lost one side's changes before 0.26)
            var fa = Path.Combine(Path.GetTempPath(), "tw-sync-A-" + Guid.NewGuid().ToString("N")[..6]);
            var fb = Path.Combine(Path.GetTempPath(), "tw-sync-B-" + Guid.NewGuid().ToString("N")[..6]);
            Directory.CreateDirectory(fa);
            Directory.CreateDirectory(fb);
            // a file changed on one side only is copied to the other; changed on both since the last sync = a conflict, and
            // each computer keeps its own copy (what we saw: "each PC has different data")
            var synced = new System.Collections.Generic.Dictionary<string, string>();
            void Drive()
            {
                var rel = Directory.GetFiles(fa, "*.json", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(fa, f))
                    .Union(Directory.GetFiles(fb, "*.json", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(fb, f))).ToList();
                foreach (var r in rel)
                {
                    string a1 = Path.Combine(fa, r), b1 = Path.Combine(fb, r);
                    var ca = File.Exists(a1) ? File.ReadAllText(a1) : null;
                    var cb = File.Exists(b1) ? File.ReadAllText(b1) : null;
                    synced.TryGetValue(r, out var last);
                    bool aChanged = ca != last, bChanged = cb != last;
                    if (aChanged && bChanged && ca != cb) continue; // conflict: both keep theirs
                    var winner = aChanged ? ca : cb;
                    if (winner == null) continue;
                    foreach (var p in new[] { a1, b1 }) { Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, winner); }
                    synced[r] = winner;
                }
            }
            var pcA = new BoardStore("work") { DeviceName = "PC-A" };
            var pcB = new BoardStore("work") { DeviceName = "PC-B" };
            pcA.Open(fa);
            pcB.Open(fb);
            bool Has(BoardStore st, string text) => st.Data.Tasks.Any(x => x.Text == text);
            pcA.Add(new TaskItem { Text = "z pracy", Day = "2026-10-21" });
            pcA.SaveNow();
            System.Threading.Thread.Sleep(40);
            pcB.Add(new TaskItem { Text = "z domu", Day = "2026-10-21" }); // B never saw A's task: its board.json is newer and wins on the drive
            pcB.SaveNow();
            Drive();
            pcA.CheckDisk(); pcB.CheckDisk();
            pcA.SaveNow(); pcB.SaveNow();
            Drive();
            pcA.CheckDisk(); pcB.CheckDisk();
            Check("sync: two computers saving before the other's change arrived – both end up with both tasks",
                Has(pcA, "z pracy") && Has(pcA, "z domu") && Has(pcB, "z pracy") && Has(pcB, "z domu"));
            var editB = pcB.Data.Tasks.First(x => x.Text == "z pracy");
            editB.Text = "z pracy (zmienione)";
            pcB.Changed(editB);
            pcB.SaveNow();
            pcA.Remove(pcA.Data.Tasks.First(x => x.Text == "z domu"));
            pcA.SaveNow();
            Drive();
            pcA.CheckDisk(); pcB.CheckDisk();
            pcA.SaveNow(); pcB.SaveNow();
            Drive();
            pcA.CheckDisk(); pcB.CheckDisk();
            Check("sync: an edit on one computer and a delete on the other both reach both",
                Has(pcA, "z pracy (zmienione)") && !Has(pcA, "z pracy") && !Has(pcA, "z domu") && Has(pcB, "z pracy (zmienione)") && !Has(pcB, "z domu"));
            // logon on B: the drive still shows yesterday's files; B saves; later the drive brings A's newer file
            pcA.Add(new TaskItem { Text = "nowe w pracy", Day = "2026-10-22" });
            pcA.SaveNow();
            pcB.Add(new TaskItem { Text = "nowe w domu", Day = "2026-10-22" });
            pcB.SaveNow();
            Drive();
            pcA.CheckDisk(); pcB.CheckDisk(); pcA.SaveNow(); pcB.SaveNow(); Drive(); pcA.CheckDisk(); pcB.CheckDisk();
            Check("sync: both computers' new tasks survive every order of saving and copying",
                new[] { "nowe w pracy", "nowe w domu", "z pracy (zmienione)" }.All(x => Has(pcA, x) && Has(pcB, x)));
            // the same, reading the folder first the way the timers do it (in the background), then saving / merging from those reads
            pcA.Add(new TaskItem { Text = "w tle A", Day = "2026-10-23" });
            pcA.SaveFromPrefetch();
            pcB.Add(new TaskItem { Text = "w tle B", Day = "2026-10-23" });
            pcB.SaveFromPrefetch();
            Drive();
            pcA.CheckFromPrefetch(); pcB.CheckFromPrefetch(); pcA.SaveFromPrefetch(); pcB.SaveFromPrefetch(); Drive(); pcA.CheckFromPrefetch(); pcB.CheckFromPrefetch();
            Check("sync from background reads: both computers' tasks reach both, nothing lost on the way",
                new[] { "w tle A", "w tle B", "nowe w pracy", "nowe w domu" }.All(x => Has(pcA, x) && Has(pcB, x)));

            // ----- notes, conflicts, deletions, clocks and broken files between the two computers (0.56)
            void Exchange() { pcA.SaveNow(); pcB.SaveNow(); Drive(); pcA.CheckDisk(); pcB.CheckDisk(); pcA.SaveNow(); pcB.SaveNow(); Drive(); pcA.CheckDisk(); pcB.CheckDisk(); }
            // a clock that is fast: the last stamp (and the parts stamped with it) moved on by `by`
            void Skew(TaskItem t, TimeSpan by)
            {
                var was = t.Modified;
                t.Modified = was + by;
                if (t.Sync?.At is { } parts) foreach (var k in parts.Keys.ToList()) if (parts[k] == was) parts[k] = was + by;
            }
            const string noteDay = "2026-12-01";
            pcA.SetNote(noteDay, "- [ ] z pracy", basis: ""); // typed at work into an empty note
            Exchange();
            bool noteArrived = pcB.Note(noteDay) == "- [ ] z pracy";
            pcB.SetNote(noteDay, "- [x] z pracy\n- z domu", basis: "- [ ] z pracy"); // edited at home after it arrived …
            var homeNote = pcB.Data.Notes![noteDay];
            homeNote.VersionsAt = homeNote.Modified = pcA.Data.Notes![noteDay].Modified.AddHours(-1); // … on a clock an hour behind
            Exchange();
            Check("notes: a note written at work reaches home; edited at home (clock an hour behind) the edit wins on both",
                noteArrived && pcA.Note(noteDay) == "- [x] z pracy\n- z domu" && pcB.Note(noteDay) == pcA.Note(noteDay), $"{noteArrived} A:{pcA.Note(noteDay)} B:{pcB.Note(noteDay)}");
            const string emptyDay = "2026-12-02";
            pcA.SetNote(emptyDay, "ważne", basis: "");
            pcB.Data.Notes![emptyDay] = DayNote.Next(null, "", "PC-B"); // an empty note saved at home without seeing work's …
            pcB.Data.Notes[emptyDay].VersionsAt = pcB.Data.Notes[emptyDay].Modified = DateTime.UtcNow.AddMinutes(5); // … even a newer one
            pcB.MarkDirty();
            Exchange();
            const string bothDay = "2026-12-03";
            pcA.SetNote(bothDay, "plan z pracy", basis: "");
            pcB.SetNote(bothDay, "plan z domu", basis: ""); // both wrote the same day's note before seeing each other's
            Exchange();
            Check("notes: an empty note never wipes a written one; written on both without seeing each other – both texts on both computers",
                pcA.Note(emptyDay) == "ważne" && pcB.Note(emptyDay) == "ważne" && pcA.Note(bothDay) == pcB.Note(bothDay)
                && pcA.Note(bothDay).Contains("plan z pracy") && pcA.Note(bothDay).Contains("plan z domu") && pcA.Conflicts.Count > 0,
                $"A:{pcA.Note(emptyDay)}|{pcA.Note(bothDay).Replace("\n", " ")} B:{pcB.Note(emptyDay)}|{pcB.Note(bothDay).Replace("\n", " ")}");
            // the editor typed over an older text while another computer's version came in: both stay
            pcA.SetNote("2026-12-04", "z innego komputera");
            pcA.SetNote("2026-12-04", "napisane tutaj", basis: "");
            pcA.SetNote("2026-12-05", "z innego komputera");
            pcA.SetNote("2026-12-05", "", basis: "stary tekst");
            Check("notes: typing over a note that changed meanwhile keeps both; an emptied editor never wipes the newer text",
                pcA.Note("2026-12-04").Contains("napisane tutaj") && pcA.Note("2026-12-04").Contains("z innego komputera") && pcA.Note("2026-12-05") == "z innego komputera");

            // the same task edited on both: different parts both stay; the same text on both – the newer one, the other in the bin
            var both = new TaskItem { Text = "wspólne", Day = "2026-12-01" };
            pcA.Add(both);
            Exchange();
            var onA = pcA.Find(both.Id)!; var onB = pcB.Find(both.Id)!;
            onA.Done = true; pcA.Changed(onA);
            onB.Text = "wspólne (dom)"; pcB.Changed(onB);
            Exchange();
            bool partsKept = pcA.Find(both.Id) is { Done: true, Text: "wspólne (dom)" } && pcB.Find(both.Id) is { Done: true, Text: "wspólne (dom)" };
            onA = pcA.Find(both.Id)!; onB = pcB.Find(both.Id)!;
            onA.Text = "tekst z pracy"; pcA.Changed(onA);
            System.Threading.Thread.Sleep(20);
            onB.Text = "tekst z domu"; pcB.Changed(onB);
            Exchange();
            bool InBin(BoardStore st, string text) => st.Data.Bin?.Any(e => e.Task.Text == text && !e.Purged) == true;
            Check("sync: both computers edit one task – a rename on one and 'done' on the other both stay; the same text changed on both: the newer wins, the other is kept in the bin",
                partsKept && pcA.Find(both.Id)?.Text == "tekst z domu" && pcB.Find(both.Id)?.Text == "tekst z domu" && InBin(pcA, "tekst z pracy") && InBin(pcB, "tekst z pracy")
                && pcA.Data.Bin!.Count(e => e.Task.Text == "tekst z pracy") == 1,
                $"{partsKept} A:{pcA.Find(both.Id)?.Text} B:{pcB.Find(both.Id)?.Text} binA:{InBin(pcA, "tekst z pracy")} binB:{InBin(pcB, "tekst z pracy")}");
            // delete on one, edit on the other (neither saw the other's change): deleted on both, the edit kept in the bin
            var race = new TaskItem { Text = "wyścig", Day = "2026-12-02" };
            pcA.Add(race);
            Exchange();
            var raceB = pcB.Find(race.Id)!;
            raceB.Text = "wyścig (poprawione)"; pcB.Changed(raceB);
            System.Threading.Thread.Sleep(20);
            pcA.Remove(pcA.Find(race.Id)!);
            Exchange();
            Exchange();
            Check("sync: a task deleted on one computer while edited on the other is gone on both – never brought back – and the edited version waits in the bin",
                pcA.Find(race.Id) == null && pcB.Find(race.Id) == null && InBin(pcA, "wyścig (poprawione)") && InBin(pcB, "wyścig (poprawione)"),
                $"A:{pcA.Find(race.Id)?.Text} B:{pcB.Find(race.Id)?.Text}");
            // a fast clock at work (an hour ahead): home's later edit still wins, on both
            var skew = new TaskItem { Text = "zegar", Day = "2026-12-03" };
            pcA.Add(skew);
            Skew(skew, TimeSpan.FromHours(1));
            pcA.MarkDirty();
            Exchange();
            var skewB = pcB.Find(skew.Id)!;
            skewB.Text = "zegar (dom)"; pcB.Changed(skewB);
            Exchange();
            Check("sync: one computer's clock an hour fast – an edit made after seeing its change still wins on both",
                pcA.Find(skew.Id)?.Text == "zegar (dom)" && pcB.Find(skew.Id)?.Text == "zegar (dom)" && pcB.ClockAhead != null,
                $"A:{pcA.Find(skew.Id)?.Text} B:{pcB.Find(skew.Id)?.Text} ahead:{pcB.ClockAhead}");
            // a third computer's file arriving half-written: skipped (never read as "everything deleted"), read once whole
            int tasksBefore = pcB.Data.Tasks.Count;
            var third = Path.Combine(fb, "devices", "board-PC-C.json");
            File.WriteAllText(third, "{\n  \"Version\": 3,\n  \"Tasks\": [\n    {\n      \"Id\": \"c1\",\n      \"Text\": \"z trzeci");
            pcB.CheckDisk();
            bool skipped = pcB.Data.Tasks.Count == tasksBefore && pcB.DeviceSyncs.Any(d => d.Computer == "PC-C" && d.Problem != null);
            File.WriteAllText(third, System.Text.Json.JsonSerializer.Serialize(new BoardData { Tasks = { new TaskItem { Id = "c1", Text = "z trzeciego" } } }, Json.Options));
            pcB.CheckDisk();
            Check("sync: a half-written file of another computer is skipped (nothing lost, shown in the sync health), read when whole",
                skipped && Has(pcB, "z trzeciego") && pcB.Data.Tasks.Count == tasksBefore + 1 && pcB.DeviceSyncs.Any(d => d.Computer == "PC-C" && d.Problem == null && d.Changes != null),
                $"{skipped} {pcB.Data.Tasks.Count}/{tasksBefore}");
            File.Delete(third);
            // a file of an older version (no part times, no note counters): merged as before – the newer copy as a whole
            var legacyT = new TaskItem { Id = "old1", Text = "stare", Modified = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc) };
            var legacyNewer = new TaskItem { Id = "old1", Text = "stare (nowsze)", Modified = new DateTime(2026, 11, 2, 0, 0, 0, DateTimeKind.Utc) };
            var legacyMerged = BoardStore.Merge(new BoardData { Tasks = { legacyT }, Notes = new() { ["2026-11-01"] = new DayNote { Text = "a", Modified = new DateTime(2026, 11, 1) } } },
                new BoardData { Tasks = { legacyNewer }, Notes = new() { ["2026-11-01"] = new DayNote { Text = "b", Modified = new DateTime(2026, 11, 2) } } });
            pcA.ForceSync();
            Check("sync: files of older versions merge as before (newer whole task / note wins); 'Synchronizuj teraz' reads every file again",
                legacyMerged.Tasks.Single().Text == "stare (nowsze)" && legacyMerged.Notes!["2026-11-01"].Text == "b" && pcA.LastForcedSync != null
                && pcA.DeviceSyncs.Any(d => d.Computer == "PC-B"));
            try { Directory.Delete(fa, true); Directory.Delete(fb, true); } catch { }

            // the same for the settings: each computer writes its own file, the newest one is taken
            if (Arg("--data") is { } devSet)
            {
                var legacyS = Path.Combine(devSet, SharedSettings.FileName);
                SharedSettings.Device = "PC-A";
                var setA = new AppSettings { Theme = "dark" };
                setA.Weather.City = "Kraków";
                SharedSettings.Push(setA);
                System.Threading.Thread.Sleep(20);
                SharedSettings.Device = "PC-B";
                var setB = new AppSettings { Theme = "light", SharedModified = setA.SharedModified, SharedPath = setA.SharedPath, SharedBaseline = setA.SharedBaseline, SharedHash = null };
                setB.Weather.City = "Kraków";
                SharedSettings.Push(setB); // a change on B
                SharedSettings.Device = "PC-A";
                var gotA = SharedSettings.Pull(setA);
                Check("shared settings: a change on another computer comes over from its own file", setA.Theme == "light" && gotA.Contains(nameof(AppSettings.Theme)));
                // each computer changes a different setting without having seen the other's file yet (the drive was
                // slow): per setting the newer change wins, so both stay on both
                setA.Weather.City = "Gdańsk";
                SharedSettings.Push(setA);
                System.Threading.Thread.Sleep(20);
                SharedSettings.Device = "PC-B";
                setB.Accent = "#FF8800"; // B never read A's new city: A's file isn't on B's drive yet
                var fileA = Path.Combine(devSet, "devices", "settings-PC-A.json");
                File.Move(fileA, fileA + ".away", true);
                SharedSettings.Push(setB);
                File.Move(fileA + ".away", fileA, true);
                SharedSettings.Device = "PC-A";
                SharedSettings.Pull(setA);
                SharedSettings.Device = "PC-B";
                SharedSettings.Pull(setB);
                Check("shared settings: one setting changed on each computer at the same time – both changes survive on both",
                    setA.Weather.City == "Gdańsk" && setA.Accent == "#FF8800" && setB.Weather.City == "Gdańsk" && setB.Accent == "#FF8800",
                    $"A {setA.Weather.City}/{setA.Accent}, B {setB.Weather.City}/{setB.Accent}");
                SharedSettings.Device = null;
                foreach (var sf3 in Directory.GetFiles(Path.Combine(devSet, "devices"), "settings-PC-*.json")) File.Delete(sf3);
                if (File.Exists(legacyS)) File.Delete(legacyS);
            }
            var carried = new TaskItem { Text = "długie", Day = "2026-10-05", Started = true };
            carried.NoteMove("2026-10-05", "2026-10-06", "2026-10-08");
            carried.NoteMove("2026-10-06", "2026-10-08", "2026-10-08");
            Check("continued: past days kept when moving forward, dropped when moving back",
                carried.WorkedDays!.SequenceEqual(new[] { "2026-10-05", "2026-10-06" }) && Do(() => carried.NoteMove("2026-10-08", "2026-10-06", "2026-10-08")) && carried.WorkedDays!.SequenceEqual(new[] { "2026-10-05" }));
            Check("progress: checklist counts as part of a task", new TaskItem { Checklist = new() { new() { Done = true }, new(), new(), new() { Done = true } } }.Progress == 0.5);
            var sundayRule = new RecurringRule { Pattern = "daily", Start = "2026-10-30", SkipSundaysHolidays = true };
            Check("series: skip Sundays and holidays (1 Nov 2026 = Sunday + All Saints, 11 Nov = holiday)",
                sundayRule.Occurs(new DateTime(2026, 10, 31)) && !sundayRule.Occurs(new DateTime(2026, 11, 1)) && !sundayRule.Occurs(new DateTime(2026, 11, 11)) && sundayRule.Occurs(new DateTime(2026, 11, 12)));
            Check("day marks: HO is a frame by default, BŚU a fill", new MarkType { Code = "HO" }.Ring && !new MarkType { Code = "BŚU" }.Ring && new MarkType { Code = "BŚU", Style = "ring" }.Ring);
            const string subJson = """
            {"object":"page","id":"2222aaaa-2222-bbbb-3333-cccc4444dddd","url":"https://www.notion.so/x","properties":{
              "Name":{"type":"title","title":[{"plain_text":"Podzadanie"}]},
              "Parent item":{"type":"relation","relation":[{"id":"1111aaaa-2222-bbbb-3333-cccc4444dddd"}]}}}
            """;
            using (var sj = System.Text.Json.JsonDocument.Parse(subJson))
                Check("notion: sub-item knows its main task", NotionSync.ParsePage(sj.RootElement)!.ParentId == "1111aaaa2222bbbb3333cccc4444dddd");
            var restoreStore = new BoardStore("work");
            restoreStore.Open(Path.Combine(dir, "restore"));
            restoreStore.Add(new TaskItem { Text = "z kopii" });
            restoreStore.SaveNow();
            var copyFile = Path.Combine(dir, "restore", "copy.json");
            File.Copy(restoreStore.FilePath, copyFile);
            restoreStore.ClearTasks();
            restoreStore.Add(new TaskItem { Text = "nowe" });
            Check("restore from a backup file (and Ctrl+Z back)", restoreStore.RestoreFrom(copyFile) && restoreStore.Data.Tasks.Single().Text == "z kopii"
                && restoreStore.Undo() && restoreStore.Data.Tasks.Single().Text == "nowe");
            Check("multi-day: '3d' = 3 workdays (Fri 9 Oct → Tue 13 Oct)", SmartAdd.Parse("Raport 3d", cats, wed).Days == 3 && SmartAdd.Parse("Raport 3d", cats, wed).Text == "Raport"
                && BoardWindow.PlanEndAfter("2026-10-09", 3) == "2026-10-13");
            var planned = new TaskItem { Text = "p", Day = "2026-10-12", PlanEnd = "2026-10-14" };
            planned.NoteMove("2026-10-12", "2026-10-15", "2026-10-12");
            Check("multi-day: moving past the planned end drops the plan", planned.PlanEnd == null);
            var wx = WeatherService.Parse("""{"daily":{"time":["2026-10-12","2026-10-13"],"weather_code":[3,61],"temperature_2m_max":[12.4,13.0],"temperature_2m_min":[7.1,null],"precipitation_probability_max":[67,null]}}""");
            Check("weather: forecast parsed (code, max/min, rain chance)", wx.Count == 2 && wx[new DateTime(2026, 10, 12)].Code == 3 && wx[new DateTime(2026, 10, 12)].Rain == 67
                && wx[new DateTime(2026, 10, 13)].Rain == null && WeatherService.Describe(61).Symbol == "🌧");
            var sealedToken = NotionSync.Protect("ntn_test_token_1234567890");
            Check("notion: token encrypted (DPAPI), not stored in plain text", sealedToken != null && !sealedToken.Contains("ntn_test"));

            // checklist copies are independent; Notion link title from the slug
            var withList = new TaskItem { Text = "x", Checklist = new() { new CheckItem { Text = "a" } } };
            var cloned = withList.Clone();
            cloned.Checklist![0].Done = true;
            Check("checklist is deep-copied", !withList.Checklist[0].Done);
            var link = ExternalDrop.FromLink("https://www.notion.so/awaken/Nowa-Woda-do-Tuathan-3333444455556666777788889999aaaa?pvs=4", null);
            Check("dropped Notion link → linked task with title", link.Text == "Nowa Woda do Tuathan" && link.NotionId == "3333444455556666777788889999aaaa");

            // categories
            var defaults = new BoardData { Categories = Category.DefaultsFor("work"), CategoriesModified = DateTime.MinValue.AddTicks(1) };
            var edited = new BoardData { Categories = new() { new Category { Name = "Moja", Color = "#123456" } }, CategoriesModified = DateTime.UtcNow };
            Check("edited categories beat defaults from a fresh PC (both directions)",
                BoardStore.Merge(defaults, edited).Categories!.Single().Name == "Moja" && BoardStore.Merge(edited, defaults).Categories!.Single().Name == "Moja");
            Check("toggle category prefix",
                BoardWindow.ToggleCategory("[ART] Model", "ART") == "Model"
                && BoardWindow.ToggleCategory("Model", "Meeting") == "[Meeting] Model"
                && BoardWindow.ToggleCategory("[ART][Meeting] Sync", "meeting") == "[ART] Sync");

            // holidays + iCal
            Check("Polish days off (Easter Monday 2026 = 6 Apr, Corpus Christi = 4 Jun, Wigilia 2026)",
                PolishHolidays.DayOff(new DateTime(2026, 4, 6)) != null && PolishHolidays.DayOff(new DateTime(2026, 6, 4)) != null
                && PolishHolidays.DayOff(new DateTime(2026, 12, 24)) != null && PolishHolidays.DayOff(new DateTime(2026, 10, 7)) == null);
            var ics = "BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nUID:a\r\nDTSTART;TZID=Europe/Warsaw:20261005T100000\r\nDTEND;TZID=Europe/Warsaw:20261005T101500\r\n"
                    + "RRULE:FREQ=WEEKLY;BYDAY=MO,WE;COUNT=6\r\nEXDATE;TZID=Europe/Warsaw:20261007T100000\r\nSUMMARY:Daily\\, standup\r\nEND:VEVENT\r\n"
                    + "BEGIN:VEVENT\r\nUID:a\r\nRECURRENCE-ID;TZID=Europe/Warsaw:20261012T100000\r\nDTSTART;TZID=Europe/Warsaw:20261012T120000\r\n"
                    + "DTEND;TZID=Europe/Warsaw:20261012T121500\r\nSUMMARY:Daily (przesunięty)\r\nEND:VEVENT\r\n"
                    + "BEGIN:VEVENT\r\nUID:b\r\nDTSTART;VALUE=DATE:20261111\r\nDTEND;VALUE=DATE:20261112\r\nSUMMARY:Urlop\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n";
            var evs = Ics.Parse(ics, "test", "events", new DateTime(2026, 1, 1), new DateTime(2026, 12, 31));
            var daily = evs.Where(e => e.Title.StartsWith("Daily")).OrderBy(e => e.Start).ToList();
            Check("iCal: weekly BYDAY + COUNT + EXDATE + moved occurrence",
                daily.Count == 5 && daily[0].Start == new DateTime(2026, 10, 5, 10, 0, 0) && daily[0].Title == "Daily, standup"
                && !daily.Any(e => e.Start.Date == new DateTime(2026, 10, 7))
                && daily.Any(e => e.Start == new DateTime(2026, 10, 12, 12, 0, 0) && e.Title == "Daily (przesunięty)")
                && !daily.Any(e => e.Start == new DateTime(2026, 10, 12, 10, 0, 0)));
            Check("iCal: all-day event", evs.Any(e => e.AllDay && e.Title == "Urlop" && e.Start == new DateTime(2026, 11, 11) && e.End == new DateTime(2026, 11, 12)));

            // undo: edit, delete, add, day mark
            var cur = store.Data.Tasks[0];
            store.Checkpoint(); cur.Text = "zmienione"; store.Changed(cur);
            store.Undo();
            Check("undo text edit", store.Data.Tasks[0].Text == "test");
            store.Checkpoint(); store.Remove(store.Data.Tasks[0]);
            store.Undo();
            Check("undo delete", store.Data.Tasks.Count == 1 && store.Data.Tasks[0].Text == "test");
            store.Checkpoint(); store.Archive(store.Data.Tasks[0]);
            store.Undo();
            Check("undo archive", !store.Data.Tasks[0].Archived);
            store.Checkpoint(); store.AddRule(new RecurringRule { Text = "x", Start = "2026-10-05" });
            store.Undo();
            Check("undo new series", store.Data.Rules.All(r => r.Deleted));
            store.Checkpoint(); store.Add(new TaskItem { Text = "nowe" });
            store.Undo();
            Check("undo add", store.Data.Tasks.Count == 1);
            store.Checkpoint(); store.SetDayMark("2026-10-08", "HO");
            store.Undo();
            Check("undo day mark", store.DayMark("2026-10-08") == null);

            // persistence + daily backup
            store.SaveNow();
            var reread = new BoardStore();
            reread.Open(dir);
            Check("save + reload keeps tasks", reread.Data.Tasks.Count == 1 && reread.Data.Tasks[0].Text == "test");
            Check("daily backup written", File.Exists(Path.Combine(dir, "backup", DateTime.Today.ToString("yyyy-MM-dd") + ".json")));

            // parsing
            Check("hours: 2 / 1,5 / 90 min / 1h 30m / 2h",
                NotionImport.ParseHours("2") == 2 && NotionImport.ParseHours("1,5") == 1.5 && NotionImport.ParseHours("90 min") == 1.5
                && NotionImport.ParseHours("1h 30m") == 1.5 && NotionImport.ParseHours("2h") == 2 && NotionImport.ParseHours("") == null);
            var tags = TaskItem.Tags("[ART][Ogrywki] Covert Camp - test", out var rest);
            Check("tags parsed", tags.Count == 2 && tags[0] == "ART" && tags[1] == "OGRYWKI" && rest == "Covert Camp - test");

            // the board's rows: a task's hours go to its second line, a meeting's stay in front; review / tests wait for others
            var timed = new TaskItem { Text = "Raport", Time = "14:00", End = "16:00" };
            var meetingTask = new TaskItem { Text = "[Meeting] Sprint", Time = "10:00" };
            Check("row hours: a task's on the second line, a meeting's in front, none without",
                BoardWindow.TimeRange(timed) == "14:00–16:00" && !BoardWindow.TimeInFirstLine(timed)
                && BoardWindow.TimeRange(meetingTask) == "10:00" && BoardWindow.TimeInFirstLine(meetingTask)
                && BoardWindow.TimeRange(new TaskItem { Text = "x" }) == null && !BoardWindow.TimeInFirstLine(new TaskItem { Text = "[Meeting] x" }),
                $"{BoardWindow.TimeRange(timed)} {BoardWindow.TimeInFirstLine(timed)} {BoardWindow.TimeInFirstLine(meetingTask)}");
            Check("waiting for others: review and tests, not held, done or in progress",
                BoardWindow.WaitsOnOthers(new TaskItem { Started = true, Review = true }) && BoardWindow.WaitsOnOthers(new TaskItem { Started = true, Testing = true })
                && !BoardWindow.WaitsOnOthers(new TaskItem { Started = true, Review = true, Hold = true }) && !BoardWindow.WaitsOnOthers(new TaskItem { Done = true, Review = true })
                && !BoardWindow.WaitsOnOthers(new TaskItem { Started = true }));
            // progress: done this week and the streak (Wed 7 Oct 2026; Tue, Mon (archived) and Fri (by its history) done,
            // Thu 1 Oct nothing; the weekend doesn't break it; today counts once something is done on it)
            var wed7 = new DateTime(2026, 10, 7);
            bool IsWd(DateTime d) => d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday);
            var done3 = new System.Collections.Generic.List<TaskItem>
            {
                new() { Day = "2026-10-06", Done = true }, new() { Day = "2026-10-05", Done = true, Archived = true },
                new() { Day = "2026-10-07", WorkedDays = new() { "2026-10-02" }, DayStates = new() { ["2026-10-02"] = "done" } },
                new() { Day = "2026-10-07" }, new() { Day = "2026-10-08", Done = true }, new() { Day = "2026-09-30", Done = true },
            };
            int streakBefore = BoardWindow.DoneStreak(BoardWindow.DoneDays(done3), wed7, IsWd), weekBefore = BoardWindow.DoneInWeek(done3, wed7);
            done3.Add(new TaskItem { Day = "2026-10-07", Done = true });
            int streakAfter = BoardWindow.DoneStreak(BoardWindow.DoneDays(done3), wed7, IsWd), weekAfter = BoardWindow.DoneInWeek(done3, wed7);
            Check("progress: done this week (Monday to today) and days in a row with something done",
                streakBefore == 3 && weekBefore == 2 && streakAfter == 4 && weekAfter == 3
                && BoardWindow.DoneStreak(new System.Collections.Generic.HashSet<string>(), wed7, IsWd) == 0,
                $"{streakBefore} {weekBefore} {streakAfter} {weekAfter}");
        }
        catch (Exception ex) { log.Add("FAIL  exception: " + ex); }
        finally { try { Directory.Delete(dir, true); } catch { } }
        File.WriteAllLines(outFile, log);
    }

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
}
