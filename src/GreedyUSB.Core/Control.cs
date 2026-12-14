using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace GreedyUSB.Core;

public static class ControlCommands
{
    public const string GetStatus = "GetStatus";
    public const string GetConfig = "GetConfig";
    public const string SetConfig = "SetConfig";
    public const string Cancel = "Cancel";
    public const string Pause = "Pause";
    public const string Resume = "Resume";
    public const string BackupNow = "BackupNow";
    public const string Rescan = "Rescan";
}

public sealed class ControlRequest
{
    public string Command { get; set; } = "";
    public BackupConfig? Config { get; set; }

    /// <summary>Drive letter for BackupNow ("E:"); empty = all connected eligible drives.</summary>
    public string? Letter { get; set; }

    public static ControlRequest Of(string command, string? letter = null) => new() { Command = command, Letter = letter };
}

public sealed class ControlResponse
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public ServiceStatus? Status { get; set; }
    public BackupConfig? Config { get; set; }

    public static ControlResponse Success() => new() { Ok = true };
    public static ControlResponse Fail(string error) => new() { Ok = false, Error = error };
}

public sealed class JobStatus
{
    public required DriveIdentity Drive { get; set; }
    public string Destination { get; set; } = "";
    public DateTime StartedUtc { get; set; }
    public DateTime? FinishedUtc { get; set; }
    public bool Manual { get; set; }
    public BackupOutcome? Outcome { get; set; }
    public string Message { get; set; } = "";
    public BackupProgress Progress { get; set; } = new();
}

public sealed class DriveRecord
{
    public required DriveIdentity Drive { get; set; }
    public DateTime FirstSeenUtc { get; set; }
    public DateTime LastSeenUtc { get; set; }
    public DateTime? LastBackupUtc { get; set; }
    public BackupOutcome? LastOutcome { get; set; }
    public string LastDestination { get; set; } = "";

    // Filled in live by the service when building a status snapshot.
    public bool IsPresent { get; set; }
    public bool Eligible { get; set; }
    public bool ManualAllowed { get; set; }
    public string EligibilityReason { get; set; } = "";

    public DriveRecord Clone() => (DriveRecord)MemberwiseClone();
}

public sealed class ServiceStatus
{
    public string Version { get; set; } = "";
    public bool Paused { get; set; }
    public JobStatus? Current { get; set; }
    public List<string> Queued { get; set; } = [];
    public List<JobStatus> Recent { get; set; } = [];
    public List<DriveRecord> Drives { get; set; } = [];
    public string BackupRoot { get; set; } = "";
    public bool ShowNotifications { get; set; } = true;
    public string? ConfigError { get; set; }
    public long? DestinationFreeBytes { get; set; }
}

/// <summary>Request/response over the control pipe: one JSON line each way per connection.</summary>
public static class ControlClient
{
    private static readonly UTF8Encoding Utf8 = new(false);

    public static async Task<ControlResponse> SendAsync(ControlRequest request, int timeoutMs = 3000, CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeoutMs);

        await using var pipe = new NamedPipeClientStream(".", AppPaths.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(cts.Token).ConfigureAwait(false);

        using var reader = new StreamReader(pipe, Utf8, false, 4096, leaveOpen: true);
        await using var writer = new StreamWriter(pipe, Utf8, 4096, leaveOpen: true) { AutoFlush = true };

        await writer.WriteLineAsync(JsonSerializer.Serialize(request, Json.Wire).AsMemory(), cts.Token).ConfigureAwait(false);
        var line = await reader.ReadLineAsync(cts.Token).ConfigureAwait(false)
            ?? throw new IOException("Service closed the connection without replying.");
        return JsonSerializer.Deserialize<ControlResponse>(line, Json.Wire)
            ?? throw new IOException("Empty reply from service.");
    }
}

public static class Format
{
    public static string Bytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0 ? $"{bytes} B" : $"{value:0.#} {units[unit]}";
    }

    public static string Outcome(BackupOutcome? outcome) => outcome switch
    {
        BackupOutcome.Completed => "completed",
        BackupOutcome.CompletedWithErrors => "completed with errors",
        BackupOutcome.Cancelled => "cancelled",
        BackupOutcome.Interrupted => "interrupted by eject",
        BackupOutcome.SourceRemoved => "drive removed",
        BackupOutcome.InsufficientSpace => "stopped: low disk space",
        BackupOutcome.Failed => "failed",
        _ => "running",
    };
}
