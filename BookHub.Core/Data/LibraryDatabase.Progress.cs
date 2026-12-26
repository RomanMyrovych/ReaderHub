using System.IO;
using Dapper;
using Microsoft.Data.Sqlite;
using BookHub.Core.Models;
using BookHub.Core.Search;

namespace BookHub.Core.Data;

public partial class LibraryDatabase
{
public async Task<bool> HasAnyBooksAsync()

    {

        await using var conn = CreateConnection();

        var res = await conn.ExecuteScalarAsync<int?>("SELECT 1 FROM Books LIMIT 1;");

        return res.HasValue;

    }

public async Task<List<BookRecord>> GetAllBooksAsync(bool includeIgnored = false)

{

await using var conn = CreateConnection();

string whereClause = includeIgnored ? "" : "WHERE (b.IsIgnored = 0 OR b.IsIgnored IS NULL)";

var rows = await conn.QueryAsync<BookRecord>($"""

SELECT b.*, bs.ShelfId AS VirtualShelfId, s.Name AS VirtualShelfName,

sec.Name AS SectionName, cat.Name AS CategoryName, sh.Name AS ShelfName

FROM Books b

LEFT JOIN BookShelves bs ON bs.BookId = b.Id

LEFT JOIN VirtualShelves s ON s.Id = bs.ShelfId

LEFT JOIN LibrarySections sec ON sec.Id = b.SectionId

LEFT JOIN LibraryCategories cat ON cat.Id = b.CategoryId

LEFT JOIN LibraryShelves sh ON sh.Id = b.ShelfId

{whereClause}

ORDER BY COALESCE(b.LastOpenedAt, b.AddedAt) DESC, b.Title ASC;

""");

return rows.ToList();

}

public async Task<List<BookRecord>> GetIgnoredBooksAsync()

{

await using var conn = CreateConnection();

var rows = await conn.QueryAsync<BookRecord>("""

SELECT b.*, bs.ShelfId AS VirtualShelfId, s.Name AS VirtualShelfName,

sec.Name AS SectionName, cat.Name AS CategoryName, sh.Name AS ShelfName

FROM Books b

LEFT JOIN BookShelves bs ON bs.BookId = b.Id

LEFT JOIN VirtualShelves s ON s.Id = bs.ShelfId

LEFT JOIN LibrarySections sec ON sec.Id = b.SectionId

LEFT JOIN LibraryCategories cat ON cat.Id = b.CategoryId

LEFT JOIN LibraryShelves sh ON sh.Id = b.ShelfId

WHERE b.IsIgnored = 1

ORDER BY COALESCE(b.LastOpenedAt, b.AddedAt) DESC, b.Title ASC;

""");

return rows.ToList();

}

public async Task<int> GetIgnoredBooksCountAsync()

{

await using var conn = CreateConnection();

return await conn.ExecuteScalarAsync<int>("SELECT COUNT(1) FROM Books WHERE IsIgnored = 1;");

}

public async Task SetBooksIgnoredStatusAsync(IEnumerable<long> bookIds, bool isIgnored)

{

var idList = bookIds.ToList();

if (idList.Count == 0) return;

await using var conn = CreateConnection();

await conn.OpenAsync();

await using var tx = await conn.BeginTransactionAsync();

foreach (var id in idList)

{

await conn.ExecuteAsync("UPDATE Books SET IsIgnored = @IsIgnored WHERE Id = @Id;",

new { Id = id, IsIgnored = isIgnored ? 1 : 0 }, tx);

}

await tx.CommitAsync();

}

public async Task<bool> IsPathOrHashIgnoredAsync(string filePath, string? fileHash)

{

await using var conn = CreateConnection();

int count = await conn.ExecuteScalarAsync<int>("""

SELECT COUNT(1) FROM Books 

WHERE IsIgnored = 1 AND (FilePath = @FilePath OR (FileHash = @FileHash AND @FileHash <> ''));

""", new { FilePath = filePath, FileHash = fileHash ?? string.Empty });

return count > 0;

}

public async Task DeleteBooksPermanentlyAsync(IEnumerable<long> bookIds, bool deleteDuplicatesOnDisk)

{

var idList = bookIds.ToList();

if (idList.Count == 0) return;

await using var conn = CreateConnection();

await conn.OpenAsync();

await using var tx = await conn.BeginTransactionAsync();

var booksToDelete = new List<(long Id, string FilePath)>();

foreach (var id in idList)

{

var book = await conn.QueryFirstOrDefaultAsync<BookRecord>(

"SELECT Id, FilePath, FileHash FROM Books WHERE Id = @Id;", new { Id = id }, tx);

if (book == null) continue;

booksToDelete.Add((book.Id, book.FilePath));

if (deleteDuplicatesOnDisk && !string.IsNullOrWhiteSpace(book.FileHash))

{

var dups = await conn.QueryAsync<BookRecord>(

"SELECT Id, FilePath FROM Books WHERE FileHash = @FileHash AND Id <> @Id;",

new { book.FileHash, book.Id }, tx);

foreach (var dup in dups)

{

if (booksToDelete.All(x => x.Id != dup.Id))

{

booksToDelete.Add((dup.Id, dup.FilePath));

}

}

}

}

foreach (var (id, path) in booksToDelete)

{

if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))

{

try

{

Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(

path,

Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,

Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);

}

catch (Exception logEx)

{
    BookHub.Core.Reliability.AppLogger.Debug(logEx, "LibraryDatabase.cs catch fallback.");

try { File.Delete(path); } catch (Exception ex) { BookHub.Core.Reliability.AppLogger.Debug(ex, $"Failed to delete cached cover '{path}'."); }

}

}

await conn.ExecuteAsync("DELETE FROM BooksFts WHERE BookId = @BookId;", new { BookId = id.ToString() }, tx);

await conn.ExecuteAsync("DELETE FROM BookPagesFts WHERE BookId = @BookId;", new { BookId = id.ToString() }, tx);

await conn.ExecuteAsync("DELETE FROM BookShelves WHERE BookId = @Id;", new { Id = id }, tx);

await conn.ExecuteAsync("DELETE FROM Annotations WHERE BookId = @Id;", new { Id = id }, tx);

await conn.ExecuteAsync("DELETE FROM RelatedItems WHERE BookId = @Id OR RelatedBookId = @Id;", new { Id = id }, tx);

await conn.ExecuteAsync("DELETE FROM Books WHERE Id = @Id;", new { Id = id }, tx);

}

await tx.CommitAsync();

}

public async Task UpdateReadingProgressAsync(long bookId, int currentPage, int totalPages, ReadingStatus? statusOverride = null)

{

double progress = totalPages > 0 ? Math.Clamp(Math.Round((double)currentPage / totalPages * 100.0, 1), 0, 100) : 0;

await using var conn = CreateConnection();

if (statusOverride.HasValue)

{

await conn.ExecuteAsync("""

UPDATE Books

SET CurrentPage = @CurrentPage,

PageCount = CASE WHEN @TotalPages > 0 THEN @TotalPages ELSE PageCount END,

ReadingProgress = @Progress,

Status = @Status,

LastOpenedAt = @Now

WHERE Id = @Id;

""", new

{

Id = bookId,

CurrentPage = Math.Max(1, currentPage),

TotalPages = totalPages,

Progress = progress,

Status = (int)statusOverride.Value,

Now = DateTime.Now.ToString("O")

});

}

else

{

await conn.ExecuteAsync("""

UPDATE Books

SET CurrentPage = @CurrentPage,

PageCount = CASE WHEN @TotalPages > 0 THEN @TotalPages ELSE PageCount END,

ReadingProgress = @Progress,

Status = CASE

WHEN @Progress >= 99.5 THEN 2

WHEN Status = 0 AND @CurrentPage > 1 THEN 1

ELSE Status

END,

LastOpenedAt = @Now

WHERE Id = @Id;

""", new

{

Id = bookId,

CurrentPage = Math.Max(1, currentPage),

TotalPages = totalPages,

Progress = progress,

Now = DateTime.Now.ToString("O")

});

}

}

public static (long BookId, int CurrentPage, int TotalPages, double ReadingProgress, DateTime? LastOpenedAt)? TryReadProgressSnapshot(
    string dbPath,
    string filePath,
    long bookId = 0)
{
    if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath) || (string.IsNullOrWhiteSpace(filePath) && bookId <= 0))
        return null;

    try
    {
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
            cmd.Parameters.AddWithValue("@FilePath", filePath);
        }
        else
        {
            cmd.CommandText = """
                SELECT Id, CurrentPage, PageCount, ReadingProgress, LastOpenedAt
                FROM Books
                WHERE FilePath = @FilePath COLLATE NOCASE
                LIMIT 1;
                """;
            cmd.Parameters.AddWithValue("@FilePath", filePath);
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

        return (id, currentPage, totalPages, progress, lastOpenedAt);
    }
    catch (Exception ex)
    {
        BookHub.Core.Reliability.AppLogger.Warn(ex, $"LibraryDatabase.TryReadProgressSnapshot failed for '{filePath}' (BookId={bookId})");
        return null;
    }
}

public static void TryWriteProgressSnapshot(
    string dbPath,
    string filePath,
    long bookId,
    int currentPage,
    int totalPages,
    DateTime lastOpenedAt)
{
    if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath) || (string.IsNullOrWhiteSpace(filePath) && bookId <= 0))
        return;

    try
    {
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
            cmd.Parameters.AddWithValue("@FilePath", filePath);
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
            cmd.Parameters.AddWithValue("@FilePath", filePath);
        }

        cmd.Parameters.AddWithValue("@CurrentPage", safePage);
        cmd.Parameters.AddWithValue("@TotalPages", totalPages);
        cmd.Parameters.AddWithValue("@Progress", progress);
        cmd.Parameters.AddWithValue("@Now", lastOpenedAt.ToString("O"));
        cmd.ExecuteNonQuery();
    }
    catch (Exception ex)
    {
        BookHub.Core.Reliability.AppLogger.Warn(ex, $"LibraryDatabase.TryWriteProgressSnapshot failed for '{filePath}' (BookId={bookId}, Page={currentPage})");
    }
}

public async Task UpdateBookStatusAsync(long bookId, ReadingStatus status)

{

await using var conn = CreateConnection();

await conn.ExecuteAsync("""

UPDATE Books

SET Status = @Status

WHERE Id = @Id;

""", new

{

Id = bookId,

Status = (int)status

});

}

public async Task UpdateBookStatusAndTagsAsync(long bookId, ReadingStatus status, string category, string tags)

{

await using var conn = CreateConnection();

await conn.ExecuteAsync("""

UPDATE Books

SET Status = @Status,

Category = @Category,

Tags = @Tags

WHERE Id = @Id;

""", new

{

Id = bookId,

Status = (int)status,

Category = string.IsNullOrWhiteSpace(category) ? "Загальне" : category.Trim(),

Tags = tags?.Trim() ?? string.Empty

});

}

public async Task DeleteBookRecordAsync(long bookId)

{

await using var conn = CreateConnection();

await conn.ExecuteAsync("DELETE FROM Books WHERE Id = @Id;", new { Id = bookId });

await conn.ExecuteAsync("DELETE FROM BooksFts WHERE BookId = @BookId;", new { BookId = bookId.ToString() });

await conn.ExecuteAsync("DELETE FROM BookPagesFts WHERE BookId = @BookId;", new { BookId = bookId.ToString() });

}

}
