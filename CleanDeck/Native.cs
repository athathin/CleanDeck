using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CleanDeck;

/// <summary>The Windows calls CleanDeck makes directly: dark title bar, admin check, job objects, icons.</summary>
internal static class Native
{
    public static bool IsElevated
    {
        get
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    /// <summary>Windows' dark title bar for a window.</summary>
    public static void DarkTitleBar(IntPtr window)
    {
        var on = DeckUpdates.Theme.TitleBarDark;
        try { DwmSetWindowAttribute(window, 20, ref on, sizeof(int)); } catch { }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    // ---------- icons ----------

    private static readonly Dictionary<string, ImageSource?> IconCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The icon in a file ("C:\x\app.exe", "app.exe,2", "x.ico"), small and frozen (safe to make on any thread); null when
    /// there's none.
    /// </summary>
    public static ImageSource? Icon(string? spec)
    {
        if (string.IsNullOrWhiteSpace(spec)) return null;
        lock (IconCache)
            if (IconCache.TryGetValue(spec, out var cached)) return cached;
        var image = LoadIcon(spec);
        lock (IconCache) IconCache[spec] = image;
        return image;
    }

    private static ImageSource? LoadIcon(string spec)
    {
        try
        {
            var (path, index) = IconPath(spec);
            if (path is null) return null;
            if (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.UriSource = new Uri(path);
                bmp.DecodePixelWidth = 32;
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            var large = new IntPtr[1];
            if (ExtractIconEx(path, index, large, null, 1) < 1 || large[0] == IntPtr.Zero) return null;
            try
            {
                var source = Imaging.CreateBitmapSourceFromHIcon(large[0], Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                return source;
            }
            finally { DestroyIcon(large[0]); }
        }
        catch { return null; }
    }

    /// <summary>"\"C:\x\app.exe\",-101" → (path, index); null path when the file isn't there.</summary>
    internal static (string? Path, int Index) IconPath(string spec)
    {
        var (path, index) = IconParts(spec);
        return File.Exists(path) ? (path, index) : (null, 0);
    }

    /// <summary>The file and index a DisplayIcon value names, even when the file is gone.</summary>
    internal static (string Path, int Index) IconParts(string spec)
    {
        var s = Environment.ExpandEnvironmentVariables(spec.Trim());
        var index = 0;
        var comma = s.LastIndexOf(',');
        if (comma > 0 && int.TryParse(s[(comma + 1)..].Trim(), out var i))
        {
            index = i;
            s = s[..comma];
        }
        return (s.Trim().Trim('"').Trim(), index);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int ExtractIconEx(string file, int index, IntPtr[]? large, IntPtr[]? small, int count);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    // ---------- job objects (an uninstaller and every program it starts) ----------

    /// <summary>A Windows job: processes put in it and their children can be waited for together.</summary>
    public sealed class Job : IDisposable
    {
        private readonly IntPtr _handle = CreateJobObject(IntPtr.Zero, null);

        /// <summary>False when Windows refused (e.g. an admin process from a normal one).</summary>
        public bool Add(IntPtr process) => _handle != IntPtr.Zero && AssignProcessToJobObject(_handle, process);

        /// <summary>How many processes in the job are still running.</summary>
        public int Running
        {
            get
            {
                var info = new BasicAccounting();
                return QueryInformationJobObject(_handle, 1, ref info, Marshal.SizeOf<BasicAccounting>(), IntPtr.Zero) ? (int)info.ActiveProcesses : 0;
            }
        }

        public void Dispose()
        {
            if (_handle != IntPtr.Zero) CloseHandle(_handle);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicAccounting
    {
        public long TotalUserTime, TotalKernelTime, ThisPeriodTotalUserTime, ThisPeriodTotalKernelTime;
        public uint TotalPageFaultCount, TotalProcesses, ActiveProcesses, TotalTerminatedProcesses;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateJobObject(IntPtr attributes, string? name);

    [DllImport("kernel32.dll")]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [DllImport("kernel32.dll")]
    private static extern bool QueryInformationJobObject(IntPtr job, int infoClass, ref BasicAccounting info, int length, IntPtr returned);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    /// <summary>True when the error means the program needs admin rights to start.</summary>
    public static bool NeedsElevation(Win32Exception e) => e.NativeErrorCode == 740;

    /// <summary>True when the user said No to Windows' admin question.</summary>
    public static bool Declined(Win32Exception e) => e.NativeErrorCode == 1223;

    // ---------- open windows and running programs ("Which program is this?", old leftovers) ----------

    /// <summary>The windows on the taskbar of other programs: their title and program file.</summary>
    public static List<(string Title, string Path)> OpenWindows()
    {
        var list = new List<(string, string)>();
        var me = Environment.ProcessId;
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h) || GetWindow(h, 4 /* GW_OWNER */) != IntPtr.Zero) return true;
            if ((GetWindowLong(h, -20 /* GWL_EXSTYLE */) & 0x80 /* TOOLWINDOW */) != 0) return true;
            if (DwmGetWindowAttribute(h, 14 /* CLOAKED */, out var cloaked, sizeof(int)) == 0 && cloaked != 0) return true;
            var length = GetWindowTextLength(h);
            if (length == 0) return true;
            var title = new System.Text.StringBuilder(length + 1);
            GetWindowText(h, title, title.Capacity);
            GetWindowThreadProcessId(h, out var pid);
            if (pid == me) return true;
            if (ProcessPath(pid) is { } path) list.Add((title.ToString(), path));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    /// <summary>The program files of every running process that can be asked.</summary>
    public static List<string> RunningPrograms()
    {
        var list = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in System.Diagnostics.Process.GetProcesses())
        {
            using (p)
                if (ProcessPath(p.Id) is { } path) list.Add(path);
        }
        return list.ToList();
    }

    public static string? ProcessPath(int pid)
    {
        var h = OpenProcess(0x1000 /* QUERY_LIMITED_INFORMATION */, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new System.Text.StringBuilder(1024);
            var size = sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally { CloseHandle(h); }
    }

    private delegate bool EnumProc(IntPtr window, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumProc proc, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr h);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr h, int cmd);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr h, int index);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr h);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr h, System.Text.StringBuilder text, int max);

    [DllImport("user32.dll")]
    private static extern int GetWindowThreadProcessId(IntPtr h, out int pid);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr h, int attribute, out int value, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(int access, bool inherit, int pid);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr h, int flags, System.Text.StringBuilder name, ref int size);

    /// <summary>The total size of a folder's files (folders that can't be read are left out); 0 when it isn't there.</summary>
    public static long FolderSize(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return 0;
            return new DirectoryInfo(dir).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint })
                .Sum(f => f.Length);
        }
        catch { return 0; }
    }
}
