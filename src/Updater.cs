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
/// update – and, independent of any folder, the releases on GitHub (<see cref="GitHub"/>): every new version pushed to
/// main gets its installer published there by the repository's release workflow, so an update made on any computer is
/// found even when the data folders don't sync.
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
        _asking = true;
        try
        {
            // both sources at once: the data folders in the cloud and the releases on GitHub (each answers on its own:
            // a folder that isn't syncing doesn't hide a release, GitHub out of reach doesn't hide the folder)
            var cloudTask = Task.Run(() => folders.Select(f => Path.Combine(f, FileName)).Select(p => (Path: p, Info: Read(p))).ToArray());
            var gitTask = GitHub.Latest();
            var found = await cloudTask;
            var git = await gitTask;
            var mine = V3(Mine);
            var newest = found.Where(x => x.Info.Version != null).OrderByDescending(x => x.Info.Version).FirstOrDefault();
            var cloudV = newest.Info.Version is { } cv ? V3(cv) : null;
            var gitV = git.Release;
            if (cloudV != null && cloudV > mine && (gitV == null || cloudV >= gitV))
            {
                Done(L.F("Jest nowsza wersja {0}.", cloudV.ToString(3)));
                if (!manual && App.Settings.SkippedUpdate == cloudV.ToString()) return;
                Offer(newest.Path, cloudV);
                return;
            }
            if (gitV != null && gitV > mine && git.Url != null)
            {
                Done(L.F("Jest nowsza wersja {0} (GitHub).", gitV.ToString(3)));
                if (!manual && App.Settings.SkippedUpdate == gitV.ToString()) return;
                OfferDownload(git.Url, gitV, git.Size);
                return;
            }
            // nothing newer: keep the first folder's installer current for the other computers
            string? published = null;
            if (found.Length > 0)
            {
                var target = found[0];
                if (!target.Info.Exists || (target.Info.Version != null && target.Info.Version < Mine))
                    published = await Publish(target.Path);
                else if (target.Info.Exists && target.Info.Version == null)
                    published = L.T("Pliku instalatora w folderze nie da się teraz odczytać (może jeszcze się synchronizuje) – zostawiam go.");
            }
            var msg = L.F("Masz najnowszą wersję ({0}).", Mine.ToString(3));
            // the code on GitHub is newer than any installer: a version was pushed without its release (yet) – said, so it
            // never goes unnoticed again
            if (git.Main is { } main && main > mine && (gitV == null || main > gitV))
            {
                msg += " " + L.F("Na GitHubie jest już wersja {0}, ale jeszcze bez instalatora (wydanie powstaje samo kilka minut po wysłaniu kodu).", main.ToString(3));
                Log.Error($"update: GitHub's main is at {main} but its latest release is {gitV?.ToString() ?? "none"}");
            }
            Done(msg);
            if (manual)
            {
                var where = string.Join("\n", found.Select(x => "• " + x.Path + " – " + (!x.Info.Exists ? L.T("brak pliku")
                    : x.Info.Version is { } v ? L.F("wersja {0}", v.ToString(3)) : L.T("nie da się odczytać"))));
                var gitLine = git.Error != null ? L.F("GitHub: nie udało się sprawdzić ({0}).", git.Error)
                    : gitV != null ? L.F("GitHub: najnowsze wydanie {0}.", gitV.ToString(3)) : L.T("GitHub: brak wydań.");
                MessageBox.Show(msg + "\n\n" + gitLine + (found.Length > 0 ? "\n\n" + L.T("Sprawdzone foldery:") + "\n" + where : "")
                    + (published != null ? "\n\n" + published : ""), "TaskWall");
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

    /// <summary>Major.minor.build: a tag "v0.59.1" and the file version 0.59.1.0 are the same version.</summary>
    public static Version V3(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    /// <summary>
    /// The releases of the public repository: every push of a new version to main builds its installer and publishes it
    /// as a release (.github/workflows/release.yml), so this finds an update whichever computer made it and wherever its
    /// data folder is. Read without an account; nothing about the user is sent.
    /// </summary>
    public static class GitHub
    {
        public const string Repo = "Falcrum/TaskWall";
        static readonly System.Net.Http.HttpClient Api = Client(TimeSpan.FromSeconds(20));
        static readonly System.Net.Http.HttpClient Download = Client(TimeSpan.FromMinutes(15));

        static System.Net.Http.HttpClient Client(TimeSpan timeout)
        {
            var c = new System.Net.Http.HttpClient { Timeout = timeout };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("TaskWall-updater");
            return c;
        }

        /// <summary>The latest release (its version and installer) and the version in main's project file; Error when unreachable.</summary>
        public static async Task<(Version? Release, string? Url, long Size, Version? Main, string? Error)> Latest()
        {
            Version? release = null, main = null;
            string? url = null, error = null;
            long size = 0;
            try
            {
                using var resp = await Api.GetAsync($"https://api.github.com/repos/{Repo}/releases/latest");
                if (resp.IsSuccessStatusCode)
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                    var tag = doc.RootElement.GetProperty("tag_name").GetString() ?? "";
                    if (Version.TryParse(tag.TrimStart('v', 'V'), out var v)) release = V3(v);
                    foreach (var a in doc.RootElement.GetProperty("assets").EnumerateArray())
                        if (string.Equals(a.GetProperty("name").GetString(), FileName, StringComparison.OrdinalIgnoreCase))
                        {
                            url = a.GetProperty("browser_download_url").GetString();
                            size = a.GetProperty("size").GetInt64();
                        }
                }
                else if (resp.StatusCode != System.Net.HttpStatusCode.NotFound) error = "HTTP " + (int)resp.StatusCode; // 404: no release yet
            }
            catch (Exception ex) { error = ex.Message; }
            try
            {
                var csproj = await Api.GetStringAsync($"https://raw.githubusercontent.com/{Repo}/main/TaskWall.csproj");
                var m = System.Text.RegularExpressions.Regex.Match(csproj, @"<Version>([0-9.]+)</Version>");
                if (m.Success && Version.TryParse(m.Groups[1].Value, out var mv)) main = V3(mv);
            }
            catch (Exception ex) { error ??= ex.Message; }
            if (error != null) Log.Error("update check on GitHub: " + error);
            return (release, url, size, main, error);
        }

        /// <summary>Downloads the installer next to the temp files (a partial file never runs) and checks it is that version.</summary>
        public static async Task<string> Fetch(string url, Version version)
        {
            var path = Path.Combine(Path.GetTempPath(), $"TaskWall-Setup-{version.ToString(3)}.exe");
            var part = path + ".part";
            using (var resp = await Download.GetAsync(url, System.Net.Http.HttpCompletionOption.ResponseHeadersRead))
            {
                resp.EnsureSuccessStatusCode();
                await using var src = await resp.Content.ReadAsStreamAsync();
                await using var dst = File.Create(part);
                await src.CopyToAsync(dst);
            }
            File.Move(part, path, true);
            if (Read(path).Version is not { } got || V3(got) != version)
            {
                File.Delete(path);
                throw new InvalidDataException(L.F("Pobrany plik nie jest instalatorem wersji {0}.", version.ToString(3)));
            }
            return path;
        }
    }

    static void OfferDownload(string url, Version theirs, long size)
    {
        GlassWindow.EndOverlays();
        var answer = MessageBox.Show(
            L.F("Jest nowsza wersja TaskWall: {0} (masz {1}).\nInstalator jest na GitHubie ({2} MB).\n\nPobrać i zaktualizować teraz? Program uruchomi się ponownie, zadania i ustawienia zostają.", theirs.ToString(3), Mine.ToString(3), Math.Max(1, size / 1048576)),
            "TaskWall", MessageBoxButton.YesNo, MessageBoxImage.Information);
        if (answer != MessageBoxResult.Yes)
        {
            App.Settings.SkippedUpdate = theirs.ToString(); // don't ask again for this version (Settings → Info can still update)
            SettingsStore.Save(App.Settings);
            return;
        }
        _ = DownloadAndInstall(url, theirs);
    }

    static async Task DownloadAndInstall(string url, Version version)
    {
        Done(L.F("Pobieram wersję {0}…", version.ToString(3)));
        try
        {
            var setup = await GitHub.Fetch(url, version);
            Process.Start(new ProcessStartInfo(setup, "--install --quiet") { UseShellExecute = false });
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            Log.Error("update download", ex);
            Done(L.T("Pobieranie aktualizacji nie powiodło się."));
            MessageBox.Show(L.T("Nie udało się pobrać aktualizacji:") + "\n" + ex.Message, "TaskWall", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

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
