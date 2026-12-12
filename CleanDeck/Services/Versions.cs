using System.Text.RegularExpressions;

namespace CleanDeck.Services;

/// <summary>How a program stands among other versions of the same thing.</summary>
internal enum VersionKind { Newest, Older, Runtime, DevTool }

/// <summary>One program that has other versions installed: its family, what it is, and a word of advice.</summary>
internal sealed record VersionInfo(string Family, VersionKind Kind, string Advice, int Order);

/// <summary>
/// Finds programs installed in several versions (two Javas, three Pythons, Visual C++ runtimes of different years) and
/// says which can probably go: runtimes are shared and kept, developer tools depend on projects, other older versions
/// are usually safe to remove when the newer one is used.
/// </summary>
internal static partial class Versions
{
    public static Dictionary<InstalledProgram, VersionInfo> Find(IReadOnlyList<InstalledProgram> programs)
    {
        var result = new Dictionary<InstalledProgram, VersionInfo>(ReferenceEqualityComparer.Instance);
        var families = programs.Where(p => !p.IsSystem)
            .GroupBy(p => Leftovers.Norm(Leftovers.CleanName(p.Name)) + "|" + Leftovers.Norm(Leftovers.CleanPublisher(p.Publisher)))
            .Where(g => g.Key.Split('|')[0].Length >= 3);
        foreach (var g in families)
        {
            var members = g.ToList();
            // the same version twice is 32- and 64-bit (or parts of one install), not several versions
            var versions = members.Select(VersionOf).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (versions.Count < 2) continue;
            var family = Leftovers.CleanName(members[0].Name);
            var ordered = members.OrderByDescending(m => VersionOf(m), Comparer).ToList();
            var newest = VersionOf(ordered[0]);
            var kind = Kind(members[0].Name);
            for (var i = 0; i < ordered.Count; i++)
            {
                var m = ordered[i];
                var others = ordered.Where(o => !string.Equals(VersionOf(o), VersionOf(m), StringComparison.OrdinalIgnoreCase)).Select(Shown).Distinct().ToList();
                var also = "  ·  also " + string.Join(", ", others);
                var isNewest = string.Equals(VersionOf(m), newest, StringComparison.OrdinalIgnoreCase);
                var (k, advice) = kind switch
                {
                    VersionKind.Runtime => (VersionKind.Runtime, "Shared runtime: keep it (programs may need this exact version)" + also),
                    VersionKind.DevTool => (VersionKind.DevTool, "Developer tool: keep it if your projects use this version" + also),
                    _ when isNewest => (VersionKind.Newest, "The newest version" + also),
                    _ => (VersionKind.Older, "Older version: usually safe to remove if you use the newer one" + also)
                };
                result[m] = new VersionInfo(family, k, advice, i);
            }
        }
        return result;
    }

    private static string Shown(InstalledProgram p) => VersionOf(p) is { Length: > 0 } v ? v : p.Name;

    /// <summary>The version: DisplayVersion, else the numbers in the name.</summary>
    internal static string VersionOf(InstalledProgram p)
    {
        if (p.Version.Length > 0) return p.Version;
        var m = Numbers().Match(p.Name);
        return m.Success ? m.Value : "";
    }

    internal static VersionKind Kind(string name) =>
        RuntimeWords().IsMatch(name) ? VersionKind.Runtime
        : DevWords().IsMatch(name) ? VersionKind.DevTool
        : VersionKind.Newest;

    /// <summary>Compares "3.12.4" with "3.13.0" by their numbers ("21.0.13.1+2" too).</summary>
    internal static readonly Comparer<string> Comparer = Comparer<string>.Create((a, b) =>
    {
        var x = Parts(a);
        var y = Parts(b);
        for (var i = 0; i < Math.Max(x.Length, y.Length); i++)
        {
            var c = (i < x.Length ? x[i] : 0).CompareTo(i < y.Length ? y[i] : 0);
            if (c != 0) return c;
        }
        return string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
    });

    private static long[] Parts(string v) =>
        Digits().Matches(v).Select(m => long.TryParse(m.Value, out var n) ? n : 0).ToArray();

    [GeneratedRegex(@"\d+")]
    private static partial Regex Digits();

    [GeneratedRegex(@"\d+(\.\d+)+")]
    private static partial Regex Numbers();

    [GeneratedRegex(@"redistributable|runtime|visual c\+\+|\.net|directx|webview|physx|vcredist|framework|openal|xna|access database engine", RegexOptions.IgnoreCase)]
    private static partial Regex RuntimeWords();

    [GeneratedRegex(@"\b(sdk|development kit|jdk|jre|java|python|node\.?js|unity|toolkit|cuda|android|git|go programming|rust|ruby|perl|php|visual studio|build tools|windows kits?|msvc)\b", RegexOptions.IgnoreCase)]
    private static partial Regex DevWords();
}
