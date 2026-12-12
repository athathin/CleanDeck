using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace CleanDeck.Services;

internal enum StartupSource { RunUser, RunAll, RunAll32, FolderUser, FolderAll, Task }

/// <summary>Something that starts with Windows: a Run value, a file in a Startup folder, or a scheduled task at sign-in/boot.</summary>
internal sealed record StartupItem
{
    public required string Name { get; init; }
    public required string Command { get; init; }
    public required StartupSource Source { get; init; }
    public bool Enabled { get; init; }
    /// <summary>The Run value's name, the Startup folder file, or the task's full path ("\Vendor\Updater").</summary>
    public required string Id { get; init; }
    public string Description { get; init; } = "";
    public string Publisher { get; init; } = "";
    public string? Exe { get; init; }

    public bool ForAllUsers => Source is StartupSource.RunAll or StartupSource.RunAll32 or StartupSource.FolderAll;
    public bool IsTask => Source == StartupSource.Task;

    public string Where => Source switch
    {
        StartupSource.RunUser => "Registry (you)",
        StartupSource.RunAll => "Registry (all users)",
        StartupSource.RunAll32 => "Registry (all users, 32-bit)",
        StartupSource.FolderUser => "Startup folder (you)",
        StartupSource.FolderAll => "Startup folder (all users)",
        _ => "Scheduled task"
    };
}

/// <summary>
/// The startup list, the way Task Manager reads and switches it: Run keys and Startup folders are turned off through
/// Explorer's StartupApproved values (Task Manager shows the same state); tasks through Task Scheduler.
/// </summary>
internal static class Startup
{
    private const string Run = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string Approved = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    private static RegPlace RunPlace(StartupSource s) => s switch
    {
        StartupSource.RunUser => new(RegistryHive.CurrentUser, RegistryView.Registry64, Run),
        StartupSource.RunAll => new(RegistryHive.LocalMachine, RegistryView.Registry64, Run),
        _ => new(RegistryHive.LocalMachine, RegistryView.Registry32, Run)
    };

    private static RegPlace ApprovedPlace(StartupSource s) => s switch
    {
        StartupSource.RunUser => new(RegistryHive.CurrentUser, RegistryView.Registry64, Approved + "Run"),
        StartupSource.RunAll => new(RegistryHive.LocalMachine, RegistryView.Registry64, Approved + "Run"),
        StartupSource.RunAll32 => new(RegistryHive.LocalMachine, RegistryView.Registry64, Approved + "Run32"),
        StartupSource.FolderUser => new(RegistryHive.CurrentUser, RegistryView.Registry64, Approved + "StartupFolder"),
        _ => new(RegistryHive.LocalMachine, RegistryView.Registry64, Approved + "StartupFolder")
    };

    private static string Folder(StartupSource s) =>
        Environment.GetFolderPath(s == StartupSource.FolderUser ? Environment.SpecialFolder.Startup : Environment.SpecialFolder.CommonStartup);

    public static List<StartupItem> List(bool windowsTasks)
    {
        var list = new List<StartupItem>();
        foreach (var source in new[] { StartupSource.RunUser, StartupSource.RunAll, StartupSource.RunAll32 })
        {
            using var k = RunPlace(source).Open();
            if (k is null) continue;
            foreach (var name in k.GetValueNames())
                if (name.Length > 0 && k.GetValue(name) is string command)
                    list.Add(Describe(name, command, source, name));
        }
        foreach (var source in new[] { StartupSource.FolderUser, StartupSource.FolderAll })
        {
            var folder = Folder(source);
            if (!Directory.Exists(folder)) continue;
            foreach (var file in Directory.GetFiles(folder))
            {
                var name = Path.GetFileName(file);
                if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                var target = name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? Shortcuts.Target(file) : null;
                list.Add(Describe(Path.GetFileNameWithoutExtension(file), string.IsNullOrEmpty(target) ? file : target, source, name));
            }
        }
        try { list.AddRange(Tasks(windowsTasks)); }
        catch (Exception e) { Log.Write(e, "Tasks"); }
        return list;
    }

    private static StartupItem Describe(string name, string command, StartupSource source, string id)
    {
        var exe = Commands.Split(command).Exe;
        string description = "", publisher = "";
        if (exe.Contains('\\') && File.Exists(exe))
            try
            {
                var v = FileVersionInfo.GetVersionInfo(exe);
                description = v.FileDescription?.Trim() ?? "";
                publisher = v.CompanyName?.Trim() ?? "";
            }
            catch { }
        return new StartupItem
        {
            Name = name, Command = command, Source = source, Id = id, Enabled = IsApproved(source, id),
            Description = description, Publisher = publisher, Exe = exe.Contains('\\') ? exe : null
        };
    }

    /// <summary>On unless its StartupApproved value says off (first byte odd: 03 = off, 02/06 = on).</summary>
    private static bool IsApproved(StartupSource source, string id)
    {
        using var k = ApprovedPlace(source).Open();
        return k?.GetValue(id) is not byte[] { Length: > 0 } data || IsOn(data);
    }

    internal static bool IsOn(byte[] data) => (data[0] & 1) == 0;

    /// <summary>The StartupApproved value Task Manager writes: 02 = on; 03 + the time it was turned off.</summary>
    internal static byte[] ApprovedValue(bool on, DateTime now)
    {
        var data = new byte[12];
        data[0] = (byte)(on ? 2 : 3);
        if (!on) BitConverter.GetBytes(now.ToFileTimeUtc()).CopyTo(data, 4);
        return data;
    }

    public static void SetEnabled(StartupItem item, bool on)
    {
        if (item.IsTask)
        {
            dynamic task = Scheduler().GetFolder(ParentOf(item.Id)).GetTask(item.Name);
            task.Enabled = on;
            return;
        }
        var place = ApprovedPlace(item.Source);
        using var hive = RegistryKey.OpenBaseKey(place.Hive, place.View);
        using var k = hive.CreateSubKey(place.Key, writable: true);
        k.SetValue(item.Id, ApprovedValue(on, DateTime.Now), RegistryValueKind.Binary);
    }

    /// <summary>What deleting a Run value or Startup folder file removes (tasks are only switched off).</summary>
    public static IReadOnlyList<Leftover> ToRemove(StartupItem item)
    {
        if (item.Source == StartupSource.Task) return [];
        var list = new List<Leftover>
        {
            item.Source is StartupSource.FolderUser or StartupSource.FolderAll
                ? new Leftover(LeftoverKind.File, Path.Combine(Folder(item.Source), item.Id), "Startup folder", true)
                : new Leftover(LeftoverKind.Value, RunPlace(item.Source).Full + "\\" + item.Id, "Run", true, Reg: RunPlace(item.Source), ValueName: item.Id)
        };
        // its on/off switch goes with it (kept in the backup too, so putting it back keeps the state)
        var approved = ApprovedPlace(item.Source);
        using (var k = approved.Open())
            if (k?.GetValue(item.Id) is not null)
                list.Add(new Leftover(LeftoverKind.Value, approved.Full + "\\" + item.Id, "On/off switch", true, Reg: approved, ValueName: item.Id));
        return list;
    }

    // ---------- scheduled tasks ----------

    private static dynamic Scheduler()
    {
        dynamic s = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;
        s.Connect();
        return s;
    }

    private static string ParentOf(string path) => path.LastIndexOf('\\') is var i and > 0 ? path[..i] : "\\";

    /// <summary>Tasks that run at sign-in or start-up (Windows' own, under \Microsoft, only when asked).</summary>
    private static List<StartupItem> Tasks(bool windowsTasks)
    {
        var list = new List<StartupItem>();
        var service = Scheduler();
        var folders = new Stack<dynamic>();
        folders.Push(service.GetFolder("\\"));
        while (folders.Count > 0)
        {
            var folder = folders.Pop();
            string path = folder.Path;
            if (!windowsTasks && path.StartsWith(@"\Microsoft", StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var sub in folder.GetFolders(0)) folders.Push(sub);
            foreach (var task in folder.GetTasks(1))   // 1 = hidden ones too
            {
                try
                {
                    var definition = task.Definition;
                    var atStart = false;
                    foreach (var trigger in definition.Triggers)
                        if ((int)trigger.Type is 8 or 9) { atStart = true; break; }   // boot, logon
                    if (!atStart) continue;
                    var command = "";
                    foreach (var action in definition.Actions)
                        if ((int)action.Type == 0) { command = ((string)action.Path + " " + (string?)action.Arguments).Trim(); break; }
                    var item = Describe((string)task.Name, command, StartupSource.Task, (string)task.Path);
                    list.Add(item with { Enabled = (bool)task.Enabled });
                }
                catch (Exception e) { Log.Write(e, "Task"); }
            }
        }
        return list;
    }
}
