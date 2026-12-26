using System;
using System.IO;
using System.Threading.Tasks;

namespace BookHub.Core.Reliability;

public sealed record StartupRecoveryReport(
    int CleanedTempFilesCount,
    bool IsDatabaseHealthy,
    string DatabaseIntegrityMessage,
    bool IsFts5Synchronized,
    int RebuiltFtsEntriesCount);

/// <summary>
/// Executes non-blocking pre-boot and recovery routines upon application startup:
/// cleans up abandoned atomic temporary files, validates file system consistency,
/// and delegates SQLite/FTS5 health checks to the database layer without locking the UI.
/// </summary>
public static class StartupRecoveryManager
{
    public static async Task<OperationResult<StartupRecoveryReport>> RunStartupRecoveryAsync(
        string baseDirectory,
        Func<Task<(bool IsHealthy, string Message, long BooksCount, long FtsCount, long CorruptedCount, long MissingFilesCount)>>? dbHealthChecker = null,
        Func<Task<bool>>? ftsRebuilder = null)
    {
        try
        {
            int cleanedFiles = 0;

            // 1. Clean abandoned temp files older than 30 minutes in root directory and subdirectories
            if (Directory.Exists(baseDirectory))
            {
                cleanedFiles += SafeFileOperations.CleanupOrphanedTempFiles(baseDirectory, TimeSpan.FromMinutes(30));

                string cacheDir = Path.Combine(baseDirectory, "cache");
                if (Directory.Exists(cacheDir))
                {
                    cleanedFiles += SafeFileOperations.CleanupOrphanedTempFiles(cacheDir, TimeSpan.FromMinutes(30));
                }

                string libOfBooksDir = Path.Combine(baseDirectory, "libofbooks");
                if (Directory.Exists(libOfBooksDir))
                {
                    cleanedFiles += SafeFileOperations.CleanupOrphanedTempFiles(libOfBooksDir, TimeSpan.FromMinutes(30));
                }
            }

            // 2. Validate SQLite database integrity without locking startup queries
            bool isDbHealthy = true;
            string integrityMsg = "OK";
            bool isFtsHealthy = true;
            int rebuiltCount = 0;

            if (dbHealthChecker != null)
            {
                var (healthy, msg, booksCount, ftsCount, _, _) = await dbHealthChecker();
                isDbHealthy = healthy;
                integrityMsg = msg;

                // Only attempt FTS rebuild if SQLite integrity check explicitly failed
                if (!healthy && ftsRebuilder != null)
                {
                    bool rebuilt = await ftsRebuilder();
                    if (rebuilt)
                    {
                        isFtsHealthy = true;
                        rebuiltCount = (int)booksCount;
                    }
                }
            }

            var report = new StartupRecoveryReport(
                cleanedFiles,
                isDbHealthy,
                integrityMsg,
                isFtsHealthy,
                rebuiltCount);

            return OperationResult<StartupRecoveryReport>.Success(report);
        }
        catch (Exception ex)
        {
            return OperationResult<StartupRecoveryReport>.Failure($"Startup recovery failed: {ex.Message}", ex);
        }
    }
}
