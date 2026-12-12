using System.IO;
using System.Windows;
using System.Windows.Controls;
using CleanDeck.Services;

namespace CleanDeck;

/// <summary>
/// "X left these behind": files and folders, then registry entries, each with a tick (sure ones ticked, "maybe" ones not),
/// why it was found, its size and a button to look at it.
/// </summary>
internal sealed class LeftoversWindow : Window
{
    /// <summary>What the window says and its buttons (the uninstall's leftovers by default).</summary>
    internal sealed record Options(string Heading, string Intro, string Action = "Remove", bool Danger = true, string Keep = "Keep everything", string? IgnoreOthers = null);

    private List<Leftover>? _result;
    private bool _ignore;

    private LeftoversWindow(Window owner, Options o, IReadOnlyList<Leftover> found)
    {
        var panel = new StackPanel { Width = 760 };
        panel.Children.Add(Ui.Heading(o.Heading));
        panel.Children.Add(Ui.Muted(o.Intro, 12.5, new Thickness(0, 6, 0, 10)));
        var boxes = new List<(CheckBox Box, Leftover Item)>();
        var list = new StackPanel();
        var ok = new Button { IsDefault = true, MinWidth = 110, Style = Ui.S(o.Danger ? "DangerFillButton" : "AccentButton") };
        void Count()
        {
            var n = boxes.Count(b => b.Box.IsChecked == true);
            ok.Content = n == 0 ? o.Action : $"{o.Action} {n}";
            ok.IsEnabled = n > 0;
        }
        void Section(string title, IEnumerable<Leftover> items)
        {
            var some = items.ToList();
            if (some.Count == 0) return;
            list.Children.Add(Ui.Label(title, list.Children.Count == 0 ? 2 : 14));
            foreach (var item in some)
            {
                var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
                var look = Ui.IconButton(item.IsRegistry ? G.Registry : G.Folder, "Look at it", () =>
                {
                    if (item.IsRegistry) Flows.ShowKey(item.Reg!.Shown);
                    else Flows.ShowFile(item.Path);
                }, 13, item.IsRegistry ? "Show in Registry Editor" : "Show in File Explorer");
                look.Width = 30;
                look.Height = 28;
                DockPanel.SetDock(look, Dock.Right);
                row.Children.Add(look);
                var words = new StackPanel();
                words.Children.Add(new TextBlock { Text = item.Shown, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = item.Shown });
                var detail = item.Why + (item.Size > 0 ? "  ·  " + Text.Size(item.Size) : "") + (item.Sure ? "" : "  ·  maybe");
                var note = Ui.Muted(detail, 11.5);
                if (!item.Sure) note.Foreground = Ui.R("Warn");
                words.Children.Add(note);
                var box = new CheckBox { Content = words, IsChecked = item.Sure, VerticalContentAlignment = VerticalAlignment.Center };
                Ui.AutomationName(box, item.Shown);
                box.Checked += (_, _) => Count();
                box.Unchecked += (_, _) => Count();
                boxes.Add((box, item));
                row.Children.Add(box);
                list.Children.Add(row);
            }
        }
        Section("Files and folders", found.Where(f => !f.IsRegistry));
        Section("Registry", found.Where(f => f.IsRegistry));
        panel.Children.Add(new ScrollViewer { Content = list, MaxHeight = Math.Max(240, SystemParameters.WorkArea.Height - (o.IgnoreOthers is null ? 380 : 420)), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 8, 0) });

        var size = found.Where(f => !f.IsRegistry).Sum(f => f.Size);
        var totals = Ui.Muted($"{Text.Count(found.Count(f => !f.IsRegistry), "file or folder", "files and folders")}{(size > 0 ? " (" + Text.Size(size) + ")" : "")}, {Text.Count(found.Count(f => f.IsRegistry), "registry entry", "registry entries")}", 12, new Thickness(0, 10, 0, 0));
        panel.Children.Add(totals);
        CheckBox? ignore = null;
        if (o.IgnoreOthers is not null)
        {
            ignore = Ui.Switch(o.IgnoreOthers, false, _ => { });
            ignore.Margin = new Thickness(0, 12, 0, 0);
            panel.Children.Add(ignore);
        }

        var buttons = new DockPanel { Margin = new Thickness(0, 18, 0, 0) };
        var all = new Button { Content = "Tick all", Margin = new Thickness(0, 0, 8, 0) };
        all.Click += (_, _) => { foreach (var b in boxes) b.Box.IsChecked = true; };
        var none = new Button { Content = "Tick none" };
        none.Click += (_, _) => { foreach (var b in boxes) b.Box.IsChecked = false; };
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        left.Children.Add(all);
        left.Children.Add(none);
        DockPanel.SetDock(left, Dock.Left);
        buttons.Children.Add(left);
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var keep = new Button { Content = o.Keep, IsCancel = true, MinWidth = 120, Margin = new Thickness(0, 0, 8, 0) };
        Ui.AutomationName(ok, o.Action);
        ok.Click += (_, _) =>
        {
            _result = boxes.Where(b => b.Box.IsChecked == true).Select(b => b.Item).ToList();
            _ignore = ignore?.IsChecked == true;
            DialogResult = true;
        };
        right.Children.Add(keep);
        right.Children.Add(ok);
        buttons.Children.Add(right);
        panel.Children.Add(buttons);
        Count();
        Dialog.Card(this, owner, "Leftovers", panel);
        Loaded += (_, _) => ok.Focus();
    }

    /// <summary>Lets the user choose which leftovers to remove; null when they keep everything.</summary>
    public static List<Leftover>? Ask(Window owner, string names, IReadOnlyList<Leftover> found) =>
        Ask(owner, new Options($"{names} left {(found.Count == 1 ? "this" : "these")} behind",
            "Ticked ones surely belong to it. Unticked ones only look like they do: tick them only if you know they're its own. " +
            "Everything removed is kept in History first, so it can be put back."), found).Picked;

    /// <summary>Lets the user tick; Picked = null when they closed it, IgnoreOthers = the "don't offer again" switch.</summary>
    public static (List<Leftover>? Picked, bool IgnoreOthers) Ask(Window owner, Options o, IReadOnlyList<Leftover> found)
    {
        var w = new LeftoversWindow(owner, o, found);
        return w.ShowDialog() == true ? (w._result, w._ignore) : (null, false);
    }
}
