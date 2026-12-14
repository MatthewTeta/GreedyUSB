namespace GreedyUSB.Service;

/// <summary>Minimal daily-rolling file logger: logs\greedyusb-yyyyMMdd.log, kept for 30 days.</summary>
public sealed class FileLoggerProvider : ILoggerProvider
{
    private const int RetentionDays = 30;
    private readonly string _directory;
    private readonly object _lock = new();

    public FileLoggerProvider(string directory)
    {
        _directory = directory;
        PurgeOldFiles();
    }

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, ShortCategory(categoryName));

    public void Dispose() { }

    internal void Write(LogLevel level, string category, string message, Exception? exception)
    {
        var now = DateTime.Now;
        var line = $"{now:yyyy-MM-dd HH:mm:ss.fff} [{LevelTag(level)}] {category}: {message}";
        if (exception is not null)
            line += Environment.NewLine + exception;

        lock (_lock)
        {
            try
            {
                Directory.CreateDirectory(_directory);
                File.AppendAllText(Path.Combine(_directory, $"greedyusb-{now:yyyyMMdd}.log"), line + Environment.NewLine);
            }
            catch
            {
                // Logging must never take the service down.
            }
        }
    }

    private void PurgeOldFiles()
    {
        try
        {
            if (!Directory.Exists(_directory))
                return;
            var cutoff = DateTime.Now.AddDays(-RetentionDays);
            foreach (var file in Directory.EnumerateFiles(_directory, "greedyusb-*.log"))
            {
                if (File.GetLastWriteTime(file) < cutoff)
                    File.Delete(file);
            }
        }
        catch
        {
            // best effort
        }
    }

    private static string ShortCategory(string category)
    {
        int dot = category.LastIndexOf('.');
        return dot >= 0 ? category[(dot + 1)..] : category;
    }

    private static string LevelTag(LogLevel level) => level switch
    {
        LogLevel.Trace => "TRC",
        LogLevel.Debug => "DBG",
        LogLevel.Information => "INF",
        LogLevel.Warning => "WRN",
        LogLevel.Error => "ERR",
        LogLevel.Critical => "CRT",
        _ => "???",
    };

    private sealed class FileLogger(FileLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
                provider.Write(logLevel, category, formatter(state, exception), exception);
        }
    }
}
