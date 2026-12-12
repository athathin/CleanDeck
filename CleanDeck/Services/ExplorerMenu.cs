using Microsoft.Win32;

namespace CleanDeck.Services;

/// <summary>
/// "Uninstall with CleanDeck" on programs (.exe), shortcuts and folders in File Explorer's right-click menu (under "Show
/// more options" on Windows 11). Written for this user only (HKCU\Software\Classes); it starts CleanDeck with
/// <c>--which "path"</c>.
/// </summary>
internal static class ExplorerMenu
{
    public const string Verb = "CleanDeck.Uninstall";
    public const string Label = "Uninstall with CleanDeck";
    private static readonly string[] Types = ["exefile", "lnkfile", "Directory"];

    /// <summary>Adds (or refreshes) the menu entries for <paramref name="exe"/>. <paramref name="classes"/> = HKCU\Software\Classes unless a test gives its own.</summary>
    public static void Register(string exe, string classes = @"Software\Classes")
    {
        foreach (var type in Types)
        {
            using var k = Registry.CurrentUser.CreateSubKey($@"{classes}\{type}\shell\{Verb}");
            k.SetValue("MUIVerb", Label);
            k.SetValue("Icon", $"\"{exe}\",0");
            using var c = k.CreateSubKey("command");
            c.SetValue("", $"\"{exe}\" --which \"%1\"");
        }
    }

    public static void Unregister(string classes = @"Software\Classes")
    {
        foreach (var type in Types)
            try { Registry.CurrentUser.DeleteSubKeyTree($@"{classes}\{type}\shell\{Verb}", false); } catch { }
    }

    /// <summary>The program the menu starts now, or null when it isn't there.</summary>
    public static string? RegisteredExe(string classes = @"Software\Classes")
    {
        using var k = Registry.CurrentUser.OpenSubKey($@"{classes}\exefile\shell\{Verb}\command");
        return k?.GetValue("") is string cmd ? Commands.Split(cmd).Exe : null;
    }

    /// <summary>At start: the menu follows the setting, pointing at this copy of CleanDeck (never for a test copy).</summary>
    public static void Sync(bool wanted, string exe)
    {
        try
        {
            if (Paths.TestCopy) return;
            if (!wanted) { if (RegisteredExe() is not null) Unregister(); return; }
            if (!string.Equals(RegisteredExe(), exe, StringComparison.OrdinalIgnoreCase)) Register(exe);
        }
        catch (Exception e) { Log.Write(e, "Explorer menu"); }
    }
}
