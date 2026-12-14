using System.Text.Json.Serialization;

namespace GreedyUSB.Core;

public sealed record DriveIdentity
{
    /// <summary>Drive letter with colon, e.g. "E:".</summary>
    public required string Letter { get; init; }

    public string Label { get; init; } = "";

    /// <summary>File-system volume serial, formatted "1A2B-3C4D". Changes on reformat.</summary>
    public string VolumeSerial { get; init; } = "";

    public string FileSystem { get; init; } = "";

    /// <summary>Vendor + product reported by the device.</summary>
    public string Model { get; init; } = "";

    /// <summary>Device serial reported by the USB controller (may be empty or non-unique on cheap sticks).</summary>
    public string HardwareSerial { get; init; } = "";

    /// <summary>Storage bus: Usb, Sd, Sata, NVMe, ...</summary>
    public string BusType { get; init; } = "Unknown";

    /// <summary>Windows reports the drive as DRIVE_REMOVABLE.</summary>
    public bool IsRemovable { get; init; }

    public long TotalSize { get; init; }

    /// <summary>Stable key used for the backup folder and drive history.</summary>
    [JsonIgnore]
    public string Key => VolumeSerial.Length > 0 ? VolumeSerial : Letter.TrimEnd(':');

    [JsonIgnore]
    public string DisplayName => $"{(Label.Length > 0 ? Label : "(no label)")} ({Letter})";

    [JsonIgnore]
    public string RootPath => Letter + @"\";
}
