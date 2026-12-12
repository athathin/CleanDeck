using System.IO;

namespace CleanDeck.Services;

/// <summary>"Which program is this?": the installed program a file, shortcut, folder or running window belongs to.</summary>
internal static class Owner
{
    /// <summary>
    /// The programs that own <paramref name="path"/> (a shortcut is followed to its target), best match first: the one
    /// whose folder holds it most closely. A folder dropped on CleanDeck also finds the programs inside it.
    /// </summary>
    public static List<InstalledProgram> Find(string path, IReadOnlyList<InstalledProgram> programs)
    {
        var target = Resolve(path);
        if (target is null) return [];
        var scored = new List<(InstalledProgram P, int Score)>();
        foreach (var p in programs)
        {
            var best = 0;
            foreach (var (place, exact) in Places(p))
            {
                if (exact && string.Equals(place, target, StringComparison.OrdinalIgnoreCase)) best = Math.Max(best, 10_000 + place.Length);
                else if (!exact && Leftovers.IsInside(target, place)) best = Math.Max(best, place.Length);
                // a folder that holds the program
                else if (!exact && Directory.Exists(target) && Leftovers.IsInside(place, target)) best = Math.Max(best, 1);
            }
            if (best > 0) scored.Add((p, best));
        }
        return scored.OrderByDescending(s => s.Score).ThenBy(s => s.P.Name, StringComparer.CurrentCultureIgnoreCase).Select(s => s.P).ToList();
    }

    /// <summary>The full path a dropped item stands for (a shortcut's target); null when it can't be told.</summary>
    internal static string? Resolve(string path)
    {
        try
        {
            var p = Path.GetFullPath(Environment.ExpandEnvironmentVariables(path.Trim().Trim('"')));
            if (p.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && File.Exists(p))
                return Shortcuts.Target(p) is { Length: > 0 } t ? Path.GetFullPath(Environment.ExpandEnvironmentVariables(t)) : null;
            return p.TrimEnd('\\');
        }
        catch { return null; }
    }

    /// <summary>Folders that are the program's (exact = false) and its own files (exact = true).</summary>
    private static IEnumerable<(string Place, bool Exact)> Places(InstalledProgram p)
    {
        if (p.IsStore)
        {
            if (p.InstallLocation is { Length: > 0 } loc) yield return (loc.TrimEnd('\\'), false);
            yield break;
        }
        if (p.Folder is { } folder) yield return (folder, false);
        // a publisher's folder given as InstallLocation (Premiere's "C:\Program Files\Adobe") still counts, closest wins
        else if (Leftovers.UsableFolder(p.InstallLocation)) yield return (Path.GetFullPath(Environment.ExpandEnvironmentVariables(p.InstallLocation!)).TrimEnd('\\'), false);
        foreach (var file in new[] { p.UninstallString is { } u ? Commands.Split(u).Exe : null, p.IconSpec is { } i ? Native.IconPath(i).Path : null })
        {
            if (file is null || !file.Contains('\\') || file.Contains("msiexec", StringComparison.OrdinalIgnoreCase)) continue;
            yield return (file, true);
        }
    }
}
