using Microsoft.Win32;
using Slop.Core.Common;

namespace Slop.Core.Hardware;

/// <summary>How large the Windows page file is allowed to become.</summary>
public static class PageFile
{
    private const string SettingsKey = @"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management";

    /// <summary>The drive is written as "?" when Windows chooses it.</summary>
    private const char AnyDrive = '?';

    /// <returns>The size limit and the free space on the drives that hold the file.</returns>
    public static (long Maximum, long DiskFree) Read(long ramTotal)
    {
        using var key = Registry.LocalMachine.OpenSubKey(SettingsKey);
        var entries = key?.GetValue("PagingFiles") as string[] ?? [];
        var maximum = 0L;
        var diskFree = 0L;
        foreach (var entry in entries.Where(entry => entry.Length > 0))
        {
            var root = entry[0] == AnyDrive ? Path.GetPathRoot(Environment.SystemDirectory) : entry[..1] + @":\";
            var drive = new DriveInfo(root ?? @"C:\");
            if (drive.IsReady)
            {
                maximum += MaximumOf(entry, ramTotal, drive.TotalSize);
                diskFree += drive.AvailableFreeSpace;
            }
        }

        return (maximum, diskFree);
    }

    /// <param name="entry">"C:\pagefile.sys 10000 15000": the path, then the smallest and the largest size in megabytes.</param>
    internal static long MaximumOf(string entry, long ramTotal, long driveSize)
    {
        var parts = entry.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 3 && long.TryParse(parts[^1], out var megabytes) && megabytes > 0)
        {
            return megabytes * Bytes.Mebibyte;
        }

        // Without sizes Windows manages the file itself: up to three times the RAM, but at most an eighth of the drive.
        return Math.Min(Math.Max(3 * ramTotal, 4 * Bytes.Gibibyte), driveSize / 8);
    }
}
