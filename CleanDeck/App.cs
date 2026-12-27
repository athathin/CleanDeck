using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Windows;
using CleanDeck.Services;

using DeckUpdates;

// it can run as administrator: Windows' DLLs are never looked for next to the exe
[assembly: System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]

namespace CleanDeck;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (FolderWindow.Asked(args)) return 0;
        if (Admin.Harden(args)) return 0;
        Updater.Init("CleanDeck", Paths.Data, args, enabled: Environment.GetEnvironmentVariable("CLEANDECK_DATA") is not { Length: > 0 });

        // CleanDeck asks for admin rights (programs for all users, their leftovers, restore points); without them it
        // still runs, limited (turned off in Settings › System; "--limited" = the user already said No)
        if (!Paths.TestCopy && !Native.IsElevated && Store.Current.AskAdmin && !args.Contains("--limited") && Elevate(args)) return 0;
        // --which "path": from Explorer's right-click menu
        var i = Array.IndexOf(args, "--which");
        new App(!Native.IsElevated, i >= 0 && i + 1 < args.Length ? args[i + 1] : null).Run();
        return 0;
    }

    /// <summary>Starts CleanDeck again as administrator; false when the user said No (or it failed).</summary>
    public static bool Elevate(IEnumerable<string> args)
    {
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, string.Join(" ", args.Where(a => a != "--limited").Select(a => "\"" + a + "\"")))
            {
                UseShellExecute = true,
                Verb = "runas"
            });
            return true;
        }
        catch (Win32Exception e)
        {
            if (!Native.Declined(e)) Log.Write(e, "Elevate");
            return false;
        }
    }
}

/// <summary>CleanDeck: removes programs and what they leave behind, Store apps too, and manages what starts with Windows. Offline.</summary>
internal sealed class App(bool limited, string? which) : Application
{
    public static bool Limited { get; private set; }

    public static string VersionText =>
        Assembly.GetExecutingAssembly().GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "0.0.0";

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Limited = limited;
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/CleanDeck;component/Theme.xaml") });
        // a new version installs first (and restarts as it); otherwise the start goes on
        Updater.Start(this, e.Args, quiet: false, then: Begin);
    }

    private void Begin()
    {
        Ui.DarkTextMenus();
        DispatcherUnhandledException += (_, args) =>
        {
            Log.Write(args.Exception, "UI");
            args.Handled = true;
        };
        TaskScheduler.UnobservedTaskException += (_, args) => { Log.Write(args.Exception, "Task"); args.SetObserved(); };
        Memory.StartRun(DateTime.Now);
        Task.Run(() => Backup.Purge(Store.Current.KeepBackupsDays));
        Task.Run(() => ExplorerMenu.Sync(Store.Current.ExplorerMenu, Environment.ProcessPath!));
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        var window = new MainWindow(which);
        SettingsKit.Rights = new("Programs for all users, their leftovers, services and restore points need administrator rights.",
            () => Store.Current.AskAdmin, on => Store.Update(x => x.AskAdmin = on), window.RestartAsAdmin);
        MainWindow = window;
        MainWindow.Show();
        Updater.AfterStart(MainWindow);
    }

    /// <summary>Gives a window Windows' dark title bar.</summary>
    public static void DarkTitleBar(Window window) =>
        window.SourceInitialized += (_, _) => Native.DarkTitleBar(new System.Windows.Interop.WindowInteropHelper(window).Handle);
}

/// <summary>Sizes and counts in words.</summary>
internal static class Text
{
    /// <summary>"0 bytes", "512 bytes", "14.2 KB", "3.4 MB", "1.25 GB".</summary>
    public static string Size(long bytes)
    {
        if (bytes < 1024) return bytes == 1 ? "1 byte" : $"{bytes} bytes";
        string[] units = ["KB", "MB", "GB", "TB"];
        double v = bytes;
        var i = -1;
        do { v /= 1024; i++; } while (v >= 1024 && i < units.Length - 1);
        return (v >= 100 ? v.ToString("0", CultureInfo.CurrentCulture) : v >= 10 ? v.ToString("0.#", CultureInfo.CurrentCulture) : v.ToString("0.##", CultureInfo.CurrentCulture)) + " " + units[i];
    }

    /// <summary>"1 program", "12 programs".</summary>
    public static string Count(int n, string one, string many) => n == 1 ? "1 " + one : $"{n:N0} {many}";

    /// <summary>A bulleted list, the first <paramref name="max"/> and how many more.</summary>
    public static string Bullets(IReadOnlyList<string> lines, int max = 8) =>
        string.Join("\n", lines.Take(max).Select(l => "  • " + l)) + (lines.Count > max ? $"\n  … and {lines.Count - max} more" : "");

    public static string Date(DateTime? d) => d is { } x ? x.ToString("d MMM yyyy", CultureInfo.CurrentCulture) : "";
}
