using Windows.ApplicationModel;
using Windows.Management.Deployment;

namespace CleanDeck.Services;

/// <summary>Microsoft Store and built-in Windows apps of this user (Windows' PackageManager).</summary>
internal static class StoreApps
{
    /// <summary>
    /// This user's apps. Frameworks and resource packages are never listed; Windows' own parts that can't be removed only
    /// with <paramref name="system"/>.
    /// </summary>
    public static List<InstalledProgram> List(bool system)
    {
        var list = new List<InstalledProgram>();
        foreach (var p in new PackageManager().FindPackagesForUser(""))
        {
            try
            {
                if (p.IsFramework || p.IsResourcePackage) continue;
                var removable = p.SignatureKind != PackageSignatureKind.System;
                if (!removable && !system) continue;
                list.Add(new InstalledProgram
                {
                    Name = Try(() => p.DisplayName) is { Length: > 0 } dn && !dn.StartsWith("ms-resource:", StringComparison.Ordinal) ? dn : p.Id.Name,
                    Publisher = Try(() => p.PublisherDisplayName) is { Length: > 0 } pub && !pub.StartsWith("ms-resource:", StringComparison.Ordinal) ? pub : "",
                    Version = $"{p.Id.Version.Major}.{p.Id.Version.Minor}.{p.Id.Version.Build}.{p.Id.Version.Revision}",
                    Installed = Try(() => p.InstalledDate.LocalDateTime) is { Year: > 2000 } d ? d : null,
                    InstallLocation = Try(() => p.InstalledPath),
                    IconSpec = Try(() => p.Logo?.LocalPath),
                    Package = p.Id.FullName,
                    IsSystem = !removable,
                    Removable = removable
                });
            }
            catch (Exception e) { Log.Write(e, "Store app " + p.Id.FullName); }
        }
        return list;
    }

    private static T? Try<T>(Func<T> get)
    {
        try { return get(); }
        catch { return default; }
    }

    public static bool Has(string fullName)
    {
        try { return new PackageManager().FindPackageForUser("", fullName) is not null; }
        catch { return false; }
    }

    /// <summary>Removes a Store app for this user (Windows deletes its data too).</summary>
    public static void Remove(string fullName, IProgress<Step>? progress, CancellationToken ct)
    {
        var op = new PackageManager().RemovePackageAsync(fullName);
        op.Progress = (_, p) => progress?.Report(new Step(p.percentage / 100.0, null));
        var task = op.AsTask(ct);
        var result = task.GetAwaiter().GetResult();
        if (result.ExtendedErrorCode is { } error && error.HResult != 0)
            throw new InvalidOperationException(result.ErrorText is { Length: > 0 } t ? t : error.Message);
    }
}
