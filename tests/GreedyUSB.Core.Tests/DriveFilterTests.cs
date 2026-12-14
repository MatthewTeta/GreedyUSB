using GreedyUSB.Core;

namespace GreedyUSB.Core.Tests;

public class DriveFilterTests
{
    // Pick a letter that is neither the system drive nor the backup destination.
    private static readonly string TestLetter =
        char.ToUpperInvariant((Path.GetPathRoot(Environment.SystemDirectory) ?? "C")[0]) == 'Q' ? "R:" : "Q:";

    private static DriveIdentity Drive(string label = "KINGSTON", string serial = "1A2B-3C4D", bool removable = true, string bus = "Usb") => new()
    {
        Letter = TestLetter,
        Label = label,
        VolumeSerial = serial,
        Model = "Kingston DataTraveler 3.0",
        HardwareSerial = "60A44C3FAE22EEC0",
        BusType = bus,
        IsRemovable = removable,
    };

    private static BackupConfig Config(DriveFilterMode mode = DriveFilterMode.AllExceptBlacklist,
        string[]? white = null, string[]? black = null) => new()
    {
        BackupRoot = @"Z:\Backup",
        FilterMode = mode,
        Whitelist = (white ?? []).ToList(),
        Blacklist = (black ?? []).ToList(),
    };

    [Fact]
    public void Removable_drive_allowed_by_default() =>
        Assert.True(DriveFilter.Evaluate(Drive(), Config()).Allowed);

    [Fact]
    public void Fixed_usb_disk_requires_opt_in()
    {
        var drive = Drive(removable: false);
        Assert.False(DriveFilter.Evaluate(drive, Config()).Allowed);

        var cfg = Config();
        cfg.IncludeUsbFixedDisks = true;
        Assert.True(DriveFilter.Evaluate(drive, cfg).Allowed);
        Assert.False(DriveFilter.Evaluate(Drive(removable: false, bus: "Sata"), cfg).Allowed);
    }

    [Fact]
    public void Blacklist_excludes()
    {
        var (allowed, reason) = DriveFilter.Evaluate(Drive(), Config(black: ["label:KING*"]));
        Assert.False(allowed);
        Assert.Equal("blacklisted", reason);
    }

    [Fact]
    public void Whitelist_mode_requires_match()
    {
        Assert.False(DriveFilter.Evaluate(Drive(), Config(DriveFilterMode.WhitelistOnly)).Allowed);
        Assert.True(DriveFilter.Evaluate(Drive(), Config(DriveFilterMode.WhitelistOnly, white: ["serial:1A2B-3C4D"])).Allowed);
    }

    [Fact]
    public void Blacklist_wins_over_whitelist() =>
        Assert.False(DriveFilter.Evaluate(Drive(),
            Config(DriveFilterMode.WhitelistOnly, white: ["KINGSTON"], black: ["model:*DataTraveler*"])).Allowed);

    [Fact]
    public void Manual_backup_ignores_lists_but_not_safety_checks()
    {
        Assert.True(DriveFilter.Evaluate(Drive(), Config(black: ["*"]), ignoreLists: true).Allowed);
        Assert.False(DriveFilter.Evaluate(Drive(removable: false, bus: "Sata"), Config(), ignoreLists: true).Allowed);
    }

    [Fact]
    public void Drive_holding_backup_destination_is_never_eligible()
    {
        var cfg = Config();
        cfg.BackupRoot = TestLetter + @"\Backups";
        Assert.False(DriveFilter.Evaluate(Drive(), cfg, ignoreLists: true).Allowed);
    }

    [Theory]
    [InlineData("KINGSTON", true)]
    [InlineData("kingston", true)]
    [InlineData("KING?TON", true)]
    [InlineData("label:KINGSTON", true)]
    [InlineData("label:1A2B-3C4D", false)]
    [InlineData("serial:1A2B3C4D", true)]
    [InlineData("1A2B-3C4D", true)]
    [InlineData("hwserial:60A44C3FAE22EEC0", true)]
    [InlineData("model:*Traveler*", true)]
    [InlineData("SANDISK", false)]
    [InlineData("# KINGSTON", false)]
    [InlineData("", false)]
    public void Entry_matching(string entry, bool expected) =>
        Assert.Equal(expected, DriveFilter.Matches(entry, Drive()));

    [Fact]
    public void Letter_entry_matches_with_or_without_prefix()
    {
        Assert.True(DriveFilter.Matches("letter:" + TestLetter, Drive()));
        Assert.True(DriveFilter.Matches(TestLetter, Drive()));
    }
}
