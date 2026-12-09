using System;

namespace TaskWall;

/// <summary>
/// The names of Store (MSIX) packages read from a program's path: the folder under WindowsApps is the package's full name
/// ("&lt;Name&gt;_&lt;version&gt;_&lt;arch&gt;_&lt;resource&gt;_&lt;publisher&gt;"), its family the name and publisher without the version.
/// </summary>
public static class PackageNames
{
    const string Marker = @"\WindowsApps\";

    /// <summary>The file lies in a Store package's folder.</summary>
    public static bool IsPackaged(string? exe) => !string.IsNullOrEmpty(exe) && exe.Replace('/', '\\').Contains(Marker, StringComparison.OrdinalIgnoreCase);

    /// <summary>"…\WindowsApps\Claude_1.2.3.0_x64__pzs8sxrjxfjjc\app\claude.exe" → ("Claude_1.2.3.0_x64__pzs8sxrjxfjjc", @"app\claude.exe"); null outside a package.</summary>
    public static (string Package, string Inside)? Split(string? exe)
    {
        if (!IsPackaged(exe)) return null;
        var path = exe!.Replace('/', '\\');
        int at = path.IndexOf(Marker, StringComparison.OrdinalIgnoreCase) + Marker.Length;
        int slash = path.IndexOf('\\', at);
        if (slash <= at || slash == path.Length - 1) return null;
        return (path[at..slash], path[(slash + 1)..]);
    }

    /// <summary>A package's full name → its family name: "Claude_1.2.3.0_x64__pzs8sxrjxfjjc" → "Claude_pzs8sxrjxfjjc" (name and publisher; a package's name has no "_").</summary>
    public static string? Family(string fullName)
    {
        var parts = fullName.Split('_');
        return parts.Length == 5 && parts[0].Length > 0 && parts[4].Length > 0 ? parts[0] + "_" + parts[4] : null;
    }

    /// <summary>An app id that shell:AppsFolder can start (a package's "family!app"; not a program's own id such as "com.squirrel.…").</summary>
    public static bool IsPackageAppId(string? appId) => !string.IsNullOrEmpty(appId) && appId.Contains('!');
}
