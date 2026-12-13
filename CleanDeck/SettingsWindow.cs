using System.Windows;
using CleanDeck.Services;
using DeckUpdates;

namespace CleanDeck;

/// <summary>Settings, in the window every Deck app shares: General (uninstalling, lists), Backups, then Appearance, System
/// and Support.</summary>
internal static class SettingsWindow
{
    private static readonly int[] KeepDays = [7, 30, 90, 0];

    /// <summary>Opens the settings; <paramref name="closed"/> runs when they're closed (the lists may show more or less).</summary>
    public static void ShowFor(Window owner, Action closed)
    {
        var fresh = SettingsKit.Open is null;
        var window = SettingsKit.Show(owner, null,
            new SettingsSection("General", "\uE713", General),
            new SettingsSection("Backups", "\uE81C", Backups));
        if (fresh) window.Closed += (_, _) => closed();
    }

    private static UIElement General()
    {
        var s = Store.Current;
        var menu = SettingsKit.Switch("\"Uninstall with CleanDeck\" in File Explorer's right-click menu",
            "On programs, shortcuts and folders (under \"Show more options\" on Windows 11). It finds the program they belong to.", s.ExplorerMenu, on =>
            {
                Store.Update(x => x.ExplorerMenu = on);
                ExplorerMenu.Sync(on, Environment.ProcessPath!);
            });
        if (Paths.TestCopy) menu.IsEnabled = false;
        return SettingsKit.Stack(
            SettingsKit.Heading("Uninstalling", first: true),
            SettingsKit.Switch("Make a restore point before uninstalling", Native.IsElevated ? null : "Needs CleanDeck to run as administrator.",
                s.RestorePoint, on => Store.Update(x => x.RestorePoint = on)),
            SettingsKit.Switch("Remove several programs quietly where they allow it", "Programs that have a quiet uninstall go one after the other without their own windows.",
                s.QuietWhenSeveral, on => Store.Update(x => x.QuietWhenSeveral = on)),
            menu,
            SettingsKit.Heading("Lists"),
            SettingsKit.Switch("Show Windows parts, updates and apps that can't be removed", null, s.ShowSystem, on => Store.Update(x => x.ShowSystem = on)),
            SettingsKit.Switch("Show Windows' own scheduled tasks on the Startup page", null, s.ShowWindowsTasks, on => Store.Update(x => x.ShowWindowsTasks = on)),
            SettingsKit.Switch("Show Windows' own services on the Services page", null, s.ShowWindowsServices, on => Store.Update(x => x.ShowWindowsServices = on)));
    }

    private static UIElement Backups()
    {
        var s = Store.Current;
        var keep = Ui.Choices("keep", ["A week", "A month", "3 months", "Until I delete them"], Math.Max(0, Array.IndexOf(KeepDays, s.KeepBackupsDays)),
            i => Store.Update(x => x.KeepBackupsDays = KeepDays[i]), "Keep backups");
        return SettingsKit.Stack(
            SettingsKit.Heading("Backups", first: true),
            SettingsKit.Card("Keep backups", "Everything CleanDeck removes is kept first, so it can be put back from History. Older backups are deleted when CleanDeck starts.", keep),
            SettingsKit.Card("Where they are", $"{Paths.Data}\n{(Native.IsElevated ? "CleanDeck runs as administrator." : Paths.TestCopy ? "A test copy." : "CleanDeck isn't running as administrator.")} It works offline: only updates come from the internet."));
    }
}
