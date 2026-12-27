using System.IO;
using System.Text.Json;

namespace CleanDeck.Services;

/// <summary>Progress: how far (0..1, null = can't tell) and what's being worked on.</summary>
internal readonly record struct Step(double? Fraction, string? Name);

/// <summary>Where CleanDeck keeps its things: %AppData%\CleanDeck (CLEANDECK_DATA moves it, for a test copy).</summary>
internal static class Paths
{
    public static bool TestCopy => Environment.GetEnvironmentVariable("CLEANDECK_DATA") is { Length: > 0 };

    public static string Data
    {
        get
        {
            var dir = Environment.GetEnvironmentVariable("CLEANDECK_DATA") is { Length: > 0 } custom
                ? custom
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CleanDeck");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string Settings => Path.Combine(Data, "settings.json");
    public static string ErrorLog => Path.Combine(Data, "error.log");

    /// <summary>Everything CleanDeck removes is moved or exported here first, one folder per clean-up (the Undo history).</summary>
    public static string Backups => Path.Combine(Data, "Backups");
}

/// <summary>error.log in the data folder (kept under 1 MB).</summary>
internal static class Log
{
    private static readonly object Gate = new();

    public static void Write(Exception e, string where) => Write($"{where}: {e}");

    public static void Write(string text)
    {
        try
        {
            lock (Gate)
            {
                var file = Paths.ErrorLog;
                if (File.Exists(file) && new FileInfo(file).Length > 1_000_000) File.Delete(file);
                File.AppendAllText(file, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {text}{Environment.NewLine}");
            }
        }
        catch { }
    }
}

/// <summary>CleanDeck's settings.</summary>
internal sealed class Settings
{
    /// <summary>Ask Windows for administrator rights at every start.</summary>
    public bool AskAdmin { get; set; } = true;
    /// <summary>Make a Windows restore point before uninstalling.</summary>
    public bool RestorePoint { get; set; } = true;
    /// <summary>When several programs are removed at once, use their quiet uninstaller when they have one.</summary>
    public bool QuietWhenSeveral { get; set; } = true;
    /// <summary>Backups of removed leftovers are deleted after this many days (0 = kept until deleted by hand).</summary>
    public int KeepBackupsDays { get; set; } = 30;
    /// <summary>Also list Windows components, updates and Store packages that can't be removed.</summary>
    public bool ShowSystem { get; set; }
    /// <summary>Also list Windows' own scheduled tasks on the Startup page.</summary>
    public bool ShowWindowsTasks { get; set; }
    /// <summary>Also list Windows' own services on the Services page.</summary>
    public bool ShowWindowsServices { get; set; }
    /// <summary>"Uninstall with CleanDeck" in File Explorer's right-click menu.</summary>
    public bool ExplorerMenu { get; set; } = true;
    public string Page { get; set; } = "programs";
    public string Sort { get; set; } = "Name";
    public bool SortDown { get; set; }
    public double Width { get; set; } = 1180;
    public double Height { get; set; } = 760;
    public bool Maximized { get; set; }
}

internal static class Store
{
    private static Settings? _current;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static Settings Current => _current ??= Load();

    private static Settings Load()
    {
        try
        {
            if (File.Exists(Paths.Settings))
                return DeckUpdates.SafeFile.Load(Paths.Settings, f => JsonSerializer.Deserialize<Settings>(File.ReadAllText(f))) ?? new Settings();
        }
        catch (Exception e) { Log.Write(e, "Settings"); }
        return new Settings();
    }

    /// <summary>Changes the settings and saves them.</summary>
    public static void Update(Action<Settings> change)
    {
        _current = Load();
        change(_current);
        try
        {
            var tmp = Paths.Settings + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_current, Json));
            File.Move(tmp, Paths.Settings, true);
        }
        catch (Exception e) { Log.Write(e, "Save settings"); }
    }
}
