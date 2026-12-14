using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace TaskWall;

/// <summary>
/// Is an account's folder on the right cloud drive? Two checks, run off the UI thread (a few file stats) after each
/// folder check, at most every 5 minutes per folder:
/// <list type="bullet">
/// <item>The same folder on ANOTHER mounted drive (e.g. "Mój dysk\TaskWall" on G: next to H:) holds a newer file of another
/// computer: that computer writes this account's data somewhere else. In December 2026 the work PC wrote to the private
/// Google Drive for four weeks while home read the company one – notes and updates never crossed, without a sign.</item>
/// <item>The drive's account (Google Drive's volume label carries the e-mail, OneDrive its folder name) differs from the
/// one seen before for this account: the drive letters were swapped or another account was signed in.</item>
/// </list>
/// The result shows in the sync button (amber dot, a warning in its tip) and in Settings → Konta.
/// </summary>
static class DriveCheck
{
    public sealed record Finding(string Warning, string? OtherFolder);

    static readonly ConcurrentDictionary<string, (DateTime At, Finding? Result)> Cache = new(StringComparer.OrdinalIgnoreCase);
    static readonly ConcurrentDictionary<string, bool> Running = new(StringComparer.OrdinalIgnoreCase);
    static readonly TimeSpan Every = TimeSpan.FromMinutes(5);
    /// <summary>A file in the other folder this much newer than its copy here counts (cloud clients lag by minutes).</summary>
    static readonly TimeSpan Ahead = TimeSpan.FromHours(6);

    /// <summary>What the last check of <paramref name="folder"/> found (null = all fine or not checked yet).</summary>
    public static Finding? For(string? folder) => folder != null && Cache.TryGetValue(folder, out var c) ? c.Result : null;

    /// <summary>Checks <paramref name="folder"/> in the background when it's due; <paramref name="done"/> runs on the UI thread when the result changed.</summary>
    public static void Refresh(string layer, string? folder, Action done)
    {
        Log.Error($"DBG drive refresh layer={layer} folder={folder}");
        if (string.IsNullOrWhiteSpace(folder) || Dev.Arg("--data") != null) return;
        if (Cache.TryGetValue(folder, out var c) && DateTime.Now - c.At < Every) return;
        if (!Running.TryAdd(folder, true)) return;
        var before = For(folder);
        var seen = App.Settings.DriveAccounts?.GetValueOrDefault(layer);
        Task.Run(() =>
        {
            Finding? f = null;
            string? account = null;
            try { (f, account) = Check(folder, seen); }
            catch (Exception ex) { Log.Error("drive check " + folder, ex); }
            finally { Running.TryRemove(folder, out _); }
            Cache[folder] = (DateTime.Now, f);
            Log.Error($"DBG drive checked account={account} finding={f?.Warning} seen={seen}");
            App.Current?.Dispatcher.BeginInvoke(() =>
            {
                // the account the folder's drive belongs to, remembered the first time it is known
                if (account != null && seen == null)
                {
                    (App.Settings.DriveAccounts ??= new())[layer] = account;
                    SettingsStore.Save(App.Settings);
                }
                if (f?.Warning != before?.Warning)
                {
                    if (f != null) Log.Error("drive check: " + f.Warning);
                    done();
                }
            });
        });
    }

    /// <summary>The account a folder's cloud drive belongs to: Google Drive's e-mail, OneDrive's "OneDrive - Firma" folder; null when unknown.</summary>
    public static string? AccountOf(string folder)
    {
        try
        {
            var full = Path.GetFullPath(folder);
            var root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(root)) return null;
            // OneDrive: the folder under the profile ("OneDrive", "OneDrive - Firma")
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (full.StartsWith(profile + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                var first = full[(profile.Length + 1)..].Split(Path.DirectorySeparatorChar)[0];
                return first.StartsWith("OneDrive", StringComparison.OrdinalIgnoreCase) ? first : null;
            }
            // Google Drive for desktop: the volume is labelled "<e-mail> - Google Drive" (cut to 32 characters)
            var d = new DriveInfo(root);
            if (!d.IsReady) return null;
            var label = d.VolumeLabel;
            int dash = label.IndexOf(" - ", StringComparison.Ordinal);
            var name = dash > 0 ? label[..dash] : label;
            return name.Contains('@') ? name.Trim() : null;
        }
        catch { return null; }
    }

    /// <summary>The check itself (plain file stats; testable with any two folders).</summary>
    public static (Finding? Finding, string? Account) Check(string folder, string? seenAccount)
    {
        var account = AccountOf(folder);
        // 1. the same path on the other mounted drives: another computer's newer file there
        var full = Path.GetFullPath(folder);
        var root = Path.GetPathRoot(full)!;
        var rest = full[root.Length..];
        var mine = Files(Path.Combine(full, "devices"));
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady || string.Equals(d.RootDirectory.FullName, root, StringComparison.OrdinalIgnoreCase)) continue;
                if (d.DriveType is not (DriveType.Fixed or DriveType.Network or DriveType.Removable)) continue;
                var other = Path.Combine(d.RootDirectory.FullName, rest);
                if (!Directory.Exists(Path.Combine(other, "devices"))) continue;
                foreach (var (computer, written) in Files(Path.Combine(other, "devices")))
                {
                    if (string.Equals(computer, BoardStore.Machine, StringComparison.OrdinalIgnoreCase)) continue;
                    var here = mine.TryGetValue(computer, out var h) ? h : (DateTime?)null;
                    if (here is { } hv && written - hv < Ahead) continue;
                    var where = AccountOf(other) is { } oa ? $"{other} ({oa})" : other;
                    var ours = account is { } a ? $"{full} ({a})" : full;
                    return (new Finding(L.F("{0} zapisuje dane tego konta w innym folderze: {1} – ostatnio {2}. Ten komputer używa {3}. Ustaw na obu komputerach ten sam folder (Ustawienia → Konta).",
                        computer, where, written.ToString("d MMM HH:mm", L.Culture), ours), other), account);
                }
            }
            catch { /* a drive that can't be read: not this check's business */ }
        }
        // 2. the drive behind the folder belongs to another account than before
        if (account != null && seenAccount != null && !string.Equals(account, seenAccount, StringComparison.OrdinalIgnoreCase))
            return (new Finding(L.F("Folder {0} jest teraz na dysku konta {1}, a wcześniej był na {2} – zmieniły się litery dysków albo zalogowane konto. Sprawdź folder w Ustawienia → Konta.",
                full, account, seenAccount), null), account);
        return (null, account);
    }

    static Dictionary<string, DateTime> Files(string devices)
    {
        var map = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(devices)) return map;
        foreach (var f in Directory.GetFiles(devices, "board-*.json"))
        {
            var name = Path.GetFileNameWithoutExtension(f);
            if (name.Contains(" (")) continue; // a cloud client's conflict copy
            map[name[6..]] = File.GetLastWriteTime(f);
        }
        return map;
    }
}
