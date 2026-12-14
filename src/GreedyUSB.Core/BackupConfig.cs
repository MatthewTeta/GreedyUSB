using System.Text.Json;

namespace GreedyUSB.Core;

public enum DriveFilterMode
{
    /// <summary>Back up every eligible drive unless it matches the blacklist.</summary>
    AllExceptBlacklist,

    /// <summary>Back up only drives matching the whitelist (blacklist still wins).</summary>
    WhitelistOnly,
}

public sealed class BackupConfig
{
    public string BackupRoot { get; set; } = @"D:\GreedyUSB";

    /// <summary>Copying stops when free space on the destination would drop below this.</summary>
    public double MinFreeSpaceGB { get; set; } = 10;

    public DriveFilterMode FilterMode { get; set; } = DriveFilterMode.AllExceptBlacklist;

    /// <summary>
    /// One entry per line. Wildcards * and ?. Optional field prefix:
    /// label:, serial:, hwserial:, model:, letter:. Lines starting with # are comments.
    /// </summary>
    public List<string> Whitelist { get; set; } = [];

    public List<string> Blacklist { get; set; } = [];

    /// <summary>.gitignore-style patterns, relative to the drive root.</summary>
    public List<string> Exclusions { get; set; } = DefaultExclusions();

    /// <summary>Also back up USB disks that Windows reports as fixed (external HDD/SSD, some fast sticks).</summary>
    public bool IncludeUsbFixedDisks { get; set; }

    /// <summary>Move the previous copy of a changed file to _versions instead of overwriting it.</summary>
    public bool KeepPreviousVersions { get; set; } = true;

    public bool BackupDrivesPresentAtStartup { get; set; } = true;

    public bool LowPriorityIo { get; set; } = true;

    public bool ShowNotifications { get; set; } = true;

    /// <summary>Wait after a volume arrives before probing it (lets Windows finish mounting).</summary>
    public int SettleDelaySeconds { get; set; } = 3;

    /// <summary>Fallback polling interval in case a device notification is missed.</summary>
    public int PollIntervalSeconds { get; set; } = 10;

    public static List<string> DefaultExclusions() =>
    [
        "# Windows / macOS system folders",
        "System Volume Information/",
        "$RECYCLE.BIN/",
        "RECYCLER/",
        ".Trashes/",
        ".Spotlight-V100/",
        ".fseventsd/",
        ".TemporaryItems/",
        "# Junk files",
        "Thumbs.db",
        "desktop.ini",
        ".DS_Store",
        "._*",
        "~$*",
    ];

    public long MinFreeBytes => (long)(Math.Max(0, MinFreeSpaceGB) * 1024 * 1024 * 1024);

    public void Normalize()
    {
        BackupRoot = (BackupRoot ?? "").Trim();
        Whitelist = CleanLines(Whitelist);
        Blacklist = CleanLines(Blacklist);
        Exclusions = CleanLines(Exclusions);
    }

    public List<string> Validate()
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(BackupRoot) || !Path.IsPathFullyQualified(BackupRoot))
            errors.Add("Backup folder must be an absolute path (e.g. D:\\GreedyUSB).");
        if (double.IsNaN(MinFreeSpaceGB) || MinFreeSpaceGB < 0)
            errors.Add("Minimum free space must be zero or more.");
        if (PollIntervalSeconds is < 2 or > 3600)
            errors.Add("Poll interval must be between 2 and 3600 seconds.");
        if (SettleDelaySeconds is < 0 or > 300)
            errors.Add("Settle delay must be between 0 and 300 seconds.");
        foreach (var line in Exclusions)
        {
            if (!IgnoreMatcher.TryValidate(line, out var error))
                errors.Add($"Exclusion \"{line}\": {error}");
        }
        return errors;
    }

    public BackupConfig Clone() => Json.Clone(this);

    private static List<string> CleanLines(List<string>? lines) =>
        (lines ?? []).Select(l => (l ?? "").Trim()).Where(l => l.Length > 0).ToList();
}

public static class ConfigStore
{
    /// <summary>Loads the config; on any problem returns defaults and sets <paramref name="error"/>.</summary>
    public static BackupConfig Load(string path, out string? error)
    {
        error = null;
        try
        {
            if (!File.Exists(path))
                return new BackupConfig();
            var cfg = JsonSerializer.Deserialize<BackupConfig>(File.ReadAllText(path), Json.File) ?? new BackupConfig();
            cfg.Normalize();
            var problems = cfg.Validate();
            if (problems.Count > 0)
            {
                error = "Invalid configuration, using defaults: " + string.Join(" ", problems);
                return new BackupConfig();
            }
            return cfg;
        }
        catch (Exception ex)
        {
            error = $"Could not read {path}, using defaults: {ex.Message}";
            return new BackupConfig();
        }
    }

    public static void Save(string path, BackupConfig config) =>
        AtomicFile.WriteAllText(path, JsonSerializer.Serialize(config, Json.File));
}
