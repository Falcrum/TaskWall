using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace TaskWall;

static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // keep Polish letters readable
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };
}

static class Log
{
    static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TaskWall");

    public static void Error(string what, Exception? ex = null)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.AppendAllText(Path.Combine(Dir, "error.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {what}{(ex != null ? ": " + ex : "")}{Environment.NewLine}");
        }
        catch { /* logging must never crash the app */ }
    }
}

/// <summary>
/// Files in the cloud folder are never seen half-written: the text goes to "name.tmp" (the sync clients skip *.tmp),
/// is flushed to the disk, and only then takes the file's place in one step. A file the sync client holds for a moment
/// is tried again a few times.
/// </summary>
static class SafeFile
{
    public static void WriteTemp(string tmp, string text)
    {
        var bytes = new UTF8Encoding(false).GetBytes(text);
        using var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None);
        fs.Write(bytes, 0, bytes.Length);
        fs.Flush(true); // on the disk before it replaces anything
    }

    public static void Replace(string tmp, string path)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { File.Move(tmp, path, true); return; }
            catch (IOException) when (attempt < 6) { Thread.Sleep(120); }
            catch (UnauthorizedAccessException) when (attempt < 6) { Thread.Sleep(120); }
        }
    }

    public static void Write(string path, string text)
    {
        var tmp = path + ".tmp";
        WriteTemp(tmp, text);
        Replace(tmp, path);
    }
}

static class SettingsStore
{
    public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TaskWall");
    /// <summary>Dev runs (--data) keep their own settings next to the test data, so they never touch the real ones.</summary>
    static string FilePath => Dev.Arg("--data") is { } dev
        ? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(dev.TrimEnd(Path.DirectorySeparatorChar))) ?? Dir, "settings.dev.json")
        : Path.Combine(Dir, "settings.json");
    const int CurrentVersion = 10;

    /// <summary>The app used to be called DeskWall: its settings folder (settings, Notion token, calendar cache) moves over once.</summary>
    public static void MigrateFromDeskWall()
    {
        try
        {
            var old = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DeskWall");
            // decided by the settings file, not the folder: a log or calendar cache may already have created the folder
            if (File.Exists(Path.Combine(Dir, "settings.json")) || !File.Exists(Path.Combine(old, "settings.json"))) return;
            Directory.CreateDirectory(Dir);
            foreach (var f in Directory.GetFiles(old, "*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(Dir, Path.GetRelativePath(old, f));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                // settings always come over; the rest only when not there yet
                if (!File.Exists(target) || Path.GetFileName(f) == "settings.json") File.Copy(f, target, true);
            }
        }
        catch (Exception ex) { Log.Error("migrate settings from DeskWall", ex); }
    }

    public static AppSettings Load()
    {
        AppSettings s = new();
        bool read = !File.Exists(FilePath);
        for (int attempt = 0; attempt < 25 && File.Exists(FilePath); attempt++)
        {
            try
            {
                s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Json.Options) ?? new AppSettings();
                read = true;
                break;
            }
            catch (IOException) { Thread.Sleep(200); } // antivirus / sync client holding the file for a moment
            catch (Exception ex)
            {
                // broken file: keep a copy instead of silently replacing the user's settings with defaults
                Log.Error("settings load", ex);
                try { File.Copy(FilePath, FilePath + ".bad", true); } catch { }
                read = true; // broken, not locked: its copy is kept, the defaults may be saved
                break;
            }
        }
        if (!read && File.Exists(FilePath))
        {
            // still locked after 5 s: run on the defaults but never overwrite the real file with them this session
            ReadOnly = true;
            Log.Error("settings.json locked at start – running on defaults, not saving settings this session");
        }
        if (string.IsNullOrWhiteSpace(s.DataFolder)) s.DataFolder = DefaultDataFolder();

        if (s.SettingsVersion < 2)
        {
            // v2: bigger layout like Todowall, blur done by the app itself, accent from wallpaper
            var d = new AppSettings();
            s.UiScale = d.UiScale;
            s.WidthPercent = d.WidthPercent;
            s.WeekHeightPercent = d.WeekHeightPercent;
            s.TintOpacity = d.TintOpacity;
            s.Accent = d.Accent;
            s.BacklogWidth = d.BacklogWidth;
            s.Blur = true;
        }
        if (s.SettingsVersion < 3 && s.Hotkey is "Ctrl+Alt+Space" or "Win+Alt+T") s.Hotkey = "Ctrl+Shift+Space"; // often taken by other apps
        if (s.SettingsVersion < 4) { s.WidthPercent = 90; s.WeekHeightPercent = 20; s.UiScale = 1.35; }
        if (s.SettingsVersion < 5 && s.Calendars.Count == 0)
            s.Calendars.Add(new CalendarFeed { Name = "Święta w Polsce", Url = CalendarFeed.PolishHolidaysUrl, Kind = "holidays" });
        if (s.SettingsVersion < 6) s.View = s.ShowNextWeek ? "week2" : "week1";
        if (string.IsNullOrWhiteSpace(s.PrivateFolder)) s.PrivateFolder = DefaultPrivateFolder(s.DataFolder);
        if (s.SettingsVersion < 10) s.DockThin = false; // v10: the dock always at full size (no shrinking with a maximised window)
        if (s.SettingsVersion < 9) s.SearchKeys = "TaskWall"; // v9: the bar's own search by the magnifier in its middle
        if (s.SettingsVersion < 8) s.TaskReminder = -1; // v8: a task's hours (the day view) are for planning – no reminder unless turned on again
        if (s.SettingsVersion < 7 && s.Accounts.Count == 0)
        {
            // v7: layers became accounts, each with its own folder and calendars
            CalendarFeed Copy(CalendarFeed f) => new() { Name = f.Name, Url = f.Url, Kind = f.Kind, Enabled = f.Enabled };
            s.Accounts.Add(new Account { Id = "work", Name = "Praca", Folder = s.DataFolder, Calendars = s.Calendars.Where(f => f.Layer is "" or "work").Select(Copy).ToList() });
            s.Accounts.Add(new Account { Id = "private", Name = "Prywatne", Folder = s.PrivateFolder, Calendars = s.Calendars.Where(f => f.Layer is "" or "private").Select(Copy).ToList() });
        }
        foreach (var id in new[] { "work", "private" })
        {
            var acc = s.AccountFor(id);
            if (string.IsNullOrWhiteSpace(acc.Folder)) acc.Folder = id == "work" ? s.DataFolder : s.PrivateFolder;
            if (s.SettingsVersion < 7 && acc.Calendars.Count == 0)
                acc.Calendars.Add(new CalendarFeed { Name = "Święta w Polsce", Url = CalendarFeed.PolishHolidaysUrl, Kind = "holidays" });
            acc.Folder = ResolveCloudFolder(acc.Folder);
            if (DataFolderFix(acc.Folder) is { } fixedFolder && fixedFolder != acc.Folder) { Log.Error($"data folder {acc.Folder} is a backup folder → {fixedFolder}"); acc.Folder = fixedFolder; }
        }
        s.SettingsVersion = CurrentVersion;
        return s;
    }

    /// <summary>The settings file couldn't be read at start: nothing is saved over it.</summary>
    public static bool ReadOnly { get; private set; }

    public static void Save(AppSettings s)
    {
        if (ReadOnly) return;
        try
        {
            SharedSettings.Push(s); // the part that follows the user to other computers (when it changed)
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            SafeFile.Write(FilePath, JsonSerializer.Serialize(s, Json.Options));
        }
        catch (Exception ex) { Log.Error("settings save", ex); }
    }

    /// <summary>"…\TaskWall\backup" (or a folder inside it) picked by mistake → the data folder above it; otherwise null.</summary>
    public static string? DataFolderFix(string folder)
    {
        try
        {
            var dir = new DirectoryInfo(Path.GetFullPath(folder));
            for (var d = dir; d?.Parent != null; d = d.Parent)
                if (d.Name.Equals("backup", StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(d.Parent.FullName, BoardStore.FileName)))
                    return d.Parent.FullName;
        }
        catch { }
        return null;
    }

    /// <summary>This computer's copy of an account's data: the board starts from it while the cloud drive isn't there yet.</summary>
    public static string CacheFolder(string layer) => Path.Combine(Dir, "cache", layer);

    static readonly string[] DriveNames = { "Mój dysk", "My Drive" };
    static readonly string[] SharedNames = { "Dyski współdzielone", "Shared drives" };

    /// <summary>"X:\Mój dysk\…" / "X:\My Drive\…": a folder on Google Drive, whatever letter it was saved with.</summary>
    public static bool IsGoogleDrivePath(string folder)
    {
        var m = System.Text.RegularExpressions.Regex.Match(folder ?? "", @"^[A-Za-z]:\\([^\\]+)");
        return m.Success && DriveNames.Concat(SharedNames).Contains(m.Groups[1].Value, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A cloud folder saved on one computer, pointed at the same cloud folder on this one: Google Drive may be mounted
    /// under another letter (H: instead of G:) or in another language ("My Drive" / "Mój dysk"), OneDrive may sit in
    /// another user profile. A folder that is there with TaskWall data is never changed; with several Google Drives
    /// (a private and a company account) only the one that has the data is taken – never just the first one.
    /// </summary>
    public static string ResolveCloudFolder(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return folder;
        try
        {
            if (File.Exists(Path.Combine(folder, BoardStore.FileName))) return folder; // there, with data: as it is
            var m = System.Text.RegularExpressions.Regex.Match(folder, @"^([A-Za-z]:\\)([^\\]+)(\\.*)?$");
            if (m.Success && IsGoogleDrivePath(folder))
            {
                var top = m.Groups[2].Value;
                var names = DriveNames.Contains(top, StringComparer.OrdinalIgnoreCase) ? DriveNames : SharedNames;
                var candidates = GoogleDriveMounts()
                    .SelectMany(mount => names.Select(n => Path.Combine(mount, n) + m.Groups[3].Value))
                    .Where(c => File.Exists(Path.Combine(c, BoardStore.FileName)))
                    .ToList();
                // the same letter first (only the language differs), then a single other drive with the data
                var pick = candidates.FirstOrDefault(c => c.StartsWith(m.Groups[1].Value, StringComparison.OrdinalIgnoreCase))
                    ?? (candidates.Count == 1 ? candidates[0] : null);
                if (pick != null && !string.Equals(pick, folder, StringComparison.OrdinalIgnoreCase))
                {
                    Log.Error($"cloud folder {folder} → {pick}");
                    return pick;
                }
                if (candidates.Count > 1) Log.Error($"cloud folder {folder}: TaskWall data on several Google Drives ({string.Join(", ", candidates)}) – left as it is");
                return folder;
            }
            if (!Directory.Exists(folder) && OneDriveRoot() is { } od)
            {
                var o = System.Text.RegularExpressions.Regex.Match(folder, @"\\OneDrive(?: - [^\\]+)?(\\.*)?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (o.Success && File.Exists(Path.Combine(od + o.Groups[1].Value, BoardStore.FileName))) return od + o.Groups[1].Value;
            }
        }
        catch (Exception ex) { Log.Error("cloud folder", ex); }
        return folder;
    }

    /// <summary>Roots of all Google Drive for desktop drives ("G:\", "H:\" – one per Google account).</summary>
    public static IReadOnlyList<string> GoogleDriveMounts()
    {
        // asked often (start, the 10 s reconnect check): remembered for a few seconds
        if (DateTime.UtcNow - _mountChecked < TimeSpan.FromSeconds(5)) return _mounts;
        var found = new List<string>();
        DriveInfo[] drives;
        try { drives = DriveInfo.GetDrives(); }
        catch (Exception ex) { Log.Error("google drive detect", ex); drives = Array.Empty<DriveInfo>(); }
        foreach (var d in drives)
        {
            try
            {
                // network drives can hang for seconds when disconnected; Google Drive is a local (fixed) drive
                if (d.DriveType is DriveType.Network or DriveType.CDRom || !d.IsReady) continue;
                // "Google Drive", or the account: "k.falenta@firma.com - …" (a long label is cut off before "Google")
                var label = d.VolumeLabel;
                if (!label.Contains("Google", StringComparison.OrdinalIgnoreCase) && !label.Contains('@')) continue;
                if (DriveNames.Concat(SharedNames).Any(n => Directory.Exists(Path.Combine(d.RootDirectory.FullName, n)))) found.Add(d.RootDirectory.FullName);
            }
            catch { /* one odd drive must not stop the search */ }
        }
        _mounts = found;
        _mountChecked = DateTime.UtcNow;
        return found;
    }
    static IReadOnlyList<string> _mounts = Array.Empty<string>();
    static DateTime _mountChecked;


    /// <summary>The folder's drive is a mounted Google Drive (and not, say, a local disk that got the same letter).</summary>
    public static bool IsOnGoogleDrive(string folder) =>
        Path.GetPathRoot(folder) is { Length: > 0 } root && GoogleDriveMounts().Any(m => string.Equals(m, root, StringComparison.OrdinalIgnoreCase));

    /// <summary>"kamil@… - Google Drive" – which account a folder's drive belongs to (shown in the sync tool tip).</summary>
    public static string? DriveLabel(string folder)
    {
        try { return Path.GetPathRoot(folder) is { Length: > 0 } root && new DriveInfo(root) is { IsReady: true } d ? d.VolumeLabel : null; }
        catch { return null; }
    }

    /// <summary>Google Drive for desktop mount ("G:\Mój dysk"), if installed.</summary>
    public static string? GoogleDriveRoot()
    {
        try
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                if (!d.IsReady) continue;
                foreach (var name in new[] { "Mój dysk", "My Drive" })
                {
                    var p = Path.Combine(d.RootDirectory.FullName, name);
                    if (Directory.Exists(p) && (d.VolumeLabel.Contains("Google", StringComparison.OrdinalIgnoreCase) || d.DriveFormat.Equals("FAT32", StringComparison.OrdinalIgnoreCase)))
                        return p;
                }
            }
        }
        catch (Exception ex) { Log.Error("google drive detect", ex); }
        return null;
    }

    public static string? OneDriveRoot()
    {
        var p = Environment.GetEnvironmentVariable("OneDrive");
        return !string.IsNullOrEmpty(p) && Directory.Exists(p) ? p : null;
    }

    /// <summary>Private tasks: personal OneDrive if present, otherwise a sub-folder next to the work data.</summary>
    public static string DefaultPrivateFolder(string workFolder)
    {
        if (OneDriveRoot() is { } od) return Path.Combine(od, "TaskWall Prywatne");
        return Path.Combine(string.IsNullOrWhiteSpace(workFolder) ? Dir : workFolder, "Prywatne");
    }

    public static string DefaultDataFolder()
    {
        var root = GoogleDriveRoot() ?? OneDriveRoot();
        return root != null ? Path.Combine(root, "TaskWall") : Dir;
    }
}

/// <summary>
/// Board persisted as board.json inside a (cloud-synced) folder.
/// Every save first merges whatever is on disk, and external changes are merged in
/// as soon as the file changes, so two computers never silently overwrite each other.
/// </summary>
public sealed class BoardStore
{
    public const string FileName = "board.json";
    const int BackupDays = 14, UndoMax = 60;

    public BoardData Data { get; private set; } = new();
    public string Folder { get; private set; } = "";
    /// <summary>"work" or "private" – picks the default categories.</summary>
    public string Layer { get; }

    public BoardStore(string layer = "work") : this() => Layer = layer;
    public string FilePath => Path.Combine(Folder, FileName);

    // ---------- one file per computer ----------
    // A cloud drive syncs a file written by one computer reliably, but a file both computers write loses one side's
    // changes: right after logon the drive still shows the old copy, TaskWall saves it, and the drive keeps that local
    // write over the other computer's newer one. So every computer writes only devices\board-<COMPUTER>.json (its whole
    // merged board) and reads everybody's; board.json is still read and written for older versions.

    /// <summary>This computer in file names (letters, digits, '-', '_').</summary>
    public static string Machine { get; } = new string(Environment.MachineName.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
    public string DeviceFolder => Path.Combine(Folder, "devices");
    /// <summary>This computer's name in its file (the self-test plays two computers with it).</summary>
    public string DeviceName { get; set; } = Machine;
    public string DeviceFile => Path.Combine(DeviceFolder, $"board-{DeviceName}.json");
    readonly Dictionary<string, string> _seenDevices = new(StringComparer.OrdinalIgnoreCase);
    string? _lastDeviceHash;
    /// <summary>The computers whose files are in the folder, with when each last wrote (for the sync tool tip).</summary>
    public List<(string Computer, DateTime Written)> Devices()
    {
        var list = new List<(string, DateTime)>();
        try
        {
            if (Directory.Exists(DeviceFolder))
                foreach (var f in Directory.GetFiles(DeviceFolder, "board-*.json").Where(f => !Path.GetFileName(f).Contains(" (")))
                    list.Add((Path.GetFileNameWithoutExtension(f)[6..], File.GetLastWriteTime(f)));
        }
        catch { }
        return list.OrderByDescending(x => x.Item2).ToList();
    }

    /// <summary>Merges the computers' files that changed since they were last read. True = something new came in.</summary>
    bool MergeDevices()
    {
        if (string.IsNullOrEmpty(Folder) || (_pre?.DeviceFiles == null && !Directory.Exists(DeviceFolder))) return false;
        string? before = null;
        bool read = false;
        foreach (var f in _pre?.DeviceFiles ?? Directory.GetFiles(DeviceFolder, "board-*.json"))
        {
            bool mine = string.Equals(f, DeviceFile, StringComparison.OrdinalIgnoreCase);
            // a computer silent for half a year: its data went into the others long ago (and its old tombstones are pruned)
            if (!mine && WriteTimeUtc(f) < DateTime.UtcNow.AddDays(-180)) continue;
            // a conflict copy of a computer's file made by the sync client ("board-PC (1).json"): read like the others
            var health = mine ? null : HealthOf(f);
            if (health != null) health.FileTime = WriteTimeUtc(f).ToLocalTime();
            DiskState d;
            try { d = Read(f, _seenDevices.GetValueOrDefault(f)); }
            catch (Exception ex)
            {
                // held by the sync client: next time (what was merged from it before stays – nothing counts as deleted)
                Log.Error("device file " + Path.GetFileName(f), ex);
                if (health != null) health.Problem = L.T("plik zajęty przez program synchronizujący – pominięty, spróbuję ponownie");
                continue;
            }
            if (d.Unreadable)
            {
                // half-synced / cut off: skipped this time, never read as an empty board
                if (health != null) health.Problem = L.T("plik niepełny (jeszcze się synchronizuje?) – pominięty, spróbuję ponownie");
                continue;
            }
            if (d.Data == null || d.Hash == null) { if (health != null && d.Hash != null) health.Problem = null; continue; }
            if (_seenDevices.TryGetValue(f, out var seen) && seen == d.Hash) { if (health != null) health.Problem = null; continue; }
            _seenDevices[f] = d.Hash;
            if (mine && d.Hash == _lastDeviceHash) continue; // ours, as written
            before ??= Canon(Data);
            var stamps = health != null ? Stamps(Data) : null;
            Data = MergeHere(Data, d.Data);
            NoteClock();
            read = true;
            if (health != null)
            {
                health.Problem = null;
                health.Read = DateTime.Now;
                health.Changes = Changes(stamps!, Stamps(Data));
                if (health.Changes != null) health.Merged = DateTime.Now;
            }
        }
        return read && Canon(Data) != before;
    }

    /// <summary>Writes this computer's file (only when its content changed).</summary>
    void WriteDevice(string json)
    {
        var hash = Hash(json);
        if (hash == _lastDeviceHash && File.Exists(DeviceFile)) return;
        Directory.CreateDirectory(DeviceFolder);
        SafeFile.Write(DeviceFile, json);
        _lastDeviceHash = hash;
        _seenDevices[DeviceFile] = hash;
    }

    // ---------- sync health (Settings → Konta): what came from which computer, and when; problems; conflicts ----------

    /// <summary>One other computer's file as last read.</summary>
    public sealed class DeviceSync
    {
        public string Computer { get; set; } = "";
        /// <summary>When its file was last written (as this computer sees it), when it was last read with something new, merged with changes.</summary>
        public DateTime? FileTime { get; set; }
        public DateTime? Read { get; set; }
        public DateTime? Merged { get; set; }
        /// <summary>What its last read brought ("zadania 2, notatki 1"), null = nothing new.</summary>
        public string? Changes { get; set; }
        /// <summary>Why its file wasn't read the last time (held, half-synced); null = fine.</summary>
        public string? Problem { get; set; }
    }

    readonly Dictionary<string, DeviceSync> _deviceSync = new(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyList<DeviceSync> DeviceSyncs => _deviceSync.Values.OrderBy(x => x.Computer, StringComparer.OrdinalIgnoreCase).ToList();
    /// <summary>Edits both computers made without seeing each other's (both versions kept), newest last.</summary>
    public List<(DateTime At, string What)> Conflicts { get; } = new();
    /// <summary>The last "Synchronizuj teraz" (everything read and merged again).</summary>
    public DateTime? LastForcedSync { get; private set; }
    /// <summary>How far ahead of this computer's clock the newest change read from the folder was (a computer whose clock is fast); null = not ahead.</summary>
    public TimeSpan? ClockAhead { get; private set; }

    DeviceSync HealthOf(string file)
    {
        var name = Path.GetFileNameWithoutExtension(file);
        if (name.StartsWith("board-", StringComparison.OrdinalIgnoreCase)) name = name[6..];
        else if (name.Equals("board", StringComparison.OrdinalIgnoreCase)) name = "board.json";
        if (!_deviceSync.TryGetValue(name, out var h)) _deviceSync[name] = h = new DeviceSync { Computer = name };
        return h;
    }

    /// <summary>
    /// Stamps are causal (an edit is always later than what it was made from), so a fast clock only decides between
    /// edits made at the same time; it is shown (changes "from the future" in the merged data), not corrected.
    /// </summary>
    void NoteClock()
    {
        var newest = Data.Tasks.Select(t => t.Modified).Concat(Data.Notes?.Values.Select(n => n.Modified) ?? Enumerable.Empty<DateTime>()).DefaultIfEmpty(DateTime.MinValue).Max();
        var ahead = newest - DateTime.UtcNow;
        ClockAhead = ahead > TimeSpan.FromMinutes(2) ? ahead : null;
    }

    /// <summary>Every record's stamp by kind ("t:" task, "n:" note …), to tell what a merge changed.</summary>
    static Dictionary<string, long> Stamps(BoardData d)
    {
        var s = new Dictionary<string, long>();
        foreach (var t in d.Tasks) s["t:" + t.Id] = t.Modified.Ticks;
        foreach (var kv in d.Deleted) s["x:" + kv.Key] = kv.Value.Ticks;
        if (d.Notes != null) foreach (var kv in d.Notes) s["n:" + kv.Key] = kv.Value.Modified.Ticks;
        foreach (var a in d.Alarms) s["a:" + a.Id] = a.Modified.Ticks;
        foreach (var kv in d.Days) s["d:" + kv.Key] = kv.Value.Modified.Ticks;
        if (d.CompanyDays != null) foreach (var kv in d.CompanyDays) s["d:c" + kv.Key] = kv.Value.Modified.Ticks;
        foreach (var r in d.Rules.Concat(d.MarkRules)) s["r:" + r.Id] = r.Modified.Ticks;
        s["o:categories"] = d.CategoriesModified.Ticks;
        s["o:marks"] = d.MarksModified.Ticks;
        if (d.Bin != null) foreach (var e in d.Bin) s["b:" + e.Task.Id] = e.Task.Modified.Ticks;
        return s;
    }

    /// <summary>"zadania 2, notatki 1" – what is new or changed in <paramref name="after"/>; null = nothing.</summary>
    static string? Changes(Dictionary<string, long> before, Dictionary<string, long> after)
    {
        var counts = new Dictionary<char, int>();
        foreach (var (k, v) in after)
            if (!before.TryGetValue(k, out var was) || was != v) counts[k[0]] = counts.GetValueOrDefault(k[0]) + 1;
        if (counts.Count == 0) return null;
        var parts = new List<string>();
        void Add(char k, string label) { if (counts.TryGetValue(k, out var n)) parts.Add(L.F(label, n)); }
        Add('t', "zadania {0}");
        Add('x', "usunięte {0}");
        Add('n', "notatki {0}");
        Add('a', "alarmy {0}");
        Add('d', "dni {0}");
        Add('r', "serie {0}");
        Add('o', "kategorie / oznaczenia {0}");
        Add('b', "kosz {0}");
        return string.Join(", ", parts);
    }

    /// <summary>
    /// "Synchronizuj teraz": everything read and merged again – this computer's pending changes written, every computer's
    /// file and board.json read whole (not only the ones whose content changed since the last read).
    /// </summary>
    public void ForceSync()
    {
        _seenDevices.Clear();
        _lastHash = null;
        LastForcedSync = DateTime.Now;
        SyncNow();
    }

    /// <summary>Conflicts found by <see cref="Merge"/> on this thread (null = not collected).</summary>
    [ThreadStatic] static List<string>? _mergeConflicts;

    /// <summary>A merge done for this store: the conflicts it kept both sides of go into <see cref="Conflicts"/>.</summary>
    BoardData MergeHere(BoardData a, BoardData b)
    {
        _mergeConflicts = new();
        try { return Merge(a, b); }
        finally
        {
            foreach (var c in _mergeConflicts)
            {
                Conflicts.Add((DateTime.Now, c));
                Log.Error("sync conflict (both versions kept): " + c);
            }
            if (Conflicts.Count > 20) Conflicts.RemoveRange(0, Conflicts.Count - 20);
            _mergeConflicts = null;
        }
    }
    public string BackupFolder => Path.Combine(Folder, "backup");
    public DateTime? LastSaved { get; private set; }
    public DateTime? LastExternalChange { get; private set; }
    /// <summary>This computer's copy of the data (outside the cloud folder): the board starts from it when the cloud drive isn't mounted yet.</summary>
    public string? MirrorFolder { get; set; }
    /// <summary>The cloud folder this account waits for (working on the local copy meanwhile); null = connected.</summary>
    public string? Offline { get; set; }
    string? _mirrorHash;

    /// <summary>Merges another board file into this one (e.g. offline edits kept by an older version elsewhere).</summary>
    public bool MergeFile(string path)
    {
        var other = TryRead(path);
        if (other.Data == null) return false;
        Data = MergeHere(Data, other.Data);
        EnsureCategories();
        MarkDirty();
        ExternalChange?.Invoke();
        return true;
    }

    public void WriteMirror(string? json)
    {
        if (MirrorFolder == null) return;
        try
        {
            json ??= JsonSerializer.Serialize(Data, Json.Options);
            var hash = Hash(json);
            if (hash == _mirrorHash) return;
            Directory.CreateDirectory(MirrorFolder);
            SafeFile.Write(Path.Combine(MirrorFolder, FileName), json);
            _mirrorHash = hash;
        }
        catch (Exception ex) { Log.Error("local copy", ex); }
    }

    // ---------- sync status (the icon in the top bar) ----------
    public DateTime? LastCheck { get; private set; }
    public string? LastError { get; private set; }
    public bool Syncing { get; private set; }
    /// <summary>Raised when syncing starts / ends or an error appears / clears.</summary>
    public event Action? SyncStateChanged;

    void SetError(string? error)
    {
        if (error == LastError) return;
        LastError = error;
        SyncStateChanged?.Invoke();
    }

    /// <summary>
    /// Full sync now: write what's pending, read the folder (changes from other computers), merge conflict copies.
    /// Called on a timer as well (the file watcher alone misses changes on some cloud drives).
    /// </summary>
    public void SyncNow()
    {
        if (Syncing) return;
        Syncing = true;
        SyncStateChanged?.Invoke();
        try
        {
            if (!Directory.Exists(Folder)) { SetError(L.F("Folder niedostępny: {0}", Folder)); return; }
            SaveNow();
            CheckDisk();
            LastCheck = DateTime.Now;
        }
        finally
        {
            Syncing = false;
            SyncStateChanged?.Invoke();
        }
    }

    /// <summary>Raised (on the UI thread) when data changed because of another computer.</summary>
    public event Action? ExternalChange;

    string? _lastHash;
    int _unreadableCount;
    FileSystemWatcher? _watcher;
    readonly DispatcherTimer _saveTimer, _reloadTimer, _pollTimer;
    readonly List<string> _undo = new();

    BoardStore()
    {
        Layer = "work";
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _saveTimer.Tick += (_, _) => SaveInBackground();
        _reloadTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _reloadTimer.Tick += (_, _) => { _reloadTimer.Stop(); CheckInBackground(); };
        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) }; // backup for missed file events
        _pollTimer.Tick += (_, _) => CheckInBackground();
    }

    public void Open(string folder)
    {
        // read first: if the folder can't be read (a sync client holding the file), nothing here changes
        Directory.CreateDirectory(folder);
        var disk = TryRead(Path.Combine(folder, FileName));
        StopWatching();
        Folder = folder;
        Data = disk.Data ?? new BoardData();
        _lastHash = disk.Data != null ? disk.Hash : null;
        _undo.Clear();
        _seenDevices.Clear();
        _lastDeviceHash = null;
        MergeDevices(); // what the other computers wrote
        MergeConflictCopies();
        EnsureCategories();
        ForgetAutoCarry();
        if (!File.Exists(FilePath) || !File.Exists(DeviceFile)) SaveNow();
        StartWatching();
    }

    /// <summary>
    /// Before the "in progress" state (0.14) every unfinished task carried on as a multi-day one when the day ended.
    /// Unfinished tasks never marked as started lose those "↷" days once (Rozpoczęte… puts them back by hand).
    /// </summary>
    void ForgetAutoCarry()
    {
        bool any = false;
        // only tasks last changed before 0.14 (13 Oct 2026): an older copy on another computer drops "Started" from what it saves
        var upgrade = new DateTime(2026, 10, 13, 19, 0, 0, DateTimeKind.Utc);
        foreach (var t in Data.Tasks.Where(t => !t.Done && t.Started == null && t.WorkedDays is { Count: > 0 } && t.Modified < upgrade))
        {
            t.WorkedDays = null;
            t.Started = false;
            t.Touch();
            any = true;
        }
        if (any) MarkDirty();
    }

    /// <summary>Default categories carry the oldest possible timestamp, so any real edit (from any PC) wins.</summary>
    void EnsureCategories()
    {
        if (Data.Categories == null)
        {
            Data.Categories = Category.DefaultsFor(Layer);
            Data.CategoriesModified = DateTime.MinValue.AddTicks(1);
        }
        if (Data.Marks == null)
        {
            Data.Marks = MarkType.DefaultsFor(Layer);
            Data.MarksModified = DateTime.MinValue.AddTicks(1);
        }
    }

    public List<Category> Categories => Data.Categories ??= Category.DefaultsFor(Layer);

    public void SetCategories(List<Category> list)
    {
        Data.Categories = list;
        Data.CategoriesModified = Stamp.After(Data.CategoriesModified);
        MarkDirty();
    }

    public Category? CategoryFor(string tag) => Categories.FirstOrDefault(c => c.Key == tag);

    // ---------- kinds of day marks (per account) ----------

    public List<MarkType> MarkTypes => Data.Marks ??= MarkType.DefaultsFor(Layer);

    public void SetMarkTypes(List<MarkType> list)
    {
        Data.Marks = list;
        Data.MarksModified = Stamp.After(Data.MarksModified);
        MarkDirty();
    }

    public MarkType? MarkTypeFor(string? code) => code == null ? null : MarkTypes.FirstOrDefault(m => m.Code == code);

    /// <summary>A day off from work in this account: a filled mark (BŚU, leave) – a frame mark (HO) is a working day.</summary>
    public bool IsLeave(DateTime d) => DayMark(Days.Key(d)) is { } code && MarkTypeFor(code) is { Ring: false };

    /// <summary>Switch to another folder, carrying the current tasks over (merged with whatever is there).</summary>
    public void SwitchFolder(string folder)
    {
        SaveNow();
        var current = Data;
        var before = Folder;
        try { Open(folder); }
        catch
        {
            // the new folder can't be read yet: stay where we were, with what we had
            Folder = before;
            Data = current;
            if (!string.IsNullOrEmpty(before)) StartWatching();
            throw;
        }
        Data = MergeHere(current, Data); // the instances the UI holds (an open editor, a running timer) stay live
        SaveNow();
        ExternalChange?.Invoke();
    }

    // ---------- mutations (always on the UI thread) ----------

    /// <summary>Any store changed (the other board, on the second screen, follows).</summary>
    public static event Action? Dirtied;

    public void MarkDirty()
    {
        _version++;
        Dirtied?.Invoke();
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    public void Add(TaskItem t)
    {
        t.Touch();
        t.Created ??= DateTime.UtcNow;
        Data.Deleted.Remove(t.Id);
        Data.DeletedFrom?.Remove(t.Id);
        Data.Bin?.RemoveAll(e => e.Task.Id == t.Id); // back from the bin (or Ctrl+Z)
        Data.Tasks.Add(t);
        MarkDirty();
    }

    // ---------- older tasks get what newer ones have ----------

    /// <summary>
    /// Fills what tasks from older versions lack, so every task can be edited like a new one: a Notion task imported
    /// before projects existed gets the account's first database's project (the only database there was then), every
    /// task its "added" date. Run at open; harmless to run again. Returns how many were filled.
    /// </summary>
    public int FillMissing(string? firstProject)
    {
        int n = 0;
        foreach (var t in Data.Tasks)
        {
            bool changed = false;
            if (t.NotionId != null && t.NotionSource == null && !string.IsNullOrEmpty(firstProject)) { t.NotionSource = firstProject; changed = true; }
            if (t.Created == null) { t.Created = t.Modified; changed = true; }
            if (changed) n++; // Modified stays: a fill-in must never win over a real edit made on another computer
        }
        // day marks of before 0.29: BŚU in its new blue with its yearly days, sick leave (ZL) as a mark of its own –
        // once per board (MarkSet); later changes by hand stay
        if (Offline == null && Data.MarkSet < 1 && Data.Marks is { } marks && marks.Any(m => m.Code == "BŚU"))
        {
            Data.MarkSet = 1; // once per board (both computers end the same)
            var list = marks.Select(m => m.Clone()).ToList();
            var l2 = list.First(m => m.Code == "BŚU");
            l2.Color = MarkType.LeaveBlue;
            l2.Allowance ??= 27;
            if (list.All(m => m.Code != "ZL")) list.Add(new MarkType { Code = "ZL", Label = "Zwolnienie lekarskie", Color = MarkType.SickPink, Allowance = 33 });
            Data.Marks = list;
            Data.MarksModified = Data.MarksModified.AddTicks(1); // an automatic change: an edit made on the other computer still wins
            n++;
        }
        if (n > 0) MarkDirty();
        return n;
    }

    // ---------- tasks in progress / in review carry on, day by day ----------

    /// <summary>A day of work: a weekday that isn't a holiday or leave – or one with overtime (or own hours) set for it by hand.</summary>
    public bool IsWorkday(DateTime d) =>
        (d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && !DaysOff.Is(d)) || Overtime(Days.Key(d)).Count > 0 || HasOwnHours(Days.Key(d));

    /// <summary>
    /// Every task in progress or in review left on a past day goes on to today (its days since stay in its history,
    /// with their state). Run at start and at midnight. Returns how many moved.
    /// </summary>
    public int StretchActive(DateTime today)
    {
        if (Offline != null) return 0; // a stale copy (the folder isn't there yet): again once it is
        var tk = Days.Key(today);
        bool Workday(DateTime d) => IsWorkday(d);
        if (!Workday(today)) return BackFromDayOff(today, Workday); // nothing carries onto a day off
        double order = Data.Tasks.Where(t => t.Day == tk).Select(t => t.Order).DefaultIfEmpty(-1).Max();
        int n = 0;
        foreach (var t in Data.Tasks.Where(t => (t.IsStarted || t.IsHold) && !t.Archived && t.Day != null && string.CompareOrdinal(t.Day, tk) < 0).OrderBy(t => t.Day).ThenBy(t => t.Order).ToList())
        {
            if (!t.Stretch(today, Workday)) continue;
            t.Order = ++order;
            // an automatic change: one tick newer only, so an edit made on another computer meanwhile (done, deleted,
            // edited) still wins over it when its file arrives
            t.Nudge();
            n++;
        }
        if (n > 0) { _undo.Clear(); MarkDirty(); } // Ctrl+Z never puts carried tasks back on yesterday
        return n;
    }

    /// <summary>
    /// Tasks carried onto a day off (by 0.25–0.31 on a weekend) go back to the last working day they were on; days
    /// off without overtime leave their history. Returns how many moved.
    /// </summary>
    int BackFromDayOff(DateTime today, Func<DateTime, bool> workday)
    {
        var tk = Days.Key(today);
        int n = 0;
        foreach (var t in Data.Tasks.Where(t => (t.IsStarted || t.IsHold) && !t.Archived && t.Day == tk && t.WorkedDays is { Count: > 0 }).ToList())
        {
            t.WorkedDays!.RemoveAll(k => Days.TryParse(k, out var d) && !workday(d));
            if (t.DayStates != null) foreach (var k in t.DayStates.Keys.Where(k => Days.TryParse(k, out var d) && !workday(d)).ToList()) t.DayStates.Remove(k);
            var last = t.WorkedDays.Where(k => string.CompareOrdinal(k, tk) < 0).OrderBy(k => k, StringComparer.Ordinal).LastOrDefault();
            if (last == null) continue;
            t.WorkedDays.Remove(last);
            t.DayStates?.Remove(last);
            t.Day = last;
            t.Nudge();
            n++;
        }
        if (n > 0) { _undo.Clear(); MarkDirty(); }
        return n;
    }

    // ---------- the work timer of a task ----------

    /// <summary>Starts the task's timer (one runs at a time: another running one stops); the task is in progress then.</summary>
    public void StartTracking(TaskItem t)
    {
        foreach (var other in Data.Tasks.Where(x => x.IsTracking && x != t).ToList()) StopTracking(other);
        if (t.IsTracking) return;
        t.TrackStart = DateTime.UtcNow;
        if (!t.Done) t.Started = true;
        Changed(t);
    }

    public void StopTracking(TaskItem t)
    {
        if (t.TrackStart is not { } s) return;
        t.TrackedMinutes = Math.Round(t.TrackedMinutes + Math.Max(0, (DateTime.UtcNow - s).TotalMinutes), 1);
        t.TrackStart = null;
        Changed(t);
    }

    // ---------- bin: deleted tasks, restorable for 30 days ----------

    public const int BinDays = 30;
    public IEnumerable<TrashEntry> BinItems => (Data.Bin ?? new()).Where(e => !e.Purged && Data.Tasks.All(t => t.Id != e.Task.Id));

    /// <summary>"Usuń": out of the board (tombstone for the other computers), a copy in the bin for 30 days.</summary>
    public void Discard(TaskItem t)
    {
        StopTracking(t);
        var copy = t.Clone();
        copy.Touch();
        Data.Bin ??= new();
        Data.Bin.RemoveAll(e => e.Task.Id == t.Id);
        Data.Bin.Add(new TrashEntry { Task = copy, Deleted = DateTime.UtcNow });
        Remove(t);
    }

    public void RestoreFromBin(TrashEntry e)
    {
        var t = e.Task.Clone();
        t.Archived = false;
        Add(t);
    }

    /// <summary>Empties the bin: entries are only marked, so a computer that hasn't seen it yet doesn't bring them back.</summary>
    public void EmptyBin()
    {
        foreach (var e in Data.Bin ?? new())
            if (!e.Purged) { e.Purged = true; e.Task.Touch(); }
        MarkDirty();
    }

    /// <summary>
    /// Deletes for good (the tombstone makes the deletion reach the other computers). A deleted occurrence of a
    /// recurring series is also skipped in the series, otherwise it would come back as a fresh virtual task.
    /// </summary>
    public void Remove(TaskItem t, bool skipOccurrence = true)
    {
        Data.Tasks.Remove(t);
        Data.Deleted[t.Id] = Stamp.After(t.Modified);
        (Data.DeletedFrom ??= new())[t.Id] = t.Modified; // the version deleted: a copy edited elsewhere after it isn't dropped silently
        if (skipOccurrence && t.RuleDay != null && Rule(t.RuleId) is { } r && !r.Skips.Contains(t.RuleDay))
        {
            r.Skips.Add(t.RuleDay);
            Changed(r);
        }
        MarkDirty();
    }

    public TaskItem? Find(string id) => Data.Tasks.FirstOrDefault(t => t.Id == id);

    /// <summary>Hides the task from the board but keeps it (search, year view, archive window).</summary>
    public void Archive(TaskItem t)
    {
        StopTracking(t);
        t.Archived = true;
        t.ArchivedAt = DateTime.UtcNow;
        Changed(t);
    }

    public void Unarchive(TaskItem t)
    {
        t.Archived = false;
        t.ArchivedAt = null;
        Changed(t);
    }

    // ---------- recurring series ----------

    public RecurringRule? Rule(string? id) => id == null ? null : Data.Rules.FirstOrDefault(r => r.Id == id);

    public void AddRule(RecurringRule r)
    {
        r.Touch();
        Data.Rules.Add(r);
        MarkDirty();
    }

    public void Changed(RecurringRule r)
    {
        r.Touch();
        MarkDirty();
    }

    // "ruleId|day" of every stored occurrence; rebuilt lazily when the task list changed
    HashSet<string>? _occurrences;
    int _occurrencesFor = -1;
    int _version;

    HashSet<string> Occurrences()
    {
        if (_occurrences == null || _occurrencesFor != _version)
        {
            _occurrences = Data.Tasks.Where(t => t.RuleId != null).Select(t => t.RuleId + "|" + t.RuleDay).ToHashSet();
            _occurrencesFor = _version;
        }
        return _occurrences;
    }

    /// <summary>Occurrences of recurring series on <paramref name="d"/> that have no real task yet.</summary>
    public IEnumerable<TaskItem> VirtualTasks(DateTime d)
    {
        if (Data.Rules.Count == 0) yield break;
        var key = Days.Key(d);
        var stored = Occurrences();
        foreach (var r in Data.Rules)
        {
            if (!r.Occurs(d)) continue;
            if (stored.Contains(r.Id + "|" + key)) continue;
            yield return new TaskItem
            {
                Id = $"v:{r.Id}:{key}", Text = r.Text, Day = key, Order = r.Order - 10000, Estimate = r.Estimate,
                RuleId = r.Id, RuleDay = key, IsVirtual = true,
            };
        }
    }

    /// <summary>
    /// The live stored task for <paramref name="v"/>: turns a virtual occurrence into a stored task (first edit /
    /// check / move), and for a stored task returns the current instance (a row may hold an older reference).
    /// </summary>
    public TaskItem Materialize(TaskItem v)
    {
        if (!v.IsVirtual) return Find(v.Id) ?? v;
        var existing = Data.Tasks.FirstOrDefault(t => t.RuleId == v.RuleId && t.RuleDay == v.RuleDay);
        if (existing != null) return existing;
        var t = v.Clone();
        t.Id = $"r:{v.RuleId}:{v.RuleDay}"; // deterministic: two PCs ticking the same occurrence merge into one task
        t.IsVirtual = false;
        Add(t);
        return t;
    }

    public void Changed(TaskItem t)
    {
        t.Touch();
        MarkDirty();
    }


    // ---------- clearing (Settings → Konta → Wyczyść dane) ----------
    // Everything goes through tombstones / "deleted" flags, so the other computers clear the same data instead of
    // bringing it back. Ctrl+Z can undo tasks and series (a checkpoint is taken first).

    /// <summary>All tasks: days, backlog, archive, plus the repeating series.</summary>
    public int ClearTasks()
    {
        SafetyCopy("before-clear");
        Checkpoint();
        var all = Data.Tasks.ToList();
        foreach (var t in all) Remove(t, skipOccurrence: false);
        foreach (var r in Data.Rules.Where(r => !r.Deleted).ToList()) { r.Deleted = true; Changed(r); }
        MarkDirty();
        return all.Count;
    }

    /// <summary>The board as it is now in backupefore-…-yyyyMMdd-HHmmss.json (before a restore or a reset; kept 30 days).</summary>
    public void SafetyCopy(string why)
    {
        try
        {
            Directory.CreateDirectory(BackupFolder);
            File.WriteAllText(Path.Combine(BackupFolder, $"{why}-{DateTime.Now:yyyyMMdd-HHmmss}.json"), JsonSerializer.Serialize(Data, Json.Options), new UTF8Encoding(false));
        }
        catch (Exception ex) { Log.Error("safety copy", ex); }
    }

    /// <summary>Backups of this account, newest first: daily copies, copies made before a reset, merged conflict copies.</summary>
    public List<(string File, DateTime When, int Tasks)> Backups()
    {
        var list = new List<(string, DateTime, int)>();
        if (!Directory.Exists(BackupFolder)) return list;
        foreach (var f in Directory.GetFiles(BackupFolder, "*.json", SearchOption.AllDirectories))
        {
            var d = TryRead(f).Data;
            if (d != null) list.Add((f, File.GetLastWriteTime(f), d.Tasks.Count));
        }
        return list.OrderByDescending(x => x.Item2).ToList();
    }

    /// <summary>
    /// Brings tasks, day marks and series back to a backup's state – as new edits, so other computers follow and
    /// Ctrl+Z can still undo it.
    /// </summary>
    public bool RestoreFrom(string file)
    {
        var d = TryRead(file).Data;
        if (d == null) return false;
        SafetyCopy("before-restore");
        Checkpoint(); // Ctrl+Z after the restore goes back to how it was
        _undo.Add(JsonSerializer.Serialize(new BoardData { Tasks = d.Tasks, Days = d.Days, Rules = d.Rules, MarkRules = d.MarkRules }, Json.Options));
        return Undo();
    }

    public int ClearAlarms(bool meetings)
    {
        var list = Data.Alarms.Where(a => !a.Deleted && a.IsMeeting == meetings).ToList();
        foreach (var a in list) DeleteAlarm(a);
        return list.Count;
    }

    /// <summary>Day marks set by hand and the repeating ones.</summary>
    public int ClearMarks()
    {
        Checkpoint();
        int n = 0;
        foreach (var key in Data.Days.Where(kv => !string.IsNullOrEmpty(kv.Value.Mark)).Select(kv => kv.Key).ToList())
        {
            var day = Data.Days[key];
            EditDay(key, "mark", x => x.Mark = null);
            n++;
        }
        foreach (var r in Data.MarkRules.Where(r => !r.Deleted).ToList()) { r.Deleted = true; Changed(r); n++; }
        MarkDirty();
        return n;
    }


    // ---------- alarms ----------

    public IEnumerable<Alarm> Alarms => Data.Alarms.Where(x => !x.Deleted);

    public void AddAlarm(Alarm x)
    {
        x.Touch();
        Data.Alarms.Add(x);
        MarkDirty();
    }

    public void Changed(Alarm x)
    {
        x.Touch();
        MarkDirty();
    }

    /// <summary>Kept as a flag (not removed), so the deletion reaches the other computers.</summary>
    public void DeleteAlarm(Alarm x)
    {
        x.Deleted = true;
        Changed(x);
    }

    /// <summary>Remembers that the occurrence rang (no new timestamp: merging keeps the latest one anyway).</summary>
    public void MarkRang(Alarm x, DateTime at)
    {
        var key = Alarm.Key(at);
        if (string.CompareOrdinal(key, x.Rang) <= 0) return;
        x.Rang = key;
        MarkDirty();
    }

    /// <summary>
    /// The mark of a day: set by hand (Days; "" = removed by hand on a day a series would mark) or else from a
    /// repeating mark series.
    /// </summary>
    public string? DayMark(string day)
    {
        if (Data.Days.TryGetValue(day, out var d) && d.Mark != null) return d.Mark.Length == 0 ? null : d.Mark;
        return SeriesMark(day);
    }

    public string? SeriesMark(string day)
    {
        if (Data.MarkRules.Count == 0 || !DateTime.TryParseExact(day, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date)) return null;
        return MarkRuleOn(date)?.Text;
    }

    public RecurringRule? MarkRuleOn(DateTime date) => Data.MarkRules.FirstOrDefault(r => r.Occurs(date));

    /// <summary>
    /// Changes one part of a day ("mark", "hours", "overtime" or "afk"): only that part gets the new time, so another computer's
    /// edit of a different part of the same day isn't outweighed by it.
    /// </summary>
    void EditDay(string day, string part, Action<DayInfo> change)
    {
        Data.Days.TryGetValue(day, out var d);
        var n = d?.Copy() ?? new DayInfo();
        // the untouched parts keep the times they had (a day from an older file: its one time)
        n.MarkAt = d?.MarkTime ?? DateTime.MinValue;
        n.HoursAt = d?.HoursTime ?? DateTime.MinValue;
        n.OvertimeAt = d?.OvertimeTime ?? DateTime.MinValue;
        n.AfkAt = d?.AfkTime ?? DateTime.MinValue;
        change(n);
        n.Modified = Stamp.After(d?.Modified ?? DateTime.MinValue);
        if (part == "mark") n.MarkAt = n.Modified;
        else if (part == "hours") n.HoursAt = n.Modified;
        else if (part == "afk") n.AfkAt = n.Modified;
        else n.OvertimeAt = n.Modified;
        Data.Days[day] = n;
    }

    public void SetDayMark(string day, string? mark)
    {
        // same as the series → no override; removing a series mark → "" (explicit "nothing")
        var series = SeriesMark(day);
        string? stored = mark == series ? null : mark ?? "";
        EditDay(day, "mark", x => x.Mark = stored);
        MarkDirty();
    }

    /// <summary>The day's working hours: its own (set on the timeline) or the defaults.</summary>
    /// <summary>The day has working hours of its own (dragged on the day view).</summary>
    public bool HasOwnHours(string day) => Data.Days.TryGetValue(day, out var d) && d.WorkStart != null;

    public (string Start, string End) WorkHours(string day, string defStart, string defEnd) =>
        Data.Days.TryGetValue(day, out var d) && d.WorkStart != null && d.WorkEnd != null ? (d.WorkStart, d.WorkEnd) : (defStart, defEnd);

    /// <summary>
    /// The day's working hours (null, null = back to the defaults). <paramref name="endSet"/>: the end was set by hand
    /// (true), follows the start (false), or stays as it was (null).
    /// </summary>
    public void SetWorkHours(string day, string? start, string? end, bool? endSet = null)
    {
        EditDay(day, "hours", x => { x.WorkStart = start; x.WorkEnd = end; x.EndSet = start == null ? null : endSet ?? x.EndSet; });
        MarkDirty();
    }

    // ---------- overtime: extra working periods of a day ----------

    /// <summary>The day's extra periods (start, end), by start.</summary>
    public List<(TimeSpan Start, TimeSpan End)> Overtime(string day)
    {
        var list = new List<(TimeSpan, TimeSpan)>();
        if (!Data.Days.TryGetValue(day, out var d) || d.Overtime == null) return list;
        foreach (var p in d.Overtime)
            if (ParsePeriod(p) is { } x) list.Add(x);
        return list.OrderBy(x => x.Item1).ToList();
    }

    public static (TimeSpan Start, TimeSpan End)? ParsePeriod(string p)
    {
        var parts = p.Split('-');
        static TimeSpan? T(string s) => s.Trim() == "24:00" ? TimeSpan.FromHours(24)
            : TimeSpan.TryParseExact(s.Trim(), @"h\:mm", System.Globalization.CultureInfo.InvariantCulture, out var t) ? t : null;
        return parts.Length == 2 && T(parts[0]) is { } a && T(parts[1]) is { } b && b > a ? (a, b) : null;
    }

    static string Period(TimeSpan a, TimeSpan b) =>
        $"{a:hh\\:mm}-{(b >= TimeSpan.FromHours(24) ? "24:00" : b.ToString(@"hh\:mm"))}";

    /// <summary>Replaces the day's extra periods (overlapping ones are joined).</summary>
    public void SetOvertime(string day, IEnumerable<(TimeSpan Start, TimeSpan End)> periods)
    {
        var merged = Join(periods);
        EditDay(day, "overtime", x => x.Overtime = merged.Count > 0 ? merged.Select(p => Period(p.Start, p.End)).ToList() : null);
        MarkDirty();
    }

    /// <summary>The end of work on this day was set by hand (moving the start doesn't move it).</summary>
    public bool EndSet(string day) => Data.Days.TryGetValue(day, out var d) && d.EndSet == true;

    // ---------- breaks within the day: AFK, lunch, private ----------

    /// <summary>
    /// The day's breaks, by start. A day that has its own (any break added, moved or removed there – even none left)
    /// shows those; any other working day shows the default lunch from the settings, if there is one.
    /// </summary>
    public List<Break> Breaks(string day)
    {
        if (Data.Days.TryGetValue(day, out var d) && d.Afk != null)
            return d.Afk.Select(ParseBreak).Where(b => b != null).Select(b => b!).OrderBy(b => b.Start).ToList();
        return DefaultLunch(day) is { } lunch ? new() { lunch } : new();
    }

    /// <summary>The breaks of this day were changed on it (the default lunch no longer applies to it).</summary>
    public bool OwnBreaks(string day) => Data.Days.TryGetValue(day, out var d) && d.Afk != null;

    /// <summary>The default lunch (Settings → Tablica) on a working day; none on weekends, holidays and leave.</summary>
    static Break? DefaultLunch(string day)
    {
        if (App.Settings?.Lunch is not { Length: > 0 } s || ParsePeriod(s) is not { } p) return null;
        if (!Days.TryParse(day, out var date) || date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday || DaysOff.Is(date)) return null;
        return new Break(p.Start, p.End, "lunch");
    }

    /// <summary>"12:00-12:30" (AFK) or "12:00-12:30 lunch" / "… private".</summary>
    static Break? ParseBreak(string s)
    {
        var parts = s.Trim().Split(' ', 2);
        if (ParsePeriod(parts[0]) is not { } p) return null;
        var kind = parts.Length > 1 ? parts[1].Trim() : "afk";
        return new Break(p.Start, p.End, Break.Kinds.Contains(kind) ? kind : "afk");
    }

    /// <summary>Replaces the day's breaks (overlapping ones of one kind are joined); kept as the day's own even when none are left.</summary>
    public void SetBreaks(string day, IEnumerable<Break> breaks)
    {
        var joined = new List<Break>();
        foreach (var b in breaks.Where(b => b.End > b.Start).OrderBy(b => b.Start))
        {
            int same = joined.FindLastIndex(x => x.Kind == b.Kind);
            if (same >= 0 && b.Start <= joined[same].End) joined[same] = joined[same] with { End = b.End > joined[same].End ? b.End : joined[same].End };
            else joined.Add(b);
        }
        EditDay(day, "afk", x => x.Afk = joined.Select(b => Period(b.Start, b.End) + (b.Kind == "afk" ? "" : " " + b.Kind)).ToList());
        MarkDirty();
    }

    /// <summary>The day's breaks back to the default (the lunch from the settings).</summary>
    public void ResetBreaks(string day)
    {
        EditDay(day, "afk", x => x.Afk = null);
        MarkDirty();
    }

    /// <summary>Hours of breaks on a day (AFK, lunch, private).</summary>
    public double BreakHours(string day) => Breaks(day).Sum(b => (b.End - b.Start).TotalHours);

    static List<(TimeSpan Start, TimeSpan End)> Join(IEnumerable<(TimeSpan Start, TimeSpan End)> periods)
    {
        var merged = new List<(TimeSpan Start, TimeSpan End)>();
        foreach (var p in periods.Where(p => p.End > p.Start).OrderBy(p => p.Start))
        {
            if (merged.Count > 0 && p.Start <= merged[^1].End) merged[^1] = (merged[^1].Start, p.End > merged[^1].End ? p.End : merged[^1].End);
            else merged.Add(p);
        }
        return merged;
    }

    /// <summary>Hours of overtime on a day.</summary>
    public double OvertimeHours(string day)
    {
        // a weekend, holiday or leave has no regular hours: all of it is overtime
        if (!HasOwnHours(day) && Days.TryParse(day, out var date) && (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday || DaysOff.Is(date)))
            return Overtime(day).Sum(p => (p.End - p.Start).TotalHours);
        // only what lies outside the day's regular hours (an extra period dragged into them doesn't count twice)
        var (s, e) = WorkHours(day, App.Settings?.WorkStart ?? "09:00", App.Settings?.WorkEnd ?? "17:00");
        TimeSpan? T(string x) => x == "23:59" ? TimeSpan.FromHours(24) : TimeSpan.TryParseExact(x, @"h\:mm", System.Globalization.CultureInfo.InvariantCulture, out var t) ? t : null;
        var ws = T(s) ?? TimeSpan.FromHours(9);
        var we = T(e) ?? TimeSpan.FromHours(17);
        if (we <= ws) we = ws + TimeSpan.FromHours(8);
        return Overtime(day).Sum(p =>
        {
            var overlap = (p.End < we ? p.End : we) - (p.Start > ws ? p.Start : ws);
            return (p.End - p.Start - (overlap > TimeSpan.Zero ? overlap : TimeSpan.Zero)).TotalHours;
        });
    }

    // ---------- leave: used, planned and carried over ----------

    /// <summary>Working days of a year marked with <paramref name="code"/>: up to today (used) and after (planned).</summary>
    public (int Used, int Planned) LeaveDays(string code, int year)
    {
        int used = 0, planned = 0;
        var today = DateTime.Today;
        for (var d = new DateTime(year, 1, 1); d.Year == year; d = d.AddDays(1))
        {
            if (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday || DaysOff.Name(d) != null) continue; // not a working day
            if (DayMark(Days.Key(d)) != code) continue;
            if (d <= today) used++; else planned++;
        }
        return (used, planned);
    }

    /// <summary>
    /// Days of a mark carried into <paramref name="year"/> from earlier years: the base set in the settings for its year,
    /// then each year after it adds what was left (its allowance minus the days taken) – never below zero.
    /// </summary>
    public int CarryInto(MarkType m, int year)
    {
        if (m.CarryYear is not { } from || year < from) return 0;
        int carry = Math.Max(0, m.CarryOver ?? 0);
        for (int y = from; y < year; y++)
        {
            var (u, p) = LeaveDays(m.Code, y);
            carry = Math.Max(0, carry + (m.Allowance ?? 0) - u - p);
        }
        return carry;
    }

    // ---------- days off the company gives ----------

    /// <summary>The company's day off on that day, with its name ("Wolne za 15 sierpnia"), or null.</summary>
    public string? CompanyDay(string day) => Data.CompanyDays != null && Data.CompanyDays.TryGetValue(day, out var c) && c.Label.Length > 0 ? c.Label : null;

    /// <summary>Sets (or with an empty / null name removes) a company day off; removing keeps an entry so the other computer follows.</summary>
    public void SetCompanyDay(string day, string? label)
    {
        Data.CompanyDays ??= new();
        var before = Data.CompanyDays.TryGetValue(day, out var c) ? c.Modified : DateTime.MinValue;
        Data.CompanyDays[day] = new CompanyDay { Label = (label ?? "").Trim(), Modified = Stamp.After(before), Extra = c?.Extra };
        MarkDirty();
    }

    public string Note(string day) => Data.Notes != null && Data.Notes.TryGetValue(day, out var n) ? n.Text : "";

    /// <summary>
    /// Stores a day's note. <paramref name="basis"/>: the text the editor started from – when the stored note changed
    /// meanwhile (another computer's version came in while typing), both versions stay instead of the typed one
    /// silently replacing the newer one.
    /// </summary>
    public void SetNote(string day, string text, string? basis = null)
    {
        Data.Notes ??= new();
        Data.Notes.TryGetValue(day, out var n);
        var current = n?.Text ?? "";
        if (n != null && current == text) return;
        if (n == null && text.Length == 0) return; // nothing there, nothing typed
        if (basis != null && current != basis && current.Trim().Length > 0 && !text.Contains(current.Trim(), StringComparison.Ordinal))
        {
            text = text.Trim().Length == 0 ? current : DayNote.Join(text, current); // an emptied editor never wipes the newer text
            Conflicts.Add((DateTime.Now, L.F("Notatka {0}: zmieniona tu i na innym komputerze – obie wersje zachowane", day)));
            Log.Error($"note {day}: changed here and elsewhere – both kept");
        }
        Data.Notes[day] = DayNote.Next(n, text, DeviceName);
        MarkDirty();
    }

    public void AddMarkRule(RecurringRule r)
    {
        r.Touch();
        Data.MarkRules.Add(r);
        MarkDirty();
    }

    // ---------- undo (local, per session) ----------
    // Undo restores the last checkpoint as new edits. Whenever changes from another computer are merged in,
    // the stack is cleared – otherwise Ctrl+Z would also revert (or delete) what the other PC did.

    public bool CanUndo => _undo.Count > 0;

    /// <summary>Call before every user action that changes the board.</summary>
    public void Checkpoint()
    {
        _undo.Add(JsonSerializer.Serialize(new BoardData { Tasks = Data.Tasks, Days = Data.Days, Rules = Data.Rules, MarkRules = Data.MarkRules, Bin = Data.Bin }, Json.Options));
        if (_undo.Count > UndoMax) _undo.RemoveAt(0);
    }

    /// <summary>Restores the state from the last checkpoint as new (sync-friendly) edits.</summary>
    public bool Undo()
    {
        if (_undo.Count == 0) return false;
        var snap = JsonSerializer.Deserialize<BoardData>(_undo[^1], Json.Options);
        _undo.RemoveAt(_undo.Count - 1);
        if (snap == null) return false;

        var old = snap.Tasks.ToDictionary(t => t.Id);
        var current = Data.Tasks.ToDictionary(t => t.Id);
        foreach (var t in Data.Tasks.Where(t => !old.ContainsKey(t.Id)).ToList())
            Remove(t, skipOccurrence: false); // e.g. an occurrence that was just materialized goes back to virtual
        foreach (var o in old.Values)
        {
            if (!current.TryGetValue(o.Id, out var cur)) Add(o);
            else if (Comparable(cur) != Comparable(o))
            {
                var stamp = cur.Modified;
                cur.CopyFrom(o);
                cur.Modified = stamp;
                Changed(cur);
            }
        }
        // bin entries of tasks that are gone again (e.g. Ctrl+Z after "Przywróć") come back to the bin
        foreach (var e in snap.Bin ?? new())
            if (Find(e.Task.Id) == null && Data.Bin?.Any(x => x.Task.Id == e.Task.Id) != true) (Data.Bin ??= new()).Add(e);
        UndoRules(snap.Rules, Data.Rules);
        UndoRules(snap.MarkRules ?? new(), Data.MarkRules);
        foreach (var key in snap.Days.Keys.Union(Data.Days.Keys).ToList())
        {
            // raw stored values ("" = removed by hand), so series marks stay series marks
            var was = snap.Days.TryGetValue(key, out var a) ? a.Mark : null;
            var now = Data.Days.TryGetValue(key, out var b) ? b.Mark : null;
            var wasStart = a?.WorkStart; var wasEnd = a?.WorkEnd;
            if (was != now || wasStart != b?.WorkStart || wasEnd != b?.WorkEnd || string.Join(",", a?.Overtime ?? new()) != string.Join(",", b?.Overtime ?? new())
                || string.Join(",", a?.Afk ?? new()) != string.Join(",", b?.Afk ?? new()) || a?.EndSet != b?.EndSet)
            {
                var at = Stamp.After(b?.Modified ?? DateTime.MinValue); // undone: every part as a new change
                Data.Days[key] = new DayInfo { Extra = b?.Extra, Mark = was, WorkStart = wasStart, WorkEnd = wasEnd, EndSet = a?.EndSet, Overtime = a?.Overtime, Afk = a?.Afk, Modified = at, MarkAt = at, HoursAt = at, OvertimeAt = at, AfkAt = at };
            }
        }
        MarkDirty();
        return true;
    }

    void UndoRules(List<RecurringRule> snap, List<RecurringRule> live)
    {
        var oldRules = snap.ToDictionary(r => r.Id);
        foreach (var r in live.Where(r => !oldRules.ContainsKey(r.Id) && !r.Deleted)) { r.Deleted = true; Changed(r); }
        foreach (var o in oldRules.Values)
        {
            var cur = live.FirstOrDefault(r => r.Id == o.Id);
            if (cur == null) { o.Touch(); live.Add(o); }
            else if (RuleKey(cur) != RuleKey(o))
            {
                var stamp = cur.Modified;
                cur.CopyFrom(o);
                cur.Modified = stamp;
                Changed(cur);
            }
        }
    }

    static string RuleKey(RecurringRule r) =>
        $"{r.Text}|{r.Pattern}|{r.Interval}|{r.SkipSundaysHolidays}|{string.Join(",", r.Weekdays ?? new())}|{r.Start}|{r.End}|{r.Estimate}|{r.Order}|{string.Join(",", r.Skips)}|{r.Deleted}";

    static string Comparable(TaskItem t)
    {
        var c = t.Clone();
        c.Modified = default;
        c.Sync = null; // stamps only: not a change to undo
        return JsonSerializer.Serialize(c);
    }

    // ---------- persistence ----------

    // Reading the cloud folder can block: a Google Drive file that isn't on this computer yet is fetched while it's read,
    // a busy disk makes every read wait. So the timers first read what a save or a check needs (board.json, the
    // computers' files, the folder's listing) on a background thread; the merging and writing then run as before on
    // the UI thread, from those reads – the same code the self-tests drive. SaveNow / CheckDisk called directly (on exit,
    // a backup, the tests) read for themselves.

    /// <summary>What was read in the background for one save or check: files by (path, the hash it may skip), listings, times.</summary>
    sealed record Prefetch(Dictionary<(string Path, string? Unless), DiskState> Files, string[]? DeviceFiles, string[]? BoardFiles, Dictionary<string, DateTime> Times);

    Prefetch? _pre;
    bool _prefetching;

    /// <summary>A file as read in the background (once), or read now.</summary>
    DiskState Read(string path, string? unlessHash = null)
    {
        if (_pre != null && _pre.Files.Remove((path, unlessHash), out var state)) return state;
        return TryRead(path, unlessHash);
    }

    DateTime WriteTimeUtc(string path) => _pre != null && _pre.Times.TryGetValue(path, out var t) ? t : File.GetLastWriteTimeUtc(path);

    /// <summary>The background part: only files and listings (nothing of this store is touched off the UI thread).</summary>
    static Prefetch Load(string folder, string boardPath, string? boardUnless, string deviceFolder, Dictionary<string, string> seen)
    {
        var files = new Dictionary<(string, string?), DiskState>();
        var times = new Dictionary<string, DateTime>();
        try { files[(boardPath, boardUnless)] = TryRead(boardPath, boardUnless); } catch { } // held: read again (and reported) on the UI thread
        string[]? devices = null, boards = null;
        try
        {
            devices = Directory.Exists(deviceFolder) ? Directory.GetFiles(deviceFolder, "board-*.json") : Array.Empty<string>();
            foreach (var f in devices)
            {
                times[f] = File.GetLastWriteTimeUtc(f);
                var unless = seen.GetValueOrDefault(f);
                try { files[(f, unless)] = TryRead(f, unless); } catch { }
            }
        }
        catch { devices = null; }
        try { boards = Directory.Exists(folder) ? Directory.GetFiles(folder, "board*.json") : null; } catch { }
        return new Prefetch(files, devices, boards, times);
    }

    /// <summary>The self-test: a save / check from reads done the way the background does them (on this thread).</summary>
    internal void SaveFromPrefetch() { _pre = Load(Folder, FilePath, null, DeviceFolder, new(_seenDevices, StringComparer.OrdinalIgnoreCase)); try { SaveNow(); } finally { _pre = null; } }
    internal void CheckFromPrefetch() { _pre = Load(Folder, FilePath, _lastHash, DeviceFolder, new(_seenDevices, StringComparer.OrdinalIgnoreCase)); try { CheckDisk(); } finally { _pre = null; } }

    /// <summary>The save timer: read in the background, then save from that.</summary>
    async void SaveInBackground()
    {
        _saveTimer.Stop();
        if (string.IsNullOrEmpty(Folder)) return;
        if (_prefetching) { _saveTimer.Start(); return; } // a read is under way: once it's done
        if (await Prefetched(null)) SaveNow();
    }

    /// <summary>The watcher / poll: read in the background, then merge what changed.</summary>
    async void CheckInBackground()
    {
        if (string.IsNullOrEmpty(Folder) || _prefetching) return; // the next poll or file event comes anyway
        if (await Prefetched(_lastHash)) CheckDisk();
    }

    /// <summary>Reads in the background; true: the reads are in <see cref="_pre"/> for the step that follows (it clears them).</summary>
    async Task<bool> Prefetched(string? boardUnless)
    {
        _prefetching = true;
        string folder = Folder, board = FilePath, devices = DeviceFolder;
        var seen = new Dictionary<string, string>(_seenDevices, StringComparer.OrdinalIgnoreCase);
        try
        {
            var pre = await Task.Run(() => Load(folder, board, boardUnless, devices, seen));
            if (folder != Folder) return false; // another folder opened meanwhile
            _pre = pre;
            Dispatcher.CurrentDispatcher.BeginInvoke(() => _pre = null, DispatcherPriority.Background); // whatever the step didn't use
            return true;
        }
        catch (Exception ex) { Log.Error("background read", ex); return false; }
        finally { _prefetching = false; }
    }

    public void SaveNow()
    {
        using var watch = Watchdog.Step("saving " + Layer);
        _saveTimer.Stop();
        if (string.IsNullOrEmpty(Folder)) return;
        try
        {
            bool merged = false;
            var disk = Read(FilePath);
            if (disk.Unreadable)
            {
                HealthOf(FilePath).Problem = L.T("plik niepełny (jeszcze się synchronizuje?) – pominięty, spróbuję ponownie");
                // Possibly a half-synced file; give the sync client about a minute before giving up on it.
                if (++_unreadableCount < 20)
                {
                    try { WriteDevice(JsonSerializer.Serialize(Data, Json.Options)); } catch (Exception wex) { Log.Error("device file", wex); } // ours is never held up by board.json
                    _saveTimer.Interval = TimeSpan.FromSeconds(3);
                    _saveTimer.Start();
                    return;
                }
                var backup = Path.Combine(Folder, $"unreadable-board-{DateTime.Now:yyyyMMdd-HHmmss}.json.bak");
                try { File.Copy(FilePath, backup, true); } catch { }
                Log.Error($"board.json unreadable, backed up to {backup}");
            }
            _unreadableCount = 0;
            _saveTimer.Interval = TimeSpan.FromMilliseconds(400);

            if (disk.Data != null && disk.Hash != _lastHash)
            {
                Data = MergeShared(disk.Data);
                merged = true;
            }
            if (MergeDevices()) merged = true;

            Prune();
            var json = JsonSerializer.Serialize(Data, Json.Options);
            var hash = Hash(json);
            WriteDevice(json); // this computer's own file first: it never loses to another computer's write
            if (disk.Data != null && (hash == disk.Hash || Canon(Data) == Canon(disk.Data)))
            {
                _lastHash = disk.Hash; // the same content (maybe in another order): nothing to write, nothing new to read
            }
            else
            {
                var tmp = FilePath + ".tmp"; // OneDrive / Drive / Dropbox skip *.tmp files
                SafeFile.WriteTemp(tmp, json);
                // the sync client may have dropped a newer file in meanwhile: merge that first instead of overwriting it
                if (disk.Hash != null && FileHash(FilePath) is { } now && now != disk.Hash)
                {
                    File.Delete(tmp);
                    MarkDirty();
                    return;
                }
                SafeFile.Replace(tmp, FilePath);
                _lastHash = hash;
                LastSaved = DateTime.Now;
                SetError(null);
            }
            DailyBackup();
            WriteMirror(json);
            if (merged)
            {
                _undo.Clear();
                LastExternalChange = DateTime.Now;
                ExternalChange?.Invoke();
            }
        }
        catch (Exception ex)
        {
            if (ex.Message != _lastSaveError) Log.Error("board save", ex); // once per kind of error, not every retry
            _lastSaveError = ex.Message;
            SetError(L.T("Zapis do folderu nie powiódł się (spróbuję ponownie)") + ": " + ex.Message);
            // the folder is gone (drive signed out …): this computer's copy keeps the edits until it is back
            try { WriteMirror(JsonSerializer.Serialize(Data, Json.Options)); } catch (Exception mex) { Log.Error("mirror on failed save", mex); }
            _saveTimer.Interval = TimeSpan.FromSeconds(10);
            _saveTimer.Start(); // retry
        }
    }

    /// <summary>One copy per day in backup\yyyy-MM-dd.json, the last 14 days are kept.</summary>
    void DailyBackup()
    {
        try
        {
            var target = Path.Combine(BackupFolder, Days.Key(DateTime.Today) + ".json");
            if (File.Exists(target) || !File.Exists(FilePath)) return;
            Directory.CreateDirectory(BackupFolder);
            File.Copy(FilePath, target);
            foreach (var old in Directory.GetFiles(BackupFolder, "????-??-??.json").OrderByDescending(f => f).Skip(BackupDays))
                File.Delete(old);
            foreach (var old in Directory.GetFiles(BackupFolder, "*-*.json").Where(f => Path.GetFileName(f).StartsWith("merged-") || Path.GetFileName(f).StartsWith("before-")))
                if (File.GetLastWriteTimeUtc(old) < DateTime.UtcNow.AddDays(-30)) File.Delete(old);
        }
        catch (Exception ex) { Log.Error("backup", ex); }
    }

    /// <summary>board.json (still written for older versions) merged in, shown as "board.json" in the sync health.</summary>
    BoardData MergeShared(BoardData disk)
    {
        var h = HealthOf(FilePath);
        var before = Stamps(Data); // taken first: the merge updates this board's tasks in place
        var merged = MergeHere(Data, disk);
        Data = merged;
        NoteClock();
        h.Problem = null;
        h.Read = DateTime.Now;
        try { h.FileTime = WriteTimeUtc(FilePath).ToLocalTime(); } catch { }
        h.Changes = Changes(before, Stamps(merged));
        if (h.Changes != null) h.Merged = DateTime.Now;
        return merged;
    }

    internal void CheckDisk()
    {
        using var watch = Watchdog.Step("reading the folder of " + Layer);
        try
        {
            var disk = Read(FilePath, _lastHash); // the same file as last time: not parsed again
            if (disk.Data != null && disk.Hash != _lastHash)
            {
                var diskCanon = Canon(disk.Data);
                var merged = MergeShared(disk.Data);
                Data = merged;
                _version++;
                _undo.Clear();
                _lastHash = disk.Hash;
                LastExternalChange = DateTime.Now;
                // If we hold changes the other side doesn't have yet, push them back.
                EnsureCategories();
                if (Canon(merged) != diskCanon) MarkDirty();
                WriteMirror(null);
                ExternalChange?.Invoke();
            }
            if (MergeDevices())
            {
                _version++;
                _undo.Clear();
                LastExternalChange = DateTime.Now;
                EnsureCategories();
                MarkDirty(); // our own file (and board.json) get the merged state
                WriteMirror(null);
                ExternalChange?.Invoke();
            }
            MergeConflictCopies();
            LastCheck = DateTime.Now;
            if (LastError != null && Directory.Exists(Folder) && !_saveTimer.IsEnabled) SetError(null);
        }
        catch (Exception ex) { Log.Error("board reload", ex); SetError(L.T("Nie mogę odczytać danych z folderu") + ": " + ex.Message); }
    }

    /// <summary>
    /// Only real conflict copies: "board-PCNAME.json" (OneDrive), "board (1).json" (Google Drive),
    /// "board (… conflicted copy …).json" (Dropbox). A user's own "board — kopia.json" is left alone.
    /// </summary>
    static readonly System.Text.RegularExpressions.Regex ConflictName = new(
        @"^board(-[A-Za-z0-9_\-]+| \(\d+\)| \([^)]*conflict[^)]*\))\.json$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>Conflict copies merged already (path and time): one that couldn't be moved away isn't merged again.</summary>
    readonly HashSet<string> _mergedCopies = new();

    /// <summary>Merges conflict copies in, then moves them to backup\ (nothing is deleted).</summary>
    void MergeConflictCopies()
    {
        if (_pre?.BoardFiles == null && !Directory.Exists(Folder)) return;
        bool any = false;
        foreach (var f in _pre?.BoardFiles ?? Directory.GetFiles(Folder, "board*.json"))
        {
            if (!ConflictName.IsMatch(Path.GetFileName(f))) continue;
            var copy = TryRead(f);
            if (copy.Data == null) continue;
            // a copy that couldn't be moved away (locked): merged once, not again on every poll
            var stamp = $"{f}|{File.GetLastWriteTimeUtc(f).Ticks}";
            if (!_mergedCopies.Add(stamp)) continue;
            Data = MergeHere(Data, copy.Data);
            any = true;
            try
            {
                Directory.CreateDirectory(BackupFolder);
                File.Move(f, Path.Combine(BackupFolder, $"merged-{DateTime.Now:yyyyMMdd-HHmmss}-{Path.GetFileName(f)}"), true);
            }
            catch (Exception ex) { Log.Error("conflict copy move", ex); }
        }
        if (any)
        {
            _undo.Clear();
            LastExternalChange = DateTime.Now;
            MarkDirty();
            ExternalChange?.Invoke();
        }
    }

    string? _lastSaveError;

    /// <summary>
    /// The board's content in a fixed order (tasks, alarms, series by id; days, notes … by key), so two computers that
    /// hold the same tasks in a different order don't take turns rewriting the file.
    /// </summary>
    static string Canon(BoardData d)
    {
        var node = JsonSerializer.SerializeToNode(d, Json.Options);
        if (node is not System.Text.Json.Nodes.JsonObject o) return "";
        foreach (var (key, value) in o.ToList())
        {
            // lists of things with an id (tasks, alarms, series) or of bin entries (their task's id)
            static string? IdOf(System.Text.Json.Nodes.JsonNode? x) => x is System.Text.Json.Nodes.JsonObject j ? (j["Id"] ?? (j["Task"] as System.Text.Json.Nodes.JsonObject)?["Id"])?.ToString() : null;
            if (value is System.Text.Json.Nodes.JsonArray arr && arr.All(x => IdOf(x) != null))
            {
                var items = arr.Select(x => x!.DeepClone()).OrderBy(x => IdOf(x), StringComparer.Ordinal).ToList();
                arr.Clear();
                foreach (var i in items) arr.Add(i);
            }
            else if (value is System.Text.Json.Nodes.JsonObject dict && key is "Days" or "Deleted" or "Notes" or "CompanyDays")
            {
                var props = dict.Select(p => (p.Key, p.Value?.DeepClone())).OrderBy(p => p.Key, StringComparer.Ordinal).ToList();
                dict.Clear();
                foreach (var (k, v) in props) dict[k] = v;
            }
        }
        return o.ToJsonString();
    }

    public static BoardData Merge(BoardData a, BoardData b)
    {
        var result = new BoardData { Extra = a.Extra ?? b.Extra };
        // tombstones: the newest deletion of each task, with the version it deleted (the latest one of equal deletions)
        foreach (var src in new[] { a, b })
            foreach (var kv in src.Deleted)
            {
                bool newer = !result.Deleted.TryGetValue(kv.Key, out var t) || kv.Value > t;
                if (!newer && kv.Value != t) continue;
                result.Deleted[kv.Key] = kv.Value;
                if (src.DeletedFrom?.TryGetValue(kv.Key, out var from) == true)
                {
                    result.DeletedFrom ??= new();
                    if (newer || !result.DeletedFrom.TryGetValue(kv.Key, out var had) || from > had) result.DeletedFrom[kv.Key] = from;
                }
                else if (newer) result.DeletedFrom?.Remove(kv.Key);
            }
        var kept = new List<TrashEntry>(); // versions that would have been lost: they go to the bin

        // a's (local) instances are kept and updated in place, so references held by the UI stay valid
        var byId = new Dictionary<string, TaskItem>();
        foreach (var t in a.Tasks) byId[t.Id] = t;
        foreach (var t in b.Tasks)
        {
            if (!byId.TryGetValue(t.Id, out var existing)) { byId[t.Id] = t; continue; }
            if (ReferenceEquals(existing, t)) continue;
            int c = t.Modified.CompareTo(existing.Modified);
            if (c == 0) c = string.CompareOrdinal(TieBreak(t), TieBreak(existing));
            if (c == 0) continue; // the same task
            var newer = c > 0 ? t : existing;
            if (existing.IsLegacy || t.IsLegacy)
            {
                // a copy from a version before 0.56 (no part times): the newer copy as a whole, as then
                if (ReferenceEquals(newer, t)) { existing.CopyFrom(t); existing.MarkSeen(); }
                continue;
            }
            // per part: one computer's rename and the other's "done" both stay
            var merged = TaskParts.Merge(existing, t, newer, out var lost);
            existing.CopyFrom(merged);
            existing.Modified = merged.Modified;
            existing.MarkSeen();
            if (lost != null) kept.Add(KeepCopy(lost, merged.Modified, L.F("Zadanie „{0}”: tekst zmieniony na obu komputerach – druga wersja („{1}”) jest w koszu", merged.Text, lost.Text)));
        }

        result.Tasks = new List<TaskItem>(byId.Count);
        foreach (var t in byId.Values)
        {
            if (!result.Deleted.TryGetValue(t.Id, out var del) || del < t.Modified) { result.Tasks.Add(t); continue; }
            // deleted on one computer while edited on the other (an edit newer than the version that was deleted, which
            // never saw the deletion): the deletion stays, the edited version goes to the bin instead of vanishing.
            // A few ticks newer only = an automatic change (carried on to today), not an edit.
            if (result.DeletedFrom?.TryGetValue(t.Id, out var from) == true && t.Modified.Ticks - from.Ticks > 10)
                kept.Add(KeepCopy(t, del, L.F("Zadanie „{0}”: usunięte na jednym komputerze, zmienione na drugim – zmieniona wersja jest w koszu", t.Text)));
        }

        // the same Notion page imported on two computers before they saw each other's file: one task stays
        foreach (var dup in result.Tasks.Where(t => t.NotionId != null).GroupBy(t => t.NotionId).Where(g => g.Count() > 1).ToList())
        {
            var keep = dup.OrderByDescending(t => t.Modified).ThenBy(t => t.Id, StringComparer.Ordinal).First();
            foreach (var t in dup.Where(t => !ReferenceEquals(t, keep)))
            {
                // what only the other copy had stays: the time measured on it, its subtasks
                if (t.TrackedMinutes > keep.TrackedMinutes) keep.TrackedMinutes = t.TrackedMinutes;
                keep.TrackStart ??= t.TrackStart;
                if (keep.Checklist is not { Count: > 0 } && t.Checklist is { Count: > 0 }) keep.Checklist = t.Checklist;
                result.Deleted[t.Id] = t.Modified;
                result.DeletedFrom?.Remove(t.Id); // the same task twice, not an edit to keep
                result.Tasks.Remove(t);
            }
        }

        // per part of the day: the copy that changed it last (one computer the mark, the other the hours – both stay)
        foreach (var kv in a.Days.Concat(b.Days))
            result.Days[kv.Key] = result.Days.TryGetValue(kv.Key, out var d) ? DayInfo.Merge(d, kv.Value) : kv.Value;
        if (a.Notes != null || b.Notes != null)
        {
            // per day: the version that has seen the other's; written on both without seeing each other – both texts stay
            result.Notes = new();
            foreach (var kv in (a.Notes ?? new()).Concat(b.Notes ?? new()))
            {
                if (!result.Notes.TryGetValue(kv.Key, out var n)) { result.Notes[kv.Key] = kv.Value; continue; }
                var m = DayNote.Merge(n, kv.Value);
                if (!ReferenceEquals(m, n) && !ReferenceEquals(m, kv.Value) && m.Text.Contains(DayNote.ConflictHeader, StringComparison.Ordinal))
                    _mergeConflicts?.Add(L.F("Notatka {0}: zmieniona na obu komputerach – obie wersje zachowane", kv.Key));
                result.Notes[kv.Key] = m;
            }
        }
        if (a.CompanyDays != null || b.CompanyDays != null)
        {
            result.CompanyDays = new();
            foreach (var kv in (a.CompanyDays ?? new()).Concat(b.CompanyDays ?? new()))
                if (!result.CompanyDays.TryGetValue(kv.Key, out var c) || kv.Value.Modified > c.Modified) result.CompanyDays[kv.Key] = kv.Value;
        }

        bool takeB = a.Categories == null || (b.Categories != null && b.CategoriesModified > a.CategoriesModified);
        result.Categories = takeB ? b.Categories : a.Categories;
        result.CategoriesModified = takeB ? b.CategoriesModified : a.CategoriesModified;

        bool takeBMarks = a.Marks == null || (b.Marks != null && b.MarksModified > a.MarksModified);
        result.Marks = takeBMarks ? b.Marks : a.Marks;
        result.MarksModified = takeBMarks ? b.MarksModified : a.MarksModified;
        result.MarkSet = Math.Max(a.MarkSet, b.MarkSet);

        result.Rules = MergeRules(a.Rules, b.Rules);
        result.MarkRules = MergeRules(a.MarkRules, b.MarkRules);

        var alarms = new Dictionary<string, Alarm>();
        foreach (var x in a.Alarms) alarms[x.Id] = x;
        foreach (var x in b.Alarms)
        {
            if (!alarms.TryGetValue(x.Id, out var cur)) { alarms[x.Id] = x; continue; }
            // "already rang" travels independently of edits, so a second PC doesn't ring again later
            var rang = string.CompareOrdinal(x.Rang, cur.Rang) > 0 ? x.Rang : cur.Rang;
            var skips = cur.Skips == null && x.Skips == null ? null : (cur.Skips ?? new()).Union(x.Skips ?? new()).OrderBy(s => s, StringComparer.Ordinal).ToList();
            if (x.Modified > cur.Modified) cur.CopyFrom(x);
            cur.Rang = rang;
            cur.Skips = skips;
        }
        result.Alarms = alarms.Values.ToList();

        // bin: the newest copy of each entry; one restored somewhere (live again, newer than the copy) leaves it
        if (a.Bin != null || b.Bin != null || kept.Count > 0)
        {
            var bin = new Dictionary<string, TrashEntry>();
            foreach (var e in (a.Bin ?? new()).Concat(b.Bin ?? new()))
                if (!bin.TryGetValue(e.Task.Id, out var cur) || e.Task.Modified > cur.Task.Modified) bin[e.Task.Id] = e;
            // versions a merge would have lost; reported once (the other files may still hold the same version)
            foreach (var e in kept)
            {
                if (bin.ContainsKey(e.Task.Id)) continue;
                bin[e.Task.Id] = e;
                if (_keptWhy.TryGetValue(e, out var why)) _mergeConflicts?.Add(why);
            }
            _keptWhy.Clear();
            var live = result.Tasks.ToDictionary(t => t.Id, t => t.Modified);
            result.Bin = bin.Values.Where(e => !(live.TryGetValue(e.Task.Id, out var m) && m >= e.Task.Modified)).OrderBy(e => e.Task.Id, StringComparer.Ordinal).ToList(); // a fixed order: no rewriting back and forth
        }
        return result;
    }

    static List<RecurringRule> MergeRules(List<RecurringRule> a, List<RecurringRule> b)
    {
        var rules = new Dictionary<string, RecurringRule>();
        foreach (var r in a) rules[r.Id] = r;
        foreach (var r in b)
        {
            if (!rules.TryGetValue(r.Id, out var cur)) { rules[r.Id] = r; continue; }
            var skips = cur.Skips.Union(r.Skips).OrderBy(s => s, StringComparer.Ordinal).ToList(); // a skip made on either PC survives a rename on the other
            if (r.Modified > cur.Modified) cur.CopyFrom(r);
            cur.Skips = skips;
        }
        return rules.Values.ToList();
    }

    /// <summary>Deterministic winner when two edits carry the same timestamp (both PCs must agree).</summary>
    static string TieBreak(TaskItem t) => JsonSerializer.Serialize(t);

    /// <summary>Why each kept version went to the bin (reported when it is new there).</summary>
    [ThreadStatic] static Dictionary<TrashEntry, string>? _keptWhyField;
    static Dictionary<TrashEntry, string> _keptWhy => _keptWhyField ??= new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// A version of a task a merge would otherwise lose, as a bin entry (restorable for <see cref="BinDays"/> days). Its id
    /// comes from the version itself, so both computers make the same entry and it is kept once.
    /// </summary>
    static TrashEntry KeepCopy(TaskItem lost, DateTime when, string why)
    {
        var c = lost.Clone();
        c.Id = lost.Id + "~" + TaskParts.Hash(lost.Text + "|" + lost.Modified.Ticks)[..8];
        c.TrackStart = null; // a copy's timer doesn't run
        c.Sync = null;
        var e = new TrashEntry { Task = c, Deleted = when };
        _keptWhy[e] = why;
        return e;
    }

    void Prune()
    {
        // tombstones are tiny – keep them for 2 years, so a laptop that was off for months can't resurrect deleted tasks
        var cutoff = DateTime.UtcNow.AddYears(-2);
        foreach (var id in Data.Deleted.Where(kv => kv.Value < cutoff).Select(kv => kv.Key).ToList())
            Data.Deleted.Remove(id);
        if (Data.DeletedFrom != null)
        {
            foreach (var id in Data.DeletedFrom.Keys.Where(id => !Data.Deleted.ContainsKey(id)).ToList()) Data.DeletedFrom.Remove(id);
            if (Data.DeletedFrom.Count == 0) Data.DeletedFrom = null;
        }
        Data.Trash = null;
        foreach (var key in Data.Days.Where(kv => kv.Value.Mark == null && kv.Value.WorkStart == null && kv.Value.WorkEnd == null && kv.Value.Overtime == null && kv.Value.Afk == null && kv.Value.Modified < cutoff).Select(kv => kv.Key).ToList())
            Data.Days.Remove(key);
        Data.Alarms.RemoveAll(x => x.Deleted && x.Modified < cutoff);
        Data.Bin?.RemoveAll(e => e.Deleted < DateTime.UtcNow.AddDays(-BinDays));
        if (Data.Bin is { Count: 0 }) Data.Bin = null;
    }

    readonly record struct DiskState(BoardData? Data, string? Hash, bool Unreadable);

    /// <summary>Reads and parses a board file; <paramref name="unlessHash"/>: the same text as last time = not parsed again (Data null, Hash set).</summary>
    static DiskState TryRead(string path, string? unlessHash = null)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                if (!File.Exists(path)) return new DiskState(null, null, false);
                string json;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var sr = new StreamReader(fs, Encoding.UTF8))
                    json = sr.ReadToEnd();
                if (string.IsNullOrWhiteSpace(json)) return new DiskState(null, null, true);
                if (unlessHash != null && Hash(json) == unlessHash) return new DiskState(null, unlessHash, false); // unchanged: no parsing
                var data = JsonSerializer.Deserialize<BoardData>(json, Json.Options);
                if (data == null) return new DiskState(null, null, true);
                data.Tasks ??= new();
                data.Deleted ??= new();
                data.Days ??= new();
                data.Rules ??= new();
                data.Alarms ??= new();
                data.MarkRules ??= new();
                MigrateTrash(data);
                return new DiskState(data, Hash(json), false);
            }
            catch (IOException) when (attempt < 4) { Thread.Sleep(80); }
            catch (UnauthorizedAccessException) when (attempt < 4) { Thread.Sleep(80); }
            catch (JsonException ex)
            {
                Log.Error($"parse {path}", ex);
                return new DiskState(null, null, true);
            }
        }
    }

    /// <summary>v1–v3 kept deleted tasks in a trash list: they become archived tasks now.</summary>
    static void MigrateTrash(BoardData data)
    {
        if (data.Trash == null) return;
        foreach (var e in data.Trash)
        {
            if (data.Tasks.Any(t => t.Id == e.Task.Id)) continue;
            var t = e.Task;
            t.Archived = true;
            t.ArchivedAt = e.Deleted;
            // stable stamp (re-reading an old file must not "re-touch" it): just after the deletion
            var tomb = data.Deleted.TryGetValue(t.Id, out var del) ? del : DateTime.MinValue;
            t.Modified = new[] { e.Deleted, tomb, t.Modified }.Max().AddTicks(1);
            data.Deleted.Remove(t.Id);
            data.Tasks.Add(t);
        }
        data.Trash = null;
    }

    static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));

    static string? FileHash(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var sr = new StreamReader(fs, Encoding.UTF8);
            return Hash(sr.ReadToEnd());
        }
        catch { return null; }
    }

    void StartWatching()
    {
        try
        {
            _watcher = new FileSystemWatcher(Folder, "*.json")
            {
                IncludeSubdirectories = true, // devicesoard-*.json
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                EnableRaisingEvents = true,
            };
            FileSystemEventHandler h = (_, _) => Kick();
            _watcher.Changed += h;
            _watcher.Created += h;
            _watcher.Renamed += (_, _) => Kick();
        }
        catch (Exception ex) { Log.Error("watcher", ex); }
        _pollTimer.Start();
    }

    void Kick() => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
    {
        _reloadTimer.Stop();
        _reloadTimer.Start();
    });

    void StopWatching()
    {
        _pollTimer.Stop();
        _reloadTimer.Stop();
        _watcher?.Dispose();
        _watcher = null;
    }
}

/// <summary>A break within a day: away from the computer ("afk"), lunch, or something private.</summary>
public sealed record Break(TimeSpan Start, TimeSpan End, string Kind = "afk")
{
    public static readonly string[] Kinds = { "afk", "lunch", "private" };
}
