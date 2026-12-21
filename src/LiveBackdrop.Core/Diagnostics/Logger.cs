namespace LiveBackdrop.Core.Diagnostics;

public enum LogLevel { Debug, Info, Warn, Error }

public interface ILogger
{
    void Log(LogLevel level, string message);
}

public static class LoggerExtensions
{
    public static void Debug(this ILogger l, string m) => l.Log(LogLevel.Debug, m);
    public static void Info(this ILogger l, string m) => l.Log(LogLevel.Info, m);
    public static void Warn(this ILogger l, string m) => l.Log(LogLevel.Warn, m);
    public static void Error(this ILogger l, string m) => l.Log(LogLevel.Error, m);
}

public sealed class NullLogger : ILogger
{
    public static NullLogger Instance { get; } = new();
    public void Log(LogLevel level, string message) { }
}

/// <summary>Appends to a daily log file and keeps the last few days.</summary>
public sealed class FileLogger : ILogger
{
    private readonly string _dir;
    private readonly object _gate = new();
    public LogLevel MinimumLevel { get; set; } = LogLevel.Info;

    /// <summary>Raised for every entry at or above <see cref="MinimumLevel"/> (e.g. for a log view).</summary>
    public event Action<LogLevel, string>? Logged;

    public FileLogger(string directory, int keepDays = 7)
    {
        _dir = directory;
        Directory.CreateDirectory(_dir);
        try
        {
            foreach (var f in Directory.GetFiles(_dir, "livebackdrop-*.log"))
                if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-keepDays)) File.Delete(f);
        }
        catch (IOException) { /* best effort */ }
    }

    public string CurrentFile => Path.Combine(_dir, $"livebackdrop-{DateTime.Now:yyyyMMdd}.log");

    public void Log(LogLevel level, string message)
    {
        if (level < MinimumLevel) return;
        var line = $"{DateTime.Now:HH:mm:ss.fff} [{level,-5}] {message}";
        lock (_gate)
        {
            try { File.AppendAllText(CurrentFile, line + Environment.NewLine); }
            catch (IOException) { /* never let logging take the app down */ }
            catch (UnauthorizedAccessException) { }
        }
        Logged?.Invoke(level, message);
    }
}
