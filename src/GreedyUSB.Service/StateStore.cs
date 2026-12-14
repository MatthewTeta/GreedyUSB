using System.Text.Json;
using GreedyUSB.Core;

namespace GreedyUSB.Service;

/// <summary>Persistent service state: pause flag and history of seen drives (keyed by volume serial).</summary>
public sealed class ServiceState
{
    private const int MaxDrives = 200;

    public bool Paused { get; set; }
    public Dictionary<string, DriveRecord> Drives { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public static ServiceState Load(string path, ILogger log)
    {
        try
        {
            if (File.Exists(path))
            {
                var state = JsonSerializer.Deserialize<ServiceState>(File.ReadAllText(path), Json.File);
                if (state is not null)
                {
                    state.Drives = new Dictionary<string, DriveRecord>(state.Drives, StringComparer.OrdinalIgnoreCase);
                    return state;
                }
            }
        }
        catch (Exception ex)
        {
            log.LogWarning("Could not read state file {Path}, starting fresh: {Error}", path, ex.Message);
        }
        return new ServiceState();
    }

    public void Save(string path, ILogger log)
    {
        try
        {
            if (Drives.Count > MaxDrives)
            {
                foreach (var stale in Drives.Values.OrderBy(d => d.LastSeenUtc).Take(Drives.Count - MaxDrives).ToList())
                    Drives.Remove(stale.Drive.Key);
            }
            AtomicFile.WriteAllText(path, JsonSerializer.Serialize(this, Json.File));
        }
        catch (Exception ex)
        {
            log.LogWarning("Could not write state file {Path}: {Error}", path, ex.Message);
        }
    }
}
