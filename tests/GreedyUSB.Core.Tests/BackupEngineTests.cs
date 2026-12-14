using GreedyUSB.Core;

namespace GreedyUSB.Core.Tests;

public sealed class BackupEngineTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "GreedyUSBTests", Guid.NewGuid().ToString("N"));
    private readonly string _source;
    private readonly string _dest;
    private readonly string _versions;

    public BackupEngineTests()
    {
        _source = Path.Combine(_root, "src");
        _dest = Path.Combine(_root, "dst");
        _versions = Path.Combine(_root, "ver");
        Directory.CreateDirectory(_source);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch { /* best effort */ }
    }

    private void Write(string rel, string content, DateTime? modified = null)
    {
        var path = Path.Combine(_source, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        if (modified is not null)
            File.SetLastWriteTimeUtc(path, modified.Value);
    }

    private BackupEngine Engine(string[]? exclusions = null, string? versions = null, Func<long>? free = null, long minFree = 0) =>
        new(new BackupOptions
        {
            SourceRoot = _source,
            DestinationRoot = _dest,
            VersionsRoot = versions,
            Exclusions = new IgnoreMatcher(exclusions ?? []),
            FreeSpaceProvider = free,
            MinFreeBytes = minFree,
        });

    [Fact]
    public void Copies_tree_and_preserves_timestamps()
    {
        var stamp = new DateTime(2024, 5, 6, 7, 8, 10, DateTimeKind.Utc);
        Write("a.txt", "alpha", stamp);
        Write(@"sub\deeper\b.txt", "bravo");

        var engine = Engine();
        var result = engine.Run(CancellationToken.None);

        Assert.Equal(BackupOutcome.Completed, result.Outcome);
        Assert.Equal(2, engine.Progress.FilesCopied);
        Assert.Equal("alpha", File.ReadAllText(Path.Combine(_dest, "a.txt")));
        Assert.Equal("bravo", File.ReadAllText(Path.Combine(_dest, @"sub\deeper\b.txt")));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(Path.Combine(_dest, "a.txt")));
        Assert.Empty(Directory.GetFiles(_dest, "*" + BackupEngine.PartialSuffix, SearchOption.AllDirectories));
    }

    [Fact]
    public void Second_run_copies_nothing()
    {
        Write("a.txt", "alpha");
        Engine().Run(CancellationToken.None);

        var engine = Engine();
        var result = engine.Run(CancellationToken.None);

        Assert.Equal(BackupOutcome.Completed, result.Outcome);
        Assert.Equal(0, engine.Progress.FilesCopied);
        Assert.Equal(1, engine.Progress.FilesUpToDate);
    }

    [Fact]
    public void Changed_file_is_recopied_and_old_version_kept()
    {
        Write("a.txt", "v1", new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Engine().Run(CancellationToken.None);

        Write("a.txt", "version2", new DateTime(2024, 2, 1, 0, 0, 0, DateTimeKind.Utc));
        var engine = Engine(versions: _versions);
        engine.Run(CancellationToken.None);

        Assert.Equal(1, engine.Progress.FilesCopied);
        Assert.Equal("version2", File.ReadAllText(Path.Combine(_dest, "a.txt")));
        Assert.Equal("v1", File.ReadAllText(Path.Combine(_versions, "a.txt")));
    }

    [Fact]
    public void Deleted_source_files_are_kept_in_backup()
    {
        Write("a.txt", "alpha");
        Engine().Run(CancellationToken.None);
        File.Delete(Path.Combine(_source, "a.txt"));

        Engine().Run(CancellationToken.None);

        Assert.True(File.Exists(Path.Combine(_dest, "a.txt")));
    }

    [Fact]
    public void Exclusions_are_applied()
    {
        Write("keep.txt", "k");
        Write("junk.tmp", "j");
        Write(@"cache\x.bin", "x");

        var engine = Engine(["*.tmp", "cache/"]);
        engine.Run(CancellationToken.None);

        Assert.True(File.Exists(Path.Combine(_dest, "keep.txt")));
        Assert.False(File.Exists(Path.Combine(_dest, "junk.tmp")));
        Assert.False(Directory.Exists(Path.Combine(_dest, "cache")));
        Assert.Equal(1, engine.Progress.FilesExcluded);
    }

    [Fact]
    public void Cancellation_stops_and_leaves_no_partial_files()
    {
        Write("a.txt", "alpha");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = Engine().Run(cts.Token);

        Assert.Equal(BackupOutcome.Cancelled, result.Outcome);
        Assert.False(File.Exists(Path.Combine(_dest, "a.txt")));
    }

    [Fact]
    public void Stops_when_free_space_threshold_would_be_crossed()
    {
        Write("a.txt", new string('x', 1000));
        Write("b.txt", new string('y', 1000));

        // 1500 bytes free, keep 1000 free -> nothing fits.
        var result = Engine(free: () => 1500, minFree: 1000).Run(CancellationToken.None);

        Assert.Equal(BackupOutcome.InsufficientSpace, result.Outcome);
        Assert.False(File.Exists(Path.Combine(_dest, "a.txt")));
    }

    [Fact]
    public void Missing_source_reports_removed()
    {
        Directory.Delete(_source);
        Assert.Equal(BackupOutcome.SourceRemoved, Engine().Run(CancellationToken.None).Outcome);
    }

    [Fact]
    public void Source_file_is_not_locked_against_writers_during_copy()
    {
        Write("a.txt", "alpha");
        // Simulate another process holding the file open for writing; we must still be able to read it.
        using var other = new FileStream(Path.Combine(_source, "a.txt"), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);

        var result = Engine().Run(CancellationToken.None);

        Assert.Equal(BackupOutcome.Completed, result.Outcome);
    }
}
