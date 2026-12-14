using System.Text.RegularExpressions;

namespace GreedyUSB.Core;

public static class DriveFilter
{
    private static readonly string[] Fields = ["label", "serial", "hwserial", "model", "letter"];

    /// <summary>
    /// Decides whether a drive should be backed up. <paramref name="ignoreLists"/> is used for
    /// manual "back up now" requests, which bypass the white/blacklists but not the safety checks.
    /// </summary>
    public static (bool Allowed, string Reason) Evaluate(DriveIdentity drive, BackupConfig config, bool ignoreLists = false)
    {
        var systemRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? "";
        if (SameLetter(drive.Letter, systemRoot))
            return (false, "system drive");

        var backupRoot = SafeRoot(config.BackupRoot);
        if (SameLetter(drive.Letter, backupRoot))
            return (false, "backup destination is on this drive");

        bool typeOk = drive.IsRemovable
            || (config.IncludeUsbFixedDisks && string.Equals(drive.BusType, "Usb", StringComparison.OrdinalIgnoreCase));
        if (!typeOk)
            return (false, drive.BusType == "Usb" ? "USB fixed disk (enable \"Include USB hard disks\")" : "not a removable drive");

        if (ignoreLists)
            return (true, "");

        if (config.Blacklist.Any(e => Matches(e, drive)))
            return (false, "blacklisted");

        if (config.FilterMode == DriveFilterMode.WhitelistOnly && !config.Whitelist.Any(e => Matches(e, drive)))
            return (false, "not whitelisted");

        return (true, "");
    }

    /// <summary>
    /// Matches one white/blacklist entry. Format: [field:]pattern with * and ? wildcards.
    /// Without a field prefix the pattern is tried against every identifier.
    /// </summary>
    public static bool Matches(string entry, DriveIdentity drive)
    {
        var text = (entry ?? "").Trim();
        if (text.Length == 0 || text[0] == '#')
            return false;

        string? field = null;
        int colon = text.IndexOf(':');
        if (colon > 0)
        {
            var candidate = text[..colon].Trim().ToLowerInvariant();
            if (Fields.Contains(candidate))
            {
                field = candidate;
                text = text[(colon + 1)..].Trim();
            }
        }
        if (text.Length == 0)
            return false;

        IEnumerable<string> values = field switch
        {
            "label" => [drive.Label],
            "serial" => [drive.VolumeSerial, drive.VolumeSerial.Replace("-", "")],
            "hwserial" => [drive.HardwareSerial],
            "model" => [drive.Model],
            "letter" => [drive.Letter, drive.Letter.TrimEnd(':')],
            _ => [drive.Label, drive.VolumeSerial, drive.VolumeSerial.Replace("-", ""),
                  drive.HardwareSerial, drive.Model, drive.Letter],
        };

        var regex = WildcardToRegex(text);
        return values.Any(v => !string.IsNullOrEmpty(v) && regex.IsMatch(v));
    }

    private static Regex WildcardToRegex(string pattern) =>
        new("^" + Regex.Escape(pattern).Replace(@"\*", ".*").Replace(@"\?", ".") + "$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static bool SameLetter(string letter, string root) =>
        root.Length >= 2 && root[1] == ':' && letter.Length >= 1
        && char.ToUpperInvariant(letter[0]) == char.ToUpperInvariant(root[0]);

    private static string SafeRoot(string path)
    {
        try { return Path.GetPathRoot(path) ?? ""; }
        catch (ArgumentException) { return ""; }
    }
}
