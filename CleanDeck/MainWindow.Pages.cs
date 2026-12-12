using System.IO;
using System.Windows;
using System.Windows.Controls;
using CleanDeck.Services;

namespace CleanDeck;

/// <summary>What each page lists, its buttons and right-click menu.</summary>
internal sealed partial class MainWindow
{
    private Button? _uninstall, _clean, _newFilter, _versionsFilter;

    // ---------- rows ----------

    private static Row ProgramRow(InstalledProgram p, IReadOnlyList<Trace> traces)
    {
        var notes = new List<string>();
        if (p.IsStore && !p.Removable) notes.Add("part of Windows, can't be removed");
        if (p.IsSystem && !p.IsStore) notes.Add("Windows component or update");
        if (p.UninstallerMissing) notes.Add("its uninstaller is missing");
        if (!p.IsStore && !p.ForAllUsers) notes.Add("installed just for you");
        if (!p.IsStore && traces.Count > 0 && Tracking.For(p, traces).Count > 0) notes.Add("install watched");
        var kind = p.IsStore ? "store" : "programs";
        var nameKey = Memory.NameKey(kind, p.Name, p.Publisher);
        var row = new Row
        {
            Item = p, Name = p.Name, Publisher = p.Publisher, Version = p.Version, Date = p.Installed,
            Note = string.Join("  ·  ", notes), Glyph = p.IsStore ? G.Store : G.Program, CanTick = !p.IsStore || p.Removable,
            SeenId = kind + "|" + (p.IsStore ? PackageFamily(p.Package!) : p.Id), NameKey = nameKey, UserNote = Memory.Note(nameKey)
        };
        row.Size = p.Size;
        return row;
    }

    /// <summary>"Name_1.2.3.0_x64__publisherid" → "Name_publisherid" (the same across updates).</summary>
    private static string PackageFamily(string fullName)
    {
        var parts = fullName.Split('_');
        return parts.Length >= 2 ? parts[0] + "_" + parts[^1] : fullName;
    }

    private Row StartupRow(StartupItem s)
    {
        var row = new Row
        {
            Item = s, Name = s.Name, Note = s.Description.Length > 0 && !s.Description.Equals(s.Name, StringComparison.OrdinalIgnoreCase) ? s.Description : "",
            Publisher = s.Publisher, Where = s.Where, Command = s.Command, Glyph = s.IsTask ? G.Task : G.Startup,
            SeenId = "startup|" + s.Source + "|" + s.Id, NameKey = "startup|" + Leftovers.Norm(s.Name)
        };
        row.UserNote = Memory.Note(row.NameKey);
        row.SetOn(s.Enabled);
        row.Switch = SwitchStartup;
        return row;
    }

    private Row ServiceRow(ServiceItem s)
    {
        var row = new Row
        {
            Item = s, Name = s.DisplayName, Note = s.Description.Length > 0 ? s.Description : s.Name, Publisher = s.Publisher,
            Where = s.StartText, Status = s.StateText, Command = s.Command, Glyph = G.Service,
            SeenId = "services|" + s.Name, NameKey = "services|" + Leftovers.Norm(s.Name)
        };
        row.UserNote = Memory.Note(row.NameKey);
        row.SetOn(s.Automatic);
        row.Switch = SwitchService;
        return row;
    }

    private static Row JunkRow(JunkFound f)
    {
        var admin = f.Kind.Admin && !Native.IsElevated;
        var row = new Row
        {
            Item = f, Name = f.Kind.Name, Note = f.Kind.About, Glyph = G.Clean, CanTick = !admin && f.Size > 0,
            Status = admin ? "needs admin rights" : f.Kind.Way == JunkWay.EmptyRecycleBin ? (f.Size > 0 ? "" : "empty") : f.Files.Count == 0 ? "nothing" : Text.Count(f.Files.Count, "file", "files"),
            Where = string.Join("; ", f.Kind.Places.Select(p => p.Folder).Distinct().Take(3)) + (f.Kind.Places.Count > 3 ? "; …" : "")
        };
        row.Size = f.Size;
        row.Ticked = f.Kind.Ticked && row.CanTick;
        return row;
    }

    private static Row BackupRow(BackupRecord b)
    {
        var files = b.Items.Count(i => i.Kind is LeftoverKind.Folder or LeftoverKind.File);
        var reg = b.Items.Count - files;
        var parts = new List<string>();
        if (files > 0) parts.Add(Text.Count(files, "file or folder", "files and folders"));
        if (reg > 0) parts.Add(Text.Count(reg, "registry entry", "registry entries"));
        var row = new Row
        {
            Item = b, Name = b.Title, Note = string.Join(", ", parts), Date = b.When, Glyph = G.History, CanTick = !b.Undone,
            Status = b.Undone ? "Put back" : "Removed (can be put back)"
        };
        row.Size = b.Size;
        return row;
    }

    // ---------- buttons above the list ----------

    private void BuildActions()
    {
        _actions.Children.Clear();
        _uninstall = null;
        _clean = null;
        _newFilter = null;
        _versionsFilter = null;
        switch (_page)
        {
            case "programs":
            case "store":
                _uninstall = Ui.Button(G.Delete, "Uninstall", UninstallChosen, "AccentButton", "Uninstall the ticked programs, or the selected one (Del)");
                _actions.Children.Add(_uninstall);
                _actions.Children.Add(Spaced(Ui.Button(G.Close, "Untick all", () => { foreach (var r in _rows) r.Ticked = false; })));
                AddNewFilter();
                if (_page == "programs")
                {
                    _versionsFilter = Spaced(Ui.Button(G.Versions, "Several versions", () => { _onlyVersions = !_onlyVersions; _onlyNew = false; FilterLooks(); ShowRows(); }, null,
                        "Show only programs installed in more than one version, with advice on which can go"));
                    _versionsFilter.Visibility = Visibility.Collapsed;
                    _actions.Children.Add(_versionsFilter);
                }
                _actions.Children.Add(Spaced(MoreButton()));
                _hint.Text = _page == "programs"
                    ? "Tick several to remove them in one go. Afterwards CleanDeck finds what they left behind."
                    : "Store and built-in apps of your account. Windows removes their data with them.";
                break;
            case "startup":
                _actions.Children.Add(Ui.Button(G.Delete, "Delete", DeleteStartup, null, "Take the selected entries out of the startup list (kept in History) (Del)"));
                _actions.Children.Add(Spaced(Ui.Button(G.Folder, "Open file location", () => { if (_list.SelectedItem is Row { StartupItem.Exe: { } exe }) Flows.ShowFile(exe); })));
                AddNewFilter();
                _hint.Text = "Switch off what doesn't need to start with Windows. Task Manager shows the same switches.";
                break;
            case "services":
                _actions.Children.Add(Ui.Button(G.Stop, "Stop", () => ServiceNow(false), null, "Stop the selected service now"));
                _actions.Children.Add(Spaced(Ui.Button(G.Play, "Start", () => ServiceNow(true), null, "Start the selected service now")));
                _actions.Children.Add(Spaced(Ui.Button(G.Folder, "Open file location", () => { if (_list.SelectedItem is Row { Service.File: { } f }) Flows.ShowFile(f); })));
                AddNewFilter();
                _hint.Text = "Off = Manual: it still starts when its program asks for it. Disabled is in the right-click menu.";
                break;
            case "cleanup":
                _clean = Ui.Button(G.Clean, "Clean", CleanChosen, "AccentButton", "Clean the ticked kinds of junk");
                _actions.Children.Add(_clean);
                _actions.Children.Add(Spaced(Ui.Button(G.Search, "Find old leftovers…", () => { if (Flows.OldLeftovers(this)) Load(); }, null,
                    "Look for folders and settings of programs removed long ago")));
                _hint.Text = "Junk is deleted for good; old installers go to the Recycle Bin.";
                break;
            default:
                _actions.Children.Add(Ui.Button(G.Undo, "Put back", UndoChosen, "AccentButton", "Put back everything this clean-up removed"));
                _actions.Children.Add(Spaced(Ui.Button(G.Delete, "Delete backup", DeleteBackup, null, "Delete the backup (what it holds can't be put back then)")));
                _actions.Children.Add(Spaced(Ui.Button(G.Folder, "Open folder", () => { if (_list.SelectedItem is Row { Backup: { } b }) Flows.OpenFolder(b.Folder); })));
                _hint.Text = "Everything CleanDeck removes is kept here first.";
                break;
        }
    }

    private static Button Spaced(Button b)
    {
        b.Margin = new Thickness(8, 0, 0, 0);
        return b;
    }

    private static void SetText(Button? b, string text)
    {
        if (b?.Content is StackPanel { Children.Count: > 1 } p && p.Children[1] is TextBlock t) t.Text = text;
    }

    private void UpdateUninstallButton(int ticked) => SetText(_uninstall, ticked > 0 ? $"Uninstall {ticked}" : "Uninstall");

    /// <summary>"New (3)": shows only what appeared since CleanDeck was last opened (hidden while there's nothing new).</summary>
    private void AddNewFilter()
    {
        _newFilter = Spaced(Ui.Button(G.New, "New", () => { _onlyNew = !_onlyNew; _onlyVersions = false; FilterLooks(); ShowRows(); }, null,
            "Show only what's new since you last opened CleanDeck"));
        _newFilter.Visibility = Visibility.Collapsed;
        _actions.Children.Add(_newFilter);
    }

    /// <summary>The filter buttons: shown when they'd show something, lit when on.</summary>
    private void FilterLooks()
    {
        var fresh = _rows.Count(r => r.IsNew);
        if (_newFilter is not null)
        {
            _newFilter.Visibility = fresh > 0 ? Visibility.Visible : Visibility.Collapsed;
            SetText(_newFilter, $"New ({fresh})");
            Lit(_newFilter, _onlyNew);
        }
        if (_versionsFilter is not null)
        {
            _versionsFilter.Visibility = _rows.Any(r => r.Versions is not null) ? Visibility.Visible : Visibility.Collapsed;
            Lit(_versionsFilter, _onlyVersions);
        }
    }

    /// <summary>A filter button lit (accent) while on; off = the theme's normal button.</summary>
    private static void Lit(Button b, bool on)
    {
        if (on) b.Style = Ui.S("AccentButton");
        else b.ClearValue(StyleProperty);
    }

    /// <summary>More ▾: which program is this, watch an install, export.</summary>
    private Button MoreButton()
    {
        Button? more = null;
        more = Ui.Button(G.More, "More", () =>
        {
            var menu = new ContextMenu { PlacementTarget = more, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            menu.Items.Add(Ui.Item("Which program is this?…", WhichAsk, G.Search));
            if (_page == "programs") menu.Items.Add(Ui.Item("Watch an install…", () => { if (Flows.WatchInstall(this)) Load(); }, G.Watch));
            menu.Items.Add(new Separator());
            menu.Items.Add(Ui.Item("Export this list…", () => Flows.Export(this, _page == "store" ? "Store apps" : "Programs", _rows), G.Export));
            menu.IsOpen = true;
        }, null, "Which program is this, watch an install, export the list");
        return more;
    }

    private void WhichAsk()
    {
        if (WhichWindow.Ask(this) is { } path) WhichNow(path);
    }

    /// <summary>Finds and shows the program a file, folder or window belongs to.</summary>
    private void WhichNow(string path)
    {
        if (Flows.Which(this, path)) Load();
    }

    private void UpdateCleanButton(int ticked) => SetText(_clean, ticked > 0 ? $"Clean {ticked}" : "Clean");

    // ---------- actions ----------

    /// <summary>The ticked programs, or else the selected ones.</summary>
    private List<InstalledProgram> Chosen()
    {
        var rows = Ticked();
        if (rows.Count == 0) rows = Selected();
        return rows.Select(r => r.Program).OfType<InstalledProgram>().ToList();
    }

    private void UninstallChosen()
    {
        var chosen = Chosen();
        if (chosen.Count == 0)
        {
            Dialog.Tell(this, "Nothing chosen", "Tick the programs to remove, or select one in the list.");
            return;
        }
        if (Flows.Uninstall(this, chosen)) Load();
    }

    private bool SwitchStartup(Row row, bool on)
    {
        if (row.StartupItem is not { } item) return false;
        try
        {
            Services.Startup.SetEnabled(item, on);
            Dispatcher.BeginInvoke(() => { _count.Text = CountText(); UpdateStatus(); });
            return true;
        }
        catch (Exception e)
        {
            Log.Write(e, "Switch " + item.Name);
            Dispatcher.BeginInvoke(() => Dialog.Tell(this, "Couldn't change it", Flows.Friendly(e, item.ForAllUsers || item.IsTask)));
            return false;
        }
    }

    private bool SwitchService(Row row, bool on)
    {
        if (row.Service is not { } s) return false;
        var start = on ? 2 : 3;
        if (!Flows.SetServiceStart(this, s, start)) return false;
        Apply(row, s with { Start = start });
        return true;
    }

    /// <summary>Shows a service's new state in its row.</summary>
    private void Apply(Row row, ServiceItem s)
    {
        row.Item = s;
        row.Where = s.StartText;
        row.Status = s.StateText;
        row.SetOn(s.Automatic);
        Dispatcher.BeginInvoke(() => { _count.Text = CountText(); UpdateStatus(); });
    }

    private void SetServiceStart(Row row, int start)
    {
        if (row.Service is not { } s || !Flows.SetServiceStart(this, s, start)) return;
        Apply(row, s with { Start = start, Delayed = start == 2 && s.Delayed });
        // the switch shows the new state too
        ShowRows();
    }

    private void ServiceNow(bool start)
    {
        if (_list.SelectedItem is not Row { Service: { } s } row) { Dialog.Tell(this, "Nothing chosen", "Select a service in the list."); return; }
        Flows.ServiceNow(this, s, start);
        Apply(row, s with { State = WinServices.StateOf(s.Name) });
    }

    private void CleanChosen()
    {
        var chosen = Ticked().Select(r => r.Junk).OfType<JunkFound>().ToList();
        if (chosen.Count == 0) { Dialog.Tell(this, "Nothing ticked", "Tick the kinds of junk to clean."); return; }
        if (Flows.CleanJunk(this, chosen)) Load();
    }

    private void DeleteStartup()
    {
        var items = Selected().Select(r => r.StartupItem).OfType<StartupItem>().ToList();
        if (items.Count == 0) return;
        if (items.All(i => i.IsTask))
        {
            Dialog.Tell(this, "Tasks are only switched off", "CleanDeck doesn't delete scheduled tasks (their program may need them). Switch it off instead.");
            return;
        }
        if (Flows.DeleteStartup(this, items.Where(i => !i.IsTask).ToList())) Load();
    }

    private void UndoChosen()
    {
        if (_list.SelectedItem is not Row { Backup: { } b }) { Dialog.Tell(this, "Nothing chosen", "Select a clean-up in the list."); return; }
        if (Flows.Undo(this, b)) Load();
    }

    private void DeleteBackup()
    {
        var chosen = Selected().Select(r => r.Backup).OfType<BackupRecord>().ToList();
        if (chosen.Count == 0) return;
        if (Flows.DeleteBackups(this, chosen)) Load();
    }

    private void DeleteKey()
    {
        switch (_page)
        {
            case "programs" or "store": UninstallChosen(); break;
            case "startup": DeleteStartup(); break;
            case "history": DeleteBackup(); break;
        }
    }

    /// <summary>Double-click / Enter: a program's details, a startup item's file, a backup's contents.</summary>
    private void Open(Row r)
    {
        if (r.Program is { } p)
        {
            if (Flows.Details(this, p)) Load();
        }
        else if (r.StartupItem is { Exe: { } exe }) Flows.ShowFile(exe);
        else if (r.Service is { File: { } file }) Flows.ShowFile(file);
        else if (r.Junk is { } j && j.Kind.Places.FirstOrDefault(p => Directory.Exists(p.Folder)) is { } place) Flows.OpenFolder(place.Folder);
        else if (r.Backup is { } b) Flows.BackupDetails(this, b);
    }

    private ContextMenu? RowMenu()
    {
        var rows = Selected();
        if (rows.Count == 0) return null;
        var one = rows.Count == 1 ? rows[0] : null;
        var menu = new ContextMenu();
        switch (_page)
        {
            case "programs":
            case "store":
            {
                var p = one?.Program;
                menu.Items.Add(Ui.Item(rows.Count > 1 ? $"Uninstall {rows.Count}" : p?.UninstallerMissing == true ? "Remove its leftovers…" : "Uninstall…",
                    () => { if (Flows.Uninstall(this, rows.Select(r => r.Program).OfType<InstalledProgram>().ToList())) Load(); }, G.Delete, "Del",
                    rows.Any(r => r.CanTick)));
                if (p is not null)
                {
                    menu.Items.Add(Ui.Item("Details", () => Open(one!), G.Info, "Enter"));
                    menu.Items.Add(new Separator());
                    menu.Items.Add(Ui.Item(one!.UserNote.Length > 0 ? "Edit your note…" : "Add a note…", () => Flows.EditNote(this, one), G.Note));
                    menu.Items.Add(new Separator());
                    var folder = p.IsStore ? p.InstallLocation : p.Folder;
                    menu.Items.Add(Ui.Item("Open its folder", () => Flows.OpenFolder(folder!), G.Folder, enabled: folder is not null && Directory.Exists(folder)));
                    if (p.Key is { } key) menu.Items.Add(Ui.Item("Show in Registry Editor", () => Flows.ShowKey(key.Shown), G.Registry));
                }
                menu.Items.Add(Ui.Item(rows.Count > 1 ? "Tick these" : "Tick it", () => { foreach (var r in rows) r.Ticked = true; }, G.Check));
                menu.Items.Add(Ui.Item("Copy name", () => Flows.Copy(string.Join(Environment.NewLine, rows.Select(r => r.Name))), G.Copy));
                break;
            }
            case "startup":
            {
                var s = one?.StartupItem;
                if (s is not null)
                {
                    menu.Items.Add(Ui.Item(one!.On ? "Turn off" : "Turn on", () => one.On = !one.On, G.Startup));
                    menu.Items.Add(Ui.Item("Open file location", () => Flows.ShowFile(s.Exe!), G.Folder, enabled: s.Exe is not null && File.Exists(s.Exe)));
                    if (!s.IsTask && s.Source is StartupSource.RunUser or StartupSource.RunAll or StartupSource.RunAll32)
                        menu.Items.Add(Ui.Item("Show in Registry Editor", () => Flows.ShowKey(Services.Startup.ToRemove(s)[0].Reg!.Shown), G.Registry));
                    menu.Items.Add(new Separator());
                }
                menu.Items.Add(Ui.Item("Delete from the startup list", DeleteStartup, G.Delete, "Del", rows.Any(r => r.StartupItem is { IsTask: false })));
                if (one is not null) menu.Items.Add(Ui.Item(one.UserNote.Length > 0 ? "Edit your note…" : "Add a note…", () => Flows.EditNote(this, one), G.Note));
                menu.Items.Add(Ui.Item("Copy command", () => Flows.Copy(string.Join(Environment.NewLine, rows.Select(r => r.Command))), G.Copy));
                break;
            }
            case "services":
            {
                if (one?.Service is not { } sv) return null;
                foreach (var (start, label) in new[] { (2, "Automatic"), (3, "Manual (starts when needed)"), (4, "Disabled") })
                {
                    var item = Ui.Item(label, () => SetServiceStart(one, start), sv.Start == start ? G.Check : null);
                    menu.Items.Add(item);
                }
                if (WinServices.Before(sv) is { } before && before != sv.Start)
                    menu.Items.Add(Ui.Item($"Back to how it was ({ServiceItem.StartName(before)})", () => SetServiceStart(one, before), G.Undo));
                menu.Items.Add(new Separator());
                menu.Items.Add(Ui.Item("Stop now", () => ServiceNow(false), G.Stop, enabled: sv.Running));
                menu.Items.Add(Ui.Item("Start now", () => ServiceNow(true), G.Play, enabled: !sv.Running && sv.Start != 4));
                menu.Items.Add(new Separator());
                menu.Items.Add(Ui.Item("Open file location", () => Flows.ShowFile(sv.File!), G.Folder, enabled: sv.File is not null && File.Exists(sv.File)));
                menu.Items.Add(Ui.Item("Show in Registry Editor", () => Flows.ShowKey(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\" + sv.Name), G.Registry));
                menu.Items.Add(Ui.Item(one.UserNote.Length > 0 ? "Edit your note…" : "Add a note…", () => Flows.EditNote(this, one), G.Note));
                menu.Items.Add(Ui.Item("Copy name", () => Flows.Copy(sv.Name), G.Copy));
                break;
            }
            case "cleanup":
            {
                if (one?.Junk is not { } j) return null;
                foreach (var place in j.Kind.Places.Select(p => p.Folder).Distinct().Where(Directory.Exists).Take(8))
                    menu.Items.Add(Ui.Item("Open " + place, () => Flows.OpenFolder(place), G.Folder));
                if (menu.Items.Count == 0) return null;
                break;
            }
            default:
                if (one?.Backup is { } b)
                {
                    menu.Items.Add(Ui.Item("What it holds", () => Flows.BackupDetails(this, b), G.Info, "Enter"));
                    menu.Items.Add(Ui.Item("Put back", UndoChosen, G.Undo, enabled: !b.Undone));
                    menu.Items.Add(Ui.Item("Open folder", () => Flows.OpenFolder(b.Folder), G.Folder));
                    menu.Items.Add(new Separator());
                }
                menu.Items.Add(Ui.Item("Delete backup", DeleteBackup, G.Delete, "Del"));
                break;
        }
        return menu;
    }
}
