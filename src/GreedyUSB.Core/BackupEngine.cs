namespace GreedyUSB.Core;

public enum BackupPhase { Scanning, Copying, Done }

public enum BackupOutcome
{
    Completed,
    CompletedWithErrors,
    Cancelled,
    Interrupted,        // drive eject requested mid-backup
    SourceRemoved,
    InsufficientSpace,
    Failed,
}

/// <summary>Progress counters. Written by the engine thread, read (racy but harmless) by status queries.</summary>
public sealed class BackupProgress
{
    public BackupPhase Phase { get; set; }
    public long FilesScanned { get; set; }
    public long FilesUpToDate { get; set; }
    public long FilesExcluded { get; set; }
    public long FilesToCopy { get; set; }
    public long FilesCopied { get; set; }
    public long FilesFailed { get; set; }
    public long BytesToCopy { get; set; }
    public long BytesCopied { get; set; }
    public string CurrentFile { get; set; } = "";

    public int? Percent => Phase switch
    {
        BackupPhase.Copying when BytesToCopy > 0 => (int)Math.Min(100, BytesCopied * 100 / BytesToCopy),
        BackupPhase.Copying => 0,
        BackupPhase.Done => 100,
        _ => null,
    };

    public BackupProgress Snapshot() => (BackupProgress)MemberwiseClone();
}

public sealed record BackupResult(BackupOutcome Outcome, string Message);

public sealed class BackupOptions
{
    /// <summary>Root of the source volume, e.g. "E:\".</summary>
    public required string SourceRoot { get; init; }

    /// <summary>Mirror destination for this drive.</summary>
    public required string DestinationRoot { get; init; }

    /// <summary>Where replaced files are moved; null = overwrite in place.</summary>
    public string? VersionsRoot { get; init; }

    public IgnoreMatcher Exclusions { get; init; } = IgnoreMatcher.Empty;

    public long MinFreeBytes { get; init; }

    /// <summary>Returns available bytes on the destination; null disables the check.</summary>
    public Func<long>? FreeSpaceProvider { get; init; }

    /// <summary>FAT stores local time, so a DST change shifts every timestamp by an hour.</summary>
    public bool TolerateDstShift { get; init; }

    public int BufferSize { get; init; } = 1024 * 1024;

    /// <summary>Abort after this many failures in a row (likely a dying drive).</summary>
    public int MaxConsecutiveFailures { get; init; } = 25;
}

/// <summary>
/// One-way incremental copy from a source volume to a destination folder.
/// The source is only ever opened for reading with full sharing; every handle is short-lived and
/// closed promptly on cancellation, so the drive can be ejected at any time.
/// Files deleted from the source are kept in the backup.
/// </summary>
public sealed class BackupEngine
{
    internal const string PartialSuffix = ".greedypart";

    private static readonly EnumerationOptions EnumOptions = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = true,
        ReturnSpecialDirectories = false,
        AttributesToSkip = FileAttributes.ReparsePoint,   // no junction/symlink loops
    };

    private readonly BackupOptions _options;
    private readonly Action<string>? _warn;
    private readonly byte[] _buffer;

    public BackupEngine(BackupOptions options, BackupProgress? progress = null, Action<string>? warn = null)
    {
        _options = options;
        _warn = warn;
        _buffer = new byte[Math.Max(64 * 1024, options.BufferSize)];
        Progress = progress ?? new BackupProgress();
    }

    public BackupProgress Progress { get; }

    private sealed record WorkItem(string RelativePath, long Length, DateTime ModifiedUtc, DateTime CreatedUtc);

    public BackupResult Run(CancellationToken ct)
    {
        try
        {
            if (!SourceAvailable())
                return new(BackupOutcome.SourceRemoved, "Source drive is not accessible.");

            Directory.CreateDirectory(_options.DestinationRoot);
            if (!HasSpaceFor(0))
                return new(BackupOutcome.InsufficientSpace, "Destination is already below the free-space threshold.");

            Progress.Phase = BackupPhase.Scanning;
            var work = Scan(ct);

            Progress.Phase = BackupPhase.Copying;
            int consecutiveFailures = 0;
            foreach (var item in work)
            {
                ct.ThrowIfCancellationRequested();

                if (!HasSpaceFor(item.Length))
                    return new(BackupOutcome.InsufficientSpace,
                        $"Stopped: copying {item.RelativePath} would leave less than the minimum free space.");

                try
                {
                    CopyOne(item, ct);
                    Progress.FilesCopied++;
                    consecutiveFailures = 0;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    if (!SourceAvailable())
                        return new(BackupOutcome.SourceRemoved, "Drive was removed during backup.");
                    if (IsDiskFull(ex))
                        return new(BackupOutcome.InsufficientSpace, "Destination disk is full.");

                    Progress.FilesFailed++;
                    _warn?.Invoke($"Failed to copy {item.RelativePath}: {ex.Message}");
                    if (++consecutiveFailures >= _options.MaxConsecutiveFailures)
                        return new(BackupOutcome.Failed, $"Aborted after {consecutiveFailures} consecutive errors (last: {ex.Message}).");
                }
            }

            Progress.Phase = BackupPhase.Done;
            Progress.CurrentFile = "";
            return Progress.FilesFailed > 0
                ? new(BackupOutcome.CompletedWithErrors, $"{Progress.FilesCopied} copied, {Progress.FilesFailed} failed.")
                : new(BackupOutcome.Completed, $"{Progress.FilesCopied} copied, {Progress.FilesUpToDate} up to date.");
        }
        catch (OperationCanceledException)
        {
            return new(BackupOutcome.Cancelled, "Cancelled.");
        }
        catch (Exception ex) when (!SourceAvailable())
        {
            return new(BackupOutcome.SourceRemoved, $"Drive was removed during backup ({ex.Message}).");
        }
        catch (Exception ex)
        {
            return new(BackupOutcome.Failed, ex.Message);
        }
    }

    private List<WorkItem> Scan(CancellationToken ct)
    {
        var work = new List<WorkItem>();
        var pending = new Stack<string>();
        pending.Push("");

        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var relDir = pending.Pop();
            var fullDir = relDir.Length == 0 ? _options.SourceRoot : Path.Combine(_options.SourceRoot, relDir);

            // Materialize the listing so the directory handle is closed before we do anything else.
            List<FileSystemInfo> entries;
            try
            {
                entries = new DirectoryInfo(fullDir).EnumerateFileSystemInfos("*", EnumOptions).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (!SourceAvailable())
                    throw;
                _warn?.Invoke($"Cannot list {(relDir.Length == 0 ? "\\" : relDir)}: {ex.Message}");
                continue;
            }

            foreach (var entry in entries)
            {
                var rel = relDir.Length == 0 ? entry.Name : relDir + "/" + entry.Name;
                bool isDir = (entry.Attributes & FileAttributes.Directory) != 0;

                if (_options.Exclusions.IsSelfExcluded(rel, isDir))
                {
                    if (!isDir)
                        Progress.FilesExcluded++;
                    continue;
                }

                if (isDir)
                {
                    pending.Push(rel);
                    continue;
                }

                var file = (FileInfo)entry;     // data comes from the directory listing; no extra handle
                Progress.FilesScanned++;
                if (IsUpToDate(DestinationPath(rel), file.Length, file.LastWriteTimeUtc))
                {
                    Progress.FilesUpToDate++;
                    continue;
                }

                work.Add(new WorkItem(rel, file.Length, file.LastWriteTimeUtc, file.CreationTimeUtc));
                Progress.FilesToCopy++;
                Progress.BytesToCopy += file.Length;
            }
        }

        return work;
    }

    private bool IsUpToDate(string destination, long length, DateTime modifiedUtc)
    {
        var dest = new FileInfo(destination);
        if (!dest.Exists || dest.Length != length)
            return false;

        var diff = Math.Abs((dest.LastWriteTimeUtc - modifiedUtc).TotalSeconds);
        if (diff <= 2)                          // FAT has 2-second timestamp resolution
            return true;
        return _options.TolerateDstShift && Math.Abs(diff - 3600) <= 2;
    }

    private void CopyOne(WorkItem item, CancellationToken ct)
    {
        var source = Path.Combine(_options.SourceRoot, item.RelativePath);
        var destination = DestinationPath(item.RelativePath);
        var partial = destination + PartialSuffix;
        Progress.CurrentFile = item.RelativePath;

        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        long copiedThisFile = 0;
        try
        {
            using (var input = new FileStream(source, new FileStreamOptions
            {
                Mode = FileMode.Open,
                Access = FileAccess.Read,
                Share = FileShare.ReadWrite | FileShare.Delete,
                Options = FileOptions.SequentialScan,
                BufferSize = 0,
            }))
            using (var output = new FileStream(partial, new FileStreamOptions
            {
                Mode = FileMode.Create,
                Access = FileAccess.Write,
                Share = FileShare.None,
                BufferSize = 0,
                PreallocationSize = item.Length,
            }))
            {
                int read;
                while ((read = input.Read(_buffer, 0, _buffer.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    output.Write(_buffer, 0, read);
                    copiedThisFile += read;
                    Progress.BytesCopied += read;
                }
                output.Flush(flushToDisk: true);
            }

            File.SetCreationTimeUtc(partial, item.CreatedUtc);
            File.SetLastWriteTimeUtc(partial, item.ModifiedUtc);

            if (_options.VersionsRoot is not null && File.Exists(destination))
            {
                var versioned = Path.Combine(_options.VersionsRoot, ToWindowsPath(item.RelativePath));
                Directory.CreateDirectory(Path.GetDirectoryName(versioned)!);
                File.Move(destination, versioned, overwrite: true);
            }

            File.Move(partial, destination, overwrite: true);
        }
        catch
        {
            Progress.BytesCopied -= copiedThisFile;
            TryDelete(partial);
            throw;
        }
    }

    private string DestinationPath(string relativePath) =>
        Path.Combine(_options.DestinationRoot, ToWindowsPath(relativePath));

    private static string ToWindowsPath(string relativePath) => relativePath.Replace('/', '\\');

    private bool HasSpaceFor(long bytes)
    {
        if (_options.FreeSpaceProvider is null)
            return true;
        return _options.FreeSpaceProvider() - bytes >= _options.MinFreeBytes;
    }

    private bool SourceAvailable()
    {
        try { return Directory.Exists(_options.SourceRoot); }
        catch { return false; }
    }

    private static bool IsDiskFull(Exception ex) =>
        (ex.HResult & 0xFFFF) is 112 /* ERROR_DISK_FULL */ or 39 /* ERROR_HANDLE_DISK_FULL */;

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch { /* best effort */ }
    }
}
