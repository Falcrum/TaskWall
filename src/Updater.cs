using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace TaskWall;

/// <summary>
/// Updates through the cloud folder (next to board.json of the first account): the computer with the newest version
/// leaves its installer there as TaskWall-Setup.exe; the others notice it on start (and every few hours) and offer to
/// update. No server, no internet download – the same Google Drive / OneDrive that syncs the tasks.
/// </summary>
static class Updater
{
    public const string FileName = "TaskWall-Setup.exe";
    static readonly DispatcherTimer Timer = new() { Interval = TimeSpan.FromHours(6) };
    static bool _asking;

    public static Version Mine => typeof(App).Assembly.GetName().Version ?? new Version(0, 0);

    /// <summary>Where the shared installer lives (the first account's data folder).</summary>
    public static string? Folder => App.Settings.Accounts.FirstOrDefault()?.Folder is { Length: > 0 } f ? f : null;
    public static string? SetupPath => Folder is { } f ? Path.Combine(f, FileName) : null;

    public static Version? VersionOf(string path) => Read(path).Version;

    /// <summary>What lies at <paramref name="path"/>: nothing, an installer of a known version, or a file we can't read
    /// (still syncing, an online-only placeholder that didn't download, locked) – never overwrite that one.</summary>
    public static (bool Exists, Version? Version) Read(string path)
    {
        try
        {
            if (!File.Exists(path)) return (false, null);
            var v = FileVersionInfo.GetVersionInfo(path).FileVersion;
            return (true, Version.TryParse(v, out var ver) ? ver : null);
        }
        catch (Exception ex) { Log.Error("read installer version " + path, ex); return (true, null); }
    }

    /// <summary>Every account's data folder: computers can list their accounts in a different order, and the newer
    /// installer may sit in any of them.</summary>
    public static string[] Folders => App.Settings.Accounts.Select(a => a.Folder).Where(f => !string.IsNullOrWhiteSpace(f))
        .Select(f => f!).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    /// <summary>When the last check ran and what it found (shown in Settings → Program).</summary>
    public static DateTime? LastCheck { get; private set; }
    public static string? LastResult { get; private set; }

    public static void Start()
    {
        if (Dev.Arg("--data") != null) return; // dev runs never update or publish
        Timer.Tick += (_, _) => _ = Check(manual: false);
        Timer.Start();
        // a moment after start: the cloud drive may still be mounting
        var once = new DispatcherTimer { Interval = TimeSpan.FromSeconds(45) };
        once.Tick += (_, _) => { once.Stop(); _ = Check(manual: false); };
        once.Start();
    }

    /// <summary>
    /// Looks into every data folder now. A newer installer → offer it (on its own only once per version, from Settings
    /// always); ours newer → leave ours in the first folder. <paramref name="manual"/>: the user pressed "Sprawdź" –
    /// always say what was found.
    /// </summary>
    public static async Task Check(bool manual)
    {
        if (_asking)
        {
            if (manual) MessageBox.Show(L.T("Sprawdzanie aktualizacji już trwa."), "TaskWall");
            return;
        }
        var folders = Folders;
        if (folders.Length == 0)
        {
            Done(L.T("Brak folderu danych."));
            if (manual) MessageBox.Show(L.T("Aktualizacje: brak folderu danych."), "TaskWall");
            return;
        }
        _asking = true;
        try
        {
            var found = await Task.Run(() => folders.Select(f => Path.Combine(f, FileName)).Select(p => (Path: p, Info: Read(p))).ToArray());
            var newest = found.Where(x => x.Info.Version != null).OrderByDescending(x => x.Info.Version).FirstOrDefault();
            if (newest.Info.Version is { } theirs && theirs > Mine)
            {
                Done(L.F("Jest nowsza wersja {0}.", theirs.ToString(3)));
                if (!manual && App.Settings.SkippedUpdate == theirs.ToString()) return;
                Offer(newest.Path, theirs);
                return;
            }
            // nothing newer: keep the first folder's installer current for the other computers
            var target = found[0];
            string? published = null;
            if (!target.Info.Exists || (target.Info.Version != null && target.Info.Version < Mine))
                published = await Publish(target.Path);
            else if (target.Info.Exists && target.Info.Version == null)
                published = L.T("Pliku instalatora w folderze nie da się teraz odczytać (może jeszcze się synchronizuje) – zostawiam go.");
            var msg = L.F("Masz najnowszą wersję ({0}).", Mine.ToString(3));
            Done(msg);
            if (manual)
            {
                var where = string.Join("\n", found.Select(x => "• " + x.Path + " – " + (!x.Info.Exists ? L.T("brak pliku")
                    : x.Info.Version is { } v ? L.F("wersja {0}", v.ToString(3)) : L.T("nie da się odczytać"))));
                MessageBox.Show(msg + "\n\n" + L.T("Sprawdzone foldery:") + "\n" + where + (published != null ? "\n\n" + published : ""), "TaskWall");
            }
        }
        catch (Exception ex)
        {
            Log.Error("update check", ex);
            Done(L.T("Sprawdzanie nie powiodło się."));
            if (manual) MessageBox.Show(L.T("Nie udało się sprawdzić aktualizacji:") + "\n" + ex.Message, "TaskWall", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { _asking = false; }
    }

    static void Done(string result) { LastCheck = DateTime.Now; LastResult = result; }

    static void Offer(string setup, Version theirs)
    {
        GlassWindow.EndOverlays();
        var answer = MessageBox.Show(
            L.F("Jest nowsza wersja TaskWall: {0} (masz {1}).\nInstalator czeka w folderze danych:\n{2}\n\nZaktualizować teraz? Program uruchomi się ponownie, zadania i ustawienia zostają.", theirs.ToString(3), Mine.ToString(3), setup),
            "TaskWall", MessageBoxButton.YesNo, MessageBoxImage.Information);
        if (answer != MessageBoxResult.Yes)
        {
            App.Settings.SkippedUpdate = theirs.ToString(); // don't ask again for this version (Settings → Info can still update)
            SettingsStore.Save(App.Settings);
            return;
        }
        _ = Install(setup);
    }

    /// <summary>Copies the installer out of the cloud folder and runs it silently (it closes this copy and starts the new one).</summary>
    public static async Task Install(string setup)
    {
        try
        {
            var temp = Path.Combine(Path.GetTempPath(), "TaskWall-Setup-" + Guid.NewGuid().ToString("N")[..6] + ".exe");
            await Task.Run(() => File.Copy(setup, temp, true));
            Process.Start(new ProcessStartInfo(temp, "--install --quiet") { UseShellExecute = false });
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            Log.Error("update", ex);
            MessageBox.Show(L.T("Nie udało się uruchomić aktualizacji:") + "\n" + ex.Message, "TaskWall", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>
    /// Leaves this version's installer in the folder for the other computers – only from an installed, self-contained
    /// copy (the installed exe is the installer itself), never from a dev build or the small .NET-dependent exe.
    /// </summary>
    static async Task<string?> Publish(string setup)
    {
        try
        {
            var me = Environment.ProcessPath;
            if (me == null || !Installer.IsRunningInstalled || new FileInfo(me).Length < 50_000_000)
                return L.T("Ta kopia nie jest zainstalowaną wersją z instalatora, więc nie zostawia go innym komputerom.");
            await Task.Run(() =>
            {
                var tmp = setup + ".tmp"; // cloud clients skip *.tmp until it's renamed
                File.Copy(me, tmp, true);
                File.Move(tmp, setup, true);
            });
            Log.Error($"published installer {Mine} to {setup}");
            return L.F("Zostawiono instalator wersji {0} dla innych komputerów.", Mine.ToString(3));
        }
        catch (Exception ex) { Log.Error("publish installer", ex); return L.T("Nie udało się zapisać instalatora w folderze:") + " " + ex.Message; }
    }
}
