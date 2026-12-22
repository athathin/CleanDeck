using System.Globalization;
using System.IO;
using Microsoft.Win32;

namespace CleanDeck.Services;

/// <summary>A registry place: hive, 64/32-bit view and key path ("SOFTWARE\Vendor").</summary>
internal sealed record RegPlace(RegistryHive Hive, RegistryView View, string Key)
{
    public string HiveName => Hive == RegistryHive.LocalMachine ? "HKEY_LOCAL_MACHINE" : Hive == RegistryHive.CurrentUser ? "HKEY_CURRENT_USER" : Hive.ToString();

    /// <summary>"HKEY_CURRENT_USER\Software\Vendor" (what Registry Editor and reg.exe show).</summary>
    public string Full => HiveName + "\\" + Key;

    /// <summary>True for the 32-bit view of HKLM (WOW6432Node), where 32-bit programs keep their settings.</summary>
    public bool Wow => Hive == RegistryHive.LocalMachine && View == RegistryView.Registry32;

    /// <summary>The path as Registry Editor shows it (32-bit keys under WOW6432Node).</summary>
    public string Shown => Wow && Key.StartsWith(@"SOFTWARE\", StringComparison.OrdinalIgnoreCase)
        ? HiveName + @"\SOFTWARE\WOW6432Node\" + Key[9..] : Full;

    public RegistryKey? Open(bool writable = false)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(Hive, View);
            return root.OpenSubKey(Key, writable);
        }
        catch { return null; }
    }

    public bool Exists
    {
        get { using var k = Open(); return k is not null; }
    }

    public RegPlace Child(string name) => this with { Key = Key + "\\" + name };

    public string Name => Key[(Key.LastIndexOf('\\') + 1)..];
}

/// <summary>An installed program (a desktop program from the registry's Uninstall list, or a Store app).</summary>
internal sealed record InstalledProgram
{
    public required string Name { get; init; }
    public string Publisher { get; init; } = "";
    public string Version { get; init; } = "";
    public DateTime? Installed { get; init; }
    /// <summary>Bytes (0 = unknown; may be filled in later from the install folder).</summary>
    public long Size { get; set; }
    public string? InstallLocation { get; init; }
    public string? UninstallString { get; init; }
    public string? QuietUninstallString { get; init; }
    /// <summary>The DisplayIcon value (or a Store app's logo file).</summary>
    public string? IconSpec { get; init; }
    /// <summary>The program's key in the Uninstall list (null for Store apps).</summary>
    public RegPlace? Key { get; init; }
    /// <summary>Windows components, updates and Store packages that can't be removed.</summary>
    public bool IsSystem { get; init; }
    /// <summary>A Windows Installer (MSI) program.</summary>
    public bool Msi { get; init; }
    /// <summary>A Store app's package (full name), or null.</summary>
    public string? Package { get; init; }
    /// <summary>A Store app Windows lets the user remove.</summary>
    public bool Removable { get; init; } = true;

    public bool IsStore => Package is not null;
    public bool ForAllUsers => Key?.Hive == RegistryHive.LocalMachine;
    /// <summary>A stable id (the registry key, or the package name).</summary>
    public string Id => Package ?? Key!.Shown;

    /// <summary>The uninstaller isn't there any more (its leftovers can still be removed).</summary>
    public bool UninstallerMissing
    {
        get
        {
            if (IsStore) return false;
            if (string.IsNullOrWhiteSpace(UninstallString)) return true;
            var (exe, _) = Commands.Split(UninstallString);
            return exe.Contains('\\') && !File.Exists(exe);
        }
    }

    /// <summary>The program's own folder: InstallLocation, else worked out from its uninstaller or icon; null when unknown.</summary>
    public string? Folder => Leftovers.ProgramFolder(this);
}

/// <summary>Reads the installed programs.</summary>
internal static class Programs
{
    public const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    /// <summary>Where Windows lists desktop programs: for all users (64- and 32-bit) and for this user.</summary>
    public static readonly RegPlace[] DefaultRoots =
    [
        new(RegistryHive.LocalMachine, RegistryView.Registry64, UninstallKey),
        new(RegistryHive.LocalMachine, RegistryView.Registry32, UninstallKey),
        new(RegistryHive.CurrentUser, RegistryView.Registry64, UninstallKey)
    ];

    /// <summary>The desktop programs in the Uninstall lists (Windows' own parts and updates only with <paramref name="system"/>).</summary>
    public static List<InstalledProgram> Desktop(bool system, IReadOnlyList<RegPlace>? roots = null)
    {
        var list = new List<InstalledProgram>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots ?? DefaultRoots)
        {
            using var key = root.Open();
            if (key is null) continue;
            foreach (var name in key.GetSubKeyNames())
            {
                try
                {
                    using var sub = key.OpenSubKey(name);
                    if (sub is null || Read(sub, root.Child(name)) is not { } p) continue;
                    if (p.IsSystem && !system) continue;
                    // the same program listed twice (64- and 32-bit views of a shared key)
                    if (!seen.Add(p.Name + "|" + p.Version + "|" + p.UninstallString)) continue;
                    list.Add(p);
                }
                catch (Exception e) { Log.Write(e, "Read " + root.Full + "\\" + name); }
            }
        }
        return list;
    }

    private static InstalledProgram? Read(RegistryKey k, RegPlace place)
    {
        if (k.GetValue("DisplayName") is not string name || name.Trim().Length == 0) return null;
        var release = k.GetValue("ReleaseType") as string ?? "";
        var system = k.GetValue("SystemComponent") is int sc && sc == 1
            || k.GetValue("ParentKeyName") is string { Length: > 0 }
            || release.Contains("Update", StringComparison.OrdinalIgnoreCase) || release.Contains("Hotfix", StringComparison.OrdinalIgnoreCase)
            || place.Name.StartsWith("KB", StringComparison.OrdinalIgnoreCase) && place.Name.Length < 12 && place.Name[2..].All(char.IsDigit);
        var uninstall = Str(k, "UninstallString");
        var msi = k.GetValue("WindowsInstaller") is int wi && wi == 1
            || uninstall is not null && uninstall.Contains("msiexec", StringComparison.OrdinalIgnoreCase);
        return new InstalledProgram
        {
            Name = name.Trim(),
            Publisher = Str(k, "Publisher") ?? "",
            Version = Str(k, "DisplayVersion") ?? "",
            Installed = Date(Str(k, "InstallDate")),
            Size = k.GetValue("EstimatedSize") is int kb && kb > 0 ? kb * 1024L : 0,
            InstallLocation = Str(k, "InstallLocation")?.Trim('"'),
            UninstallString = uninstall,
            QuietUninstallString = Str(k, "QuietUninstallString"),
            IconSpec = Str(k, "DisplayIcon"),
            Key = place,
            IsSystem = system,
            Msi = msi
        };
    }

    private static string? Str(RegistryKey k, string name) =>
        k.GetValue(name) is string s && s.Trim().Length > 0 ? s.Trim() : null;

    /// <summary>"20261211" → that day.</summary>
    internal static DateTime? Date(string? text) =>
        text is { Length: 8 } && DateTime.TryParseExact(text, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    /// <summary>Whether the program's entry is still in the Uninstall list (false = its uninstaller removed it).</summary>
    public static bool StillInstalled(InstalledProgram p) => p.Key is { } k ? k.Exists : StoreApps.Has(p.Package!);
}
