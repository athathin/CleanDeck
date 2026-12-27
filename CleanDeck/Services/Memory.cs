using System.IO;
using System.Text.Json;

namespace CleanDeck.Services;

/// <summary>What CleanDeck remembers between runs (memory.json): what it has seen, the user's notes, what not to offer again.</summary>
internal sealed class Remembered
{
    /// <summary>When CleanDeck was last opened (the start of the run before this one, once a run has begun).</summary>
    public DateTime? LastOpened { get; set; }
    /// <summary>Every program, app, startup item and service seen, by id, with when it was first seen (MinValue = before tracking began).</summary>
    public Dictionary<string, DateTime> Seen { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The same by name ("kind|name|publisher"), so an update (a new key, a new package version) isn't "new".</summary>
    public Dictionary<string, DateTime> SeenNames { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The kinds of list read at least once ("programs", "store", "startup", "services").</summary>
    public HashSet<string> Kinds { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The user's notes, by name key (kept across versions of the program).</summary>
    public Dictionary<string, string> Notes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Old leftovers the user said not to offer again (as shown).</summary>
    public HashSet<string> Ignored { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>A service's start type before CleanDeck first changed it (2 automatic, 3 manual, 4 disabled).</summary>
    public Dictionary<string, int> ServiceStartBefore { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>Reads and writes <see cref="Remembered"/> (thread-safe; every change is saved at once).</summary>
internal static class Memory
{
    private static readonly object Gate = new();
    private static Remembered? _current;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private static string File_ => Path.Combine(Paths.Data, "memory.json");

    /// <summary>The previous run's start: things first seen after it are "new". Null on the first run.</summary>
    public static DateTime? Previous { get; private set; }

    public static T Read<T>(Func<Remembered, T> read)
    {
        lock (Gate) return read(_current ??= Load());
    }

    public static void Update(Action<Remembered> change)
    {
        lock (Gate)
        {
            _current ??= Load();
            change(_current);
            try
            {
                var tmp = File_ + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(_current, Json));
                File.Move(tmp, File_, true);
            }
            catch (Exception e) { Log.Write(e, "Save memory"); }
        }
    }

    private static Remembered Load()
    {
        try
        {
            if (File.Exists(File_))
                if (DeckUpdates.SafeFile.Load(File_, f => JsonSerializer.Deserialize<Remembered>(File.ReadAllText(f))) is { } r)
                {
                    // the comparers aren't kept by JSON
                    r.Seen = new(r.Seen, StringComparer.OrdinalIgnoreCase);
                    r.SeenNames = new(r.SeenNames, StringComparer.OrdinalIgnoreCase);
                    r.Kinds = new(r.Kinds, StringComparer.OrdinalIgnoreCase);
                    r.Notes = new(r.Notes, StringComparer.OrdinalIgnoreCase);
                    r.Ignored = new(r.Ignored, StringComparer.OrdinalIgnoreCase);
                    r.ServiceStartBefore = new(r.ServiceStartBefore, StringComparer.OrdinalIgnoreCase);
                    return r;
                }
        }
        catch (Exception e) { Log.Write(e, "Memory"); }
        return new Remembered();
    }

    /// <summary>Called once at start: remembers when this run began, and when the one before did.</summary>
    public static void StartRun(DateTime now)
    {
        Update(r =>
        {
            Previous = r.LastOpened;
            r.LastOpened = now;
        });
    }

    /// <summary>For tests: forgets what was loaded (the data folder changed).</summary>
    internal static void Reset(DateTime? previous)
    {
        lock (Gate) _current = null;
        Previous = previous;
    }

    /// <summary>
    /// Writes down what a list holds and returns the ids that are new: first seen after the previous run began (an
    /// update of something seen before, with a new id but the same name, isn't new). The first time a kind of list is
    /// read, nothing in it is new.
    /// </summary>
    public static HashSet<string> Notice(string kind, IEnumerable<(string Id, string NameKey)> items, DateTime now)
    {
        var fresh = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Update(r =>
        {
            var first = r.Kinds.Add(kind) || Previous is null && !r.Seen.Keys.Any(k => k.StartsWith(kind + "|", StringComparison.OrdinalIgnoreCase));
            foreach (var (id, nameKey) in items)
            {
                if (!r.Seen.TryGetValue(id, out var when))
                {
                    when = first || r.SeenNames.TryGetValue(nameKey, out var byName) && byName <= (Previous ?? DateTime.MaxValue) ? DateTime.MinValue : now;
                    r.Seen[id] = when;
                }
                if (!r.SeenNames.ContainsKey(nameKey)) r.SeenNames[nameKey] = when;
                if (Previous is { } p && when > p) fresh.Add(id);
            }
        });
        return fresh;
    }

    /// <summary>"programs|7zip|igorpavlov": a name that stays the same across versions.</summary>
    public static string NameKey(string kind, string name, string publisher) =>
        kind + "|" + Leftovers.Norm(Leftovers.CleanName(name)) + "|" + Leftovers.Norm(Leftovers.CleanPublisher(publisher));

    public static string Note(string nameKey) => Read(r => r.Notes.TryGetValue(nameKey, out var n) ? n : "");

    public static void SetNote(string nameKey, string text) => Update(r =>
    {
        if (string.IsNullOrWhiteSpace(text)) r.Notes.Remove(nameKey);
        else r.Notes[nameKey] = text.Trim();
    });
}
