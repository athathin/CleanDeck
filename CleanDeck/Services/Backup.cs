using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace CleanDeck.Services;

/// <summary>One removed thing in a backup: a folder or file (moved into the backup), a registry key (exported) or value.</summary>
internal sealed class BackupItem
{
    public LeftoverKind Kind { get; set; }
    /// <summary>Where it was (folder/file path, or the key as shown).</summary>
    public string Original { get; set; } = "";
    /// <summary>Its copy inside the backup folder ("files\3", "keys\2.reg").</summary>
    public string? Stored { get; set; }
    public RegistryHive Hive { get; set; }
    public RegistryView View { get; set; }
    public string? Key { get; set; }
    public string? ValueName { get; set; }
    public RegistryValueKind ValueKind { get; set; }
    /// <summary>A value's data: text, a number, lines joined by \0, or base64 for binary.</summary>
    public string? ValueData { get; set; }
    /// <summary>The copy is whole, but not everything could be removed (a file in use): putting back fills in what's missing.</summary>
    public bool Partial { get; set; }
    /// <summary>Put back already (the rest of a clean-up can be tried again).</summary>
    public bool Restored { get; set; }
}

/// <summary>A clean-up that can be undone: what was removed and where its copies are.</summary>
internal sealed class BackupRecord
{
    public string Title { get; set; } = "";
    public DateTime When { get; set; }
    public List<BackupItem> Items { get; set; } = [];
    public bool Undone { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public string Folder { get; set; } = "";
    [System.Text.Json.Serialization.JsonIgnore] public long Size { get; set; }
}

internal sealed record RemoveResult(BackupRecord Record, int Removed, IReadOnlyList<string> Failed);

/// <summary>
/// Removes leftovers and startup entries, keeping a copy of each in %AppData%\CleanDeck\Backups so everything can be put
/// back (History page): files and folders are moved there, registry keys exported with reg.exe, values written down.
/// </summary>
internal static class Backup
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static RemoveResult Remove(string title, IReadOnlyList<Leftover> items, IProgress<Step>? progress, CancellationToken ct)
    {
        var folder = Path.Combine(Paths.Backups, DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Safe(title));
        Directory.CreateDirectory(folder);
        var record = new BackupRecord { Title = title, When = DateTime.Now, Folder = folder };
        var failed = new List<string>();
        int n = 0, removed = 0;
        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new Step((double)n / Math.Max(1, items.Count), item.Shown));
            n++;
            try
            {
                // written down as soon as its copy is made, before anything is deleted: whatever happens next can be put back
                if (RemoveOne(item, folder, n, saved => { record.Items.Add(saved); Save(record); })) removed++;
            }
            catch (Exception e)
            {
                Log.Write(e, "Remove " + item.Shown);
                failed.Add(item.Shown + ": " + Why(e));
            }
            Save(record);
        }
        if (record.Items.Count == 0) { try { Directory.Delete(folder, true); } catch { } }
        return new RemoveResult(record, removed, failed);
    }

    /// <summary>Removes one thing; <paramref name="keep"/> gets its record once the copy exists. False when it wasn't there any more.</summary>
    private static bool RemoveOne(Leftover item, string folder, int n, Action<BackupItem> keep)
    {
        switch (item.Kind)
        {
            case LeftoverKind.Folder:
            case LeftoverKind.File:
            {
                if (!File.Exists(item.Path) && !Directory.Exists(item.Path)) return false;
                var stored = Path.Combine("files", n.ToString());
                Directory.CreateDirectory(Path.Combine(folder, "files"));
                var saved = new BackupItem { Kind = item.Kind, Original = item.Path, Stored = stored, Partial = true };
                MoveAway(item.Path, Path.Combine(folder, stored), item.Kind == LeftoverKind.Folder, () => keep(saved));
                saved.Partial = false;
                return true;
            }
            case LeftoverKind.Key:
            {
                var reg = item.Reg!;
                if (!reg.Exists) return false;
                var stored = Path.Combine("keys", n + ".reg");
                Directory.CreateDirectory(Path.Combine(folder, "keys"));
                RegExe($"export \"{reg.Full}\" \"{Path.Combine(folder, stored)}\" /y {ViewFlag(reg.View)}");
                keep(new BackupItem { Kind = item.Kind, Original = reg.Shown, Stored = stored, Hive = reg.Hive, View = reg.View, Key = reg.Key });
                using (var hive = RegistryKey.OpenBaseKey(reg.Hive, reg.View)) hive.DeleteSubKeyTree(reg.Key, throwOnMissingSubKey: false);
                return true;
            }
            case LeftoverKind.Value:
            {
                var reg = item.Reg!;
                using var k = reg.Open(writable: true) ?? throw new InvalidOperationException("The key isn't there any more.");
                if (k.GetValue(item.ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not { } data) return false;
                var kind = k.GetValueKind(item.ValueName);
                keep(new BackupItem
                {
                    Kind = item.Kind, Original = reg.Shown + "\\" + item.ValueName, Hive = reg.Hive, View = reg.View, Key = reg.Key,
                    ValueName = item.ValueName, ValueKind = kind, ValueData = Encode(data, kind)
                });
                k.DeleteValue(item.ValueName!, throwOnMissingValue: false);
                return true;
            }
        }
        return false;
    }

    /// <summary>Tests: copy and delete also on the same drive, as between two.</summary>
    internal static bool AlwaysCopy;

    /// <summary>
    /// Moves a file or folder (copy + delete across drives). <paramref name="copied"/> is told once everything is at
    /// <paramref name="to"/>. Throws when it couldn't be moved, or (after <paramref name="copied"/>) not all of the original deleted.
    /// </summary>
    private static void MoveAway(string from, string to, bool folder, Action? copied = null)
    {
        if (!AlwaysCopy)
            try
            {
                if (folder) Directory.Move(from, to);
                else File.Move(from, to);
                copied?.Invoke();
                return;
            }
            catch (IOException) when (!SameVolume(from, to)) { }
        // another drive: copy, then delete what can be deleted
        try
        {
            if (folder) CopyFolder(from, to);
            else File.Copy(from, to);
        }
        catch
        {
            // half a copy is no use, and the original is still whole
            try { if (folder) { ClearReadOnly(to); Directory.Delete(to, true); } else File.Delete(to); } catch { }
            throw;
        }
        copied?.Invoke();
        if (folder)
        {
            ClearReadOnly(from);
            Directory.Delete(from, true);
        }
        else
        {
            File.SetAttributes(from, FileAttributes.Normal);
            File.Delete(from);
        }
    }

    private static bool SameVolume(string a, string b) =>
        string.Equals(Path.GetPathRoot(Path.GetFullPath(a)), Path.GetPathRoot(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    private static void CopyFolder(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var dir in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)), true);
    }

    /// <summary>Puts back the files of a folder that aren't there (those that couldn't be removed are left as they are).</summary>
    private static void CopyMissing(string from, string to)
    {
        foreach (var dir in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            if (Path.Combine(to, Path.GetRelativePath(from, file)) is var target && !File.Exists(target)) File.Copy(file, target);
    }

    private static void ClearReadOnly(string dir)
    {
        foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories))
            if (f.IsReadOnly) f.IsReadOnly = false;
    }

    // ---------- undo ----------

    /// <summary>Puts everything of a backup back (files and folders only where nothing has taken their place). Returns what couldn't be.</summary>
    public static List<string> Undo(BackupRecord record, IProgress<Step>? progress, CancellationToken ct)
    {
        var problems = new List<string>();
        var n = 0;
        foreach (var item in Enumerable.Reverse(record.Items))
        {
            ct.ThrowIfCancellationRequested();
            if (item.Restored) { n++; continue; }
            progress?.Report(new Step((double)n++ / Math.Max(1, record.Items.Count), item.Original));
            try
            {
                switch (item.Kind)
                {
                    case LeftoverKind.Folder:
                    case LeftoverKind.File:
                        var stored = Path.Combine(record.Folder, item.Stored!);
                        if (item.Partial && item.Kind == LeftoverKind.Folder && Directory.Exists(item.Original)) { CopyMissing(stored, item.Original); break; }
                        if (item.Partial && item.Kind == LeftoverKind.File && File.Exists(item.Original)) break;   // it never went
                        if (File.Exists(item.Original) || Directory.Exists(item.Original)) { problems.Add(item.Original + ": something new is there now; left as it is."); continue; }
                        Directory.CreateDirectory(Path.GetDirectoryName(item.Original)!);
                        MoveAway(stored, item.Original, item.Kind == LeftoverKind.Folder);
                        break;
                    case LeftoverKind.Key:
                        RegExe($"import \"{Path.Combine(record.Folder, item.Stored!)}\" {ViewFlag(item.View)}");
                        break;
                    case LeftoverKind.Value:
                        using (var hive = RegistryKey.OpenBaseKey(item.Hive, item.View))
                        using (var k = hive.CreateSubKey(item.Key!))
                            k.SetValue(item.ValueName ?? "", Decode(item.ValueData ?? "", item.ValueKind), item.ValueKind);
                        break;
                }
                item.Restored = true;
                Save(record);
            }
            catch (Exception e)
            {
                Log.Write(e, "Undo " + item.Original);
                problems.Add(item.Original + ": " + Why(e));
            }
        }
        record.Undone = record.Items.All(i => i.Restored);   // what couldn't go back yet can be tried again
        Save(record);
        return problems;
    }

    // ---------- the history ----------

    public static List<BackupRecord> List()
    {
        var list = new List<BackupRecord>();
        if (!Directory.Exists(Paths.Backups)) return list;
        foreach (var dir in Directory.GetDirectories(Paths.Backups))
        {
            try
            {
                var file = Path.Combine(dir, "backup.json");
                if (!File.Exists(file)) continue;
                var r = JsonSerializer.Deserialize<BackupRecord>(File.ReadAllText(file));
                if (r is null) continue;
                r.Folder = dir;
                r.Size = Native.FolderSize(dir);
                list.Add(r);
            }
            catch (Exception e) { Log.Write(e, "Backup " + dir); }
        }
        return list.OrderByDescending(r => r.When).ToList();
    }

    public static void Delete(BackupRecord record)
    {
        if (!Directory.Exists(record.Folder)) return;
        ClearReadOnly(record.Folder);
        Directory.Delete(record.Folder, true);
    }

    /// <summary>Deletes backups older than the setting allows (at start).</summary>
    public static void Purge(int days)
    {
        if (days <= 0) return;
        try
        {
            foreach (var r in List().Where(r => r.When < DateTime.Now.AddDays(-days)))
                try { Delete(r); } catch (Exception e) { Log.Write(e, "Purge " + r.Folder); }
        }
        catch (Exception e) { Log.Write(e, "Purge"); }
    }

    private static void Save(BackupRecord r)
    {
        // whole or not at all: without it the copies can't be put back
        var file = Path.Combine(r.Folder, "backup.json");
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(r, Json));
        File.Move(file + ".tmp", file, overwrite: true);
    }

    // ---------- helpers ----------

    internal static string Encode(object data, RegistryValueKind kind) => kind switch
    {
        RegistryValueKind.MultiString => string.Join('\0', (string[])data),
        RegistryValueKind.Binary => System.Convert.ToBase64String((byte[])data),
        RegistryValueKind.None => System.Convert.ToBase64String(data as byte[] ?? []),
        _ => System.Convert.ToString(data, System.Globalization.CultureInfo.InvariantCulture) ?? ""
    };

    internal static object Decode(string text, RegistryValueKind kind) => kind switch
    {
        RegistryValueKind.MultiString => text.Length == 0 ? Array.Empty<string>() : text.Split('\0'),
        RegistryValueKind.Binary or RegistryValueKind.None => System.Convert.FromBase64String(text),
        RegistryValueKind.DWord => unchecked((int)long.Parse(text, System.Globalization.CultureInfo.InvariantCulture)),
        RegistryValueKind.QWord => long.Parse(text, System.Globalization.CultureInfo.InvariantCulture),
        _ => text
    };

    private static string ViewFlag(RegistryView view) => view == RegistryView.Registry32 ? "/reg:32" : "/reg:64";

    private static void RegExe(string args)
    {
        using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "reg.exe"), args)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true
        })!;
        var error = p.StandardError.ReadToEndAsync();
        p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException("reg.exe: " + error.Result.Trim());
    }

    private static string Why(Exception e) => e switch
    {
        UnauthorizedAccessException => "Windows didn't allow it (it needs admin rights, or a file is in use).",
        IOException => "a file is in use or protected (" + e.Message.Split('\n')[0] + ")",
        System.Security.SecurityException => "Windows didn't allow it (it needs admin rights).",
        _ => e.Message.Split('\n')[0]
    };

    private static readonly char[] Invalid = Path.GetInvalidFileNameChars();

    private static string Safe(string title)
    {
        var s = new string(title.Select(c => Invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return s.Length > 40 ? s[..40].Trim() : s;
    }
}
