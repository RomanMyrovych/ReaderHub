using BookHub.Core.Data;
using BookHub.Core.Reliability;

namespace BookHub.Core.Services;

public sealed record CatalogBookProgressSnapshot(
    long BookId,
    int CurrentPage,
    int TotalPages,
    double ReadingProgress,
    DateTime? LastOpenedAt);

/// <summary>
/// Легкий сервіс двосторонньої синхронізації останньої прочитаної сторінки
/// між AllReaderBook (allreaderbook_settings.json) та каталогом ReaderHub (LibraryDatabase).
/// Уся робота зі схемою SQLite делегується виключно у LibraryDatabase.
/// </summary>
public static class BookProgressSyncService
{
    public static string? ResolveCatalogDatabasePath()
    {
        string baseDir = AppDomain.CurrentDomain.BaseDirectory;
        string direct = Path.Combine(baseDir, "bookhub.db");
        return File.Exists(direct) ? direct : null;
    }

    public static CatalogBookProgressSnapshot? TryReadProgressFromCatalogDb(string filePath, long bookId = 0)
    {
        string? dbPath = ResolveCatalogDatabasePath();
        if (string.IsNullOrWhiteSpace(dbPath))
            return null;

        string normalized = NormalizePath(filePath);
        var snap = LibraryDatabase.TryReadProgressSnapshot(dbPath, normalized, bookId);
        if (snap == null)
            return null;

        return new CatalogBookProgressSnapshot(
            snap.Value.BookId,
            snap.Value.CurrentPage,
            snap.Value.TotalPages,
            snap.Value.ReadingProgress,
            snap.Value.LastOpenedAt);
    }

    public static void TryWriteProgressToCatalogDb(string filePath, long bookId, int currentPage, int totalPages, DateTime lastOpenedAt)
    {
        string? dbPath = ResolveCatalogDatabasePath();
        if (string.IsNullOrWhiteSpace(dbPath))
            return;

        string normalized = NormalizePath(filePath);
        LibraryDatabase.TryWriteProgressSnapshot(dbPath, normalized, bookId, currentPage, totalPages, lastOpenedAt);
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

        var hist = readerSettings.GetProgressEntry(normalized);
        if (hist != null)
        {
            Consider(hist.CurrentPage, hist.LastOpenedAt);
        }

        var recent = readerSettings.GetRecentEntry(normalized);
        if (recent != null)
        {
            Consider(recent.CurrentPage, recent.LastOpenedAt);
        }

        var sessionTab = readerSettings.Current.OpenSessionTabs?.FirstOrDefault(t =>
            string.Equals(NormalizePath(t.FilePath), normalized, StringComparison.OrdinalIgnoreCase));
        if (sessionTab != null && sessionTab.CurrentPage > 1 && bestPage == 1)
        {
            Consider(sessionTab.CurrentPage, DateTime.MinValue);
        }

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
            AppLogger.Debug(ex, $"NormalizePath failed for '{path}'");
            return path.Trim('"', ' ');
        }
    }
}
