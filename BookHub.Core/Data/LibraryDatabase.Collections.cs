using System.IO;
using Dapper;
using Microsoft.Data.Sqlite;
using BookHub.Core.Models;
using BookHub.Core.Search;

namespace BookHub.Core.Data;

public partial class LibraryDatabase
{
public async Task<List<VirtualShelfRecord>> GetVirtualShelvesAsync()

{

await using var conn = CreateConnection();

var rows = await conn.QueryAsync<VirtualShelfRecord>("""

SELECT s.*, COUNT(bs.BookId) AS BookCount

FROM VirtualShelves s

LEFT JOIN BookShelves bs ON bs.ShelfId = s.Id

GROUP BY s.Id

ORDER BY s.Name;

""");

return rows.ToList();

}

public async Task<long> CreateVirtualShelfAsync(string name, string icon = "📁")

{

await using var conn = CreateConnection();

return await conn.ExecuteScalarAsync<long>("""

INSERT INTO VirtualShelves (Name, Icon, CreatedAt)

VALUES (@Name, @Icon, @Now)

ON CONFLICT(Name) DO UPDATE SET Icon = excluded.Icon

RETURNING Id;

""", new { Name = name.Trim(), Icon = icon, Now = DateTime.Now.ToString("O") });

}

public async Task AssignBookToShelfAsync(long bookId, long shelfId)

{

await using var conn = CreateConnection();

await conn.ExecuteAsync("DELETE FROM BookShelves WHERE BookId = @BookId;", new { BookId = bookId });

if (shelfId > 0)

{

await conn.ExecuteAsync("""

INSERT OR IGNORE INTO BookShelves (BookId, ShelfId)

VALUES (@BookId, @ShelfId);

""", new { BookId = bookId, ShelfId = shelfId });

}

}

public async Task RemoveBookFromShelfAsync(long bookId)

{

await using var conn = CreateConnection();

await conn.ExecuteAsync("DELETE FROM BookShelves WHERE BookId = @BookId;", new { BookId = bookId });

}

public async Task<HashSet<long>> GetBookIdsInShelfAsync(long shelfId)

{

await using var conn = CreateConnection();

var ids = await conn.QueryAsync<long>("SELECT BookId FROM BookShelves WHERE ShelfId = @ShelfId;", new { ShelfId = shelfId });

return ids.ToHashSet();

}

// Smart Collections

public async Task<List<SmartCollectionRecord>> GetSmartCollectionsAsync()

{

await using var conn = CreateConnection();

var rows = await conn.QueryAsync<SmartCollectionRecord>("SELECT * FROM SmartCollections ORDER BY Id;");

return rows.ToList();

}

public async Task CreateSmartCollectionAsync(SmartCollectionRecord sc)

{

await using var conn = CreateConnection();

await conn.ExecuteAsync("""

INSERT INTO SmartCollections (Name, KeywordRule, FormatRule, StatusRule, AddedThisYearOnly, Icon)

VALUES (@Name, @KeywordRule, @FormatRule, @StatusRule, @AddedThisYearOnly, @Icon)

ON CONFLICT(Name) DO UPDATE SET

KeywordRule = excluded.KeywordRule,

FormatRule = excluded.FormatRule,

StatusRule = excluded.StatusRule,

AddedThisYearOnly = excluded.AddedThisYearOnly;

""", sc);

}

// Related Items

public async Task<List<RelatedItemRecord>> GetRelatedItemsForBookAsync(long bookId)

{

await using var conn = CreateConnection();

var rows = await conn.QueryAsync<RelatedItemRecord>(

"SELECT * FROM RelatedItems WHERE BookId = @BookId ORDER BY CreatedAt DESC;",

new { BookId = bookId });

return rows.ToList();

}

public async Task AddRelatedItemAsync(RelatedItemRecord item)

{

await using var conn = CreateConnection();

await conn.ExecuteAsync("""

INSERT INTO RelatedItems (BookId, RelatedBookId, Title, RelationType, TargetPathOrNote, CreatedAt)

VALUES (@BookId, @RelatedBookId, @Title, @RelationType, @TargetPathOrNote, @Now);

""", new

{

item.BookId,

item.RelatedBookId,

item.Title,

item.RelationType,

item.TargetPathOrNote,

Now = DateTime.Now.ToString("O")

});

}

public async Task DeleteRelatedItemAsync(long id)

{

await using var conn = CreateConnection();

await conn.ExecuteAsync("DELETE FROM RelatedItems WHERE Id = @Id;", new { Id = id });

}

// Annotations & Bookmarks

public async Task<List<AnnotationRecord>> GetAnnotationsForBookAsync(long bookId)

{

await using var conn = CreateConnection();

var rows = await conn.QueryAsync<AnnotationRecord>(

"SELECT * FROM Annotations WHERE BookId = @BookId ORDER BY PageNumber ASC, CreatedAt ASC;",

new { BookId = bookId });

return rows.ToList();

}

public async Task<List<AnnotationRecord>> GetAllAnnotationsAsync()

{

await using var conn = CreateConnection();

var rows = await conn.QueryAsync<AnnotationRecord>("SELECT * FROM Annotations ORDER BY BookId, PageNumber;");

return rows.ToList();

}

public async Task<long> AddAnnotationAsync(AnnotationRecord ann)

{

await using var conn = CreateConnection();

return await conn.ExecuteScalarAsync<long>("""

INSERT INTO Annotations (BookId, PageNumber, ScrollOffset, QuoteText, CommentText, HighlightColor, IsBookmark, CreatedAt, PrefixContext, SuffixContext, BoundingBoxJson, AnchorStatus)

VALUES (@BookId, @PageNumber, @ScrollOffset, @QuoteText, @CommentText, @HighlightColor, @IsBookmark, @Now, @PrefixContext, @SuffixContext, @BoundingBoxJson, @AnchorStatus)

RETURNING Id;

""", new

{

ann.BookId,

ann.PageNumber,

ann.ScrollOffset,

ann.QuoteText,

ann.CommentText,

ann.HighlightColor,

IsBookmark = ann.IsBookmark ? 1 : 0,

Now = DateTime.Now.ToString("O"),

ann.PrefixContext,

ann.SuffixContext,

ann.BoundingBoxJson,

AnchorStatus = (int)ann.AnchorStatus

});

}

public async Task DeleteAnnotationAsync(long id)

{

await using var conn = CreateConnection();

await conn.ExecuteAsync("DELETE FROM Annotations WHERE Id = @Id;", new { Id = id });

}

public async Task UpdateAnnotationAsync(AnnotationRecord ann)

{

await using var conn = CreateConnection();

await conn.ExecuteAsync("""

UPDATE Annotations

SET QuoteText = @QuoteText,

CommentText = @CommentText,

HighlightColor = @HighlightColor,

ScrollOffset = @ScrollOffset,

PrefixContext = @PrefixContext,

SuffixContext = @SuffixContext,

BoundingBoxJson = @BoundingBoxJson,

AnchorStatus = @AnchorStatus

WHERE Id = @Id;

""", new

{

ann.QuoteText,

ann.CommentText,

ann.HighlightColor,

ann.ScrollOffset,

ann.PrefixContext,

ann.SuffixContext,

ann.BoundingBoxJson,

AnchorStatus = (int)ann.AnchorStatus,

ann.Id

});

}

public async Task ExecuteInTransactionAsync(Func<SqliteConnection, SqliteTransaction, Task> action)

{

await using var conn = CreateConnection();

await conn.OpenAsync();

await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync();

try

{

await action(conn, tx);

await tx.CommitAsync();

}

catch (Exception logEx)

{
    BookHub.Core.Reliability.AppLogger.Debug(logEx, "LibraryDatabase.cs catch fallback.");

await tx.RollbackAsync();

throw;

}

}

public async Task<(bool IsHealthy, string Message, long BooksCount, long FtsCount, long CorruptedCount, long MissingFilesCount)> GetDatabaseHealthMetricsAsync()

{

await using var conn = CreateConnection();

await conn.OpenAsync();

var checkResults = (await conn.QueryAsync<string>("PRAGMA quick_check;")).AsList();

bool isHealthy = checkResults.Count > 0 && checkResults[0].Equals("ok", StringComparison.OrdinalIgnoreCase);

string message = isHealthy ? "OK" : string.Join("; ", checkResults);

long booksCount = await conn.ExecuteScalarAsync<long>("SELECT COUNT(1) FROM Books WHERE IsIgnored = 0;");

long ftsCount = await conn.ExecuteScalarAsync<long>("SELECT COUNT(1) FROM BooksFts;");

long corruptedCount = await conn.ExecuteScalarAsync<long>("SELECT COUNT(1) FROM Books WHERE IsCorrupted = 1;");

var filePaths = (await conn.QueryAsync<string>("SELECT FilePath FROM Books WHERE IsIgnored = 0;")).AsList();

long missingFiles = 0;

foreach (var path in filePaths)

{

if (!File.Exists(path)) missingFiles++;

}

return (isHealthy, message, booksCount, ftsCount, corruptedCount, missingFiles);

}

public async Task<bool> RebuildFts5IndexAsync()

{

await using var conn = CreateConnection();

await conn.OpenAsync();

try

{

await conn.ExecuteAsync("INSERT INTO BooksFts(BooksFts) VALUES('rebuild');");

return true;

}

catch (Exception logEx)

{
    BookHub.Core.Reliability.AppLogger.Debug(logEx, "LibraryDatabase.cs catch fallback.");

return false;

}

}

// Duplicate Detection & Merging

public async Task<List<DuplicateGroup>> FindDuplicatesAsync()

{

var allBooks = await GetAllBooksAsync();

var groups = new List<DuplicateGroup>();

// Group by FileHash + FileSize or Normalized Title

var byHash = allBooks

.GroupBy(b => $"{b.FileHash}_{b.FileSize}")

.Where(g => g.Count() > 1);

foreach (var g in byHash)

{

groups.Add(new DuplicateGroup

{

GroupKey = g.Key,

Reason = $"Однаковий SHA-256 хеш та розмір ({g.First().FormattedSize})",

Books = g.ToList()

});

}

var byTitle = allBooks

.GroupBy(b => b.Title.Trim().ToLowerInvariant())

.Where(g => g.Count() > 1 && !groups.Any(existing => existing.Books.Select(x => x.Id).Intersect(g.Select(y => y.Id)).Count() > 1));

foreach (var g in byTitle)

{

groups.Add(new DuplicateGroup

{

GroupKey = g.Key,

Reason = $"Збіг назви книги («{g.First().Title}»)",

Books = g.ToList()

});

}

return groups;

}

public async Task MergeDuplicateBooksAsync(long primaryBookId, IEnumerable<long> duplicateBookIds)

{

var dupIds = duplicateBookIds.Where(id => id != primaryBookId).ToList();

if (dupIds.Count == 0) return;

await using var conn = CreateConnection();

await conn.OpenAsync();

await using var tx = await conn.BeginTransactionAsync();

var primary = await conn.QueryFirstOrDefaultAsync<BookRecord>("SELECT * FROM Books WHERE Id = @Id;", new { Id = primaryBookId }, tx);

if (primary == null) return;

foreach (var dupId in dupIds)

{

var dup = await conn.QueryFirstOrDefaultAsync<BookRecord>("SELECT * FROM Books WHERE Id = @Id;", new { Id = dupId }, tx);

if (dup == null) continue;

// Merge tags

var mergedTags = (primary.Tags + "," + dup.Tags)

.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)

.Distinct(StringComparer.OrdinalIgnoreCase);

primary.Tags = string.Join(", ", mergedTags);

if (dup.ReadingProgress > primary.ReadingProgress)

{

primary.CurrentPage = dup.CurrentPage;

primary.ReadingProgress = dup.ReadingProgress;

}

// Re-point annotations, shelves, and related items to primaryBookId

await conn.ExecuteAsync("UPDATE Annotations SET BookId = @PrimaryId WHERE BookId = @DupId;", new { PrimaryId = primaryBookId, DupId = dupId }, tx);

await conn.ExecuteAsync("UPDATE OR IGNORE BookShelves SET BookId = @PrimaryId WHERE BookId = @DupId;", new { PrimaryId = primaryBookId, DupId = dupId }, tx);

await conn.ExecuteAsync("DELETE FROM BookShelves WHERE BookId = @DupId;", new { DupId = dupId }, tx);

await conn.ExecuteAsync("UPDATE RelatedItems SET BookId = @PrimaryId WHERE BookId = @DupId;", new { PrimaryId = primaryBookId, DupId = dupId }, tx);

await conn.ExecuteAsync("DELETE FROM BooksFts WHERE BookId = @DupId;", new { DupId = dupId.ToString() }, tx);
await conn.ExecuteAsync("DELETE FROM BookPagesFts WHERE BookId = @DupId;", new { DupId = dupId.ToString() }, tx);

await conn.ExecuteAsync("DELETE FROM Books WHERE Id = @DupId;", new { DupId = dupId }, tx);

}

await conn.ExecuteAsync("""

UPDATE Books

SET Tags = @Tags, CurrentPage = @CurrentPage, ReadingProgress = @ReadingProgress

WHERE Id = @Id;

""", new { primary.Id, primary.Tags, primary.CurrentPage, primary.ReadingProgress }, tx);

await tx.CommitAsync();

}

public async Task<(int DeletedDbRecords, int DeletedFilesCount)> DeleteDuplicateBooksAsync(
    long primaryBookId,
    IEnumerable<long> duplicateBookIds,
    bool moveFilesToRecycleBin)
{
    var dupIds = duplicateBookIds.Where(id => id != primaryBookId).Distinct().ToList();
    if (dupIds.Count == 0) return (0, 0);

    int deletedDb = 0;
    int deletedFiles = 0;
    var filesToRecycle = new List<string>();
    string? primaryFilePath = null;

    await using (var conn = CreateConnection())
    {
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();

        var primary = await conn.QueryFirstOrDefaultAsync<BookRecord>(
            "SELECT * FROM Books WHERE Id = @Id;", new { Id = primaryBookId }, tx);
        if (primary == null) return (0, 0);
        primaryFilePath = primary.FilePath;

        foreach (var dupId in dupIds)
        {
            var dup = await conn.QueryFirstOrDefaultAsync<BookRecord>(
                "SELECT * FROM Books WHERE Id = @Id;", new { Id = dupId }, tx);
            if (dup == null) continue;

            // Preserve any annotations/relations on primary before deleting duplicate record
            await conn.ExecuteAsync("UPDATE Annotations SET BookId = @PrimaryId WHERE BookId = @DupId;", new { PrimaryId = primaryBookId, DupId = dupId }, tx);
            await conn.ExecuteAsync("UPDATE OR IGNORE BookShelves SET BookId = @PrimaryId WHERE BookId = @DupId;", new { PrimaryId = primaryBookId, DupId = dupId }, tx);
            await conn.ExecuteAsync("DELETE FROM BookShelves WHERE BookId = @DupId;", new { DupId = dupId }, tx);
            await conn.ExecuteAsync("UPDATE RelatedItems SET BookId = @PrimaryId WHERE BookId = @DupId;", new { PrimaryId = primaryBookId, DupId = dupId }, tx);
            await conn.ExecuteAsync("DELETE FROM BooksFts WHERE BookId = @DupId;", new { DupId = dupId.ToString() }, tx);
            await conn.ExecuteAsync("DELETE FROM BookPagesFts WHERE BookId = @DupId;", new { DupId = dupId.ToString() }, tx);
            await conn.ExecuteAsync("DELETE FROM Books WHERE Id = @DupId;", new { DupId = dupId }, tx);
            deletedDb++;

            if (moveFilesToRecycleBin &&
                !string.IsNullOrWhiteSpace(dup.FilePath) &&
                !string.Equals(dup.FilePath, primaryFilePath, StringComparison.OrdinalIgnoreCase) &&
                File.Exists(dup.FilePath))
            {
                filesToRecycle.Add(dup.FilePath);
            }
        }

        await tx.CommitAsync();
    }

    foreach (var filePath in filesToRecycle.Distinct(StringComparer.OrdinalIgnoreCase))
    {
        try
        {
            if (File.Exists(filePath))
            {
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(
                    filePath,
                    Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                    Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                deletedFiles++;
            }
        }
        catch (Exception ex)
        {
            BookHub.Core.Observability.DevObservabilityEngine.Instance.InterceptException(
                ex, nameof(DeleteDuplicateBooksAsync), filePath, true);
        }
    }

    return (deletedDb, deletedFiles);
}

public async Task<int> RelinkRestoredBooksPathsAsync(
    Dictionary<long, string> bookIdToNewPath,
    Dictionary<string, string> fileHashToNewPath,
    string targetBooksRootDir)
{
    int updatedCount = 0;
    await using var conn = CreateConnection();
    await conn.OpenAsync();
    await using var tx = await conn.BeginTransactionAsync();

    var allBooks = (await conn.QueryAsync<BookRecord>("SELECT Id, FilePath, FileHash, CoverPath FROM Books;", transaction: tx)).ToList();
    foreach (var b in allBooks)
    {
        string? newPath = null;
        if (bookIdToNewPath.TryGetValue(b.Id, out var byId) && !string.IsNullOrWhiteSpace(byId))
        {
            newPath = byId;
        }
        else if (!string.IsNullOrWhiteSpace(b.FileHash) && fileHashToNewPath.TryGetValue(b.FileHash, out var byHash) && !string.IsNullOrWhiteSpace(byHash))
        {
            newPath = byHash;
        }

        string? newCoverPath = !string.IsNullOrWhiteSpace(b.FileHash)
            ? Path.Combine(CacheDirectory, $"{b.FileHash}.png")
            : b.CoverPath;

        if (!string.IsNullOrWhiteSpace(newPath) && !string.Equals(b.FilePath, newPath, StringComparison.OrdinalIgnoreCase))
        {
            await conn.ExecuteAsync(
                "UPDATE Books SET FilePath = @NewPath, CoverPath = @CoverPath WHERE Id = @Id;",
                new { NewPath = newPath, CoverPath = newCoverPath, b.Id },
                tx);
            updatedCount++;
        }
        else if (!string.IsNullOrWhiteSpace(newCoverPath) && !string.Equals(b.CoverPath, newCoverPath, StringComparison.OrdinalIgnoreCase) && File.Exists(newCoverPath))
        {
            await conn.ExecuteAsync(
                "UPDATE Books SET CoverPath = @CoverPath WHERE Id = @Id;",
                new { CoverPath = newCoverPath, b.Id },
                tx);
        }
    }

    if (!string.IsNullOrWhiteSpace(targetBooksRootDir) && Directory.Exists(targetBooksRootDir))
    {
        await conn.ExecuteAsync("""
            INSERT OR IGNORE INTO RootFolders (Path, IsEnabled, AddedAt, LastScannedAt)
            VALUES (@Path, 1, @Now, @Now);
        """, new { Path = Path.GetFullPath(targetBooksRootDir), Now = DateTime.Now.ToString("o") }, tx);
    }

    await tx.CommitAsync();
    return updatedCount;
}

}
