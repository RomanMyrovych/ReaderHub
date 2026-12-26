using Microsoft.Data.Sqlite;
using BookHub.Core.Models;

namespace BookHub.Core.Services;

public sealed record CatalogBookProgressSnapshot(
    long BookId,
    int CurrentPage,
    int TotalPages,
    double ReadingProgress,
    DateTime? LastOpenedAt);

/// <summary>
/// Легкий та надшвидкий сервіс двосторонньої синхронізації останньої прочитаної сторінки
/// між AllReaderBook (allreaderbook_settings.json) та каталогом ReaderHub (bookhub.db).
/// Гарантує однакове відновлення позиції читання незалежно від способу запуску рідера.
/// </summary>
public static class BookProgressSyncService
{
    public static string? ResolveCatalogDatabasePath()
    {
        string baseDir = AppDomain.CurrentDomain.BaseDirectory;
        string direct = Path.Combine(baseDir, "bookhub.db");
        if (File.Exists(direct))
            return direct;

        return null;
    }

    public static CatalogBookProgressSnapshot? TryReadProgressFromCatalogDb(string filePath, long bookId = 0)
    {
        string? dbPath = ResolveCatalogDatabasePath();
        if (string.IsNullOrWhiteSpace(dbPath) || (string.IsNullOrWhiteSpace(filePath) && bookId <= 0))
            return null;

        try
        {
            string normalized = NormalizePath(filePath);
            using var conn = new SqliteConnection($"Data Source={dbPath};Mode=ReadOnly;Cache=Shared;Default Timeout=2");
            conn.Open();

            using var cmd = conn.CreateCommand();
            if (bookId > 0)
            {
                cmd.CommandText = """
                    SELECT Id, CurrentPage, PageCount, ReadingProgress, LastOpenedAt
                    FROM Books
                    WHERE Id = @Id OR FilePath = @FilePath COLLATE NOCASE
                    LIMIT 1;
                    """;
                cmd.Parameters.AddWithValue("@Id", bookId);
                cmd.Parameters.AddWithValue("@FilePath", normalized);
            }
            else
            {
                cmd.CommandText = """
                    SELECT Id, CurrentPage, PageCount, ReadingProgress, LastOpenedAt
                    FROM Books
                    WHERE FilePath = @FilePath COLLATE NOCASE
                    LIMIT 1;
                    """;
                cmd.Parameters.AddWithValue("@FilePath", normalized);
            }

            using var reader = cmd.ExecuteReader();
            if (!reader.Read())
                return null;

            long id = reader.IsDBNull(0) ? 0 : reader.GetInt64(0);
            int currentPage = reader.IsDBNull(1) ? 1 : Math.Max(1, reader.GetInt32(1));
            int totalPages = reader.IsDBNull(2) ? 1 : Math.Max(1, reader.GetInt32(2));
            double progress = reader.IsDBNull(3) ? 0.0 : reader.GetDouble(3);
            DateTime? lastOpenedAt = null;
            if (!reader.IsDBNull(4))
            {
                string rawDate = reader.GetString(4);
                if (DateTime.TryParse(rawDate, null, System.Globalization.DateTimeStyles.RoundtripKind, out DateTime parsed))
                {
                    lastOpenedAt = parsed;
                }
            }

            return new CatalogBookProgressSnapshot(id, currentPage, totalPages, progress, lastOpenedAt);
        }
        catch (Exception ex)
        {
            BookHub.Core.Reliability.AppLogger.Warn(ex, $"TryReadProgressFromCatalogDb failed for '{filePath}' (BookId={bookId})");
            return null;
        }
    }

    public static void TryWriteProgressToCatalogDb(string filePath, long bookId, int currentPage, int totalPages, DateTime lastOpenedAt)
    {
        string? dbPath = ResolveCatalogDatabasePath();
        if (string.IsNullOrWhiteSpace(dbPath) || (string.IsNullOrWhiteSpace(filePath) && bookId <= 0))
            return;

        try
        {
            string normalized = NormalizePath(filePath);
            int safeTotal = Math.Max(1, totalPages);
            int safePage = Math.Clamp(currentPage, 1, safeTotal);
            double progress = Math.Clamp(Math.Round((double)safePage / safeTotal * 100.0, 1), 0, 100);

            using var conn = new SqliteConnection($"Data Source={dbPath};Mode=ReadWrite;Cache=Shared;Default Timeout=3");
            conn.Open();

            using (var pragma = conn.CreateCommand())
            {
                pragma.CommandText = "PRAGMA busy_timeout = 3000;";
                pragma.ExecuteNonQuery();
            }

            using var cmd = conn.CreateCommand();
            if (bookId > 0)
            {
                cmd.CommandText = """
                    UPDATE Books
                    SET CurrentPage = @CurrentPage,
                        PageCount = CASE WHEN @TotalPages > 1 THEN @TotalPages ELSE PageCount END,
                        ReadingProgress = @Progress,
                        Status = CASE
                            WHEN @TotalPages > 1 AND @CurrentPage >= @TotalPages THEN 2
                            WHEN @CurrentPage > 1 AND Status = 0 THEN 1
                            ELSE Status
                        END,
                        LastOpenedAt = @Now
                    WHERE Id = @Id OR FilePath = @FilePath COLLATE NOCASE;
                    """;
                cmd.Parameters.AddWithValue("@Id", bookId);
                cmd.Parameters.AddWithValue("@FilePath", normalized);
            }
            else
            {
                cmd.CommandText = """
                    UPDATE Books
                    SET CurrentPage = @CurrentPage,
                        PageCount = CASE WHEN @TotalPages > 1 THEN @TotalPages ELSE PageCount END,
                        ReadingProgress = @Progress,
                        Status = CASE
                            WHEN @TotalPages > 1 AND @CurrentPage >= @TotalPages THEN 2
                            WHEN @CurrentPage > 1 AND Status = 0 THEN 1
                            ELSE Status
                        END,
                        LastOpenedAt = @Now
                    WHERE FilePath = @FilePath COLLATE NOCASE;
                    """;
                cmd.Parameters.AddWithValue("@FilePath", normalized);
            }

            cmd.Parameters.AddWithValue("@CurrentPage", safePage);
            cmd.Parameters.AddWithValue("@TotalPages", totalPages);
            cmd.Parameters.AddWithValue("@Progress", progress);
            cmd.Parameters.AddWithValue("@Now", lastOpenedAt.ToString("O"));
            cmd.ExecuteNonQuery();
        }
        catch (Exception ex)
        {
            // Do not crash reading session if catalog DB is locked, but record the failure
            BookHub.Core.Reliability.AppLogger.Warn(ex, $"TryWriteProgressToCatalogDb failed for '{filePath}' (BookId={bookId}, Page={currentPage})");
        }
    }

    /// <summary>
    /// Обирає найактуальнішу збережену сторінку серед усіх джерел (bookhub.db, BookProgressHistory,
    /// RecentFiles, OpenSessionTabs), якщо не передано явний перехід на сторінку (напр. із глобального пошуку).
    /// </summary>
    public static int ResolveLatestSavedPage(
        string filePath,
        long bookId,
        ReaderSettingsService readerSettings,
        int? explicitRequestPage)
    {
        if (explicitRequestPage is > 0)
            return explicitRequestPage.Value;

        string normalized = NormalizePath(filePath);
        int bestPage = 1;
        DateTime bestTimestamp = DateTime.MinValue;

        void Consider(int page, DateTime? timestamp)
        {
            if (page < 1) return;
            DateTime ts = timestamp ?? DateTime.MinValue;

            if (ts > bestTimestamp)
            {
                // Не дозволяємо порожньому запису (стор. 1 без дати) затерти реальну сторінку > 1
                if (page == 1 && bestPage > 1 && ts == DateTime.MinValue)
                    return;

                bestPage = page;
                bestTimestamp = ts;
            }
            else if (ts == bestTimestamp && page > bestPage)
            {
                bestPage = page;
            }
        }

        // 1. Необмежена історія прогресу AllReaderBook
        var hist = readerSettings.GetProgressEntry(normalized);
        if (hist != null)
        {
            Consider(hist.CurrentPage, hist.LastOpenedAt);
        }

        // 2. Топ-10 нещодавніх файлів AllReaderBook
        var recent = readerSettings.GetRecentEntry(normalized);
        if (recent != null)
        {
            Consider(recent.CurrentPage, recent.LastOpenedAt);
        }

        // 3. Збережена вкладка сесії AllReaderBook
        var sessionTab = readerSettings.Current.OpenSessionTabs?.FirstOrDefault(t =>
            string.Equals(NormalizePath(t.FilePath), normalized, StringComparison.OrdinalIgnoreCase));
        if (sessionTab != null && sessionTab.CurrentPage > 1 && bestPage == 1)
        {
            Consider(sessionTab.CurrentPage, DateTime.MinValue);
        }

        // 4. Каталог ReaderHub (bookhub.db)
        var dbSnap = TryReadProgressFromCatalogDb(normalized, bookId);
        if (dbSnap != null)
        {
            Consider(dbSnap.CurrentPage, dbSnap.LastOpenedAt);
        }

        return Math.Max(1, bestPage);
    }

    public static string NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return string.Empty;

        try
        {
            return Path.GetFullPath(path.Trim('"', ' '));
        }
        catch (Exception ex)
        {
            BookHub.Core.Reliability.AppLogger.Debug(ex, $"NormalizePath failed for '{path}'");
            return path.Trim('"', ' ');
        }
    }
}
