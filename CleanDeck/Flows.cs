using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using CleanDeck.Services;

namespace CleanDeck;

/// <summary>The jobs with their questions and messages: uninstalling (+ restore point, leftovers), startup, history.</summary>
internal static partial class Flows
{
    // ---------- uninstalling ----------

    /// <summary>
    /// Uninstalls the programs one after another (asks first; a restore point before, if chosen), then looks for what they
    /// left and offers to remove it. Returns true when anything changed.
    /// </summary>
    public static bool Uninstall(Window owner, IReadOnlyList<InstalledProgram> chosen)
    {
        var programs = chosen.Where(p => !p.IsStore || p.Removable).ToList();
        if (programs.Count == 0)
        {
            Dialog.Tell(owner, "Can't be removed", "Windows doesn't let this app be removed: it's part of Windows.");
            return false;
        }
        var many = programs.Count > 1;
        var desktop = programs.Any(p => !p.IsStore);
        var title = many ? $"Uninstall {programs.Count} programs?" : programs[0].UninstallerMissing ? $"Clean up {programs[0].Name}?" : $"Uninstall {programs[0].Name}?";
        var message = many
            ? Text.Bullets(programs.Select(p => p.Name).ToList()) + "\n\n"
            : "";
        message += programs.All(p => p.IsStore)
            ? "Windows removes the app" + (many ? "s" : "") + " and " + (many ? "their" : "its") + " data. They can be installed again from the Microsoft Store."
            : programs.Count(p => !p.IsStore) == 1 && programs.First(p => !p.IsStore).UninstallerMissing && !many
                ? "Its uninstaller isn't there any more. CleanDeck can look for what it left behind and remove that, with its entry in the list."
                : "Each program's own uninstaller runs first" + (many ? ", one after another" : "") + ". Then CleanDeck looks for what " + (many ? "they" : "it") + " left behind, and you choose what to remove.";

        var s = Store.Current;
        var extras = new StackPanel();
        CheckBox? point = null, quiet = null;
        if (desktop)
        {
            point = Ui.Switch("Make a restore point first", s.RestorePoint && Native.IsElevated, _ => { });
            point.ToolTip = "A Windows restore point lets you undo the uninstall from System Restore if something goes wrong.";
            if (!Native.IsElevated)
            {
                point.IsEnabled = false;
                point.ToolTip = "Making a restore point needs CleanDeck to run as administrator.";
            }
            extras.Children.Add(point);
            if (many && programs.Any(p => !string.IsNullOrWhiteSpace(p.QuietUninstallString) || p.Msi))
            {
                quiet = Ui.Switch("Remove quietly where the program allows it", s.QuietWhenSeveral, _ => { });
                quiet.Margin = new Thickness(0, 8, 0, 0);
                quiet.ToolTip = "Programs that have a quiet uninstaller are removed without their questions. The others still show theirs.";
                extras.Children.Add(quiet);
            }
        }
        if (!Dialog.Offer(owner, title, message, programs[0].UninstallerMissing && !many ? "Look for leftovers" : "Uninstall", "Cancel", extras.Children.Count > 0 ? extras : null)) return false;
        var makePoint = point?.IsChecked == true;
        var beQuiet = quiet?.IsChecked == true;
        Store.Update(x =>
        {
            if (point is { IsEnabled: true }) x.RestorePoint = makePoint;
            if (quiet is not null) x.QuietWhenSeveral = beQuiet;
        });

        if (makePoint)
        {
            var label = "CleanDeck: uninstall " + (many ? $"{programs.Count} programs" : programs[0].Name);
            try { Work.Run(owner, "Making a restore point", (_, _) => RestorePoint.Create(label), canCancel: false); }
            catch (Exception e)
            {
                if (e is not RestorePoint.Failed) Log.Write(e, "Restore point");
                if (Dialog.Choose(owner, "No restore point", (e is RestorePoint.Failed ? e.Message : "Windows couldn't make a restore point: " + e.Message) + "\n\nUninstall anyway?", "Uninstall anyway") < 0)
                    return false;
            }
        }

        var results = new List<UninstallResult>();
        var exes = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase); // read before the folder goes
        foreach (var p in programs)
        {
            if (p.UninstallerMissing) { results.Add(new UninstallResult(p, Outcome.NoUninstaller)); continue; }
            try
            {
                results.Add(Work.Run(owner, (p.IsStore ? "Removing " : "Uninstalling ") + p.Name, (pr, ct) =>
                {
                    if (!p.IsStore) exes[p.Id] = Services.Leftovers.ProgramExes(p);
                    return Uninstaller.Run(p, beQuiet && many, pr, ct);
                }));
            }
            catch (OperationCanceledException) { results.Add(new UninstallResult(p, Programs.StillInstalled(p) ? Outcome.StillThere : Outcome.Removed, "CleanDeck stopped waiting.")); }
            catch (Exception e)
            {
                Log.Write(e, "Uninstall " + p.Name);
                results.Add(new UninstallResult(p, Outcome.Failed, e.Message));
            }
        }

        // what they left behind
        var gone = results.Where(r => r.Outcome == Outcome.Removed && !r.Program.IsStore).Select(r => r.Program).ToList();
        var orphans = results.Where(r => r.Outcome == Outcome.NoUninstaller).Select(r => r.Program).ToList();
        if (orphans.Count > 0 && (programs.Count == 1 || Dialog.Offer(owner, "Some uninstallers are missing",
                Text.Bullets(orphans.Select(o => o.Name).ToList()) + "\n\n" + (orphans.Count == 1 ? "Its uninstaller isn't" : "Their uninstallers aren't") + " there any more. Look for what " + (orphans.Count == 1 ? "it" : "they") + " left behind, with " + (orphans.Count == 1 ? "its entry" : "their entries") + " in the list?",
                "Look for leftovers", "Skip")))
            gone.AddRange(orphans);
        else orphans.Clear();

        var lines = results.Select(Line).ToList();
        if (gone.Count > 0) lines.Add(Leftovers(owner, gone, exes));
        Dialog.Tell(owner, results.All(r => r.Outcome == Outcome.Removed) || orphans.Count > 0 && results.All(r => r.Outcome is Outcome.Removed or Outcome.NoUninstaller) ? "Done" : "Finished, with problems",
            string.Join("\n", lines.Where(l => l.Length > 0)), width: 480);
        return true;
    }

    private static string Line(UninstallResult r) => r.Outcome switch
    {
        Outcome.Removed => $"✓  {r.Program.Name} was removed.",
        Outcome.NoUninstaller => "",
        Outcome.StillThere => $"✗  {r.Program.Name} is still installed: its uninstaller was cancelled or didn't finish." + (r.Note is { } n ? " " + n : ""),
        _ => $"✗  {r.Program.Name} couldn't be removed: {r.Note}"
    };

    /// <summary>Looks for what the removed programs left, lets the user choose, removes it (with a backup). Returns a line for the summary.</summary>
    private static string Leftovers(Window owner, List<InstalledProgram> gone, Dictionary<string, List<string>> exes)
    {
        var names = gone.Count == 1 ? gone[0].Name : Text.Count(gone.Count, "program", "programs");
        List<Leftover> found;
        try
        {
            found = Work.Run(owner, "Looking for leftovers", (pr, ct) =>
            {
                pr.Report(new Step(null, "Files, folders, shortcuts and registry…"));
                var ids = gone.Select(g => g.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var installed = Programs.Desktop(system: true).Where(p => !ids.Contains(p.Id)).ToList();
                // what watched installs of these programs added
                var traces = Tracking.List();
                var tracked = Tracking.StillThere(gone.SelectMany(g => Tracking.For(g, traces)).Distinct());
                return Services.Leftovers.Scan(gone, installed, ScanPlaces.Default, Native.FolderSize, ct, tracked, exes);
            });
        }
        catch (OperationCanceledException) { return "The search for leftovers was stopped."; }
        catch (Exception e)
        {
            Log.Write(e, "Scan");
            return "The search for leftovers failed: " + e.Message;
        }
        if (found.Count == 0) return $"Nothing was left behind by {names}.";
        var pick = LeftoversWindow.Ask(owner, names, found);
        if (pick is null || pick.Count == 0) return $"{Text.Count(found.Count, "leftover was", "leftovers were")} found and kept.";
        try
        {
            var result = Work.Run(owner, "Removing leftovers", (pr, ct) => Backup.Remove(names, pick, pr, ct));
            var line = $"{Text.Count(result.Removed, "leftover was", "leftovers were")} removed (kept in History, so {(result.Removed == 1 ? "it" : "they")} can be put back).";
            if (result.Failed.Count > 0) line += $"\n\n{Text.Count(result.Failed.Count, "thing", "things")} couldn't be removed:\n" + Text.Bullets(result.Failed, 6);
            return line;
        }
        catch (OperationCanceledException) { return "Removing leftovers was stopped; what was already removed is in History."; }
    }

    /// <summary>A program's details, with Uninstall; true when it was uninstalled. <paramref name="intro"/> = a line above them.</summary>
    public static bool Details(Window owner, InstalledProgram p, string intro = "")
    {
        var grid = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        void Line(string label, string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            var r = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = Ui.Muted(label, 13, new Thickness(0, 4, 8, 4));
            Grid.SetRow(l, r);
            grid.Children.Add(l);
            var v = new TextBox { Text = value, Style = Ui.S("SelectableText"), FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) };
            Ui.AutomationName(v, label);
            Grid.SetRow(v, r);
            Grid.SetColumn(v, 1);
            grid.Children.Add(v);
        }
        Line("Publisher", p.Publisher);
        Line("Version", p.Version);
        Line("Installed", Text.Date(p.Installed));
        Line("Size", p.Size > 0 ? Text.Size(p.Size) : null);
        Line("For", p.IsStore ? "Your account (Store app)" : p.ForAllUsers ? "Everyone on this PC" : "Just you");
        Line("Folder", p.IsStore ? p.InstallLocation : p.Folder);
        Line("Uninstaller", p.UninstallerMissing ? (p.UninstallString ?? "none") + "  (missing)" : p.UninstallString);
        Line("Quiet", p.QuietUninstallString);
        Line("Registry", p.Key?.Shown);
        Line("Package", p.Package);
        Line("Your note", Memory.Note(Memory.NameKey(p.IsStore ? "store" : "programs", p.Name, p.Publisher)));
        if (!p.IsStore && Tracking.For(p, Tracking.List()).Count > 0) Line("Install", "Watched by CleanDeck: what it added is removed with it.");
        if (!p.Removable) { Dialog.Tell(owner, p.Name, (intro.Length > 0 ? intro + "\n\n" : "") + "Part of Windows: it can't be removed.", grid, 560); return false; }
        return Dialog.Offer(owner, p.Name, intro, p.UninstallerMissing ? "Remove its leftovers…" : "Uninstall…", "Close", grid) && Uninstall(owner, [p]);
    }

    // ---------- startup ----------

    public static bool DeleteStartup(Window owner, IReadOnlyList<StartupItem> items)
    {
        var what = items.Count == 1 ? $"\"{items[0].Name}\"" : Text.Count(items.Count, "entry", "entries");
        if (!Dialog.Confirm(owner, "Delete from the startup list?", $"{what} won't start with Windows any more. The program itself stays installed, and the entry is kept in History so it can be put back.", "Delete"))
            return false;
        try
        {
            var r = Work.Run(owner, "Deleting", (pr, ct) => Backup.Remove("Startup: " + (items.Count == 1 ? items[0].Name : Text.Count(items.Count, "entry", "entries")), items.SelectMany(Services.Startup.ToRemove).ToList(), pr, ct));
            if (r.Failed.Count > 0) Dialog.Tell(owner, "Not everything was deleted", Text.Bullets(r.Failed, 6) + (Native.IsElevated ? "" : "\n\nEntries for all users need CleanDeck to run as administrator."));
            return true;
        }
        catch (OperationCanceledException) { return true; }
    }

    // ---------- history ----------

    public static bool Undo(Window owner, BackupRecord b)
    {
        if (b.Undone) { Dialog.Tell(owner, "Already put back", "This clean-up was put back already."); return false; }
        if (!Dialog.Offer(owner, "Put it back?", $"Everything \"{b.Title}\" removed goes back where it was ({Text.Count(b.Items.Count, "item", "items")}). A removed program itself doesn't come back: only what CleanDeck removed.", "Put back", "Cancel"))
            return false;
        try
        {
            var problems = Work.Run(owner, "Putting back " + b.Title, (pr, ct) => Backup.Undo(b, pr, ct));
            Dialog.Tell(owner, problems.Count == 0 ? "Put back" : "Put back, with problems",
                problems.Count == 0 ? "Everything is back where it was." : Text.Bullets(problems, 6) + (Native.IsElevated ? "" : "\n\nPlaces for all users need CleanDeck to run as administrator."), width: 480);
        }
        catch (OperationCanceledException) { }
        return true;
    }

    public static bool DeleteBackups(Window owner, IReadOnlyList<BackupRecord> chosen)
    {
        var what = chosen.Count == 1 ? $"\"{chosen[0].Title}\"" : Text.Count(chosen.Count, "backup", "backups");
        if (!Dialog.Confirm(owner, "Delete the backup?", $"{what} will be deleted ({Text.Size(chosen.Sum(c => c.Size))}). What it holds can't be put back after that.", "Delete")) return false;
        var failed = new List<string>();
        foreach (var b in chosen)
            try { Backup.Delete(b); }
            catch (Exception e) { Log.Write(e, "Delete backup"); failed.Add(b.Title + ": " + e.Message); }
        if (failed.Count > 0) Dialog.Tell(owner, "Not everything was deleted", Text.Bullets(failed));
        return true;
    }

    public static void BackupDetails(Window owner, BackupRecord b)
    {
        var box = new TextBox
        {
            Text = string.Join("\n", b.Items.Select(i => (i.Kind switch { LeftoverKind.Folder => "Folder   ", LeftoverKind.File => "File     ", LeftoverKind.Key => "Key      ", _ => "Value    " }) + i.Original)),
            IsReadOnly = true, FontFamily = Ui.Mono, FontSize = 12, TextWrapping = TextWrapping.NoWrap, MaxHeight = 360,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(8)
        };
        Ui.AutomationName(box, "Items");
        Dialog.Tell(owner, b.Title, $"{b.When:ddd d MMM yyyy, HH:mm}  ·  {(b.Undone ? "put back" : "removed")}  ·  {Text.Size(b.Size)}", box, 720);
    }

    // ---------- small helpers ----------

    public static string Friendly(Exception e, bool admin) => e switch
    {
        UnauthorizedAccessException or System.Security.SecurityException => "Windows didn't allow it." + (admin && !Native.IsElevated ? " This one needs CleanDeck to run as administrator." : ""),
        _ => e.Message.Split('\n')[0]
    };

    public static void OpenFolder(string folder)
    {
        try { Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true }); }
        catch (Exception e) { Log.Write(e, "Open folder " + folder); }
    }

    /// <summary>Opens Explorer with the file selected (or its folder).</summary>
    public static void ShowFile(string path)
    {
        try
        {
            if (File.Exists(path)) Process.Start(new ProcessStartInfo(DeckUpdates.Admin.Explorer, $"/select,\"{path}\"") { UseShellExecute = true });
            else if (Path.GetDirectoryName(path) is { } dir && Directory.Exists(dir)) OpenFolder(dir);
        }
        catch (Exception e) { Log.Write(e, "Show " + path); }
    }

    /// <summary>Opens Registry Editor at a key (it opens where it was last; that place is set first).</summary>
    public static void ShowKey(string key)
    {
        try
        {
            using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Applets\Regedit"))
                k.SetValue("LastKey", "Computer\\" + key);
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "regedit.exe"), "/m") { UseShellExecute = true });
        }
        catch (Exception e) { Log.Write(e, "Regedit " + key); }
    }

    public static void Copy(string text)
    {
        try { Clipboard.SetText(text); } catch { }
    }
}
