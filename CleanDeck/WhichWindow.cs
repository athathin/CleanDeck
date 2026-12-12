using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace CleanDeck;

/// <summary>"Which program is this?": drop a file, shortcut or folder, browse for one, or pick an open window.</summary>
internal sealed class WhichWindow : Window
{
    private string? _path;

    private WhichWindow(Window owner)
    {
        var panel = new StackPanel { Width = 560 };
        panel.Children.Add(Ui.Heading("Which program is this?"));
        panel.Children.Add(Ui.Muted("Drop a program file, shortcut or folder here (or on CleanDeck's window), browse for one, or pick an open window. " +
                                    "CleanDeck finds the installed program it belongs to.", 12.5, new Thickness(0, 6, 0, 12)));

        var zone = new Border
        {
            BorderBrush = Ui.R("Line"), BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(10), Background = Ui.R("Card"),
            Padding = new Thickness(16, 18, 16, 18), AllowDrop = true
        };
        var zoneText = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        var glyph = Ui.Glyph(G.Drop, 26, Ui.R("Muted"));
        glyph.HorizontalAlignment = HorizontalAlignment.Center;
        zoneText.Children.Add(glyph);
        zoneText.Children.Add(new TextBlock { Text = "Drop it here", FontSize = 13.5, Margin = new Thickness(0, 8, 0, 10), HorizontalAlignment = HorizontalAlignment.Center });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        buttons.Children.Add(Ui.Button(G.File, "Choose a file…", () => Browse(false)));
        var folder = Ui.Button(G.Folder, "Choose a folder…", () => Browse(true));
        folder.Margin = new Thickness(8, 0, 0, 0);
        buttons.Children.Add(folder);
        zoneText.Children.Add(buttons);
        zone.Child = zoneText;
        zone.DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Link : DragDropEffects.None;
            zone.BorderBrush = e.Effects == DragDropEffects.None ? Ui.R("Line") : Ui.R("Accent");
            e.Handled = true;
        };
        zone.DragLeave += (_, _) => zone.BorderBrush = Ui.R("Line");
        zone.Drop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files) Done(files[0]);
        };
        Ui.AutomationName(zone, "Drop it here");
        panel.Children.Add(zone);

        panel.Children.Add(Ui.Label("Open windows", 16));
        var windows = new ListBox { MaxHeight = 260, Margin = new Thickness(0, 4, 0, 0), Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
        Ui.AutomationName(windows, "Open windows");
        foreach (var (title, path) in Native.OpenWindows().DistinctBy(w => w.Title + w.Path))
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 3, 2, 3) };
            row.Children.Add(new Image { Source = Native.Icon(path), Width = 18, Height = 18, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
            var words = new StackPanel();
            words.Children.Add(new TextBlock { Text = title, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 480 });
            words.Children.Add(Ui.Muted(Path.GetFileName(path), 11.5));
            row.Children.Add(words);
            var item = new ListBoxItem { Content = row, Tag = path, Cursor = Cursors.Hand };
            Ui.AutomationName(item, title);
            item.MouseDoubleClick += (_, _) => Done(path);
            item.KeyDown += (_, e) => { if (e.Key == Key.Enter) Done(path); };
            windows.Items.Add(item);
        }
        if (windows.Items.Count == 0) panel.Children.Add(Ui.Muted("No other windows are open.", 12.5, new Thickness(0, 4, 0, 0)));
        else panel.Children.Add(windows);

        var bottom = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 90, Margin = new Thickness(0, 0, 8, 0) };
        var pick = new Button { Content = "Find its program", IsDefault = true, MinWidth = 120, Style = Ui.S("AccentButton") };
        pick.Click += (_, _) => { if (windows.SelectedItem is ListBoxItem { Tag: string p }) Done(p); };
        Ui.AutomationName(pick, "Find its program");
        bottom.Children.Add(cancel);
        bottom.Children.Add(pick);
        panel.Children.Add(bottom);
        Dialog.Card(this, owner, "Which program is this?", panel);
    }

    private void Browse(bool folder)
    {
        if (folder)
        {
            var d = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a folder" };
            if (d.ShowDialog(this) == true) Done(d.FolderName);
        }
        else
        {
            // shortcuts are given as they are (not followed by the dialog): CleanDeck follows them itself
            var d = new Microsoft.Win32.OpenFileDialog { Title = "Choose a program, shortcut or file", Filter = "Programs and shortcuts|*.exe;*.lnk|All files|*.*", DereferenceLinks = false };
            if (d.ShowDialog(this) == true) Done(d.FileName);
        }
    }

    private void Done(string path)
    {
        _path = path;
        DialogResult = true;
    }

    /// <summary>The file, folder or window's program to look up; null when cancelled.</summary>
    public static string? Ask(Window owner)
    {
        var w = new WhichWindow(owner);
        return w.ShowDialog() == true ? w._path : null;
    }
}
