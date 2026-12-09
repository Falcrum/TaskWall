using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace TaskWall;

/// <summary>
/// Store (MSIX) programs – the Claude and ChatGPT apps, WhatsApp … – live under C:\Program Files\WindowsApps\&lt;Name&gt;_&lt;version&gt;_&lt;arch&gt;__&lt;publisher&gt;\,
/// a folder that changes with every automatic update. A pin keeps the package's AppUserModelID ("&lt;family&gt;!&lt;app&gt;", what
/// shell:AppsFolder starts and takes the icon from) and a pin whose program file went away with an update is pointed at the
/// installed version of the same package (the same family: the folder's name without the version).
/// </summary>
static class PackagedApps
{
    /// <summary>The file lies in a Store package's folder.</summary>
    public static bool IsPackaged(string? exe) => PackageNames.IsPackaged(exe);

    /// <summary>An app id that shell:AppsFolder can start (a package's "family!app").</summary>
    public static bool IsPackageAppId(string? appId) => PackageNames.IsPackageAppId(appId);

    static (string Package, string Inside)? Split(string? exe) => PackageNames.Split(exe);
    static string? Family(string fullName) => PackageNames.Family(fullName);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern int GetPackagesByPackageFamily(string family, ref uint count, IntPtr fullNames, ref uint bufferLength, IntPtr buffer);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern int GetPackagePathByFullName(string fullName, ref uint length, StringBuilder? path);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern int OpenPackageInfoByFullName(string fullName, uint reserved, out IntPtr info);
    [DllImport("kernel32.dll")] static extern int ClosePackageInfo(IntPtr info);
    [DllImport("kernel32.dll")] static extern int GetPackageApplicationIds(IntPtr info, ref uint bufferLength, IntPtr buffer, out uint count);
    const int ERROR_INSUFFICIENT_BUFFER = 122;

    /// <summary>The installed packages of a family (full names) – usually one; none when the program was removed.</summary>
    static List<string> Installed(string family)
    {
        var list = new List<string>();
        uint count = 0, len = 0;
        try
        {
            if (GetPackagesByPackageFamily(family, ref count, IntPtr.Zero, ref len, IntPtr.Zero) != ERROR_INSUFFICIENT_BUFFER || count == 0) return list;
            IntPtr names = Marshal.AllocHGlobal((int)count * IntPtr.Size), buffer = Marshal.AllocHGlobal((int)len * 2);
            try
            {
                if (GetPackagesByPackageFamily(family, ref count, names, ref len, buffer) != 0) return list;
                for (int i = 0; i < count; i++)
                    if (Marshal.PtrToStringUni(Marshal.ReadIntPtr(names, i * IntPtr.Size)) is { Length: > 0 } n) list.Add(n);
            }
            finally { Marshal.FreeHGlobal(names); Marshal.FreeHGlobal(buffer); }
        }
        catch (Exception ex) { Log.Error("packages of " + family, ex); }
        return list;
    }

    static string? PathOf(string fullName)
    {
        try
        {
            uint len = 0;
            if (GetPackagePathByFullName(fullName, ref len, null) != ERROR_INSUFFICIENT_BUFFER || len == 0) return null;
            var sb = new StringBuilder((int)len);
            return GetPackagePathByFullName(fullName, ref len, sb) == 0 ? sb.ToString() : null;
        }
        catch { return null; }
    }

    /// <summary>The package's app ids ("family!App"), from its manifest.</summary>
    static List<string> AppIds(string fullName, string family)
    {
        var list = new List<string>();
        try
        {
            if (OpenPackageInfoByFullName(fullName, 0, out var info) != 0) return list;
            try
            {
                uint len = 0;
                if (GetPackageApplicationIds(info, ref len, IntPtr.Zero, out _) != ERROR_INSUFFICIENT_BUFFER || len == 0) return list;
                var buffer = Marshal.AllocHGlobal((int)len);
                try
                {
                    if (GetPackageApplicationIds(info, ref len, buffer, out var count) != 0) return list;
                    // the buffer starts with the pointers to the strings that follow them
                    for (int i = 0; i < count; i++)
                        if (Marshal.PtrToStringUni(Marshal.ReadIntPtr(buffer, i * IntPtr.Size)) is { Length: > 0 } id)
                            list.Add(id.Contains('!') ? id : family + "!" + id);
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
            finally { ClosePackageInfo(info); }
        }
        catch (Exception ex) { Log.Error("app ids of " + fullName, ex); }
        return list;
    }

    /// <summary>The program file in the installed version of its package (null when the package or the file isn't there).</summary>
    public static string? CurrentExe(string exe)
    {
        if (Split(exe) is not { } s || Family(s.Package) is not { } family) return null;
        foreach (var full in Installed(family))
            if (PathOf(full) is { } dir && Path.Combine(dir, s.Inside) is var now && File.Exists(now)) return now;
        return null;
    }

    /// <summary>The AppUserModelID that starts the program of this package file (its package's first app; the shell's app list when the manifest can't be read).</summary>
    public static string? AppIdFor(string exe)
    {
        if (Split(exe) is not { } s || Family(s.Package) is not { } family) return null;
        foreach (var full in Installed(family))
            if (AppIds(full, family) is { Count: > 0 } ids) return ids[0];
        return FromAppsFolder(family);
    }

    /// <summary>The first app of the family among the Start menu's programs (shell:AppsFolder, parsing names "family!app").</summary>
    static string? FromAppsFolder(string family)
    {
        try
        {
            var type = Type.GetTypeFromProgID("Shell.Application");
            if (type == null) return null;
            dynamic shell = Activator.CreateInstance(type)!;
            dynamic folder = shell.NameSpace("shell:AppsFolder");
            foreach (dynamic item in folder.Items())
            {
                string path = item.Path;
                if (path != null && path.StartsWith(family + "!", StringComparison.OrdinalIgnoreCase)) return path;
            }
        }
        catch (Exception ex) { Log.Error("apps folder " + family, ex); }
        return null;
    }


    /// <summary>The last try per pin (its key and file): a package that can't be resolved (mid-update, removed) is tried again a minute later, not at every refresh.</summary>
    static readonly Dictionary<string, DateTime> Tried = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Pins of Store programs (in stacks too) made whole: the package's app id added where it is missing, a program file gone with
    /// an update pointed at the installed version. True when anything changed (the caller saves); the icons of repaired pins are
    /// read again.
    /// </summary>
    public static bool Repair(IEnumerable<DockPin> pins)
    {
        bool changed = false;
        foreach (var p in pins)
        {
            if (p.Items != null) { changed |= Repair(p.Items); continue; }
            if (!IsPackaged(p.Exe)) continue;
            var exe = p.Exe!.Replace('/', '\\');
            bool gone = !File.Exists(exe), noId = !IsPackageAppId(p.AppId);
            if (!gone && !noId) continue;
            var mark = p.Key + "|" + exe;
            if (Tried.TryGetValue(mark, out var last) && (DateTime.Now - last).TotalSeconds < 60) continue;
            Tried[mark] = DateTime.Now;
            bool fixedOne = false;
            if (gone && CurrentExe(exe) is { } now) { p.Exe = now; fixedOne = true; }
            if (noId && AppIdFor(p.Exe!) is { } id) { p.AppId = id; fixedOne = true; }
            if (fixedOne) { ShellIcons.Forget(p.Key); changed = true; }
            else if (!gone) Tried[mark] = DateTime.MaxValue; // the file is there, only no app id found: not asked again this session
        }
        return changed;
    }
}
