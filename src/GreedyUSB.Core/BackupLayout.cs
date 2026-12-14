namespace GreedyUSB.Core;

/// <summary>
/// Destination layout:
///   {root}\{Label} [{VolumeSerial}]\...                        mirror of the drive
///   {root}\_versions\{Label} [{VolumeSerial}]\{timestamp}\...  previous copies of changed files
/// </summary>
public static class BackupLayout
{
    public const string VersionsFolderName = "_versions";

    public static string ResolveDriveFolder(string backupRoot, DriveIdentity drive)
    {
        Directory.CreateDirectory(backupRoot);
        var suffix = $" [{drive.Key}]";

        // Reuse an existing folder for this volume even if the label has changed since.
        var existing = Directory.EnumerateDirectories(backupRoot)
            .FirstOrDefault(d => Path.GetFileName(d).EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
            return existing;

        var label = SanitizeName(drive.Label);
        return Path.Combine(backupRoot, (label.Length > 0 ? label : "USB") + suffix);
    }

    public static string VersionsFolder(string backupRoot, string driveFolder, DateTime localTime) =>
        Path.Combine(backupRoot, VersionsFolderName, Path.GetFileName(driveFolder), localTime.ToString("yyyyMMdd-HHmmss"));

    public static string SanitizeName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = name.Select(c => invalid.Contains(c) ? '_' : c).ToArray();
        return new string(chars).Trim().TrimEnd('.');
    }
}
