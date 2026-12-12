using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace CleanDeck.Services;

/// <summary>Windows restore points (System Restore), made before uninstalling.</summary>
internal static class RestorePoint
{
    /// <summary>Why a restore point couldn't be made (shown to the user).</summary>
    internal sealed class Failed(string message) : Exception(message);

    private const string Key = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore";
    private const string Frequency = "SystemRestorePointCreationFrequency";

    /// <summary>
    /// Makes a restore point named <paramref name="description"/>. Windows normally makes at most one a day for programs, so
    /// that limit is lifted for the moment and put back afterwards. Needs admin rights.
    /// </summary>
    public static void Create(string description)
    {
        if (!Native.IsElevated) throw new Failed("Making a restore point needs admin rights. Start CleanDeck as administrator.");
        using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = hive.CreateSubKey(Key, writable: true);
        var old = key.GetValue(Frequency);
        key.SetValue(Frequency, 0, RegistryValueKind.DWord);
        try
        {
            var info = new Info { EventType = 100, Type = 1, Description = description.Length > 250 ? description[..250] : description };   // BEGIN_SYSTEM_CHANGE, APPLICATION_UNINSTALL
            if (!SRSetRestorePointW(ref info, out var status))
                throw new Failed(status.Status switch
                {
                    1058 => "System Restore is turned off on this PC (Control Panel › Recovery › Configure System Restore).",
                    112 => "There isn't enough disk space for a restore point.",
                    _ => $"Windows couldn't make a restore point (error {status.Status})."
                });
            var end = new Info { EventType = 101, Type = 1, Sequence = status.Sequence };   // END_SYSTEM_CHANGE
            SRSetRestorePointW(ref end, out _);
        }
        catch (DllNotFoundException) { throw new Failed("System Restore isn't available on this PC."); }
        catch (EntryPointNotFoundException) { throw new Failed("System Restore isn't available on this PC."); }
        finally
        {
            if (old is null) key.DeleteValue(Frequency, throwOnMissingValue: false);
            else key.SetValue(Frequency, old, RegistryValueKind.DWord);
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1, CharSet = CharSet.Unicode)]
    private struct Info
    {
        public int EventType;
        public int Type;
        public long Sequence;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Description;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct MgrStatus
    {
        public int Status;
        public long Sequence;
    }

    [DllImport("srclient.dll", CharSet = CharSet.Unicode)]
    private static extern bool SRSetRestorePointW(ref Info info, out MgrStatus status);
}
