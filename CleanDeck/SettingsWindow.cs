using System.Windows;
using System.Windows.Controls;
using CleanDeck.Services;

namespace CleanDeck;

/// <summary>Settings: uninstalling, what's listed, how long backups are kept, and about.</summary>
internal sealed class SettingsWindow : Window
{
    private static readonly int[] KeepDays = [7, 30, 90, 0];

    private SettingsWindow(Window owner)
    {
        var s = Store.Current;
        var panel = new StackPanel { Width = 600 };
        panel.Children.Add(Ui.Heading("Settings", 18));
        panel.Children.Add(new Border { Height = 14 });

        var uninstall = new StackPanel();
        var point = Ui.Switch("Make a restore point before uninstalling", s.RestorePoint, on => Store.Update(x => x.RestorePoint = on));
        uninstall.Children.Add(point);
        if (!Native.IsElevated) uninstall.Children.Add(Ui.Muted("Needs CleanDeck to run as administrator.", 12, new Thickness(0, 2, 0, 0)));
        var quiet = Ui.Switch("Remove several programs quietly where they allow it", s.QuietWhenSeveral, on => Store.Update(x => x.QuietWhenSeveral = on));
        quiet.Margin = new Thickness(0, 10, 0, 0);
        uninstall.Children.Add(quiet);
        var menu = Ui.Switch("\"Uninstall with CleanDeck\" in File Explorer's right-click menu", s.ExplorerMenu, on =>
        {
            Store.Update(x => x.ExplorerMenu = on);
            ExplorerMenu.Sync(on, Environment.ProcessPath!);
        });
        menu.Margin = new Thickness(0, 10, 0, 0);
        menu.ToolTip = "On programs, shortcuts and folders (under \"Show more options\" on Windows 11). It finds the program they belong to.";
        if (Paths.TestCopy) menu.IsEnabled = false;
        uninstall.Children.Add(menu);
        panel.Children.Add(Ui.Card("Uninstalling", "", uninstall));

        var lists = new StackPanel();
        lists.Children.Add(Ui.Switch("Show Windows parts, updates and apps that can't be removed", s.ShowSystem, on => Store.Update(x => x.ShowSystem = on)));
        var tasks = Ui.Switch("Show Windows' own scheduled tasks on the Startup page", s.ShowWindowsTasks, on => Store.Update(x => x.ShowWindowsTasks = on));
        tasks.Margin = new Thickness(0, 10, 0, 0);
        lists.Children.Add(tasks);
        var services = Ui.Switch("Show Windows' own services on the Services page", s.ShowWindowsServices, on => Store.Update(x => x.ShowWindowsServices = on));
        services.Margin = new Thickness(0, 10, 0, 0);
        lists.Children.Add(services);
        panel.Children.Add(Ui.Card("Lists", "", lists));

        var keep = Ui.Choices("keep", ["A week", "A month", "3 months", "Until I delete them"], Math.Max(0, Array.IndexOf(KeepDays, s.KeepBackupsDays)),
            i => Store.Update(x => x.KeepBackupsDays = KeepDays[i]), "Keep backups");
        panel.Children.Add(Ui.Card("Backups", "Everything CleanDeck removes is kept first, so it can be put back from History. Older backups are deleted when CleanDeck starts.", keep));

        panel.Children.Add(Ui.Card("Updates", "New versions of CleanDeck, from its GitHub page (the only time it goes online).", DeckUpdates.UpdatesPanel.Create(this)));

        panel.Children.Add(Ui.Muted($"CleanDeck {App.VersionText}  ·  works offline. {(Native.IsElevated ? "Running as administrator." : Paths.TestCopy ? "Test copy." : "Not running as administrator.")} Data and backups: {Paths.Data}", 12, new Thickness(2, 4, 0, 0)));

        var close = new Button { Content = "Done", IsDefault = true, IsCancel = true, MinWidth = 90, Style = Ui.S("AccentButton"), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        close.Click += (_, _) => DialogResult = true;
        panel.Children.Add(close);
        Dialog.Card(this, owner, "Settings", new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = Math.Max(400, owner.ActualHeight - 60) });
    }

    public static void ShowFor(Window owner) => new SettingsWindow(owner).ShowDialog();
}
