using System.Reflection;
using System.Threading.Channels;
using GreedyUSB.Core;

namespace GreedyUSB.Service;

/// <summary>
/// Detects drive arrivals (device notifications + polling fallback), queues backups and runs them
/// one at a time on a dedicated low-priority thread.
/// </summary>
public sealed class BackupCoordinator(ILogger<BackupCoordinator> log) : BackgroundService
{
    private const int MaxRecentJobs = 20;
    private static readonly TimeSpan EjectReleaseTimeout = TimeSpan.FromSeconds(10);

    private readonly object _gate = new();
    private readonly Channel<QueuedJob> _queue = Channel.CreateUnbounded<QueuedJob>();
    private readonly HashSet<string> _queued = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DriveIdentity> _present = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _ignoredFixed = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<JobStatus> _recent = [];
    private readonly SemaphoreSlim _rescanSignal = new(0);
    private readonly string _version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "";

    private BackupConfig _config = new();
    private string? _configError;
    private ServiceState _state = new();
    private RunningJob? _current;
    private int _forceProbe;

    private sealed record QueuedJob(string Letter, bool Manual);

    private sealed class RunningJob
    {
        public required DriveIdentity Drive { get; init; }
        public required CancellationTokenSource Cts { get; init; }
        public required bool Manual { get; init; }
        public DateTime StartedUtc { get; } = DateTime.UtcNow;
        public BackupProgress Progress { get; } = new();
        public string Destination { get; set; } = "";
        public volatile bool EjectRequested;
        public volatile bool UserCancelled;
    }

    private BackupConfig Config
    {
        get { lock (_gate) return _config; }
    }

    // ───────────────────────────── lifecycle ─────────────────────────────

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();                     // don't block host startup
        Directory.CreateDirectory(AppPaths.DataDir);
        LoadConfig();
        _state = ServiceState.Load(AppPaths.StateFile, log);
        log.LogInformation("GreedyUSB service {Version} started. Destination: {Root}. Paused: {Paused}",
            _version, Config.BackupRoot, _state.Paused);

        using var arrivals = VolumeArrivalWatcher.TryCreate(RequestRescan, out var watchError);
        if (arrivals is null)
            log.LogWarning("Device notifications unavailable ({Error}); relying on polling only", watchError);

        var worker = Task.Run(() => WorkerLoopAsync(stoppingToken), CancellationToken.None);

        bool initial = true;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                bool force = Interlocked.Exchange(ref _forceProbe, 0) == 1;
                ScanDrives(initial, force || initial);
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Drive scan failed");
            }
            initial = false;

            try
            {
                var cfg = Config;
                if (await _rescanSignal.WaitAsync(TimeSpan.FromSeconds(cfg.PollIntervalSeconds), stoppingToken))
                {
                    // Let Windows finish mounting, then coalesce bursts of notifications.
                    await Task.Delay(TimeSpan.FromSeconds(cfg.SettleDelaySeconds), stoppingToken);
                    while (_rescanSignal.Wait(0)) { }
                    Interlocked.Exchange(ref _forceProbe, 1);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        _queue.Writer.TryComplete();
        try { await worker; }
        catch (OperationCanceledException) { }
        log.LogInformation("GreedyUSB service stopped");
    }

    private void LoadConfig()
    {
        var cfg = ConfigStore.Load(AppPaths.ConfigFile, out var error);
        if (error is not null)
            log.LogError("{Error}", error);
        else if (!File.Exists(AppPaths.ConfigFile))
        {
            try { ConfigStore.Save(AppPaths.ConfigFile, cfg); }
            catch (Exception ex) { log.LogWarning("Could not write default config: {Error}", ex.Message); }
        }
        lock (_gate)
        {
            _config = cfg;
            _configError = error;
        }
    }

    private void RequestRescan() => _rescanSignal.Release();

    // ───────────────────────────── detection ─────────────────────────────

    private void ScanDrives(bool initial, bool forceProbe)
    {
        var cfg = Config;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var arrived = new List<DriveIdentity>();

        if (forceProbe)
            lock (_gate) _ignoredFixed.Clear();

        DriveInfo[] drives;
        try { drives = DriveInfo.GetDrives(); }
        catch (IOException ex)
        {
            log.LogWarning("Could not enumerate drives: {Error}", ex.Message);
            return;
        }

        foreach (var info in drives)
        {
            bool fixedCandidate = info.DriveType == DriveType.Fixed && cfg.IncludeUsbFixedDisks;
            if (info.DriveType != DriveType.Removable && !fixedCandidate)
                continue;

            var letter = info.Name[..2].ToUpperInvariant();
            DriveIdentity? known;
            lock (_gate)
            {
                _present.TryGetValue(letter, out known);
                if (known is null && _ignoredFixed.Contains(letter))
                    continue;
            }

            // Already-known drives are not touched on routine polls: no handles opened on them.
            if (known is not null && !forceProbe)
            {
                seen.Add(letter);
                continue;
            }

            var id = DriveProbe.TryProbe(info);
            if (id is null)
                continue;                       // no media / not ready
            if (!id.IsRemovable && id.BusType != "Usb")
            {
                lock (_gate) _ignoredFixed.Add(letter);   // internal disk
                continue;
            }

            seen.Add(letter);
            if (known is null || known.VolumeSerial != id.VolumeSerial)
                arrived.Add(id);
            lock (_gate) _present[letter] = id;
        }

        List<DriveIdentity> removed;
        lock (_gate)
        {
            removed = _present.Where(kv => !seen.Contains(kv.Key)).Select(kv => kv.Value).ToList();
            foreach (var drive in removed)
                _present.Remove(drive.Letter);
        }

        foreach (var drive in removed)
            log.LogInformation("Drive removed: {Drive} [{Serial}]", drive.DisplayName, drive.VolumeSerial);

        foreach (var drive in arrived)
        {
            var (allowed, reason) = DriveFilter.Evaluate(drive, cfg);
            log.LogInformation(
                "Drive connected: {Drive} serial={Serial} fs={Fs} model=\"{Model}\" hwserial=\"{Hw}\" bus={Bus} removable={Removable} size={Size} -> {Decision}",
                drive.DisplayName, drive.VolumeSerial, drive.FileSystem, drive.Model, drive.HardwareSerial,
                drive.BusType, drive.IsRemovable, Format.Bytes(drive.TotalSize), allowed ? "back up" : "skip: " + reason);

            lock (_gate)
            {
                var now = DateTime.UtcNow;
                if (!_state.Drives.TryGetValue(drive.Key, out var record))
                    _state.Drives[drive.Key] = record = new DriveRecord { Drive = drive, FirstSeenUtc = now };
                record.Drive = drive;
                record.LastSeenUtc = now;
            }

            if (!allowed)
                continue;
            if (initial && !cfg.BackupDrivesPresentAtStartup)
                continue;
            if (_state.Paused)
            {
                log.LogInformation("Automatic backups are paused; not backing up {Drive}", drive.DisplayName);
                continue;
            }
            Enqueue(drive.Letter, manual: false);
        }

        if (arrived.Count > 0)
            SaveState();
    }

    // ───────────────────────────── queue / jobs ─────────────────────────────

    private bool Enqueue(string letter, bool manual)
    {
        lock (_gate)
        {
            if (_current is not null && string.Equals(_current.Drive.Letter, letter, StringComparison.OrdinalIgnoreCase))
                return false;
            if (!_queued.Add(letter))
                return false;
        }
        return _queue.Writer.TryWrite(new QueuedJob(letter, manual));
    }

    private async Task WorkerLoopAsync(CancellationToken ct)
    {
        await foreach (var job in _queue.Reader.ReadAllAsync(ct))
        {
            DriveIdentity? drive;
            lock (_gate)
            {
                if (!_queued.Remove(job.Letter))
                    continue;                   // removed by Cancel
                _present.TryGetValue(job.Letter, out drive);
            }
            if (drive is null && job.Manual)
                drive = DriveProbe.TryProbe(new DriveInfo(job.Letter));
            if (drive is null)
            {
                log.LogInformation("Drive {Letter} is no longer present; skipping queued backup", job.Letter);
                continue;
            }

            var cfg = Config;
            var (allowed, reason) = DriveFilter.Evaluate(drive, cfg, ignoreLists: job.Manual);
            if (!allowed)
            {
                log.LogInformation("Skipping {Drive}: {Reason}", drive.DisplayName, reason);
                continue;
            }
            if (!job.Manual && _state.Paused)
                continue;

            try
            {
                // Dedicated thread: background I/O priority is per-thread and must be ended on the same thread.
                await Task.Factory.StartNew(() => RunJob(drive, cfg, job.Manual, ct),
                    CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Backup of {Drive} crashed", drive.DisplayName);
            }
        }
    }

    private void RunJob(DriveIdentity drive, BackupConfig cfg, bool manual, CancellationToken serviceToken)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(serviceToken);
        using var handlesReleased = new ManualResetEventSlim(false);
        var job = new RunningJob { Drive = drive, Cts = cts, Manual = manual };
        lock (_gate) _current = job;

        log.LogInformation("Backup started: {Drive}{Manual}", drive.DisplayName, manual ? " (manual)" : "");

        BackupResult result;
        DeviceRemovalWatcher? watcher = null;
        IDisposable? lowPriority = null;
        try
        {
            // Eject handling: when Windows asks to remove the drive, cancel and block the
            // notification until our handles are closed, so the eject succeeds.
            watcher = DeviceRemovalWatcher.TryCreate(drive.Letter, () =>
            {
                job.EjectRequested = true;
                log.LogInformation("Eject requested for {Drive}; stopping backup", drive.DisplayName);
                cts.Cancel();
                if (!handlesReleased.Wait(EjectReleaseTimeout))
                    log.LogWarning("Backup of {Drive} did not release the drive within {Timeout}s", drive.DisplayName, EjectReleaseTimeout.TotalSeconds);
            }, out var watchError);
            if (watcher is null)
                log.LogWarning("Eject monitoring unavailable for {Drive}: {Error}", drive.DisplayName, watchError);

            if (cfg.LowPriorityIo)
                lowPriority = IoPriority.EnterBackgroundMode();

            var destination = BackupLayout.ResolveDriveFolder(cfg.BackupRoot, drive);
            job.Destination = destination;
            var options = new BackupOptions
            {
                SourceRoot = drive.RootPath,
                DestinationRoot = destination,
                VersionsRoot = cfg.KeepPreviousVersions
                    ? BackupLayout.VersionsFolder(cfg.BackupRoot, destination, DateTime.Now)
                    : null,
                Exclusions = new IgnoreMatcher(cfg.Exclusions),
                MinFreeBytes = cfg.MinFreeBytes,
                FreeSpaceProvider = () => DiskSpace.GetAvailableBytes(cfg.BackupRoot),
                TolerateDstShift = drive.FileSystem.StartsWith("FAT", StringComparison.OrdinalIgnoreCase),
            };
            var engine = new BackupEngine(options, job.Progress,
                warning => log.LogWarning("[{Drive}] {Warning}", drive.Letter, warning));
            result = engine.Run(cts.Token);
        }
        catch (Exception ex)
        {
            result = new BackupResult(BackupOutcome.Failed, ex.Message);
        }
        finally
        {
            // Order matters: release first (unblocks a pending eject callback), then unregister.
            handlesReleased.Set();
            lowPriority?.Dispose();
            watcher?.Dispose();
        }

        if (job.EjectRequested && result.Outcome is BackupOutcome.Cancelled or BackupOutcome.SourceRemoved or BackupOutcome.Failed)
            result = new BackupResult(BackupOutcome.Interrupted, "Interrupted because the drive was ejected; will resume next time it is connected.");
        else if (result.Outcome == BackupOutcome.Cancelled && job.UserCancelled)
            result = result with { Message = "Cancelled by user." };
        else if (result.Outcome == BackupOutcome.Cancelled && serviceToken.IsCancellationRequested)
            result = result with { Message = "Service stopping." };

        var p = job.Progress;
        var level = result.Outcome is BackupOutcome.Completed or BackupOutcome.Interrupted or BackupOutcome.Cancelled
            ? LogLevel.Information
            : LogLevel.Warning;
        log.Log(level,
            "Backup {Outcome}: {Drive} -> {Dest}. {Message} copied={Copied} ({Bytes}), upToDate={UpToDate}, excluded={Excluded}, failed={Failed}, elapsed={Elapsed:hh\\:mm\\:ss}",
            result.Outcome, drive.DisplayName, job.Destination, result.Message, p.FilesCopied, Format.Bytes(p.BytesCopied),
            p.FilesUpToDate, p.FilesExcluded, p.FilesFailed, DateTime.UtcNow - job.StartedUtc);

        var finished = Snapshot(job);
        finished.FinishedUtc = DateTime.UtcNow;
        finished.Outcome = result.Outcome;
        finished.Message = result.Message;

        lock (_gate)
        {
            _current = null;
            _recent.Insert(0, finished);
            if (_recent.Count > MaxRecentJobs)
                _recent.RemoveRange(MaxRecentJobs, _recent.Count - MaxRecentJobs);

            if (_state.Drives.TryGetValue(drive.Key, out var record))
            {
                record.LastOutcome = result.Outcome;
                record.LastDestination = job.Destination;
                if (result.Outcome is BackupOutcome.Completed or BackupOutcome.CompletedWithErrors)
                    record.LastBackupUtc = finished.FinishedUtc;
            }
        }
        SaveState();
    }

    private static JobStatus Snapshot(RunningJob job) => new()
    {
        Drive = job.Drive,
        Destination = job.Destination,
        StartedUtc = job.StartedUtc,
        Manual = job.Manual,
        Progress = job.Progress.Snapshot(),
    };

    private void SaveState()
    {
        lock (_gate) _state.Save(AppPaths.StateFile, log);
    }

    // ───────────────────────────── control API (pipe) ─────────────────────────────

    public ServiceStatus GetStatus()
    {
        lock (_gate)
        {
            var cfg = _config;
            var drives = _state.Drives.Values.Select(r =>
            {
                var copy = r.Clone();
                copy.IsPresent = _present.TryGetValue(r.Drive.Letter, out var p)
                                 && string.Equals(p.VolumeSerial, r.Drive.VolumeSerial, StringComparison.OrdinalIgnoreCase);
                (copy.Eligible, copy.EligibilityReason) = DriveFilter.Evaluate(r.Drive, cfg);
                copy.ManualAllowed = DriveFilter.Evaluate(r.Drive, cfg, ignoreLists: true).Allowed;
                return copy;
            })
            .OrderByDescending(d => d.IsPresent)
            .ThenByDescending(d => d.LastSeenUtc)
            .ToList();

            long? free = null;
            try { free = DiskSpace.GetAvailableBytes(cfg.BackupRoot); }
            catch { /* destination missing or offline */ }

            return new ServiceStatus
            {
                Version = _version,
                Paused = _state.Paused,
                Current = _current is null ? null : Snapshot(_current),
                Queued = _queued.ToList(),
                Recent = _recent.ToList(),
                Drives = drives,
                BackupRoot = cfg.BackupRoot,
                ShowNotifications = cfg.ShowNotifications,
                ConfigError = _configError,
                DestinationFreeBytes = free,
            };
        }
    }

    public BackupConfig GetConfig() => Config.Clone();

    /// <returns>null on success, otherwise an error message.</returns>
    public string? ApplyConfig(BackupConfig? cfg)
    {
        if (cfg is null)
            return "No configuration supplied.";
        cfg.Normalize();
        var errors = cfg.Validate();
        if (errors.Count > 0)
            return string.Join(" ", errors);

        try { ConfigStore.Save(AppPaths.ConfigFile, cfg); }
        catch (Exception ex) { return "Could not save configuration: " + ex.Message; }

        lock (_gate)
        {
            _config = cfg;
            _configError = null;
        }
        log.LogInformation("Configuration updated. Destination: {Root}, min free: {Min} GB, mode: {Mode}, exclusions: {Count}",
            cfg.BackupRoot, cfg.MinFreeSpaceGB, cfg.FilterMode, cfg.Exclusions.Count);
        RequestRescan();
        return null;
    }

    public bool CancelAll()
    {
        lock (_gate)
        {
            _queued.Clear();                    // queued entries are skipped when dequeued
            if (_current is null)
                return false;
            _current.UserCancelled = true;
            _current.Cts.Cancel();
            log.LogInformation("Cancel requested for {Drive}", _current.Drive.DisplayName);
            return true;
        }
    }

    public void SetPaused(bool paused)
    {
        lock (_gate)
        {
            if (_state.Paused == paused)
                return;
            _state.Paused = paused;
        }
        log.LogInformation(paused ? "Automatic backups paused" : "Automatic backups resumed");
        SaveState();
    }

    /// <returns>Number of drives queued.</returns>
    public int BackupNow(string? letter)
    {
        if (!string.IsNullOrWhiteSpace(letter))
        {
            var normalized = letter.Trim().TrimEnd('\\').ToUpperInvariant();
            if (normalized.Length == 1)
                normalized += ":";
            return Enqueue(normalized, manual: true) ? 1 : 0;
        }

        List<DriveIdentity> present;
        lock (_gate) present = _present.Values.ToList();
        var cfg = Config;
        return present.Count(d => DriveFilter.Evaluate(d, cfg).Allowed && Enqueue(d.Letter, manual: true));
    }

    public void Rescan() => RequestRescan();
}
