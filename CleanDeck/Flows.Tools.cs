using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using CleanDeck.Services;

namespace CleanDeck;

/// <summary>The tools: which program is this, watching an install, exporting the list, notes, junk, old leftovers, services.</summary>
internal static partial class Flows
{
    // ---------- which program is this? ----------

    /// <summary>Finds the program a file, shortcut, folder or window's program belongs to and shows it (with Uninstall). True when it was uninstalled.</summary>
    public static bool Which(Window owner, string path)
    {
        List<InstalledProgram> matches;
        try
        {
            matches = Work.Run(owner, "Looking for its program", (_, _) =>
            {
                var all = Programs.Desktop(system: true);
                try { all.AddRange(StoreApps.List(system: true)); } catch (Exception e) { Log.Write(e, "Store apps"); }
                return Owner.Find(path, all);
            });
        }
        catch (OperationCanceledException) { return false; }
        var name = Path.GetFileName(path.TrimEnd('\\'));
        if (matches.Count == 0)
        {
            Dialog.Tell(owner, "No installed program owns it",
                $"\"{name}\" isn't part of any program in the list. It may be a portable program (one that's never installed), part of Windows, " +
                "or something left behind by a program removed earlier: Clean up › Find old leftovers looks for those.", width: 460);
            return false;
        }
        var p = matches[0];
        var intro = matches.Count > 1 && Directory.Exists(Owner.Resolve(path))
            ? $"\"{name}\" holds {Text.Count(matches.Count, "program", "programs")}. The closest one:"
            : $"\"{name}\" belongs to this program.";
        return Details(owner, p, intro);
    }

    // ---------- watching an install ----------

    /// <summary>Snapshot, install, snapshot again, remember what the install added. True when something was remembered.</summary>
    public static bool WatchInstall(Window owner)
    {
        if (!Dialog.Offer(owner, "Watch an install",
                "CleanDeck notes your programs' folders, shortcuts and settings now, and again when the install is finished. " +
                "What the install added is remembered, so when you uninstall that program later, all of it goes.\n\n" +
                "Other programs' changes meanwhile would be seen too: you can untick those at the end.", "Start", "Cancel"))
            return false;
        Snapshot before;
        try { before = Work.Run(owner, "Noting what's there now", (_, ct) => Tracking.Take(ScanPlaces.Default, Programs.DefaultRoots, ct)); }
        catch (OperationCanceledException) { return false; }

        while (true)
        {
            var pick = Dialog.Choose(owner, "Now install the program",
                "Run its installer and let it finish (start the program once if you like). Then come back and press \"It's installed\".",
                "Run an installer…", "It's installed");
            if (pick < 0) return false;
            if (pick == 1) break;
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Choose the installer", Filter = "Installers|*.exe;*.msi;*.msix;*.msixbundle;*.appx|All files|*.*" };
            if (dialog.ShowDialog(owner) != true) continue;
            try { Process.Start(new ProcessStartInfo(dialog.FileName) { UseShellExecute = true }); }
            catch (Win32Exception e) when (Native.Declined(e)) { }
            catch (Exception e) { Dialog.Tell(owner, "It didn't start", e.Message); }
        }

        List<Leftover> added;
        List<RegPlace> entries;
        try
        {
            (added, entries) = Work.Run(owner, "Seeing what changed", (_, ct) => Tracking.Compare(before, Tracking.Take(ScanPlaces.Default, Programs.DefaultRoots, ct)));
        }
        catch (OperationCanceledException) { return false; }
        if (added.Count == 0 && entries.Count == 0)
        {
            Dialog.Tell(owner, "Nothing changed", "CleanDeck saw nothing new. Was the install finished?");
            return false;
        }
        var programs = entries.Select(e =>
        {
            using var k = e.Open();
            return (Name: k?.GetValue("DisplayName") as string ?? e.Name, Publisher: k?.GetValue("Publisher") as string ?? "");
        }).ToList();
        var title = programs.Count > 0 ? string.Join(", ", programs.Select(x => x.Name)) : Dialog.Ask(owner, "What did you install?", "No new program appeared in Windows' list. Give it a name so you can find it later.", "", "OK");
        if (title is null) return false;
        if (added.Count == 0)
        {
            Tracking.Save(title, [], entries, programs.Select(x => Memory.NameKey("programs", x.Name, x.Publisher)).ToList());
            Dialog.Tell(owner, "Remembered", $"{title} added only its entry in the list of programs.");
            return true;
        }
        var (picked, _) = LeftoversWindow.Ask(owner, new LeftoversWindow.Options($"Installing {title} added these",
            "Untick anything that isn't the program's (another program may have changed something meanwhile). The ticked ones are " +
            "offered when you uninstall it.", "Remember", Danger: false, Keep: "Forget it"), added);
        if (picked is null) return false;
        Tracking.Save(title, picked, entries, programs.Select(x => Memory.NameKey("programs", x.Name, x.Publisher)).ToList());
        Dialog.Tell(owner, "Remembered", $"When you uninstall {title}, CleanDeck offers {Text.Count(picked.Count, "thing", "things")} its install added with the other leftovers.");
        return true;
    }

    // ---------- export ----------

    /// <summary>Saves the list (.txt to read, .csv for a spreadsheet).</summary>
    public static void Export(Window owner, string what, IReadOnlyList<Row> rows)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Export the list",
            FileName = $"{what} on {Environment.MachineName} {DateTime.Now:yyyy-MM-dd}",
            Filter = "Text file (*.txt)|*.txt|Spreadsheet (*.csv)|*.csv",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        };
        if (dialog.ShowDialog(owner) != true) return;
        var sorted = rows.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var sb = new StringBuilder();
        if (dialog.FileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
        {
            sb.AppendLine("Name,Version,Publisher,Installed,Size (MB),For,Note");
            foreach (var r in sorted)
                sb.AppendLine(string.Join(",", new[]
                {
                    r.Name, r.Version, r.Publisher, r.Date?.ToString("yyyy-MM-dd") ?? "", r.Size > 0 ? (r.Size / 1048576.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) : "",
                    r.Program is { IsStore: true } ? "Store app" : r.Program?.ForAllUsers == true ? "Everyone" : "Just you", r.UserNote
                }.Select(Csv)));
        }
        else
        {
            sb.AppendLine($"{what} on {Environment.MachineName}, {DateTime.Now:d MMM yyyy} ({sorted.Count})");
            sb.AppendLine();
            foreach (var r in sorted)
            {
                sb.AppendLine(r.Name + (r.Version.Length > 0 && !r.Name.Contains(r.Version) ? "  " + r.Version : "") + (r.Publisher.Length > 0 ? "  ·  " + r.Publisher : ""));
                if (r.UserNote.Length > 0) sb.AppendLine("    Note: " + r.UserNote);
            }
        }
        try
        {
            File.WriteAllText(dialog.FileName, sb.ToString(), new UTF8Encoding(true));
            if (Dialog.Offer(owner, "Exported", $"{Text.Count(sorted.Count, "line", "lines")} saved to {dialog.FileName}", "Show it", "Close")) ShowFile(dialog.FileName);
        }
        catch (Exception e) { Dialog.Tell(owner, "Couldn't save it", e.Message); }
    }

    private static string Csv(string s) => s.IndexOfAny([',', '"', '\n']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

    // ---------- notes ----------

    public static void EditNote(Window owner, Row row)
    {
        var text = Dialog.Ask(owner, "Your note", $"A note about {row.Name}, for later (\"needed for FL Studio\", \"came with the Alienware drivers\"). Empty removes it.", row.UserNote, "Save", allowEmpty: true);
        if (text is null) return;
        Memory.SetNote(row.NameKey, text);
        row.UserNote = text;
    }

    // ---------- junk ----------

    /// <summary>Cleans the ticked kinds of junk. True when anything was cleaned.</summary>
    public static bool CleanJunk(Window owner, IReadOnlyList<JunkFound> chosen)
    {
        var size = chosen.Sum(c => c.Size);
        var recycle = chosen.Any(c => c.Kind.Way == JunkWay.RecycleBin);
        if (!Dialog.Confirm(owner, $"Clean {Text.Size(size)}?",
                Text.Bullets(chosen.Select(c => $"{c.Kind.Name}: {Text.Size(c.Size)}").ToList()) + "\n\n" +
                "Junk is deleted for good, not kept in History" + (recycle ? " (old installers go to the Recycle Bin)" : "") + ". Files in use are skipped.", "Clean"))
            return false;
        long freed = 0;
        var skipped = 0;
        try
        {
            Work.Run(owner, "Cleaning", (pr, ct) =>
            {
                foreach (var c in chosen)
                {
                    pr.Report(new Step(null, c.Kind.Name));
                    var r = Junk.Clean(c, pr, ct);
                    freed += r.Freed;
                    skipped += r.Skipped;
                }
            });
        }
        catch (OperationCanceledException) { }
        Dialog.Tell(owner, "Cleaned", $"{Text.Size(freed)} freed." + (skipped > 0 ? $" {Text.Count(skipped, "file was", "files were")} in use and left alone." : ""));
        return true;
    }

    // ---------- leftovers of programs removed earlier ----------

    public const int OldDays = 60;

    /// <summary>Looks for leftovers of programs removed long ago and offers them (all unticked but dead Start menu shortcuts). True when anything changed.</summary>
    public static bool OldLeftovers(Window owner)
    {
        List<Leftover> found;
        try
        {
            found = Work.Run(owner, "Looking for old leftovers", (pr, ct) =>
            {
                pr.Report(new Step(null, "What's installed and running…"));
                var installed = Programs.Desktop(system: true);
                try { installed.AddRange(StoreApps.List(system: true)); } catch (Exception e) { Log.Write(e, "Store apps"); }
                var inUse = Native.RunningPrograms();
                try { inUse.AddRange(Services.Startup.List(windowsTasks: true).Select(s => s.Exe).OfType<string>()); } catch (Exception e) { Log.Write(e, "Startup"); }
                try { inUse.AddRange(WinServices.List(windows: true).Select(s => s.File).OfType<string>()); } catch (Exception e) { Log.Write(e, "Services"); }
                var ignored = Memory.Read(r => new HashSet<string>(r.Ignored, StringComparer.OrdinalIgnoreCase));
                return Services.Leftovers.Old(installed, inUse, ScanPlaces.Default, ignored, OldDays, pr, ct);
            });
        }
        catch (OperationCanceledException) { return false; }
        if (found.Count == 0)
        {
            Dialog.Tell(owner, "Nothing old was found", "Everything in the places CleanDeck looks belongs to something installed, or was used in the last two months.");
            return false;
        }
        var (picked, ignore) = LeftoversWindow.Ask(owner, new LeftoversWindow.Options("Leftovers of programs removed earlier",
            $"Nothing installed or running uses these, and they haven't changed for {OldDays / 30} months. Only dead Start menu shortcuts are ticked: " +
            "look at the others before ticking them (they may be a portable program's, a game's saves or your own files). Everything removed is kept in History.",
            IgnoreOthers: "Don't offer the unticked ones again"), found);
        if (picked is null) return false;
        if (ignore)
            Memory.Update(r => { foreach (var f in found.Except(picked)) r.Ignored.Add(f.Shown); });
        if (picked.Count == 0) return ignore;
        try
        {
            var result = Work.Run(owner, "Removing old leftovers", (pr, ct) => Backup.Remove("Old leftovers", picked, pr, ct));
            Dialog.Tell(owner, result.Failed.Count == 0 ? "Done" : "Done, with problems",
                $"{Text.Count(result.Removed, "thing was", "things were")} removed (kept in History, so {(result.Removed == 1 ? "it" : "they")} can be put back)." +
                (result.Failed.Count > 0 ? "\n\nNot removed:\n" + Text.Bullets(result.Failed, 6) : ""), width: 480);
        }
        catch (OperationCanceledException) { }
        return true;
    }

    // ---------- services ----------

    /// <summary>Changes how a service starts; false (with a message) when Windows says no.</summary>
    public static bool SetServiceStart(Window owner, ServiceItem s, int start)
    {
        try
        {
            WinServices.SetStart(s, start);
            return true;
        }
        catch (Exception e)
        {
            Log.Write(e, "Service " + s.Name);
            Dialog.Tell(owner, "Couldn't change it", e is Win32Exception { NativeErrorCode: 5 } ? "Windows didn't allow it." + (Native.IsElevated ? " This service is protected." : " Services need CleanDeck to run as administrator.") : e.Message);
            return false;
        }
    }

    public static void ServiceNow(Window owner, ServiceItem s, bool start)
    {
        try
        {
            Work.Run(owner, (start ? "Starting " : "Stopping ") + s.DisplayName, (_, _) =>
            {
                if (start) WinServices.StartNow(s); else WinServices.Stop(s);
                // a moment for it to get there
                for (var i = 0; i < 20 && WinServices.StateOf(s.Name) is 2 or 3; i++) Thread.Sleep(250);
            }, canCancel: false);
        }
        catch (Exception e)
        {
            Log.Write(e, "Service " + s.Name);
            Dialog.Tell(owner, start ? "It didn't start" : "It didn't stop", e is Win32Exception { NativeErrorCode: 5 } ? "Windows didn't allow it." + (Native.IsElevated ? "" : " Services need CleanDeck to run as administrator.") : e.Message);
        }
    }
}
