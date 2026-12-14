using System.Diagnostics;
using GreedyUSB.Core;

namespace GreedyUSB.Tray;

internal sealed class TrayContext : ApplicationContext
{
    private const int MaxTooltip = 127;

    private readonly NotifyIcon _icon;
    private readonly ContextMenuStrip _menu = new();
    private readonly ToolStripMenuItem _statusItem = new("Connecting to service…") { Enabled = false };
    private readonly ToolStripMenuItem _backupNow = new("Back up now");
    private readonly ToolStripMenuItem _cancel = new("Cancel current backup");
    private readonly ToolStripMenuItem _pause = new("Pause automatic backups");
    private readonly ToolStripMenuItem _recent = new("Recent backups");
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 2000 };

    private ServiceStatus? _status;
    private string? _serviceError;
    private bool _polling;
    private bool _firstPoll = true;
    private string? _lastRunningKey;
    private DateTime? _lastFinishedUtc;
    private ConfigForm? _settings;

    public TrayContext(bool openSettings)
    {
        var settingsItem = new ToolStripMenuItem("Settings…", null, (_, _) => ShowSettings());
        settingsItem.Font = new Font(settingsItem.Font, FontStyle.Bold);

        _menu.Items.AddRange(new ToolStripItem[]
        {
            _statusItem,
            new ToolStripSeparator(),
            _backupNow,
            _cancel,
            _pause,
            _recent,
            new ToolStripSeparator(),
            settingsItem,
            new ToolStripMenuItem("Open backup folder", null, (_, _) => OpenFolder(_status?.BackupRoot)),
            new ToolStripMenuItem("Open log folder", null, (_, _) => OpenFolder(AppPaths.LogDir)),
            new ToolStripSeparator(),
            new ToolStripMenuItem("Exit tray icon", null, (_, _) => ExitThread()),
        });
        _menu.Opening += (_, _) => RebuildMenu();

        _cancel.Click += async (_, _) => await SendAsync(ControlRequest.Of(ControlCommands.Cancel));
        _pause.Click += async (_, _) =>
            await SendAsync(ControlRequest.Of(_status?.Paused == true ? ControlCommands.Resume : ControlCommands.Pause));

        _icon = new NotifyIcon
        {
            Icon = TrayIcons.Offline,
            Text = "GreedyUSB",
            ContextMenuStrip = _menu,
            Visible = true,
        };
        _icon.DoubleClick += (_, _) => ShowSettings();

        _timer.Tick += async (_, _) => await PollAsync();
        _timer.Start();
        _ = PollAsync();

        if (openSettings)
            ShowSettings();
    }

    protected override void ExitThreadCore()
    {
        _timer.Stop();
        _settings?.Close();
        _icon.Visible = false;
        _icon.Dispose();
        base.ExitThreadCore();
    }

    // ───────────────────────────── polling ─────────────────────────────

    private async Task PollAsync()
    {
        if (_polling)
            return;
        _polling = true;
        try
        {
            var response = await ControlClient.SendAsync(ControlRequest.Of(ControlCommands.GetStatus), timeoutMs: 1500);
            if (response.Ok && response.Status is not null)
                ApplyStatus(response.Status);
            else
                ApplyOffline(response.Error ?? "No status returned");
        }
        catch (Exception ex)
        {
            ApplyOffline(ex is TimeoutException or OperationCanceledException
                ? "GreedyUSB service is not running"
                : ex.Message);
        }
        finally
        {
            _polling = false;
        }
    }

    private void ApplyOffline(string error)
    {
        _status = null;
        _serviceError = error;
        _icon.Icon = TrayIcons.Offline;
        SetTooltip("GreedyUSB — service not reachable");
    }

    private void ApplyStatus(ServiceStatus status)
    {
        _status = status;
        _serviceError = null;

        var last = status.Recent.FirstOrDefault();
        _icon.Icon = status.Current is not null ? TrayIcons.Busy
            : status.ConfigError is not null ? TrayIcons.Error
            : status.Paused ? TrayIcons.Paused
            : last?.Outcome is BackupOutcome.Failed or BackupOutcome.InsufficientSpace ? TrayIcons.Error
            : TrayIcons.Idle;
        SetTooltip("GreedyUSB — " + Describe(status));

        // Notifications on job start / finish (suppressed for state that existed before we started).
        if (status.Current is { } current)
        {
            var key = current.Drive.Key + current.StartedUtc.Ticks;
            if (key != _lastRunningKey)
            {
                _lastRunningKey = key;
                if (!_firstPoll)
                    Notify("Backing up " + current.Drive.DisplayName, $"Copying new and changed files to {current.Destination}", ToolTipIcon.Info);
            }
        }

        if (last?.FinishedUtc is { } finished && finished != _lastFinishedUtc)
        {
            _lastFinishedUtc = finished;
            if (!_firstPoll)
            {
                var icon = last.Outcome is BackupOutcome.Completed or BackupOutcome.Interrupted or BackupOutcome.Cancelled
                    ? ToolTipIcon.Info
                    : ToolTipIcon.Warning;
                Notify($"Backup {Format.Outcome(last.Outcome)}: {last.Drive.DisplayName}", Summary(last), icon);
            }
        }

        _firstPoll = false;
    }

    private void Notify(string title, string text, ToolTipIcon icon)
    {
        if (_status?.ShowNotifications == true)
            _icon.ShowBalloonTip(5000, title, text, icon);
    }

    private void SetTooltip(string text) =>
        _icon.Text = text.Length > MaxTooltip ? text[..(MaxTooltip - 1)] + "…" : text;

    // ───────────────────────────── text ─────────────────────────────

    private static string Describe(ServiceStatus s)
    {
        if (s.Current is { } c)
        {
            var p = c.Progress;
            return p.Phase == BackupPhase.Scanning
                ? $"Scanning {c.Drive.DisplayName}… {p.FilesScanned:N0} files"
                : $"Backing up {c.Drive.DisplayName}: {p.Percent ?? 0}% ({p.FilesCopied:N0}/{p.FilesToCopy:N0} files, {Format.Bytes(p.BytesCopied)}/{Format.Bytes(p.BytesToCopy)})";
        }
        if (s.ConfigError is not null)
            return "Configuration error (using defaults)";
        if (s.Paused)
            return "Automatic backups paused";
        var last = s.Recent.FirstOrDefault();
        return last is null
            ? "Idle"
            : $"Idle. Last: {last.Drive.Label} {Format.Outcome(last.Outcome)} {last.FinishedUtc?.ToLocalTime():t}";
    }

    private static string Summary(JobStatus job)
    {
        var p = job.Progress;
        var text = $"{p.FilesCopied:N0} files copied ({Format.Bytes(p.BytesCopied)}), {p.FilesUpToDate:N0} unchanged";
        if (p.FilesFailed > 0)
            text += $", {p.FilesFailed:N0} failed";
        if (job.Outcome is not (BackupOutcome.Completed or BackupOutcome.CompletedWithErrors))
            text += ". " + job.Message;
        return text;
    }

    // ───────────────────────────── menu ─────────────────────────────

    private void RebuildMenu()
    {
        var s = _status;
        _statusItem.Text = s is null ? (_serviceError ?? "Service not reachable") : Describe(s);
        _cancel.Enabled = s?.Current is not null;
        _pause.Enabled = s is not null;
        _pause.Checked = s?.Paused == true;

        _backupNow.DropDownItems.Clear();
        var present = s?.Drives.Where(d => d.IsPresent).ToList() ?? [];
        foreach (var drive in present)
        {
            var label = $"{drive.Drive.Letter}  {drive.Drive.Label}";
            if (!drive.Eligible)
                label += $"   ({drive.EligibilityReason})";
            var letter = drive.Drive.Letter;
            _backupNow.DropDownItems.Add(new ToolStripMenuItem(label, null,
                async (_, _) => await SendAsync(ControlRequest.Of(ControlCommands.BackupNow, letter)))
            {
                Enabled = drive.ManualAllowed,
            });
        }
        if (present.Count(d => d.Eligible) > 1)
        {
            _backupNow.DropDownItems.Add(new ToolStripSeparator());
            _backupNow.DropDownItems.Add(new ToolStripMenuItem("All eligible drives", null,
                async (_, _) => await SendAsync(ControlRequest.Of(ControlCommands.BackupNow))));
        }
        if (present.Count == 0)
            _backupNow.DropDownItems.Add(new ToolStripMenuItem("(no drives connected)") { Enabled = false });
        _backupNow.Enabled = s is not null;

        _recent.DropDownItems.Clear();
        foreach (var job in s?.Recent.Take(10) ?? [])
        {
            var text = $"{job.FinishedUtc?.ToLocalTime():g}  {job.Drive.DisplayName}: {Format.Outcome(job.Outcome)}, {job.Progress.FilesCopied:N0} files";
            var dest = job.Destination;
            _recent.DropDownItems.Add(new ToolStripMenuItem(text, null, (_, _) => OpenFolder(dest))
            {
                ToolTipText = job.Message,
            });
        }
        _recent.Enabled = _recent.DropDownItems.Count > 0;
    }

    private async Task SendAsync(ControlRequest request)
    {
        try
        {
            var response = await ControlClient.SendAsync(request);
            if (!response.Ok)
                _icon.ShowBalloonTip(4000, "GreedyUSB", response.Error ?? "Request failed", ToolTipIcon.Warning);
        }
        catch (Exception ex)
        {
            _icon.ShowBalloonTip(4000, "GreedyUSB", "Service not reachable: " + ex.Message, ToolTipIcon.Error);
        }
        await PollAsync();
    }

    private void ShowSettings()
    {
        if (_settings is { IsDisposed: false })
        {
            if (_settings.WindowState == FormWindowState.Minimized)
                _settings.WindowState = FormWindowState.Normal;
            _settings.Activate();
            return;
        }
        _settings = new ConfigForm();
        _settings.FormClosed += (_, _) =>
        {
            _settings = null;
            _ = PollAsync();
        };
        _settings.Show();
        _settings.Activate();
    }

    private void OpenFolder(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            _icon.ShowBalloonTip(3000, "GreedyUSB", $"Folder does not exist yet: {path}", ToolTipIcon.Info);
            return;
        }
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
    }
}
