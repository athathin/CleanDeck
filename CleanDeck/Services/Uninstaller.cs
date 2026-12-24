using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace CleanDeck.Services;

/// <summary>Command lines from the registry (pure, tested).</summary>
internal static partial class Commands
{
    /// <summary>
    /// Splits a command line into the program and its arguments. Handles quotes, environment variables and unquoted paths
    /// with spaces ("C:\Program Files\X\uninst.exe /S" → the exe, "/S").
    /// </summary>
    public static (string Exe, string Args) Split(string command)
    {
        var c = Environment.ExpandEnvironmentVariables(command.Trim());
        if (c.StartsWith('"'))
        {
            var end = c.IndexOf('"', 1);
            return end < 0 ? (c.Trim('"'), "") : (c[1..end], c[(end + 1)..].Trim());
        }
        // the longest start that names a file which exists (spaces in an unquoted path)
        for (var i = c.Length; i > 0; i = c.LastIndexOf(' ', i - 1))
        {
            var head = c[..i].TrimEnd();
            if (head.Contains('\\') && File.Exists(head)) return (head, c[i..].Trim());
            if (i == 0) break;
        }
        // an exe that isn't there (any more): cut after ".exe"
        var exe = ExeEnd().Match(c);
        if (exe.Success) return (c[..(exe.Index + exe.Length)].Trim(), c[(exe.Index + exe.Length)..].Trim());
        var space = c.IndexOf(' ');
        return space < 0 ? (c, "") : (c[..space], c[(space + 1)..].Trim());
    }

    /// <summary>The MSI product code in "MsiExec.exe /I{…}" or "/X{…}", or null.</summary>
    public static string? MsiProduct(string command) => MsiCode().Match(command) is { Success: true } m ? m.Value : null;

    /// <summary>
    /// The command that removes the program: MSI programs always /X (some list /I, which only opens "Repair"); quiet
    /// = its quiet uninstaller, or MSI's /passive. Null when it has none.
    /// </summary>
    public static (string Exe, string Args)? For(InstalledProgram p, bool quiet)
    {
        if (p.Msi && (MsiProduct(p.UninstallString ?? "") ?? (p.Key is { } k && MsiCode().IsMatch(k.Name) ? k.Name : null)) is { } code)
            return (DeckUpdates.Admin.SystemExe("msiexec.exe"), $"/X{code}" + (quiet ? " /passive /norestart" : ""));
        var command = quiet && !string.IsNullOrWhiteSpace(p.QuietUninstallString) ? p.QuietUninstallString : p.UninstallString;
        return string.IsNullOrWhiteSpace(command) ? null : Split(command);
    }

    [GeneratedRegex(@"\.exe(?=\s|$|"")", RegexOptions.IgnoreCase)]
    private static partial Regex ExeEnd();

    [GeneratedRegex(@"\{[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}")]
    private static partial Regex MsiCode();
}

internal enum Outcome { Removed, StillThere, NoUninstaller, Failed }

internal sealed record UninstallResult(InstalledProgram Program, Outcome Outcome, string? Note = null);

/// <summary>Runs programs' own uninstallers and waits for them (and everything they start) to finish.</summary>
internal static class Uninstaller
{
    public static UninstallResult Run(InstalledProgram p, bool quiet, IProgress<Step>? progress, CancellationToken ct)
    {
        if (p.IsStore)
        {
            try
            {
                progress?.Report(new Step(null, "Windows is removing it…"));
                StoreApps.Remove(p.Package!, progress, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                Log.Write(e, "Remove " + p.Package);
                return new UninstallResult(p, Outcome.Failed, e.Message);
            }
            return new UninstallResult(p, StoreApps.Has(p.Package!) ? Outcome.StillThere : Outcome.Removed);
        }
        if (Commands.For(p, quiet) is not var (exe, args)) return new UninstallResult(p, Outcome.NoUninstaller);
        progress?.Report(new Step(null, quiet ? "Removing it quietly…" : "Waiting for its uninstaller: answer its questions in its own window."));
        using var job = new Native.Job();
        Process? process;
        var inJob = false;
        try
        {
            process = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, WorkingDirectory = WorkingDir(exe) });
            if (process is not null) inJob = job.Add(process.Handle);
        }
        catch (Win32Exception e) when (Native.NeedsElevation(e))
        {
            // the uninstaller wants admin rights and CleanDeck doesn't have them: Windows asks the user
            try { process = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true, Verb = "runas", WorkingDirectory = WorkingDir(exe) }); }
            catch (Win32Exception e2) when (Native.Declined(e2)) { return new UninstallResult(p, Outcome.StillThere, "Windows' admin question was answered No."); }
        }
        catch (Exception e) when (e is Win32Exception or FileNotFoundException)
        {
            Log.Write(e, "Start " + exe);
            return new UninstallResult(p, Outcome.Failed, "Its uninstaller couldn't be started: " + e.Message);
        }
        if (process is null) return new UninstallResult(p, Outcome.Failed, "Its uninstaller couldn't be started.");
        using (process)
        {
            // wait for the uninstaller and the programs it starts (many copy themselves to %Temp% and run from there)
            while (!ct.IsCancellationRequested && (inJob ? job.Running > 0 : !process.HasExited)) Thread.Sleep(250);
            if (ct.IsCancellationRequested) return new UninstallResult(p, Programs.StillInstalled(p) ? Outcome.StillThere : Outcome.Removed, "CleanDeck stopped waiting.");
            // without the job, a helper it started may still be finishing: give the list a moment to change
            for (var i = 0; i < (inJob ? 4 : 20) && Programs.StillInstalled(p); i++) Thread.Sleep(250);
        }
        return new UninstallResult(p, Programs.StillInstalled(p) ? Outcome.StillThere : Outcome.Removed);
    }

    private static string WorkingDir(string exe)
    {
        var dir = Path.GetDirectoryName(exe);
        return dir is { Length: > 0 } && Directory.Exists(dir) ? dir : Environment.SystemDirectory;
    }
}
