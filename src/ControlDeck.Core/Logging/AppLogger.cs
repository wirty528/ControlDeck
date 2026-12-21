using System.Text;

namespace ControlDeck.Core.Logging;

public enum LogLevel
{
    Info,
    Warning,
    Error
}

public sealed record LogEntry(DateTimeOffset Timestamp, LogLevel Level, string Source, string Message);

public sealed class AppLogger
{
    private readonly Lock _sync = new();
    private readonly Queue<LogEntry> _recent = new(128);
    private readonly string _logDir;

    public string LogDirectoryPath => _logDir;

    public AppLogger(string? customLogDirectory = null)
    {
        _logDir = customLogDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "ControlDeck",
            "logs");

        try
        {
            Directory.CreateDirectory(_logDir);
            PruneOldLogs();
        }
        catch
        {
            // Never crash application startup due to logging directory restrictions.
        }
    }

    public void Info(string source, string message) => Write(LogLevel.Info, source, message, null);
    public void Warning(string source, string message, Exception? ex = null) => Write(LogLevel.Warning, source, message, ex);
    public void Error(string source, string message, Exception? ex = null) => Write(LogLevel.Error, source, message, ex);

    public IReadOnlyList<LogEntry> GetRecentEntries()
    {
        lock (_sync)
        {
            return _recent.ToArray();
        }
    }

    private void Write(LogLevel level, string source, string message, Exception? ex)
    {
        var now = DateTimeOffset.Now;
        var fullMessage = ex is null ? message : $"{message} | {ex.GetType().Name}: {ex.Message}";
        var entry = new LogEntry(now, level, source, fullMessage);

        lock (_sync)
        {
            if (_recent.Count >= 120)
                _recent.Dequeue();
            _recent.Enqueue(entry);

            try
            {
                var file = Path.Combine(_logDir, $"controldeck-{now:yyyyMMdd}.log");
                var line = $"[{now:HH:mm:ss.fff}] [{level.ToString().ToUpperInvariant()}] [{source}] {fullMessage}{Environment.NewLine}";
                File.AppendAllText(file, line, Encoding.UTF8);
            }
            catch
            {
                // Swallow I/O errors during logging.
            }
        }
    }

    private void PruneOldLogs()
    {
        try
        {
            var threshold = DateTime.Now.AddDays(-7);
            foreach (var file in Directory.EnumerateFiles(_logDir, "controldeck-*.log"))
            {
                if (File.GetLastWriteTime(file) < threshold)
                {
                    File.Delete(file);
                }
            }
        }
        catch
        {
            // Ignore cleanup failures.
        }
    }
}
