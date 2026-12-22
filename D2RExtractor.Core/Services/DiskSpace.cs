using D2RExtractor.Models;

namespace D2RExtractor.Services;

/// <summary>Whether there is room for what an extraction is about to write.</summary>
public static class DiskSpace
{
    private const long Gigabyte = 1024L * 1024 * 1024;

    /// <summary>
    /// One warning for each disk that looks too full, across every active destination.
    ///
    /// <para>
    /// The destinations are what gets written to, not the game folder. Those sharing a disk also
    /// share its free space, so their requirements are added together per disk.
    /// </para>
    /// </summary>
    public static IReadOnlyList<string> Warnings(D2RInstallation install, AppPreferences preferences)
    {
        long each = (preferences.ExtractInternationalFiles ? 50L : 48L) * Gigabyte;

        return install.ActiveTargets
            .GroupBy(t => VolumeKey(t.FolderPath))
            .Select(g =>
            {
                int count = g.Count();
                string? warning = CascExtractorService.CheckDiskSpace(g.First().FolderPath, each * count);
                return warning is null || count == 1
                    ? warning
                    : $"{warning}\n\n{count} destinations share this drive, so they need {count}× the space.";
            })
            .OfType<string>()
            .ToList();
    }

    /// <summary>
    /// Identifies the filesystem holding a path. On Unix, DriveInfo built from a path keeps that
    /// path as its name and exposes no device id, so two paths that report the same total and
    /// free bytes are treated as one filesystem.
    /// </summary>
    private static string VolumeKey(string path)
    {
        try
        {
            var volume = CascExtractorService.FindVolume(path);
            if (volume == null) return path;
            return OperatingSystem.IsWindows()
                ? volume.Name.ToUpperInvariant()
                : $"{volume.TotalSize}:{volume.AvailableFreeSpace}";
        }
        catch
        {
            return path;
        }
    }
}
