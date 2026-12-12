using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace CleanDeck.Services;

/// <summary>What was there at one moment: folders (3 levels deep), shortcuts, settings keys (2 levels), Run values, App Paths and the programs list.</summary>
internal sealed class Snapshot
{
    /// <summary>The folders looked in (noise is judged below them).</summary>
    public List<string> Roots { get; } = [];
    public HashSet<string> Dirs { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Links { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, RegPlace> Keys { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, (RegPlace Place, string Name)> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, RegPlace> Entries { get; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>One thing an install added, as saved.</summary>
internal sealed class TraceItem
{
    public LeftoverKind Kind { get; set; }
    public string Path { get; set; } = "";
    public RegistryHive Hive { get; set; }
    public RegistryView View { get; set; }
    public string? Key { get; set; }
    public string? ValueName { get; set; }
}

/// <summary>A watched install: the program(s) it added to the list, and everything else it added.</summary>
internal sealed class Trace
{
    public string Title { get; set; } = "";
    public DateTime When { get; set; }
    /// <summary>The program's entries in the Uninstall list (as shown).</summary>
    public List<string> Entries { get; set; } = [];
    /// <summary>The programs' name keys (<see cref="Memory.NameKey"/>), to find them again after an update.</summary>
    public List<string> NameKeys { get; set; } = [];
    public List<TraceItem> Items { get; set; } = [];
    [System.Text.Json.Serialization.JsonIgnore] public string File { get; set; } = "";
}

/// <summary>
/// Watching an install: a snapshot before, one after, and the difference saved (Data\Traces). When that program is
/// uninstalled later, what its install added is offered with the other leftovers.
/// </summary>
internal static class Tracking
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>Folder and key names that change by themselves all the time (Windows, browsers, caches): never part of an install.</summary>
    private static readonly HashSet<string> Noise = new(StringComparer.OrdinalIgnoreCase)
    {
        "Temp", "Packages", "Microsoft", "CrashDumps", "D3DSCache", "DXCache", "GLCache", "User Data", "Cache", "Caches", "Logs",
        "CleanDeck", "Package Cache", "WER", "Comms", "ConnectedDevicesPlatform", "Policies", "WOW6432Node", "Wow6432Node",
        "Local Settings", "SoftwareDistribution", "regid.1991-06.com.microsoft"
    };

    public static string Folder => Path.Combine(Paths.Data, "Traces");

    // ---------- snapshots ----------

    public static Snapshot Take(ScanPlaces places, IReadOnlyList<RegPlace> uninstallRoots, CancellationToken ct)
    {
        var s = new Snapshot();
        s.Roots.AddRange(places.FolderRoots);
        foreach (var root in places.FolderRoots) AddDirs(s, root, 1, ct);
        foreach (var lnk in Leftovers.Links(places)) s.Links.Add(lnk);
        foreach (var root in places.RegistryRoots) AddKeys(s, root, 1, ct);
        foreach (var run in places.RunKeys)
        {
            using var k = run.Open();
            if (k is null) continue;
            foreach (var v in k.GetValueNames()) s.Values[Id(run) + "|" + v] = (run, v);
        }
        foreach (var root in places.AppPaths.Concat(uninstallRoots))
        {
            using var k = root.Open();
            if (k is null) continue;
            foreach (var name in k.GetSubKeyNames())
            {
                var child = root.Child(name);
                if (uninstallRoots.Contains(root)) s.Entries[Id(child)] = child;
                else s.Keys[Id(child)] = child;
            }
        }
        return s;
    }

    private static string Id(RegPlace r) => r.Hive + "|" + r.View + "|" + r.Key;

    private static void AddDirs(Snapshot s, string dir, int depth, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string[] subs;
        try { subs = Directory.GetDirectories(dir); }
        catch { return; }
        foreach (var sub in subs)
        {
            s.Dirs.Add(sub);
            if (depth < 3 && !Noise.Contains(Path.GetFileName(sub))) AddDirs(s, sub, depth + 1, ct);
        }
    }

    private static void AddKeys(Snapshot s, RegPlace place, int depth, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var k = place.Open();
        if (k is null) return;
        string[] names;
        try { names = k.GetSubKeyNames(); }
        catch { return; }
        foreach (var name in names)
        {
            if (depth == 1 && Noise.Contains(name)) continue;
            var child = place.Child(name);
            s.Keys[Id(child)] = child;
            // "Vendor\Product" (and "Classes\filetype") is deep enough
            if (depth < 2) AddKeys(s, child, depth + 1, ct);
        }
    }

    /// <summary>What appeared between the two snapshots (the outermost new folder or key only), and the new programs-list entries.</summary>
    public static (List<Leftover> Added, List<RegPlace> NewEntries) Compare(Snapshot before, Snapshot after)
    {
        var added = new List<Leftover>();
        var newDirs = after.Dirs.Where(d => !before.Dirs.Contains(d) && !IsNoise(d, after.Roots)).ToList();
        foreach (var d in newDirs)
            if (!newDirs.Any(o => !string.Equals(o, d, StringComparison.OrdinalIgnoreCase) && Leftovers.IsInside(d, o)))
                added.Add(new Leftover(LeftoverKind.Folder, d, "Added when it was installed", true));
        foreach (var lnk in after.Links.Where(l => !before.Links.Contains(l)))
            if (!newDirs.Any(d => Leftovers.IsInside(lnk, d)))
                added.Add(new Leftover(LeftoverKind.File, lnk, "A shortcut added when it was installed", true));
        // (a key shared by the 64- and 32-bit views is seen in both: the 64-bit one is kept)
        var newKeys = after.Keys.Where(k => !before.Keys.ContainsKey(k.Key)).Select(k => k.Value)
            .Where(k => !k.Wow || !Leftovers.SharedWithWow64(k)).ToList();
        foreach (var k in newKeys)
            if (!newKeys.Any(o => o != k && o.Hive == k.Hive && o.View == k.View && k.Key.StartsWith(o.Key + "\\", StringComparison.OrdinalIgnoreCase)))
                added.Add(new Leftover(LeftoverKind.Key, k.Full, "Settings added when it was installed", true, Reg: k));
        foreach (var (id, v) in after.Values)
            if (!before.Values.ContainsKey(id))
                added.Add(new Leftover(LeftoverKind.Value, v.Place.Full + "\\" + v.Name, "Made it start with Windows", true, Reg: v.Place, ValueName: v.Name));
        var entries = after.Entries.Where(e => !before.Entries.ContainsKey(e.Key)).Select(e => e.Value).ToList();
        return (added, entries);
    }

    /// <summary>True when a folder below its root passes through a noisy one ("Local\\Temp\\…", "…\\User Data\\…").</summary>
    private static bool IsNoise(string path, IReadOnlyList<string> roots)
    {
        var root = roots.Where(r => Leftovers.IsInside(path, r)).MaxBy(r => r.Length);
        var below = root is null ? path : path[root.TrimEnd('\\').Length..];
        return below.Split('\\', StringSplitOptions.RemoveEmptyEntries).Any(Noise.Contains);
    }

    // ---------- saved traces ----------

    public static Trace Save(string title, IReadOnlyList<Leftover> items, IReadOnlyList<RegPlace> entries, IReadOnlyList<string> nameKeys)
    {
        Directory.CreateDirectory(Folder);
        var t = new Trace
        {
            Title = title, When = DateTime.Now, Entries = entries.Select(e => e.Shown).ToList(), NameKeys = nameKeys.ToList(),
            Items = items.Select(i => new TraceItem { Kind = i.Kind, Path = i.Path, Hive = i.Reg?.Hive ?? 0, View = i.Reg?.View ?? 0, Key = i.Reg?.Key, ValueName = i.ValueName }).ToList(),
            File = Path.Combine(Folder, DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".json")
        };
        File.WriteAllText(t.File, JsonSerializer.Serialize(t, Json));
        return t;
    }

    public static List<Trace> List()
    {
        var list = new List<Trace>();
        if (!Directory.Exists(Folder)) return list;
        foreach (var file in Directory.GetFiles(Folder, "*.json"))
            try
            {
                if (JsonSerializer.Deserialize<Trace>(File.ReadAllText(file)) is { } t) { t.File = file; list.Add(t); }
            }
            catch (Exception e) { Log.Write(e, "Trace " + file); }
        return list;
    }

    /// <summary>The watched installs of a program (by its entry, or by name after an update).</summary>
    public static List<Trace> For(InstalledProgram p, IReadOnlyList<Trace> traces)
    {
        var nameKey = Memory.NameKey("programs", p.Name, p.Publisher);
        return traces.Where(t => p.Key is { } k && t.Entries.Contains(k.Shown, StringComparer.OrdinalIgnoreCase)
                                 || t.NameKeys.Contains(nameKey, StringComparer.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>What the watched installs added that is still there, as leftovers (sure).</summary>
    public static List<Leftover> StillThere(IEnumerable<Trace> traces)
    {
        var list = new List<Leftover>();
        foreach (var i in traces.SelectMany(t => t.Items))
        {
            const string why = "Added when it was installed (CleanDeck watched)";
            switch (i.Kind)
            {
                case LeftoverKind.Folder when Directory.Exists(i.Path):
                case LeftoverKind.File when File.Exists(i.Path):
                    list.Add(new Leftover(i.Kind, i.Path, why, true));
                    break;
                case LeftoverKind.Key when i.Key is not null:
                {
                    var r = new RegPlace(i.Hive, i.View, i.Key);
                    if (r.Exists) list.Add(new Leftover(LeftoverKind.Key, r.Full, why, true, Reg: r));
                    break;
                }
                case LeftoverKind.Value when i.Key is not null:
                {
                    var r = new RegPlace(i.Hive, i.View, i.Key);
                    using var k = r.Open();
                    if (k?.GetValue(i.ValueName) is not null) list.Add(new Leftover(LeftoverKind.Value, i.Path, why, true, Reg: r, ValueName: i.ValueName));
                    break;
                }
            }
        }
        return list;
    }
}
