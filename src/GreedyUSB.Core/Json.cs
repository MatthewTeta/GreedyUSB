using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GreedyUSB.Core;

public static class Json
{
    /// <summary>Human-editable files on disk (config/state).</summary>
    public static readonly JsonSerializerOptions File = Create(indented: true);

    /// <summary>Single-line wire format for the control pipe.</summary>
    public static readonly JsonSerializerOptions Wire = Create(indented: false);

    private static JsonSerializerOptions Create(bool indented) => new()
    {
        WriteIndented = indented,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static T Clone<T>(T value) =>
        JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, Wire), Wire)!;
}

public static class AtomicFile
{
    /// <summary>Write to a temp file, flush to disk, then rename over the target.</summary>
    public static void WriteAllText(string path, string contents)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var tmp = path + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            var bytes = new UTF8Encoding(false).GetBytes(contents);
            fs.Write(bytes);
            fs.Flush(flushToDisk: true);
        }
        System.IO.File.Move(tmp, path, overwrite: true);
    }
}
