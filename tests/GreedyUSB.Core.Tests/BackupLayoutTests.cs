using GreedyUSB.Core;

namespace GreedyUSB.Core.Tests;

public sealed class BackupLayoutTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "GreedyUSBTests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch { /* best effort */ }
    }

    [Fact]
    public void Folder_uses_label_and_serial()
    {
        var drive = new DriveIdentity { Letter = "E:", Label = "MY:STICK", VolumeSerial = "1A2B-3C4D" };
        Assert.Equal(Path.Combine(_root, "MY_STICK [1A2B-3C4D]"), BackupLayout.ResolveDriveFolder(_root, drive));
    }

    [Fact]
    public void Existing_folder_is_reused_after_label_change()
    {
        Directory.CreateDirectory(Path.Combine(_root, "OLDNAME [1A2B-3C4D]"));
        var drive = new DriveIdentity { Letter = "E:", Label = "NEWNAME", VolumeSerial = "1A2B-3C4D" };
        Assert.Equal(Path.Combine(_root, "OLDNAME [1A2B-3C4D]"), BackupLayout.ResolveDriveFolder(_root, drive));
    }

    [Fact]
    public void Config_roundtrips_and_validates()
    {
        var path = Path.Combine(_root, "config.json");
        var cfg = new BackupConfig { BackupRoot = @"E:\Backups", MinFreeSpaceGB = 2.5, Blacklist = ["label:X"] };
        ConfigStore.Save(path, cfg);

        var loaded = ConfigStore.Load(path, out var error);

        Assert.Null(error);
        Assert.Equal(@"E:\Backups", loaded.BackupRoot);
        Assert.Equal(2.5, loaded.MinFreeSpaceGB);
        Assert.Equal(new[] { "label:X" }, loaded.Blacklist);
    }

    [Fact]
    public void Relative_backup_root_is_rejected() =>
        Assert.NotEmpty(new BackupConfig { BackupRoot = "backups" }.Validate());
}
