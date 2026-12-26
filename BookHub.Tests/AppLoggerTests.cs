using System;
using System.IO;
using BookHub.Core.Reliability;
using Xunit;

namespace BookHub.Tests;

public class AppLoggerTests : IDisposable
{
    private readonly string _originalLogsDir;
    private readonly string _tempLogsDir;

    public AppLoggerTests()
    {
        _originalLogsDir = AppLogger.LogsDirectory;
        _tempLogsDir = Path.Combine(Path.GetTempPath(), $"bookhub_logs_test_{Guid.NewGuid():N}");
        AppLogger.Configure(_tempLogsDir, LogLevel.Debug);
    }

    [Fact]
    public void Error_WritesMessageAndExceptionDetailsToDailyLogFile()
    {
        var ex = new InvalidOperationException("Simulated PDFium load failure");
        AppLogger.Error(ex, "UnitTest context");

        string logFile = AppLogger.GetCurrentLogFilePath();
        Assert.True(File.Exists(logFile));

        string content = File.ReadAllText(logFile);
        Assert.Contains("[ERROR]", content);
        Assert.Contains("UnitTest context", content);
        Assert.Contains("Simulated PDFium load failure", content);
    }

    public void Dispose()
    {
        AppLogger.Configure(_originalLogsDir);
        try
        {
            if (Directory.Exists(_tempLogsDir))
                Directory.Delete(_tempLogsDir, recursive: true);
        }
        catch (IOException)
        {
            // Ignore temp lock on Windows test runner teardown
        }
    }
}
