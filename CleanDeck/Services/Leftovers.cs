using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace CleanDeck.Services;

internal enum LeftoverKind { Folder, File, Key, Value }

/// <summary>
/// Something a removed program left behind. <see cref="Sure"/> ones are ticked at the start; the others ("maybe") only
/// look like they belong to it and are left unticked.
/// </summary>
internal sealed record Leftover(LeftoverKind Kind, string Path, string Why, bool Sure, long Size = 0, RegPlace? Reg = null, string? ValueName = null)
{
    public bool IsRegistry => Kind is LeftoverKind.Key or LeftoverKind.Value;
    public string Shown => Kind switch
    {
        LeftoverKind.Key => Reg!.Shown,
        LeftoverKind.Value => Reg!.Shown + "  →  " + ValueName,
        _ => Path
    };
}

/// <summary>Where leftovers are looked for (the real places by default; tests use their own).</summary>
internal sealed class ScanPlaces
{
    /// <summary>Folders that hold programs' own folders (Program Files, AppData, ProgramData, Start Menu…).</summary>
    public required IReadOnlyList<string> FolderRoots { get; init; }
    /// <summary>Folders with shortcuts (searched with their subfolders): Start Menu and desktops.</summary>
    public required IReadOnlyList<string> ShortcutFolders { get; init; }
    /// <summary>Registry keys that hold programs' settings keys (HKCU\Software, HKLM\SOFTWARE 64 and 32-bit).</summary>
    public required IReadOnlyList<RegPlace> RegistryRoots { get; init; }
    /// <summary>Run keys and App Paths keys: values / keys there that point into a removed folder.</summary>
    public required IReadOnlyList<RegPlace> RunKeys { get; init; }
    public required IReadOnlyList<RegPlace> AppPaths { get; init; }
    /// <summary>Where Windows keeps crash dumps (files named after the exe that crashed).</summary>
    public IReadOnlyList<string> CrashDumps { get; init; } = [];
    /// <summary>Windows Error Reporting's folders (report folders named after the exe).</summary>
    public IReadOnlyList<string> ErrorReports { get; init; } = [];
    /// <summary>Windows' Prefetch folder (launch caches named after the exe).</summary>
    public IReadOnlyList<string> Prefetch { get; init; } = [];
    /// <summary>Download folders: an installer named like the program is offered as "maybe".</summary>
    public IReadOnlyList<string> Downloads { get; init; } = [];

    private static List<string> Existing(params string[] dirs) =>
        dirs.Where(r => r.Length > 0 && Directory.Exists(r)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The user's Downloads folder, also when it was moved.</summary>
    internal static string DownloadsFolder()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders");
            if (k?.GetValue("{374DE290-123F-4565-9164-39C4925E467B}") is string s && s.Length > 0) return Environment.ExpandEnvironmentVariables(s);
        }
        catch { }
        return Path.Combine(Sf(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    private static string Sf(Environment.SpecialFolder f) => Environment.GetFolderPath(f);

    public static ScanPlaces Default
    {
        get
        {
            var local = Sf(Environment.SpecialFolder.LocalApplicationData);
            var roots = new[]
            {
                Sf(Environment.SpecialFolder.ProgramFiles), Sf(Environment.SpecialFolder.ProgramFilesX86),
                Sf(Environment.SpecialFolder.CommonApplicationData), Sf(Environment.SpecialFolder.ApplicationData), local,
                Path.Combine(local, "Programs"), Path.Combine(Path.GetDirectoryName(local)!, "LocalLow"),
                Sf(Environment.SpecialFolder.Programs), Sf(Environment.SpecialFolder.CommonPrograms)
            };
            const string run = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
            const string appPaths = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths";
            return new ScanPlaces
            {
                FolderRoots = roots.Where(r => r.Length > 0 && Directory.Exists(r)).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                ShortcutFolders = new[]
                {
                    Sf(Environment.SpecialFolder.Programs), Sf(Environment.SpecialFolder.CommonPrograms),
                    Sf(Environment.SpecialFolder.DesktopDirectory), Sf(Environment.SpecialFolder.CommonDesktopDirectory)
                }.Where(r => r.Length > 0 && Directory.Exists(r)).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                RegistryRoots =
                [
                    new(RegistryHive.CurrentUser, RegistryView.Registry64, "Software"),
                    new(RegistryHive.LocalMachine, RegistryView.Registry64, "SOFTWARE"),
                    new(RegistryHive.LocalMachine, RegistryView.Registry32, "SOFTWARE")
                ],
                RunKeys =
                [
                    new(RegistryHive.CurrentUser, RegistryView.Registry64, run),
                    new(RegistryHive.LocalMachine, RegistryView.Registry64, run),
                    new(RegistryHive.LocalMachine, RegistryView.Registry32, run)
                ],
                AppPaths =
                [
                    new(RegistryHive.CurrentUser, RegistryView.Registry64, appPaths),
                    new(RegistryHive.LocalMachine, RegistryView.Registry64, appPaths),
                    new(RegistryHive.LocalMachine, RegistryView.Registry32, appPaths)
                ],
                CrashDumps = Existing(Path.Combine(local, "CrashDumps")),
                ErrorReports = Existing(
                    Path.Combine(local, @"Microsoft\Windows\WER\ReportArchive"), Path.Combine(local, @"Microsoft\Windows\WER\ReportQueue"),
                    Path.Combine(Sf(Environment.SpecialFolder.CommonApplicationData), @"Microsoft\Windows\WER\ReportArchive"),
                    Path.Combine(Sf(Environment.SpecialFolder.CommonApplicationData), @"Microsoft\Windows\WER\ReportQueue")),
                Prefetch = Existing(Path.Combine(Sf(Environment.SpecialFolder.Windows), "Prefetch")),
                Downloads = Existing(DownloadsFolder())
            };
        }
    }
}

/// <summary>
/// Finds what removed programs left behind: their folder, folders and registry keys named after them (directly or under
/// their publisher), shortcuts and Run / App Paths entries pointing into their folder. It never offers Windows' or
/// shared folders and keys, nor anything holding a program that's still installed; names another installed program
/// also uses are only "maybe".
/// </summary>
internal static partial class Leftovers
{
    /// <summary>Names never offered, whoever matches them.</summary>
    private static readonly HashSet<string> Protected = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft", "Windows", "Common Files", "Microsoft Shared", "Packages", "Temp", "Programs", "Windows Defender",
        "WindowsApps", "ModifiableWindowsApps", "Package Cache", "Microsoft.NET", "dotnet", "Internet Explorer", "Windows NT",
        "Windows Mail", "Windows Media Player", "Windows Photo Viewer", "Windows Sidebar", "WindowsPowerShell",
        "Reference Assemblies", "MSBuild", "Uninstall Information", "Start Menu", "Startup", "Administrative Tools",
        "Accessories", "Maintenance", "System Tools", "Accessibility", "Windows Tools", "Classes", "Policies", "Wow6432Node",
        "Clients", "RegisteredApplications", "ODBC", "Khronos", "Intel", "Realtek", "NVIDIA Corporation", "AMD", "Partner",
        "Description", "Setup", "SystemCertificates", "Cryptography", "Installer", "CleanDeck", "Users", "Public", "Default"
    };

    /// <summary>Words too general to say a folder or key belongs to one program.</summary>
    private static readonly HashSet<string> Generic = new(StringComparer.OrdinalIgnoreCase)
    {
        "app", "apps", "application", "tools", "tool", "update", "updater", "setup", "installer", "install", "launcher", "client",
        "driver", "drivers", "helper", "service", "services", "common", "shared", "data", "config", "cache", "logs", "log", "temp",
        "bin", "plugins", "system", "program", "programs", "software", "game", "games", "player", "studio", "files", "x64", "x86",
        "runtime", "redistributable", "sdk", "uninstall", "uninst", "settings", "user", "users", "local", "default", "the", "free",
        "desktop", "pro", "manager", "center", "centre", "hub", "cloud", "online", "plus", "suite", "edition", "assistant", "agent",
        "browser", "editor", "viewer", "reader", "connect", "sync", "drive", "photos", "music", "video", "mail", "maps", "chat",
        "web", "home", "lite", "beta", "preview", "insider", "portable", "server", "core", "engine", "framework", "bridge", "link",
        "control", "panel", "monitor", "documents", "downloads", "pictures", "videos", "start", "menu", "microsoft", "windows"
    };

    /// <summary>Folders whose subfolders are shared by many programs (Common Files).</summary>
    private static readonly string[] SharedParents = new[] { Environment.SpecialFolder.CommonProgramFiles, Environment.SpecialFolder.CommonProgramFilesX86 }
        .Select(Environment.GetFolderPath).Where(p => p.Length > 0).ToArray();

    /// <summary>Folder names a program's uninstaller often sits in below the program's own folder.</summary>
    private static readonly HashSet<string> SubfolderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "uninstall", "uninst", "uninstaller", "_uninst", "bin", "x64", "x86", "setup", "installer", "_installer"
    };

    // ---------- names ----------

    /// <summary>Lower-case letters and digits only: "Notepad++" → "notepad", "7-Zip" → "7zip".</summary>
    public static string Norm(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    /// <summary>A program's name without versions, bitness, languages and brackets: "7-Zip 24.08 (x64)" → "7-Zip".</summary>
    public static string CleanName(string name)
    {
        var s = Brackets().Replace(name, " ");
        s = Version().Replace(s, " ");
        s = Noise().Replace(s, " ");
        s = Regex.Replace(s, @"\s+", " ").Trim(' ', '-', '–', ',', '.', '_');
        return s.Length > 0 ? s : name.Trim();
    }

    /// <summary>A publisher without "Inc.", "Corporation", "GmbH"…: "Mozilla Corporation" → "Mozilla".</summary>
    public static string CleanPublisher(string publisher)
    {
        var s = publisher.Replace(",", " ").Trim();
        for (var changed = true; changed;)
        {
            var t = CompanySuffix().Replace(s, "").Trim(' ', '.', ',');
            changed = t != s && t.Length > 0;
            if (changed) s = t;
        }
        return s;
    }

    /// <summary>The names that would mark a folder or key as the program's (normalized), each marked strong or not.</summary>
    public static List<(string Norm, bool Strong)> Keys(InstalledProgram p)
    {
        var keys = new List<(string, bool)>();
        void Add(string? raw, bool strong)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            var n = Norm(raw);
            if (n.Length < 3 || Generic.Contains(n) || Protected.Contains(raw.Trim())) return;
            var i = keys.FindIndex(k => k.Item1 == n);
            if (i >= 0) { if (strong && !keys[i].Item2) keys[i] = (n, true); return; }
            keys.Add((n, strong && n.Length >= 4));
        }
        var name = CleanName(p.Name);
        Add(name, true);
        Add(Brackets().Replace(p.Name, " "), true);   // as written, version and all ("Adobe Premiere Pro 2024")
        if (p.Folder is { } folder && !IsVendorFolder(folder, p.Publisher)) Add(Path.GetFileName(folder), true);
        // "Mozilla Firefox" by "Mozilla" → also "Firefox"
        var publisher = CleanPublisher(p.Publisher);
        if (publisher.Length > 0 && name.StartsWith(publisher + " ", StringComparison.OrdinalIgnoreCase))
            Add(name[(publisher.Length + 1)..], true);
        return keys;
    }

    // ---------- the program's own folder ----------

    private static readonly string Windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    /// <summary>Folders that are never a program's own folder (roots, the profile, Windows…).</summary>
    private static readonly HashSet<string> NotAProgramFolder = new(
        new[]
        {
            Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData,
            Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.UserProfile,
            Environment.SpecialFolder.Desktop, Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.MyDocuments,
            Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms, Environment.SpecialFolder.StartMenu,
            Environment.SpecialFolder.CommonStartMenu, Environment.SpecialFolder.Windows, Environment.SpecialFolder.System,
            Environment.SpecialFolder.SystemX86, Environment.SpecialFolder.CommonProgramFiles, Environment.SpecialFolder.CommonProgramFilesX86,
            Environment.SpecialFolder.MyMusic, Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyVideos
        }.Select(Environment.GetFolderPath).Where(p => p.Length > 0)
            .Concat([Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
                Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) ?? ""])
            .Where(p => p.Length > 0).Select(Trim),
        StringComparer.OrdinalIgnoreCase);

    private static string Trim(string path) => path.TrimEnd('\\');

    /// <summary>True when a folder could be one program's own (not a drive, Windows, the profile or a shared root).</summary>
    public static bool UsableFolder(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string full;
        try { full = Trim(Path.GetFullPath(Environment.ExpandEnvironmentVariables(path.Trim().Trim('"')))); }
        catch { return false; }
        if (Path.GetPathRoot(full) is not { Length: > 0 } root || string.Equals(Trim(root), full, StringComparison.OrdinalIgnoreCase)) return false;
        if (!Path.IsPathFullyQualified(full) || NotAProgramFolder.Contains(full)) return false;
        if (Windows.Length > 0 && (full + "\\").StartsWith(Trim(Windows) + "\\", StringComparison.OrdinalIgnoreCase)) return false;
        if (SharedParents.Any(s => IsInside(full, s))) return false;
        if (full.Contains(@"\Package Cache\", StringComparison.OrdinalIgnoreCase) || full.Contains(@"\Installer\{", StringComparison.OrdinalIgnoreCase)) return false;
        return !Protected.Contains(Path.GetFileName(full));
    }

    /// <summary>True when a folder is named after the publisher ("C:\Program Files\Adobe" for an Adobe program): it holds their other programs too.</summary>
    public static bool IsVendorFolder(string folder, string publisher)
    {
        var n = Norm(Path.GetFileName(folder));
        var clean = CleanPublisher(publisher);
        return n.Length > 0 && (n == Norm(clean) || clean.Split(' ')[0] is { Length: >= 3 } first && n == Norm(first));
    }

    /// <summary>
    /// The program's own folder: InstallLocation, else the folder of its uninstaller or icon; null when unknown, or when
    /// it's the publisher's folder (that holds their other programs).
    /// </summary>
    public static string? ProgramFolder(InstalledProgram p)
    {
        if (p.IsStore) return null;
        if (UsableFolder(p.InstallLocation) && Trim(Path.GetFullPath(Environment.ExpandEnvironmentVariables(p.InstallLocation!.Trim('"')))) is var location
            && !IsVendorFolder(location, p.Publisher))
            return location;
        foreach (var exe in new[] { p.UninstallString is { } u ? Commands.Split(u).Exe : null, p.IconSpec is { } i ? Native.IconPath(i).Path ?? IconFile(i) : null })
        {
            if (exe is null || !exe.Contains('\\') || exe.Contains("msiexec", StringComparison.OrdinalIgnoreCase)) continue;
            var dir = Path.GetDirectoryName(exe);
            if (dir is not null && SubfolderNames.Contains(Path.GetFileName(dir))) dir = Path.GetDirectoryName(dir);
            if (UsableFolder(dir) && !IsVendorFolder(dir!, p.Publisher)) return Trim(dir!);
        }
        return null;
    }

    /// <summary>The file named in a DisplayIcon value, even when it's gone.</summary>
    private static string IconFile(string spec) => Native.IconParts(spec).Path;

    // ---------- scanning ----------

    /// <summary>
    /// What the removed programs left. <paramref name="installed"/> = the programs still installed (their folders and keys
    /// are never offered). <paramref name="sizeOf"/> works out folder sizes (null = leave them 0).
    /// </summary>
    public static List<Leftover> Scan(IReadOnlyList<InstalledProgram> removed, IReadOnlyList<InstalledProgram> installed, ScanPlaces places,
        Func<string, long>? sizeOf = null, CancellationToken ct = default, IReadOnlyList<Leftover>? tracked = null,
        IReadOnlyDictionary<string, List<string>>? exes = null)
    {
        var found = new List<Leftover>();
        var otherFolders = installed.Select(p => p.Folder).OfType<string>().ToList();
        // files installed programs still use (their uninstallers and icons): a folder holding one is theirs too
        var otherFiles = installed.SelectMany(p => new[] { p.UninstallString is { } u ? Commands.Split(u).Exe : null, p.IconSpec is { } i ? IconFile(i) : null })
            .OfType<string>().Where(f => f.Contains('\\')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var otherKeys = installed.SelectMany(Keys).Where(k => k.Strong).Select(k => k.Norm).ToHashSet();
        // where working shortcuts point: a folder something still opens isn't left over
        var shortcuts = Links(places).Select(l => (Lnk: l, Target: Shortcuts.Target(l))).ToList();
        var live = shortcuts.Where(s => !string.IsNullOrEmpty(s.Target) && File.Exists(s.Target)).Select(s => s.Target!).ToList();
        bool InUse(string dir) => live.Any(t => IsInside(t, dir));
        bool HoldsOther(string path) => otherFolders.Any(o => IsInside(o, path) || IsInside(path, o)) || otherFiles.Any(f => IsInside(f, path));
        bool Sure(string norm, bool strong) => strong && !otherKeys.Contains(norm);
        var otherUninstallKeys = installed.Select(p => p.Key?.Shown).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var otherExeNames = otherFiles.Select(Path.GetFileName).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Windows' trace folders, read once for all programs (Prefetch alone holds hundreds of files)
        var dumps = places.CrashDumps.SelectMany(d => TopFiles(d, "*.dmp")).ToList();
        var reports = places.ErrorReports.SelectMany(Dirs).ToList();
        var prefetch = places.Prefetch.SelectMany(d => TopFiles(d, "*.pf")).ToList();
        var downloads = places.Downloads.SelectMany(d => TopFiles(d, "*.*")).Where(f => InstallerTypes.Contains(Path.GetExtension(f))).ToList();

        foreach (var p in removed)
        {
            ct.ThrowIfCancellationRequested();
            var keys = Keys(p);
            var publisher = Norm(CleanPublisher(p.Publisher));
            var folder = p.Folder;

            // its own folder
            if (folder is not null && Directory.Exists(folder) && !HoldsOther(folder))
                found.Add(new Leftover(LeftoverKind.Folder, folder, "The program's folder", true));

            // folders named after it, directly in a root or in its publisher's folder
            foreach (var root in places.FolderRoots)
            {
                foreach (var dir in Dirs(root))
                {
                    var name = Path.GetFileName(dir);
                    if (Protected.Contains(name)) continue;
                    var n = Norm(name);
                    var hit = keys.FirstOrDefault(k => k.Norm == n);
                    if (hit.Norm is not null)
                    {
                        if (!HoldsOther(dir) && !InUse(dir)) found.Add(new Leftover(LeftoverKind.Folder, dir, "Named after the program", Sure(n, hit.Strong)));
                        continue;
                    }
                    if (publisher.Length < 3 || n != publisher) continue;
                    var inside = new List<Leftover>();
                    foreach (var sub in Dirs(dir))
                    {
                        var sn = Norm(Path.GetFileName(sub));
                        var subHit = keys.FirstOrDefault(k => k.Norm == sn);
                        if (subHit.Norm is not null && !HoldsOther(sub) && !InUse(sub))
                            inside.Add(new Leftover(LeftoverKind.Folder, sub, "Named after the program, in its publisher's folder", Sure(sn, subHit.Strong)));
                    }
                    if (inside.Count == 0) continue;
                    // the publisher's folder holds nothing else: it goes too
                    var all = Directory.EnumerateFileSystemEntries(dir).ToList();
                    if (inside.All(i => i.Sure) && all.All(e => inside.Any(i => string.Equals(i.Path, e, StringComparison.OrdinalIgnoreCase))) && !HoldsOther(dir))
                        found.Add(new Leftover(LeftoverKind.Folder, dir, "The publisher's folder, empty without the program", true));
                    else found.AddRange(inside);
                }
            }

            // shortcuts that pointed into its folder (or that point nowhere and carry its name)
            // (a folder another installed program uses too isn't the removed one's, so nothing pointing into it is offered)
            var removedFolders = found.Where(f => f.Kind == LeftoverKind.Folder).Select(f => f.Path)
                .Append(folder is not null && !HoldsOther(folder) ? folder : null).OfType<string>().ToList();
            foreach (var (lnk, target) in shortcuts)
            {
                // only shortcuts whose program is gone (one that still opens belongs to something installed)
                if (string.IsNullOrEmpty(target) || File.Exists(target) || Directory.Exists(target)) continue;
                if (removedFolders.Any(f => IsInside(lnk, f))) continue;
                if (removedFolders.Any(f => IsInside(target, f)))
                    found.Add(new Leftover(LeftoverKind.File, lnk, "A shortcut to the program", true));
                else if (keys.Any(k => Norm(Path.GetFileNameWithoutExtension(lnk)).Contains(k.Norm)))
                    found.Add(new Leftover(LeftoverKind.File, lnk, "A shortcut with its name that points nowhere", false));
            }

            // registry: keys named after it (or its publisher's key holding only it)
            foreach (var root in places.RegistryRoots)
            {
                using var rk = root.Open();
                if (rk is null) continue;
                foreach (var name in rk.GetSubKeyNames())
                {
                    if (Protected.Contains(name)) continue;
                    var n = Norm(name);
                    var hit = keys.FirstOrDefault(k => k.Norm == n);
                    if (hit.Norm is not null) { found.Add(new Leftover(LeftoverKind.Key, root.Child(name).Full, "Settings named after the program", Sure(n, hit.Strong), Reg: root.Child(name))); continue; }
                    if (publisher.Length < 3 || n != publisher) continue;
                    using var pk = rk.OpenSubKey(name);
                    if (pk is null) continue;
                    var inside = new List<Leftover>();
                    foreach (var subName in pk.GetSubKeyNames())
                    {
                        var sn = Norm(subName);
                        var subHit = keys.FirstOrDefault(k => k.Norm == sn);
                        if (subHit.Norm is not null)
                            inside.Add(new Leftover(LeftoverKind.Key, root.Child(name).Child(subName).Full, "Settings named after the program, under its publisher", Sure(sn, subHit.Strong), Reg: root.Child(name).Child(subName)));
                    }
                    if (inside.Count == 0) continue;
                    if (inside.All(i => i.Sure) && pk.ValueCount == 0 && pk.SubKeyCount == inside.Count)
                        found.Add(new Leftover(LeftoverKind.Key, root.Child(name).Full, "The publisher's settings, empty without the program", true, Reg: root.Child(name)));
                    else found.AddRange(inside);
                }
            }

            // its entry in the Uninstall list, when it's still there (an uninstaller that's gone)
            if (p.Key is { Exists: true } own && !otherUninstallKeys.Contains(own.Shown))
                found.Add(new Leftover(LeftoverKind.Key, own.Full, "Its entry in Windows' list of programs", true, Reg: own));

            // Run values and App Paths that point into a removed folder
            foreach (var run in places.RunKeys)
            {
                using var k = run.Open();
                if (k is null) continue;
                foreach (var v in k.GetValueNames())
                    if (k.GetValue(v) is string data && Points(data, removedFolders))
                        found.Add(new Leftover(LeftoverKind.Value, run.Full + "\\" + v, "Starts the program with Windows", true, Reg: run, ValueName: v));
            }
            foreach (var ap in places.AppPaths)
            {
                using var k = ap.Open();
                if (k is null) continue;
                foreach (var name in k.GetSubKeyNames())
                {
                    using var sub = k.OpenSubKey(name);
                    if (sub?.GetValue("") is string data && Points(data, removedFolders))
                        found.Add(new Leftover(LeftoverKind.Key, ap.Child(name).Full, "Lets Windows find the program by name", true, Reg: ap.Child(name)));
                }
            }

            // what Windows itself kept about its exes: crash dumps, error reports, launch caches
            var mineExes = (exes is not null && exes.TryGetValue(p.Id, out var before) ? before : []).Concat(ProgramExes(p))
                .Where(e => !otherExeNames.Contains(e)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (mineExes.Count > 0)
            {
                bool Own(string exe) => OwnExe(exe, keys) && !otherKeys.Contains(Norm(Path.GetFileNameWithoutExtension(exe)));
                string? Which(string? name) => name is null ? null : mineExes.FirstOrDefault(e => string.Equals(e, name, StringComparison.OrdinalIgnoreCase));
                foreach (var f in dumps)
                    if (Which(DumpExe(Path.GetFileName(f))) is { } exe)
                        found.Add(new Leftover(LeftoverKind.File, f, "A crash report of the program (" + exe + ")", Own(exe)));
                foreach (var d in reports)
                    if (Which(ReportExe(Path.GetFileName(d))) is { } exe)
                        found.Add(new Leftover(LeftoverKind.Folder, d, "An error report about the program (" + exe + ")", Own(exe)));
                foreach (var f in prefetch)
                    if (PrefetchExe(Path.GetFileName(f)) is { } pf && mineExes.FirstOrDefault(e => PrefetchMatches(pf, e)) is { } exe)
                        found.Add(new Leftover(LeftoverKind.File, f, "Windows' launch cache for the program (" + exe + ")", Own(exe)));
            }

            // the installer it came from, still in Downloads (only "maybe": the user may want it again)
            var strong = keys.Where(k => k.Strong && k.Norm.Length >= 3 && !otherKeys.Contains(k.Norm)).Select(k => k.Norm).ToHashSet();
            if (strong.Count > 0)
                foreach (var f in downloads)
                    if (strong.Contains(InstallerName(Path.GetFileNameWithoutExtension(f))))
                        found.Add(new Leftover(LeftoverKind.File, f, "Looks like the installer it came from (in Downloads)", false));
        }
        // what a watched install added (still kept away from anything an installed program uses)
        var mine = removed.SelectMany(Keys).Select(x => x.Norm).ToHashSet();
        foreach (var t in tracked ?? [])
        {
            if (!t.IsRegistry && (HoldsOther(t.Path) || InUse(t.Path))) continue;
            if (t.Kind == LeftoverKind.Key && otherUninstallKeys.Contains(t.Reg!.Shown)) continue;
            // a key that holds settings named after a program still installed (a publisher's key now shared): only "maybe"
            if (t.Kind == LeftoverKind.Key)
            {
                using var k = t.Reg!.Open();
                var names = (k?.GetSubKeyNames() ?? []).Append(t.Reg.Name).Select(Norm);
                if (names.Any(n => otherKeys.Contains(n) && !mine.Contains(n))) { found.Add(t with { Sure = false, Why = t.Why + " (another installed program may use it too)" }); continue; }
            }
            found.Add(t);
        }
        return Tidy(found, sizeOf);
    }

    // ---------- exes ----------

    /// <summary>
    /// The exe names of a program, from its folder (3 levels down) and its uninstaller / icon when they're inside it.
    /// Names too general to say anything ("setup.exe", "unins000.exe") are left out. Read it before the uninstaller
    /// runs: afterwards the folder is usually gone.
    /// </summary>
    public static List<string> ProgramExes(InstalledProgram p)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (p.Folder is { } folder)
        {
            foreach (var f in ExeFiles(folder, 3).Take(300)) names.Add(Path.GetFileName(f));
            foreach (var exe in new[] { p.UninstallString is { } u ? Commands.Split(u).Exe : null, p.IconSpec is { } i ? IconFile(i) : null })
                if (exe is not null && exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && IsInside(exe, folder)) names.Add(Path.GetFileName(exe));
        }
        return names.Where(n => !GenericExe(n)).ToList();
    }

    private static IEnumerable<string> ExeFiles(string dir, int depth)
    {
        foreach (var f in TopFiles(dir, "*.exe")) yield return f;
        if (depth > 1)
            foreach (var d in Dirs(dir))
                foreach (var f in ExeFiles(d, depth - 1)) yield return f;
    }

    internal static bool GenericExe(string name)
    {
        var s = Norm(Path.GetFileNameWithoutExtension(name));
        return s.Length < 3 || Generic.Contains(s) || UninstallerExe().IsMatch(s);
    }

    /// <summary>True when the exe's name is the program's own (holds or is held by one of its strong names).</summary>
    internal static bool OwnExe(string exe, List<(string Norm, bool Strong)> keys)
    {
        var s = Norm(Path.GetFileNameWithoutExtension(exe));
        return keys.Any(k => k.Strong && k.Norm.Length >= 3 && (s.Contains(k.Norm) || s.Length >= 4 && k.Norm.Contains(s)));
    }

    /// <summary>"OverDisk.exe.22936.dmp" / "OverDisk.exe(1).22936.dmp" → "OverDisk.exe".</summary>
    internal static string? DumpExe(string file) => DumpName().Match(file) is { Success: true } m ? m.Groups[1].Value : null;

    /// <summary>"AppCrash_OverDisk.exe_1f2e…_…" → "OverDisk.exe".</summary>
    internal static string? ReportExe(string folder) => ReportName().Match(folder) is { Success: true } m ? m.Groups[1].Value : null;

    /// <summary>"OVERDISK.EXE-C40502DC.pf" → "OVERDISK.EXE" (Windows cuts the name to 29 characters).</summary>
    internal static string? PrefetchExe(string file) => PrefetchName().Match(file) is { Success: true } m ? m.Groups[1].Value : null;

    private static bool PrefetchMatches(string pf, string exe) =>
        string.Equals(pf, exe, StringComparison.OrdinalIgnoreCase) || pf.Length == 29 && exe.Length > 29 && exe.StartsWith(pf, StringComparison.OrdinalIgnoreCase);

    private static readonly HashSet<string> InstallerTypes = new(StringComparer.OrdinalIgnoreCase) { ".exe", ".msi", ".zip", ".7z", ".rar" };

    private static readonly HashSet<string> InstallerWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "setup", "installer", "install", "x64", "x86", "win", "win32", "win64", "windows", "amd64", "arm64", "full", "portable",
        "latest", "release", "final", "offline", "web", "en", "us", "bit", "64bit", "32bit"
    };

    /// <summary>"OverDisk_Setup_v1.2.3 (1)" → "overdisk": the name an installer file carries, without versions and setup words.</summary>
    internal static string InstallerName(string stem)
    {
        var words = NonWord().Split(stem).Where(w => w.Length > 0 && !InstallerWords.Contains(w) && !VersionWord().IsMatch(w));
        var name = Norm(string.Concat(words));
        return InstallerSuffix().Replace(name, "");
    }

    [GeneratedRegex(@"^(unins|uninst|uninstall|uninstaller)\d*$")]
    private static partial Regex UninstallerExe();

    [GeneratedRegex(@"^(.+?\.exe)(\(\d+\))?\.\d+\.dmp$", RegexOptions.IgnoreCase)]
    private static partial Regex DumpName();

    [GeneratedRegex(@"^[A-Za-z]+_(.+?\.exe)_", RegexOptions.IgnoreCase)]
    private static partial Regex ReportName();

    [GeneratedRegex(@"^(.+)-[0-9A-F]{8}\.pf$", RegexOptions.IgnoreCase)]
    private static partial Regex PrefetchName();

    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex NonWord();

    [GeneratedRegex(@"^v?\d+[a-z]?$", RegexOptions.IgnoreCase)]
    private static partial Regex VersionWord();

    [GeneratedRegex(@"(setup|installer|install)$")]
    private static partial Regex InstallerSuffix();

    /// <summary>Each thing once, nothing inside something already listed (sure wins), folders with their sizes.</summary>
    private static List<Leftover> Tidy(List<Leftover> found, Func<string, long>? sizeOf)
    {
        var byPath = new Dictionary<string, Leftover>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in found)
        {
            var id = f.Kind + "|" + (f.Reg is { } r ? r.Hive + "|" + r.View + "|" + r.Key + "|" + f.ValueName : f.Path);
            if (!byPath.TryGetValue(id, out var had) || f.Sure && !had.Sure) byPath[id] = f;
        }
        // a key shared by the 64- and 32-bit views shows up in both: keep the 64-bit one
        var list = byPath.Values.Where(f => f.Reg is not { Wow: true } r || !SharedWithWow64(r)).ToList();
        list = list.Where(f => !list.Any(o => !ReferenceEquals(o, f) && Contains(o, f))).ToList();
        return list
            .Select(f => f.Kind == LeftoverKind.Folder && sizeOf is not null ? f with { Size = sizeOf(f.Path) } : f.Kind == LeftoverKind.File ? f with { Size = SafeLength(f.Path) } : f)
            .OrderBy(f => f.IsRegistry).ThenBy(f => !f.Sure).ThenBy(f => f.Shown, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>True when a 32-bit view key is really the shared 64-bit one (there's no WOW6432Node copy of it).</summary>
    internal static bool SharedWithWow64(RegPlace r) =>
        r.Key.StartsWith(@"SOFTWARE\", StringComparison.OrdinalIgnoreCase)
        && !new RegPlace(RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\WOW6432Node\" + r.Key[9..]).Exists;

    /// <summary>True when <paramref name="outer"/> (a folder or key) holds <paramref name="inner"/>.</summary>
    private static bool Contains(Leftover outer, Leftover inner)
    {
        if (outer.Kind == LeftoverKind.Folder && !inner.IsRegistry) return !string.Equals(outer.Path, inner.Path, StringComparison.OrdinalIgnoreCase) && IsInside(inner.Path, outer.Path);
        if (outer.Kind == LeftoverKind.Key && inner.Reg is { } ir && outer.Reg is { } or && ir.Hive == or.Hive && ir.View == or.View)
            return inner.Kind == LeftoverKind.Value ? string.Equals(ir.Key, or.Key, StringComparison.OrdinalIgnoreCase) || ir.Key.StartsWith(or.Key + "\\", StringComparison.OrdinalIgnoreCase)
                : ir.Key.StartsWith(or.Key + "\\", StringComparison.OrdinalIgnoreCase);
        return false;
    }

    /// <summary>True when a command line or path points into one of the folders, at a program that isn't there any more.</summary>
    private static bool Points(string data, IReadOnlyList<string> folders)
    {
        if (folders.Count == 0) return false;
        var exe = Commands.Split(data).Exe;
        if (File.Exists(exe)) return false;
        return folders.Any(f => IsInside(exe, f) || data.Contains(f + "\\", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>True when <paramref name="path"/> is <paramref name="folder"/> or inside it.</summary>
    public static bool IsInside(string path, string folder)
    {
        var p = Trim(path);
        var f = Trim(folder);
        return string.Equals(p, f, StringComparison.OrdinalIgnoreCase) || p.StartsWith(f + "\\", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The shortcuts to look at: Start menus with their folders (they're also folder roots), desktops only on top (the
    /// user's own folders on the desktop are never searched).
    /// </summary>
    internal static List<string> Links(ScanPlaces places) =>
        places.ShortcutFolders.SelectMany(f => places.FolderRoots.Contains(f, StringComparer.OrdinalIgnoreCase) ? Files(f, "*.lnk") : TopFiles(f, "*.lnk")).ToList();

    private static IEnumerable<string> TopFiles(string dir, string pattern)
    {
        try { return Directory.GetFiles(dir, pattern); }
        catch { return []; }
    }

    internal static IEnumerable<string> Dirs(string root)
    {
        try { return Directory.GetDirectories(root); }
        catch { return []; }
    }

    private static IEnumerable<string> Files(string root, string pattern)
    {
        try { return Directory.GetFiles(root, pattern, new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }); }
        catch { return []; }
    }

    private static long SafeLength(string file)
    {
        try { return new FileInfo(file).Length; }
        catch { return 0; }
    }

    [GeneratedRegex(@"\([^)]*\)|\[[^\]]*\]")]
    private static partial Regex Brackets();

    [GeneratedRegex(@"(?<![\p{L}])v?\d+([.,_]\d+)+[a-z]?\b|\b(19|20)\d\d\b|\b\d+\b(?=\s*$)", RegexOptions.IgnoreCase)]
    private static partial Regex Version();

    [GeneratedRegex(@"\b(x64|x86|amd64|arm64|64-bit|32-bit|64 bit|32 bit|[a-z]{2}-[a-z]{2}|version|build|update)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Noise();

    [GeneratedRegex(@"\b(inc|llc|ltd|limited|corporation|corp|gmbh|co|ag|s\.?a|b\.?v|pty|s\.?r\.?l|technologies|software)\.?$", RegexOptions.IgnoreCase)]
    private static partial Regex CompanySuffix();
}

/// <summary>Reads where Windows shortcuts (.lnk) point.</summary>
internal static class Shortcuts
{
    [ThreadStatic] private static dynamic? _shell;
    private static readonly Dictionary<string, (DateTime Written, string? Target)> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The shortcut's target (remembered until the shortcut file changes); null when it can't be read.</summary>
    public static string? Target(string lnk)
    {
        DateTime written;
        try { written = File.GetLastWriteTimeUtc(lnk); }
        catch { return null; }
        lock (Cache)
            if (Cache.TryGetValue(lnk, out var c) && c.Written == written) return c.Target;
        string? target;
        try
        {
            _shell ??= Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!);
            target = (string?)_shell!.CreateShortcut(lnk).TargetPath;
        }
        catch { target = null; }
        lock (Cache) Cache[lnk] = (written, target);
        return target;
    }
}
