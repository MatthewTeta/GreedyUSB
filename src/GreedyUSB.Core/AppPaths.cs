namespace GreedyUSB.Core;

public static class AppPaths
{
    public const string ServiceName = "GreedyUSB";
    public const string PipeName = "GreedyUSB.Control";

    public static string DataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GreedyUSB");

    public static string ConfigFile => Path.Combine(DataDir, "config.json");
    public static string StateFile => Path.Combine(DataDir, "state.json");
    public static string LogDir => Path.Combine(DataDir, "logs");
}
