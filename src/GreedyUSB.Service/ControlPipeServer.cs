using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using GreedyUSB.Core;

namespace GreedyUSB.Service;

/// <summary>
/// Named-pipe control endpoint for the tray app. One JSON request line, one JSON response line.
/// Access: SYSTEM, Administrators and interactively logged-on users (no network access).
/// </summary>
public sealed class ControlPipeServer(BackupCoordinator coordinator, ILogger<ControlPipeServer> log) : BackgroundService
{
    private static readonly UTF8Encoding Utf8 = new(false);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var security = CreateSecurity();
        while (!stoppingToken.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = NamedPipeServerStreamAcl.Create(AppPaths.PipeName, PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous, 0, 0, security);
                await pipe.WaitForConnectionAsync(stoppingToken);
                var connected = pipe;
                pipe = null;
                _ = HandleAsync(connected, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                log.LogWarning("Control pipe error: {Error}", ex.Message);
                await Task.Delay(1000, stoppingToken).ContinueWith(_ => { });
            }
            finally
            {
                pipe?.Dispose();
            }
        }
    }

    private async Task HandleAsync(NamedPipeServerStream pipe, CancellationToken stoppingToken)
    {
        await using (pipe)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                cts.CancelAfter(RequestTimeout);

                using var reader = new StreamReader(pipe, Utf8, false, 4096, leaveOpen: true);
                await using var writer = new StreamWriter(pipe, Utf8, 4096, leaveOpen: true) { AutoFlush = true };

                var line = await reader.ReadLineAsync(cts.Token);
                if (line is null)
                    return;

                ControlResponse response;
                try
                {
                    var request = JsonSerializer.Deserialize<ControlRequest>(line, Json.Wire);
                    response = request is null ? ControlResponse.Fail("Empty request.") : Dispatch(request);
                }
                catch (JsonException ex)
                {
                    response = ControlResponse.Fail("Malformed request: " + ex.Message);
                }

                await writer.WriteLineAsync(JsonSerializer.Serialize(response, Json.Wire).AsMemory(), cts.Token);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
            {
                // Client went away or timed out; nothing to do.
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "Error handling control request");
            }
        }
    }

    private ControlResponse Dispatch(ControlRequest request)
    {
        switch (request.Command)
        {
            case ControlCommands.GetStatus:
                return new ControlResponse { Ok = true, Status = coordinator.GetStatus() };

            case ControlCommands.GetConfig:
                return new ControlResponse { Ok = true, Config = coordinator.GetConfig() };

            case ControlCommands.SetConfig:
                var error = coordinator.ApplyConfig(request.Config);
                return error is null
                    ? new ControlResponse { Ok = true, Config = coordinator.GetConfig() }
                    : ControlResponse.Fail(error);

            case ControlCommands.Cancel:
                coordinator.CancelAll();
                return ControlResponse.Success();

            case ControlCommands.Pause:
                coordinator.SetPaused(true);
                return ControlResponse.Success();

            case ControlCommands.Resume:
                coordinator.SetPaused(false);
                return ControlResponse.Success();

            case ControlCommands.BackupNow:
                int queued = coordinator.BackupNow(request.Letter);
                return queued > 0
                    ? ControlResponse.Success()
                    : ControlResponse.Fail("Nothing queued (drive not eligible, not present, or already running).");

            case ControlCommands.Rescan:
                coordinator.Rescan();
                return ControlResponse.Success();

            default:
                return ControlResponse.Fail($"Unknown command \"{request.Command}\".");
        }
    }

    private static PipeSecurity CreateSecurity()
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.InteractiveSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        return security;
    }
}
