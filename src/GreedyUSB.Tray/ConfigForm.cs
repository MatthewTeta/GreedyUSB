using GreedyUSB.Core;

namespace GreedyUSB.Tray;

/// <summary>Configuration editor. Reads and writes the config through the service (which owns the file).</summary>
internal sealed class ConfigForm : Form
{
    private readonly TextBox _backupRoot = new() { Dock = DockStyle.Fill };
    private readonly NumericUpDown _minFree = new() { DecimalPlaces = 1, Maximum = 1_000_000, Increment = 1, Width = 90 };
    private readonly NumericUpDown _settle = new() { Maximum = 300, Width = 90 };
    private readonly NumericUpDown _poll = new() { Minimum = 2, Maximum = 3600, Width = 90 };
    private readonly Label _freeNow = new() { AutoSize = true, ForeColor = SystemColors.GrayText, Anchor = AnchorStyles.Left };
    private readonly CheckBox _includeFixed = Check("Include USB hard disks / SSDs that Windows reports as fixed disks");
    private readonly CheckBox _keepVersions = Check("Keep previous versions of changed files (in the _versions folder)");
    private readonly CheckBox _backupAtStart = Check("Back up drives that are already connected when the service starts");
    private readonly CheckBox _lowPriority = Check("Use low-priority disk I/O");
    private readonly CheckBox _notifications = Check("Show tray notifications");

    private readonly RadioButton _modeAll = new() { Text = "Back up all removable drives except blacklisted ones", AutoSize = true };
    private readonly RadioButton _modeWhitelist = new() { Text = "Back up only whitelisted drives", AutoSize = true };
    private readonly TextBox _whitelist = Multiline();
    private readonly TextBox _blacklist = Multiline();
    private readonly ListView _drives = new()
    {
        Dock = DockStyle.Fill,
        View = View.Details,
        FullRowSelect = true,
        HideSelection = false,
        MultiSelect = true,
    };

    private readonly TextBox _exclusions = Multiline();

    private readonly Label _status = new() { AutoSize = true, Anchor = AnchorStyles.Left, ForeColor = Color.Firebrick };
    private readonly Button _save = new() { Text = "Save", AutoSize = true, Enabled = false };
    private readonly Button _cancel = new() { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };

    private BackupConfig _loaded = new();

    public ConfigForm()
    {
        Text = "GreedyUSB Settings";
        Icon = TrayIcons.Idle;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        MinimumSize = new Size(640, 560);
        Size = new Size(760, 640);
        CancelButton = _cancel;

        var tabs = new TabControl { Dock = DockStyle.Fill };
        tabs.TabPages.Add(BuildGeneralTab());
        tabs.TabPages.Add(BuildDrivesTab());
        tabs.TabPages.Add(BuildExclusionsTab());

        var bottom = new TableLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, ColumnCount = 3, Padding = new Padding(8) };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottom.Controls.Add(_status, 0, 0);
        bottom.Controls.Add(_save, 1, 0);
        bottom.Controls.Add(_cancel, 2, 0);

        Controls.Add(tabs);
        Controls.Add(bottom);

        _save.Click += async (_, _) => await SaveAsync();
        _cancel.Click += (_, _) => Close();
        Load += async (_, _) => await LoadFromServiceAsync();
    }

    // ───────────────────────────── layout ─────────────────────────────

    private TabPage BuildGeneralTab()
    {
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, AutoScroll = true, Padding = new Padding(10) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var browse = new Button { Text = "Browse…", AutoSize = true };
        browse.Click += (_, _) => BrowseForFolder();

        int row = 0;
        grid.Controls.Add(Caption("Backup folder:"), 0, row);
        grid.Controls.Add(_backupRoot, 1, row);
        grid.Controls.Add(browse, 2, row++);

        grid.Controls.Add(Caption("Minimum free space (GB):"), 0, row);
        grid.Controls.Add(Row(_minFree, _freeNow), 1, row++);

        grid.Controls.Add(Caption("Wait after insert (s):"), 0, row);
        grid.Controls.Add(_settle, 1, row++);

        grid.Controls.Add(Caption("Fallback poll interval (s):"), 0, row);
        grid.Controls.Add(_poll, 1, row++);

        foreach (var check in new[] { _includeFixed, _keepVersions, _backupAtStart, _lowPriority, _notifications })
        {
            grid.Controls.Add(check, 0, row);
            grid.SetColumnSpan(check, 3);
            row++;
        }

        var hint = Hint(
            "Each drive is mirrored to <backup folder>\\<Label> [<volume serial>]. Only new and changed files are copied; " +
            "files deleted from the drive are kept in the backup. Copying stops when free space on the destination " +
            "would drop below the minimum. The drive is opened read-only and released immediately when you eject it.");
        grid.Controls.Add(hint, 0, row);
        grid.SetColumnSpan(hint, 3);

        return new TabPage("General") { Controls = { grid } };
    }

    private TabPage BuildDrivesTab()
    {
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(10) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        for (int i = 0; i < 8; i++)
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles[3] = new RowStyle(SizeType.Absolute, 120);
        grid.RowStyles[6] = new RowStyle(SizeType.Percent, 100);

        int row = 0;
        grid.Controls.Add(_modeAll, 0, row);
        grid.SetColumnSpan(_modeAll, 2);
        row++;
        grid.Controls.Add(_modeWhitelist, 0, row);
        grid.SetColumnSpan(_modeWhitelist, 2);
        row++;

        grid.Controls.Add(Caption("Whitelist:"), 0, row);
        grid.Controls.Add(Caption("Blacklist (always wins):"), 1, row++);
        grid.Controls.Add(_whitelist, 0, row);
        grid.Controls.Add(_blacklist, 1, row++);

        var hint = Hint(
            "One entry per line; * and ? wildcards; # starts a comment. Optional prefix to match one field: " +
            "label:  serial:  hwserial:  model:  letter:   e.g.  label:BACKUP*   serial:1A2B-3C4D   model:*SanDisk*");
        grid.Controls.Add(hint, 0, row);
        grid.SetColumnSpan(hint, 2);
        row++;

        var known = Caption("Known drives (select and add to a list):");
        grid.Controls.Add(known, 0, row);
        grid.SetColumnSpan(known, 2);
        row++;

        _drives.Columns.Add("Drive", 55);
        _drives.Columns.Add("Label", 110);
        _drives.Columns.Add("Volume serial", 95);
        _drives.Columns.Add("Model", 150);
        _drives.Columns.Add("HW serial", 110);
        _drives.Columns.Add("Status", 160);
        _drives.Columns.Add("Last backup", 120);
        grid.Controls.Add(_drives, 0, row);
        grid.SetColumnSpan(_drives, 2);
        row++;

        var addWhite = new Button { Text = "Add to whitelist", AutoSize = true };
        var addBlack = new Button { Text = "Add to blacklist", AutoSize = true };
        var refresh = new Button { Text = "Refresh", AutoSize = true };
        addWhite.Click += (_, _) => AddSelectedDrives(_whitelist);
        addBlack.Click += (_, _) => AddSelectedDrives(_blacklist);
        refresh.Click += async (_, _) => await RefreshDrivesAsync();
        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Controls = { addWhite, addBlack, refresh } };
        grid.Controls.Add(buttons, 0, row);
        grid.SetColumnSpan(buttons, 2);

        return new TabPage("Drives") { Controls = { grid } };
    }

    private TabPage BuildExclusionsTab()
    {
        var hint = Hint(
            "Files and folders to skip, .gitignore style, relative to the drive root:\r\n" +
            "  *.tmp   any .tmp file      build/   any folder named build      /notes.txt   only at the root\r\n" +
            "  docs/**/*.bak   under docs at any depth      !keep.tmp   re-include (last matching line wins)");
        hint.Dock = DockStyle.Top;

        _exclusions.Dock = DockStyle.Fill;
        _exclusions.Font = new Font(FontFamily.GenericMonospace, 9.5f);

        var reset = new Button { Text = "Restore defaults", AutoSize = true };
        reset.Click += (_, _) => _exclusions.Lines = BackupConfig.DefaultExclusions().ToArray();
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Controls = { reset } };

        var page = new TabPage("Exclusions") { Padding = new Padding(10) };
        page.Controls.Add(_exclusions);
        page.Controls.Add(bar);
        page.Controls.Add(hint);
        return page;
    }

    // ───────────────────────────── data ─────────────────────────────

    private async Task LoadFromServiceAsync()
    {
        _status.ForeColor = SystemColors.GrayText;
        _status.Text = "Loading…";
        try
        {
            var response = await ControlClient.SendAsync(ControlRequest.Of(ControlCommands.GetConfig));
            if (!response.Ok || response.Config is null)
                throw new InvalidOperationException(response.Error ?? "No configuration returned.");
            Populate(response.Config);
            await RefreshDrivesAsync();
            _save.Enabled = true;
            _status.Text = "";
        }
        catch (Exception ex)
        {
            Populate(new BackupConfig());
            _save.Enabled = false;
            _status.ForeColor = Color.Firebrick;
            _status.Text = "Cannot reach the GreedyUSB service (" + Short(ex) + "). Settings cannot be saved.";
        }
    }

    private void Populate(BackupConfig cfg)
    {
        _loaded = cfg;
        _backupRoot.Text = cfg.BackupRoot;
        _minFree.Value = (decimal)Math.Clamp(cfg.MinFreeSpaceGB, 0, (double)_minFree.Maximum);
        _settle.Value = Math.Clamp(cfg.SettleDelaySeconds, (int)_settle.Minimum, (int)_settle.Maximum);
        _poll.Value = Math.Clamp(cfg.PollIntervalSeconds, (int)_poll.Minimum, (int)_poll.Maximum);
        _includeFixed.Checked = cfg.IncludeUsbFixedDisks;
        _keepVersions.Checked = cfg.KeepPreviousVersions;
        _backupAtStart.Checked = cfg.BackupDrivesPresentAtStartup;
        _lowPriority.Checked = cfg.LowPriorityIo;
        _notifications.Checked = cfg.ShowNotifications;
        _modeAll.Checked = cfg.FilterMode == DriveFilterMode.AllExceptBlacklist;
        _modeWhitelist.Checked = cfg.FilterMode == DriveFilterMode.WhitelistOnly;
        _whitelist.Lines = cfg.Whitelist.ToArray();
        _blacklist.Lines = cfg.Blacklist.ToArray();
        _exclusions.Lines = cfg.Exclusions.ToArray();
    }

    private BackupConfig Collect()
    {
        var cfg = _loaded.Clone();
        cfg.BackupRoot = _backupRoot.Text.Trim();
        cfg.MinFreeSpaceGB = (double)_minFree.Value;
        cfg.SettleDelaySeconds = (int)_settle.Value;
        cfg.PollIntervalSeconds = (int)_poll.Value;
        cfg.IncludeUsbFixedDisks = _includeFixed.Checked;
        cfg.KeepPreviousVersions = _keepVersions.Checked;
        cfg.BackupDrivesPresentAtStartup = _backupAtStart.Checked;
        cfg.LowPriorityIo = _lowPriority.Checked;
        cfg.ShowNotifications = _notifications.Checked;
        cfg.FilterMode = _modeWhitelist.Checked ? DriveFilterMode.WhitelistOnly : DriveFilterMode.AllExceptBlacklist;
        cfg.Whitelist = _whitelist.Lines.ToList();
        cfg.Blacklist = _blacklist.Lines.ToList();
        cfg.Exclusions = _exclusions.Lines.ToList();
        cfg.Normalize();
        return cfg;
    }

    private async Task SaveAsync()
    {
        var cfg = Collect();
        var errors = cfg.Validate();
        if (cfg.FilterMode == DriveFilterMode.WhitelistOnly && cfg.Whitelist.All(l => l.StartsWith('#')))
        {
            var answer = MessageBox.Show(this, "Whitelist mode is selected but the whitelist is empty, so nothing will be backed up. Save anyway?",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (answer != DialogResult.Yes)
                return;
        }
        if (errors.Count > 0)
        {
            MessageBox.Show(this, string.Join(Environment.NewLine, errors), "Invalid settings", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        _save.Enabled = false;
        _status.ForeColor = SystemColors.GrayText;
        _status.Text = "Saving…";
        try
        {
            var response = await ControlClient.SendAsync(new ControlRequest { Command = ControlCommands.SetConfig, Config = cfg });
            if (response.Ok)
            {
                Close();
                return;
            }
            _status.ForeColor = Color.Firebrick;
            _status.Text = response.Error ?? "Save failed.";
        }
        catch (Exception ex)
        {
            _status.ForeColor = Color.Firebrick;
            _status.Text = "Cannot reach the service: " + Short(ex);
        }
        _save.Enabled = true;
    }

    private async Task RefreshDrivesAsync()
    {
        try
        {
            var response = await ControlClient.SendAsync(ControlRequest.Of(ControlCommands.GetStatus));
            if (response.Status is not { } status)
                return;

            _freeNow.Text = status.DestinationFreeBytes is { } free ? $"currently free: {Format.Bytes(free)}" : "destination not available";

            _drives.BeginUpdate();
            _drives.Items.Clear();
            foreach (var record in status.Drives)
            {
                var d = record.Drive;
                var state = record.IsPresent
                    ? (record.Eligible ? "connected" : "connected – " + record.EligibilityReason)
                    : (record.Eligible ? "not connected" : record.EligibilityReason);
                var item = new ListViewItem(new[]
                {
                    record.IsPresent ? d.Letter : "",
                    d.Label,
                    d.VolumeSerial,
                    d.Model,
                    d.HardwareSerial,
                    state,
                    record.LastBackupUtc?.ToLocalTime().ToString("g") ?? "never",
                })
                { Tag = record };
                if (!record.IsPresent)
                    item.ForeColor = SystemColors.GrayText;
                _drives.Items.Add(item);
            }
            _drives.EndUpdate();
        }
        catch
        {
            // Load error is already reported in the status line.
        }
    }

    private void AddSelectedDrives(TextBox target)
    {
        var lines = target.Lines.ToList();
        foreach (ListViewItem item in _drives.SelectedItems)
        {
            if (item.Tag is not DriveRecord { Drive: var d })
                continue;
            // Prefer the hardware serial (survives reformatting); fall back to the volume serial.
            var entry = d.HardwareSerial.Length > 0 ? $"hwserial:{d.HardwareSerial}" : $"serial:{d.VolumeSerial}";
            if (lines.Contains(entry, StringComparer.OrdinalIgnoreCase))
                continue;
            lines.Add($"# {(d.Label.Length > 0 ? d.Label : "(no label)")} – {d.Model}".TrimEnd(' ', '–'));
            lines.Add(entry);
        }
        target.Lines = lines.ToArray();
    }

    private void BrowseForFolder()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Choose where USB drives are backed up",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true,
        };
        if (Directory.Exists(_backupRoot.Text))
            dialog.InitialDirectory = _backupRoot.Text;
        if (dialog.ShowDialog(this) == DialogResult.OK)
            _backupRoot.Text = dialog.SelectedPath;
    }

    // ───────────────────────────── helpers ─────────────────────────────

    private static string Short(Exception ex) =>
        ex is OperationCanceledException or TimeoutException ? "service not running" : ex.Message;

    private static CheckBox Check(string text) => new() { Text = text, AutoSize = true, Margin = new Padding(3, 6, 3, 0) };

    private static TextBox Multiline() => new()
    {
        Multiline = true,
        AcceptsReturn = true,
        ScrollBars = ScrollBars.Both,
        WordWrap = false,
        Dock = DockStyle.Fill,
    };

    private static Label Caption(string text) => new() { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 8, 3, 3) };

    private static Label Hint(string text) => new()
    {
        Text = text,
        AutoSize = true,
        MaximumSize = new Size(680, 0),
        ForeColor = SystemColors.GrayText,
        Margin = new Padding(3, 12, 3, 6),
    };

    private static FlowLayoutPanel Row(params Control[] controls)
    {
        var panel = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        panel.Controls.AddRange(controls);
        return panel;
    }
}
