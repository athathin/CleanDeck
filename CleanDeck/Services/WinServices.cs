using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace CleanDeck.Services;

/// <summary>A Windows service (a program that runs in the background without a window).</summary>
internal sealed record ServiceItem
{
    /// <summary>The service's short name (its key under Services).</summary>
    public required string Name { get; init; }
    public required string DisplayName { get; init; }
    public string Description { get; init; } = "";
    public string Command { get; init; } = "";
    /// <summary>The program file (for svchost services, their dll).</summary>
    public string? File { get; init; }
    public string Publisher { get; init; } = "";
    /// <summary>2 automatic, 3 manual, 4 disabled (0/1 = drivers' boot/system).</summary>
    public int Start { get; init; }
    public bool Delayed { get; init; }
    /// <summary>1 stopped, 2 starting, 3 stopping, 4 running, 5-7 continuing/pausing/paused; 0 = unknown.</summary>
    public int State { get; init; }
    public bool IsWindows { get; init; }

    public bool Automatic => Start is 2 or 0 or 1;
    public bool Running => State is 2 or 4;

    public string StartText => Start switch
    {
        2 when Delayed => "Automatic (delayed)",
        2 or 0 or 1 => "Automatic",
        3 => "Manual",
        4 => "Disabled",
        _ => "?"
    };

    public static string StartName(int start) => start switch { 2 => "Automatic", 3 => "Manual", 4 => "Disabled", _ => "Automatic" };

    public string StateText => State switch
    {
        1 => "Stopped",
        2 => "Starting",
        3 => "Stopping",
        4 => "Running",
        7 => "Paused",
        _ => ""
    };
}

/// <summary>
/// The services list, read from the registry (HKLM\SYSTEM\CurrentControlSet\Services) with each one's state from the
/// Service Control Manager. Changes go through the Service Control Manager (they need admin rights).
/// </summary>
internal static class WinServices
{
    private const string Root = @"SYSTEM\CurrentControlSet\Services";

    /// <summary>The services of programs (Windows' own only with <paramref name="windows"/>); drivers and per-user copies are never listed.</summary>
    public static List<ServiceItem> List(bool windows)
    {
        var list = new List<ServiceItem>();
        using var root = Registry.LocalMachine.OpenSubKey(Root);
        if (root is null) return list;
        var windowsFolder = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var scm = OpenSCManager(null, null, 1 /* CONNECT */);
        try
        {
            foreach (var name in root.GetSubKeyNames())
            {
                try
                {
                    using var k = root.OpenSubKey(name);
                    if (k?.GetValue("Type") is not int type || (type & 0x30) == 0 || (type & 0x40) != 0) continue;
                    if (k.GetValue("ImagePath") is not string image) continue;
                    var exe = ImageFile(image);
                    var file = exe;
                    if (exe is not null && Path.GetFileName(exe).Equals("svchost.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            using var p = k.OpenSubKey("Parameters");
                            if (p?.GetValue("ServiceDll") is string dll) file = Environment.ExpandEnvironmentVariables(dll);
                        }
                        catch (System.Security.SecurityException) { }   // a few of Windows' own are closed to non-admins
                    }
                    var company = Company(file);
                    var isWindows = company.Contains("Microsoft", StringComparison.OrdinalIgnoreCase)
                                    || company.Length == 0 && file is not null && file.StartsWith(windowsFolder, StringComparison.OrdinalIgnoreCase);
                    if (isWindows && !windows) continue;
                    list.Add(new ServiceItem
                    {
                        Name = name,
                        DisplayName = Indirect(k.GetValue("DisplayName") as string) is { Length: > 0 } dn ? dn : name,
                        Description = Indirect(k.GetValue("Description") as string),
                        Command = image,
                        File = file,
                        Publisher = company,
                        Start = k.GetValue("Start") is int s ? s : 3,
                        Delayed = k.GetValue("DelayedAutostart") is int d && d == 1,
                        State = State(scm, name),
                        IsWindows = isWindows
                    });
                }
                catch (Exception e) { Log.Write(e, "Service " + name); }
            }
        }
        finally { if (scm != IntPtr.Zero) CloseServiceHandle(scm); }
        return list;
    }

    /// <summary>The program file in an ImagePath ("\SystemRoot\…", "system32\…", quoted or not).</summary>
    internal static string? ImageFile(string image)
    {
        var s = image.Trim();
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (s.StartsWith(@"\??\", StringComparison.Ordinal)) s = s[4..];
        if (s.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase)) s = windows + s[11..];
        else if (s.StartsWith(@"system32\", StringComparison.OrdinalIgnoreCase)) s = Path.Combine(windows, s);
        var exe = Commands.Split(s).Exe;
        return exe.Contains('\\') ? exe : null;
    }

    private static string Company(string? file)
    {
        if (file is null || !System.IO.File.Exists(file)) return "";
        try { return FileVersionInfo.GetVersionInfo(file).CompanyName?.Trim() ?? ""; }
        catch { return ""; }
    }

    /// <summary>"@%SystemRoot%\x.dll,-101" → the text it stands for.</summary>
    private static string Indirect(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        if (!text.StartsWith('@')) return text.Trim();
        var sb = new StringBuilder(1024);
        return SHLoadIndirectString(text, sb, sb.Capacity, IntPtr.Zero) == 0 ? sb.ToString().Trim() : "";
    }

    /// <summary>A service's state now (see <see cref="ServiceItem.State"/>).</summary>
    public static int StateOf(string name)
    {
        var scm = OpenSCManager(null, null, 1);
        try { return State(scm, name); }
        finally { if (scm != IntPtr.Zero) CloseServiceHandle(scm); }
    }

    private static int State(IntPtr scm, string name)
    {
        if (scm == IntPtr.Zero) return 0;
        var h = OpenService(scm, name, 4 /* QUERY_STATUS */);
        if (h == IntPtr.Zero) return 0;
        try { return QueryServiceStatus(h, out var st) ? st.CurrentState : 0; }
        finally { CloseServiceHandle(h); }
    }

    // ---------- changes (admin) ----------

    /// <summary>Sets how the service starts (2 automatic, 3 manual, 4 disabled), remembering how it was the first time.</summary>
    public static void SetStart(ServiceItem s, int start)
    {
        Memory.Update(r => r.ServiceStartBefore.TryAdd(s.Name, s.Start));
        With(s.Name, 2 /* CHANGE_CONFIG */, h =>
        {
            if (!ChangeServiceConfig(h, NoChange, (uint)start, NoChange, null, null, IntPtr.Zero, null, null, null, null))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        });
    }

    public static void Stop(ServiceItem s) => With(s.Name, 0x20 /* STOP */, h =>
    {
        if (!ControlService(h, 1 /* STOP */, out _)) throw new Win32Exception(Marshal.GetLastWin32Error());
    });

    public static void StartNow(ServiceItem s) => With(s.Name, 0x10 /* START */, h =>
    {
        if (!StartService(h, 0, null)) throw new Win32Exception(Marshal.GetLastWin32Error());
    });

    /// <summary>How the service started before CleanDeck changed it, or null.</summary>
    public static int? Before(ServiceItem s) => Memory.Read(r => r.ServiceStartBefore.TryGetValue(s.Name, out var v) ? v : (int?)null);

    private static void With(string name, uint access, Action<IntPtr> act)
    {
        var scm = OpenSCManager(null, null, 1);
        if (scm == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var h = OpenService(scm, name, access);
            if (h == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            try { act(h); }
            finally { CloseServiceHandle(h); }
        }
        finally { CloseServiceHandle(scm); }
    }

    private const uint NoChange = 0xFFFFFFFF;

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public int Type, CurrentState, ControlsAccepted, Win32ExitCode, ServiceExitCode, CheckPoint, WaitHint;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManager(string? machine, string? database, uint access);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenService(IntPtr scm, string name, uint access);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool CloseServiceHandle(IntPtr h);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool QueryServiceStatus(IntPtr h, out ServiceStatus status);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool ControlService(IntPtr h, int control, out ServiceStatus status);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool StartService(IntPtr h, int argc, string[]? argv);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ChangeServiceConfig(IntPtr h, uint type, uint start, uint error, string? binary, string? group, IntPtr tag,
        string? dependencies, string? account, string? password, string? displayName);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHLoadIndirectString(string source, StringBuilder output, int size, IntPtr reserved);
}
