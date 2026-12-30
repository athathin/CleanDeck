using System.IO;
using System.Runtime.InteropServices;

namespace CleanDeck.Services;

/// <summary>
/// Where a kind of junk is: files matching <see cref="Pattern"/> in <see cref="Folder"/> (and below, when <see cref="Deep"/>), older than
/// <see cref="MinAgeDays"/>. <see cref="Unpacked"/>: a whole old copy of a .NET app's unpacked files, removed with its folder unless an app
/// started using it since it was measured.
/// </summary>
internal sealed record JunkPlace(string Folder, string Pattern = "*", bool Deep = true, int MinAgeDays = 0, bool Unpacked = false);

internal enum JunkWay
{
    /// <summary>Deleted for good (junk isn't worth a backup).</summary>
    Delete,
    /// <summary>Sent to the Recycle Bin (things that were the user's own, like old installers).</summary>
    RecycleBin,
    /// <summary>The Recycle Bin itself, emptied.</summary>
    EmptyRecycleBin
}

/// <summary>A kind of junk: what it is, where, whether it's ticked at first and whether it needs admin rights.</summary>
internal sealed record JunkKind(string Id, string Name, string About, IReadOnlyList<JunkPlace> Places, bool Ticked = true, bool Admin = false, JunkWay Way = JunkWay.Delete);

/// <summary>What was found of a kind: the files, how many bytes.</summary>
internal sealed record JunkFound(JunkKind Kind, IReadOnlyList<string> Files, long Size);

internal sealed record JunkResult(long Freed, int Deleted, int Skipped);

/// <summary>
/// Junk files: temporary files, old copies of unpacked .NET apps, crash dumps and error reports, Windows Update and Delivery Optimization downloads,
/// graphics shader caches, browser caches, old installers in Downloads and the Recycle Bin. Files in use are skipped.
/// </summary>
internal static class Junk
{
    private static string Sf(Environment.SpecialFolder f) => Environment.GetFolderPath(f);

    public static IReadOnlyList<JunkKind> Kinds()
    {
        var local = Sf(Environment.SpecialFolder.LocalApplicationData);
        var windows = Sf(Environment.SpecialFolder.Windows);
        var programData = Sf(Environment.SpecialFolder.CommonApplicationData);
        var downloads = ScanPlaces.DownloadsFolder();
        var roaming = Sf(Environment.SpecialFolder.ApplicationData);
        return new List<JunkKind>
        {
            new("temp", "Temporary files", "Files programs left in your temp folder (older than a day).", [new(Path.GetTempPath().TrimEnd('\\'), MinAgeDays: 1)]),
            new("wintemp", "Windows' temporary files", "Temp folders of Windows and its services (older than a day), installers' leftovers too.",
            [
                new(Path.Combine(windows, "Temp"), MinAgeDays: 1), new(Path.Combine(windows, "SystemTemp"), MinAgeDays: 1),
                new(Path.Combine(windows, @"ServiceProfiles\LocalService\AppData\Local\Temp"), MinAgeDays: 1),
                new(Path.Combine(windows, @"ServiceProfiles\NetworkService\AppData\Local\Temp"), MinAgeDays: 1),
                new(Path.Combine(windows, @"System32\config\systemprofile\AppData\Local\Temp"), MinAgeDays: 1),
                new(Path.Combine(windows, @"SysWOW64\config\systemprofile\AppData\Local\Temp"), MinAgeDays: 1)
            ], Admin: true),
            new("unpacked", "Old copies of unpacked apps", "Every new version of a .NET app (the Deck apps too) unpacks itself again. Older copies no app is using go; the newest stays.",
                OldUnpacked(UnpackRoot())),
            new("dumps", "Crash dumps and error reports", "Memory dumps and reports written when programs or Windows crashed.",
            [
                new(Path.Combine(local, "CrashDumps")), new(Path.Combine(windows, "Minidump")), new(windows, "MEMORY.DMP", Deep: false),
                // (a driver that hung without a blue screen: often several GB each)
                new(Path.Combine(windows, "LiveKernelReports"), "*.dmp"),
                new(Path.Combine(windows, @"System32\config\systemprofile\AppData\Local\CrashDumps")),
                new(Path.Combine(windows, @"SysWOW64\config\systemprofile\AppData\Local\CrashDumps")),
                new(Path.Combine(programData, @"Microsoft\Windows\WER\Temp"), MinAgeDays: 1),
                new(Path.Combine(programData, @"Microsoft\Windows\WER\ReportArchive")), new(Path.Combine(programData, @"Microsoft\Windows\WER\ReportQueue")),
                new(Path.Combine(local, @"Microsoft\Windows\WER\ReportArchive")), new(Path.Combine(local, @"Microsoft\Windows\WER\ReportQueue"))
            ], Admin: true),
            new("wu", "Windows Update downloads", "Updates already installed. Windows downloads them again if it ever needs them.",
                [new(Path.Combine(windows, @"SoftwareDistribution\Download"), MinAgeDays: 3)], Admin: true),
            new("do", "Delivery Optimization files", "Update pieces Windows keeps to share with other PCs.",
                [new(Path.Combine(windows, @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache"))], Admin: true),
            new("shaders", "Graphics shader caches", "DirectX, NVIDIA, AMD and Intel caches. Games build them again; their first start may be a little slower.",
            [
                new(Path.Combine(local, "D3DSCache")), new(Path.Combine(local, @"NVIDIA\DXCache")), new(Path.Combine(local, @"NVIDIA\GLCache")),
                new(Path.Combine(local, @"AMD\DxCache")), new(Path.Combine(local, @"AMD\DxcCache")), new(Path.Combine(local, @"AMD\GLCache")),
                new(Path.Combine(local, @"Intel\ShaderCache")), new(Path.Combine(programData, @"NVIDIA Corporation\NV_Cache"))
            ], Ticked: false),
            new("browsers", "Browser caches", "Copies of web pages Chrome, Edge, Brave, Opera, Vivaldi and Firefox keep. Sites load a bit slower the first time. A browser that's open keeps some.",
                BrowserCaches(local), Ticked: false),
            new("thumbs", "Thumbnail cache", "Small pictures File Explorer keeps of your photos and videos. It makes them again as you browse.",
                [new(Path.Combine(local, @"Microsoft\Windows\Explorer"), "thumbcache_*.db", Deep: false)]),
            new("webcache", "Internet and app web caches", "Web pages saved by Windows and by Store apps (the old Internet cache, app web views, app temp files).",
                WebCaches(local)),
            new("logs", "Windows log files", "Setup and servicing logs Windows writes (older than a week; its finished update logs after a day). Only needed to look into old problems.",
            [
                new(Path.Combine(windows, "Logs"), "*.log", MinAgeDays: 7), new(Path.Combine(windows, "Logs"), "*.etl", MinAgeDays: 7),
                new(Path.Combine(windows, "Logs"), "*.cab", MinAgeDays: 7), new(Path.Combine(windows, @"Logs\CBS"), "CbsPersist_*.log", Deep: false, MinAgeDays: 1),
                new(Path.Combine(windows, "Panther"), "*.log", MinAgeDays: 7),
                new(Path.Combine(windows, @"System32\LogFiles"), "*.log", MinAgeDays: 7)
            ], Admin: true),
            new("apps", "App caches", "Web caches of Discord, Spotify, Teams, Slack and Steam's store pages. The apps download them again.",
                AppCaches(local, roaming), Ticked: false),
            new("installers", "Old installers in Downloads", "Setup files (.exe, .msi) you downloaded more than a month ago. They go to the Recycle Bin.",
            [
                new(downloads, "*.exe", Deep: false, MinAgeDays: 30), new(downloads, "*.msi", Deep: false, MinAgeDays: 30),
                new(downloads, "*.msix", Deep: false, MinAgeDays: 30), new(downloads, "*.msixbundle", Deep: false, MinAgeDays: 30)
            ], Ticked: false, Way: JunkWay.RecycleBin),
            new("bin", "Recycle Bin", "What's in the Recycle Bin is deleted for good.", [], Ticked: false, Way: JunkWay.EmptyRecycleBin)
        };
    }

    /// <summary>The cache folders of every Chrome, Edge, Brave, Vivaldi, Opera and Firefox profile.</summary>
    private static List<JunkPlace> BrowserCaches(string local)
    {
        var places = new List<JunkPlace>();
        // Opera keeps its cache under Local in a folder named like its profile (no "User Data" with profiles inside)
        foreach (var opera in new[] { @"Opera Software\Opera Stable", @"Opera Software\Opera GX Stable" })
            places.AddRange(ChromiumCaches(Path.Combine(local, opera)));
        var firefox = Path.Combine(local, @"Mozilla\Firefox\Profiles");
        if (Directory.Exists(firefox))
            foreach (var profile in Leftovers.Dirs(firefox))
                if (Directory.Exists(Path.Combine(profile, "cache2"))) places.Add(new JunkPlace(Path.Combine(profile, "cache2")));
        foreach (var browser in new[] { @"Google\Chrome\User Data", @"Microsoft\Edge\User Data", @"BraveSoftware\Brave-Browser\User Data", @"Vivaldi\User Data" })
        {
            var data = Path.Combine(local, browser);
            if (!Directory.Exists(data)) continue;
            foreach (var profile in Leftovers.Dirs(data)) places.AddRange(ChromiumCaches(profile));
            places.Add(new JunkPlace(Path.Combine(data, "ShaderCache")));
            places.Add(new JunkPlace(Path.Combine(data, "GrShaderCache")));
        }
        return places;
    }

    /// <summary>The cache folders a Chromium browser (or an app built on one) keeps in a profile folder.</summary>
    private static IEnumerable<JunkPlace> ChromiumCaches(string profile) =>
        new[] { @"Cache\Cache_Data", "Code Cache", "GPUCache" }.Select(c => Path.Combine(profile, c)).Where(Directory.Exists).Select(f => new JunkPlace(f));

    /// <summary>The old Internet cache and every Store app's web cache and temp files.</summary>
    private static List<JunkPlace> WebCaches(string local)
    {
        var places = new List<JunkPlace> { new(Path.Combine(local, @"Microsoft\Windows\INetCache"), MinAgeDays: 1) };
        var packages = Path.Combine(local, "Packages");
        if (Directory.Exists(packages))
            foreach (var app in Leftovers.Dirs(packages))
                foreach (var cache in new[] { @"AC\INetCache", @"AC\Temp", "TempState" })
                    if (Directory.Exists(Path.Combine(app, cache))) places.Add(new JunkPlace(Path.Combine(app, cache), MinAgeDays: 1));
        return places;
    }

    /// <summary>The web caches of chat and music apps built on a browser (Electron), and Steam's built-in browser.</summary>
    private static List<JunkPlace> AppCaches(string local, string roaming)
    {
        var places = new List<JunkPlace>();
        foreach (var app in new[] { "discord", "Slack", @"Microsoft\Teams" }) places.AddRange(ChromiumCaches(Path.Combine(roaming, app)));
        foreach (var folder in new[] { Path.Combine(local, @"Spotify\Data"), Path.Combine(local, @"Steam\htmlcache") })
            if (Directory.Exists(folder)) places.Add(new JunkPlace(folder));
        return places;
    }

    /// <summary>Finds a kind's files now (nothing is changed).</summary>
    public static JunkFound Measure(JunkKind kind, CancellationToken ct = default)
    {
        if (kind.Way == JunkWay.EmptyRecycleBin)
        {
            var info = new RecycleInfo { Size = Marshal.SizeOf<RecycleInfo>() };
            return new JunkFound(kind, [], SHQueryRecycleBin(null, ref info) == 0 ? info.Bytes : 0);
        }
        var files = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // places may overlap (CBS logs, Windows' logs)
        long size = 0;
        foreach (var place in kind.Places)
        {
            if (!Directory.Exists(place.Folder)) continue;
            var before = DateTime.Now.AddDays(-place.MinAgeDays);
            var options = new EnumerationOptions { RecurseSubdirectories = place.Deep, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System };
            try
            {
                foreach (var f in new DirectoryInfo(place.Folder).EnumerateFiles(place.Pattern, options))
                {
                    ct.ThrowIfCancellationRequested();
                    // (an installer's unpacked files keep their old "changed" date: when they came here counts too)
                    if (place.MinAgeDays > 0 && (f.LastWriteTime > before || f.CreationTime > before)) continue;
                    if (!place.Unpacked && Kept(f.FullName)) continue;
                    if (!seen.Add(f.FullName)) continue;
                    files.Add(f.FullName);
                    size += f.Length;
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { Log.Write(e, "Junk " + place.Folder); }
        }
        return new JunkFound(kind, files, size);
    }

    /// <summary>
    /// Files never cleaned, however old: the parts .NET apps unpack into the temp folder's ".net" folder when they start (every
    /// Deck app, CleanDeck too). They stay old while the app keeps using them, and an app whose graphics files went missing
    /// draws only a white window. Old copies no app is using are cleaned by their own kind (<see cref="OldUnpacked"/>).
    /// </summary>
    internal static bool Kept(string path) =>
        path.Contains(@"\.net\", StringComparison.OrdinalIgnoreCase);

    /// <summary>Where .NET apps unpack themselves: %TEMP%\.net, unless DOTNET_BUNDLE_EXTRACT_BASE_DIR moves it.</summary>
    private static string UnpackRoot() =>
        Environment.GetEnvironmentVariable("DOTNET_BUNDLE_EXTRACT_BASE_DIR") is { Length: > 0 } dir ? dir : Path.Combine(Path.GetTempPath(), ".net");

    /// <summary>
    /// The unpacked copies (.net\&lt;app&gt;\&lt;copy&gt;) that can go: not the newest of their app, a day old at least, and not in use.
    /// The newest stays even when the app isn't running, so its next start doesn't unpack again.
    /// </summary>
    internal static List<JunkPlace> OldUnpacked(string root)
    {
        var places = new List<JunkPlace>();
        if (!Directory.Exists(root)) return places;
        var dayAgo = DateTime.Now.AddDays(-1);
        foreach (var app in Leftovers.Dirs(root))
            foreach (var copy in Leftovers.Dirs(app).Select(d => new DirectoryInfo(d)).OrderByDescending(d => d.CreationTime).Skip(1))
                if (copy.CreationTime < dayAgo && (copy.Attributes & FileAttributes.ReparsePoint) == 0 && !InUse(copy.FullName))
                    places.Add(new JunkPlace(copy.FullName, Unpacked: true));
        return places;
    }

    /// <summary>
    /// A running app keeps the libraries it loaded from its copy mapped, and Windows won't open a mapped file for writing.
    /// One such file is enough: the whole copy is in use.
    /// </summary>
    internal static bool InUse(string copy)
    {
        try
        {
            foreach (var dll in Directory.EnumerateFiles(copy, "*.dll"))
                try { new FileStream(dll, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete).Dispose(); }
                catch (FileNotFoundException) { }
                catch (Exception) { return true; }
        }
        catch (Exception e) { Log.Write(e, "Unpacked " + copy); return true; }
        return false;
    }

    /// <summary>Removes what was found (files in use are skipped), then the folders it leaves empty.</summary>
    public static JunkResult Clean(JunkFound found, IProgress<Step>? progress, CancellationToken ct)
    {
        if (found.Kind.Way == JunkWay.EmptyRecycleBin)
        {
            var r = SHEmptyRecycleBin(IntPtr.Zero, null, NoConfirmation | NoProgressUi | NoSound);
            return r == 0 || r == unchecked((int)0x8000FFFF) ? new JunkResult(found.Size, 0, 0) : new JunkResult(0, 0, 1);
        }
        long freed = 0;
        int deleted = 0, skipped = 0;
        // an old copy an app started from since the scan stays whole (a copy missing some files draws a white window)
        var busy = found.Kind.Places.Where(p => p.Unpacked && Directory.Exists(p.Folder) && InUse(p.Folder)).Select(p => p.Folder + "\\").ToList();
        for (var i = 0; i < found.Files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var file = found.Files[i];
            if (busy.Count > 0 && busy.Exists(b => file.StartsWith(b, StringComparison.OrdinalIgnoreCase)))
            {
                skipped++;
                continue;
            }
            if (i % 50 == 0) progress?.Report(new Step((double)i / found.Files.Count, file));
            try
            {
                var length = new FileInfo(file).Length;
                if (found.Kind.Way == JunkWay.RecycleBin) ToRecycleBin(file);
                else
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                    File.Delete(file);
                }
                freed += length;
                deleted++;
            }
            catch { skipped++; }
        }
        // folders emptied by the clean-up (never the places themselves)
        if (found.Kind.Way == JunkWay.Delete)
            foreach (var place in found.Kind.Places.Where(p => p.Deep && Directory.Exists(p.Folder)))
                RemoveEmpty(place.Folder, top: !place.Unpacked);   // an old unpacked copy's own folder goes too
        return new JunkResult(freed, deleted, skipped);
    }

    private static void RemoveEmpty(string dir, bool top)
    {
        foreach (var sub in Leftovers.Dirs(dir))
        {
            if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0) continue;
            RemoveEmpty(sub, false);
        }
        if (top) return;
        try { if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); } catch { }
    }

    // ---------- the Recycle Bin ----------

    /// <summary>Sends a file to the Recycle Bin (it can be restored from there).</summary>
    public static void ToRecycleBin(string path)
    {
        var op = new FileOp { Func = 3 /* FO_DELETE */, From = path + "\0\0", Flags = 0x0040 | 0x0010 | 0x0400 | 0x0004 | 0x4000 /* ALLOWUNDO, NOCONFIRMATION, NOERRORUI, SILENT, WANTNUKEWARNING (Windows asks before deleting for good) */ };
        var r = SHFileOperation(ref op);
        if (r != 0 || op.Aborted) throw new IOException($"The Recycle Bin didn't take it (error {r}).");
    }

    private const int NoConfirmation = 1, NoProgressUi = 2, NoSound = 4;

    // (64-bit Windows lays these out naturally; only 32-bit packs them)
    [StructLayout(LayoutKind.Sequential)]
    private struct RecycleInfo
    {
        public int Size;
        public long Bytes;
        public long Items;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string? root, ref RecycleInfo info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr window, string? root, int flags);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileOp
    {
        public IntPtr Window;
        public int Func;
        [MarshalAs(UnmanagedType.LPWStr)] public string From;
        [MarshalAs(UnmanagedType.LPWStr)] public string? To;
        public ushort Flags;
        [MarshalAs(UnmanagedType.Bool)] public bool Aborted;
        public IntPtr NameMappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Title;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref FileOp op);
}
