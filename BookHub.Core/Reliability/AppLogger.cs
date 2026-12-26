using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;

namespace BookHub.Core.Reliability;

public enum LogLevel
{
    Debug = 0,
    Info = 1,
    Warn = 2,
    Error = 3
}

/// <summary>
/// Легкий потокобезпечний файловий логер для BookHub / ReaderHub / AllReaderBook.
/// Пише у logs/app-YYYY-MM-DD.log з рівнями Debug, Info, Warn, Error та стектрейсом.
/// </summary>
public static class AppLogger
{
    private static readonly object FileLock = new();
    private static string _logsDirectory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs");

    public static string LogsDirectory => _logsDirectory;

    public static LogLevel MinimumLevel { get; set; } =
#if DEBUG
        LogLevel.Debug;
#else
        LogLevel.Info;
#endif

    public static void Configure(string logsDirectory, LogLevel? minimumLevel = null)
    {
        if (!string.IsNullOrWhiteSpace(logsDirectory))
        {
            _logsDirectory = logsDirectory;
        }
        if (minimumLevel.HasValue)
        {
            MinimumLevel = minimumLevel.Value;
        }
    }

    public static void Debug(
        string message,
        Exception? ex = null,
        [CallerMemberName] string caller = "",
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0)
        => Write(LogLevel.Debug, message, ex, caller, file, line);

    public static void Debug(
        Exception ex,
        string message,
        [CallerMemberName] string caller = "",
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0)
        => Write(LogLevel.Debug, message, ex, caller, file, line);

    public static void Info(
        string message,
        [CallerMemberName] string caller = "",
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0)
        => Write(LogLevel.Info, message, null, caller, file, line);

    public static void Warn(
        string message,
        Exception? ex = null,
        [CallerMemberName] string caller = "",
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0)
        => Write(LogLevel.Warn, message, ex, caller, file, line);

    public static void Warn(
        Exception ex,
        string message,
        [CallerMemberName] string caller = "",
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0)
        => Write(LogLevel.Warn, message, ex, caller, file, line);

    public static void Error(
        Exception ex,
        string message,
        [CallerMemberName] string caller = "",
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0)
        => Write(LogLevel.Error, message, ex, caller, file, line);

    public static void Error(
        string message,
        Exception? ex = null,
        [CallerMemberName] string caller = "",
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0)
        => Write(LogLevel.Error, message, ex, caller, file, line);

    public static string GetCurrentLogFilePath()
    {
        return Path.Combine(_logsDirectory, $"app-{DateTime.Now:yyyy-MM-dd}.log");
    }

    private static void Write(LogLevel level, string message, Exception? ex, string caller, string file, int line)
    {
        if (level < MinimumLevel)
            return;

        string fileName = string.IsNullOrWhiteSpace(file) ? string.Empty : Path.GetFileName(file);
        var sb = new StringBuilder(256);
        sb.Append('[').Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff")).Append("] ")
          .Append('[').Append(level.ToString().ToUpperInvariant()).Append("] ")
          .Append('[').Append(fileName).Append(':').Append(line).Append(' ').Append(caller).Append("] ")
          .Append(message);

        if (ex != null)
        {
            sb.AppendLine()
              .Append("  Exception: ").Append(ex.GetType().FullName).Append(": ").Append(ex.Message);
            if (!string.IsNullOrWhiteSpace(ex.StackTrace))
            {
                sb.AppendLine().Append(ex.StackTrace);
            }
            if (ex.InnerException != null)
            {
                sb.AppendLine()
                  .Append("  Inner: ").Append(ex.InnerException.GetType().FullName).Append(": ").Append(ex.InnerException.Message);
            }
        }

        sb.AppendLine();
        string payload = sb.ToString();

        lock (FileLock)
        {
            try
            {
                Directory.CreateDirectory(_logsDirectory);
                File.AppendAllText(GetCurrentLogFilePath(), payload, Encoding.UTF8);
            }
            catch (IOException)
            {
                // Fallback only to debug output to avoid recursive logging failures when disk is full or locked
                System.Diagnostics.Debug.Write(payload);
            }
            catch (UnauthorizedAccessException)
            {
                System.Diagnostics.Debug.Write(payload);
            }
        }
    }
}
