using System.IO;

namespace CleanDeck.Services;

/// <summary>Leftovers of programs removed long ago: folders and settings no installed program uses.</summary>
internal static partial class Leftovers
{
    /// <summary>Folder names that belong to Windows, developer tools' caches or many programs at once: never "old leftovers".</summary>
    private static readonly HashSet<string> NeverOld = new(StringComparer.OrdinalIgnoreCase)
    {
        "packages", "temp", "tmp", "comms", "connecteddevicesplatform", "publishers", "virtualstore", "history", "crashdumps",
        "d3dscache", "placeholdertilelogofolder", "peerdistrepub", "isolatedstorage", "fontcache", "programs", "desktop",
        "documents", "startmenu", "templates", "ssh", "nuget", "npm", "npmcache", "pip", "pypa", "yarn", "pnpm", "deno", "bun",
        "uv", "poetry", "pipx", "go", "gradle", "maven", "cargo", "rustup", "conda", "node", "nodegyp", "chocolatey", "scoop",
        "usoprivate", "usoshared", "softwaredistribution", "packagecache", "oracle", "sun", "dbg", "downloadedinstallations",
        "licenses", "boostinterprocess", "applicationdata", "regid", "ssl", "certs", "fonts", "cache", "caches", "logs",
        "crashpad", "squirreltemp", "elevateddiagnostics", "diagnostics", "identities", "deliveryoptimization", "wer",
        "iis", "iisexpress", "windowsapps", "modifiablewindowsapps", "commonfiles", "internetexplorer", "referenceassemblies",
        "nvidia", "nvidiacorporation", "intel", "amd", "realtek", "dell", "alienware", "hp", "lenovo", "asus", "msi", "acer"
    };

    /// <summary>
    /// Folders and settings keys of programs that are gone: named after nothing installed, unused for
    /// <paramref name="minAgeDays"/> days, holding no installed or running program, plus Start menu shortcuts (and
    /// folders of them) that point at programs that aren't there. Everything but those dead shortcuts is a "maybe".
    /// <paramref name="inUse"/> = files still used (running programs, startup items, services).
    /// </summary>
    public static List<Leftover> Old(IReadOnlyList<InstalledProgram> installed, IReadOnlyList<string> inUse, ScanPlaces places,
        ISet<string> ignored, int minAgeDays, IProgress<Step>? progress, CancellationToken ct)
    {
        var owned = OwnedNames(installed, inUse);
        var programFolders = installed.SelectMany(p => new[] { p.Folder, UsableFolder(p.InstallLocation) ? p.InstallLocation!.Trim('"').TrimEnd('\\') : null })
            .OfType<string>().Concat(inUse.Select(Path.GetDirectoryName).OfType<string>()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        bool HoldsOther(string dir) => programFolders.Any(o => IsInside(o, dir) || IsInside(dir, o));
        var shortcuts = Links(places).Select(l => (Lnk: l, Target: Shortcuts.Target(l))).ToList();
        var live = shortcuts.Where(s => !string.IsNullOrEmpty(s.Target) && (File.Exists(s.Target) || Directory.Exists(s.Target))).Select(s => s.Target!).ToList();
        var startMenus = places.ShortcutFolders.Where(f => places.FolderRoots.Contains(f, StringComparer.OrdinalIgnoreCase)).ToList();
        var found = new List<Leftover>();
        var before = DateTime.Now.AddDays(-minAgeDays);

        // folders named after nothing installed
        var roots = places.FolderRoots.Where(r => !startMenus.Contains(r, StringComparer.OrdinalIgnoreCase)).ToList();
        var candidates = roots.SelectMany(Dirs).ToList();
        for (var i = 0; i < candidates.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var dir = candidates[i];
            progress?.Report(new Step((double)i / candidates.Count, dir));
            var name = Path.GetFileName(dir);
            if (!LooksLikeAProgram(name) || IsOwned(Norm(name), owned)) continue;
            if (HoldsOther(dir) || live.Any(t => IsInside(t, dir))) continue;
            if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) continue;
            var (size, newest) = Stats(dir, ct);
            if (newest > before) continue;
            found.Add(new Leftover(LeftoverKind.Folder, dir, $"No installed program uses it  ·  last changed {Text.Date(newest)}", false, size));
        }

        // Start menu: shortcuts to programs that are gone, and folders holding nothing else
        var targetOf = new Dictionary<string, string?>();
        foreach (var (lnk, target) in shortcuts) targetOf.TryAdd(lnk, target);
        foreach (var menu in startMenus)
        {
            foreach (var dir in Dirs(menu))
            {
                if (Protected.Contains(Path.GetFileName(dir))) continue;
                var entries = Files(dir, "*").Where(f => !Path.GetFileName(f).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)).ToList();
                if (entries.Count > 0 && entries.All(f => f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && IsDead(targetOf.GetValueOrDefault(f))))
                    found.Add(new Leftover(LeftoverKind.Folder, dir, "Shortcuts to programs that aren't there any more", true, entries.Sum(SafeLength)));
            }
        }
        foreach (var (lnk, target) in shortcuts)
        {
            if (!IsDead(target)) continue;
            var inMenu = startMenus.Any(m => IsInside(lnk, m));
            found.Add(new Leftover(LeftoverKind.File, lnk, "A shortcut to a program that isn't there any more", inMenu, SafeLength(lnk)));
        }

        // settings keys with the name of an old folder found above (a key alone says too little)
        var oldNames = found.Where(f => f.Kind == LeftoverKind.Folder && !f.Sure).Select(f => Norm(Path.GetFileName(f.Path))).Where(n => n.Length >= 3).ToHashSet();
        foreach (var root in places.RegistryRoots)
        {
            ct.ThrowIfCancellationRequested();
            using var rk = root.Open();
            if (rk is null) continue;
            foreach (var name in rk.GetSubKeyNames())
            {
                if (Protected.Contains(name) || !LooksLikeAProgram(name)) continue;
                var n = Norm(name);
                if (oldNames.Contains(n) && !IsOwned(n, owned))
                    found.Add(new Leftover(LeftoverKind.Key, root.Child(name).Full, "Settings with the name of an old leftover folder", false, Reg: root.Child(name)));
            }
        }
        return Tidy(found.Where(f => !ignored.Contains(f.Shown)).ToList(), null);
    }

    /// <summary>Every name that marks something as still used: installed programs' names and publishers, and each folder name on their paths.</summary>
    private static HashSet<string> OwnedNames(IReadOnlyList<InstalledProgram> installed, IReadOnlyList<string> inUse)
    {
        var owned = new HashSet<string>();
        void AddPath(string? path)
        {
            if (string.IsNullOrWhiteSpace(path) || !path.Contains('\\')) return;
            foreach (var part in path.Trim('"').Split('\\', StringSplitOptions.RemoveEmptyEntries).Skip(1))
                if (Norm(part) is { Length: >= 3 } n) owned.Add(n);
        }
        foreach (var p in installed)
        {
            foreach (var k in Keys(p)) owned.Add(k.Norm);
            var publisher = CleanPublisher(p.Publisher);
            if (Norm(publisher) is { Length: >= 3 } pn) owned.Add(pn);
            if (publisher.Split(' ')[0] is var first && Norm(first) is { Length: >= 4 } fn) owned.Add(fn);
            if (Norm(p.Name) is { Length: >= 3 } whole) owned.Add(whole);
            AddPath(p.Folder);
            AddPath(p.InstallLocation);
            if (p.UninstallString is { } u) AddPath(Path.GetDirectoryName(Commands.Split(u).Exe));
            if (p.IconSpec is { } i) AddPath(Path.GetDirectoryName(IconFile(i)));
        }
        foreach (var path in inUse) AddPath(Path.GetDirectoryName(path));
        return owned;
    }

    /// <summary>True when a name (normalized) is, holds or is held by a name still in use (5 letters or more for the partial match).</summary>
    private static bool IsOwned(string n, HashSet<string> owned) =>
        n.Length < 3 || owned.Contains(n) || NeverOld.Contains(n)
        || owned.Any(o => o.Length >= 5 && n.Length >= 5 && (n.Contains(o) || o.Contains(n)));

    /// <summary>False for names that are surely Windows' or shared (Microsoft…, Windows…, GUIDs, dot-folders).</summary>
    private static bool LooksLikeAProgram(string name) =>
        !Protected.Contains(name) && !name.StartsWith('.') && !name.StartsWith('{') && !name.StartsWith('$')
        && !name.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase) && !name.StartsWith("Windows", StringComparison.OrdinalIgnoreCase)
        && !name.StartsWith("regid.", StringComparison.OrdinalIgnoreCase) && !name.StartsWith("MS", StringComparison.Ordinal)
        && !NeverOld.Contains(Norm(name));

    /// <summary>A shortcut whose target is gone (on a drive that's there: an unplugged drive's programs aren't gone).</summary>
    private static bool IsDead(string? target)
    {
        if (string.IsNullOrEmpty(target) || !Path.IsPathFullyQualified(target)) return false;
        var root = Path.GetPathRoot(target);
        if (root is null || !Directory.Exists(root)) return false;
        return !File.Exists(target) && !Directory.Exists(target);
    }

    /// <summary>A folder's size and the newest change inside it (files and folders).</summary>
    private static (long Size, DateTime Newest) Stats(string dir, CancellationToken ct)
    {
        long size = 0;
        var newest = DateTime.MinValue;
        try
        {
            newest = Directory.GetLastWriteTime(dir);
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var e in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", options))
            {
                ct.ThrowIfCancellationRequested();
                if (e is FileInfo f) size += f.Length;
                if (e.LastWriteTime > newest) newest = e.LastWriteTime;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { }
        return (size, newest);
    }
}
