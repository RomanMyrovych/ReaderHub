using System.IO;
using Dapper;
using Microsoft.Data.Sqlite;
using BookHub.Core.Models;
using BookHub.Core.Search;

namespace BookHub.Core.Data;

public partial class LibraryDatabase
{
public async Task<List<LibrarySection>> GetSectionsHierarchyAsync()

{

await using var conn = CreateConnection();

var sections = (await conn.QueryAsync<LibrarySection>(

"SELECT * FROM LibrarySections ORDER BY SortOrder ASC, Name ASC;")).ToList();

var categories = (await conn.QueryAsync<LibraryCategory>(

"SELECT * FROM LibraryCategories ORDER BY SortOrder ASC, Name ASC;")).ToList();

var shelves = (await conn.QueryAsync<LibraryShelf>(

"SELECT * FROM LibraryShelves ORDER BY SortOrder ASC, Name ASC;")).ToList();

var sectionCounts = (await conn.QueryAsync<(long SectionId, int Count)>(

"SELECT SectionId, COUNT(1) AS Count FROM Books WHERE SectionId IS NOT NULL AND (IsIgnored = 0 OR IsIgnored IS NULL) GROUP BY SectionId;"))

.ToDictionary(x => x.SectionId, x => x.Count);

var categoryCounts = (await conn.QueryAsync<(long CategoryId, int Count)>(

"SELECT CategoryId, COUNT(1) AS Count FROM Books WHERE CategoryId IS NOT NULL AND (IsIgnored = 0 OR IsIgnored IS NULL) GROUP BY CategoryId;"))

.ToDictionary(x => x.CategoryId, x => x.Count);

var shelfCounts = (await conn.QueryAsync<(long ShelfId, int Count)>(

"SELECT ShelfId, COUNT(1) AS Count FROM Books WHERE ShelfId IS NOT NULL AND (IsIgnored = 0 OR IsIgnored IS NULL) GROUP BY ShelfId;"))

.ToDictionary(x => x.ShelfId, x => x.Count);

var shelvesByCat = shelves.GroupBy(s => s.CategoryId).ToDictionary(g => g.Key, g => g.ToList());

foreach (var sh in shelves)

{

if (shelfCounts.TryGetValue(sh.Id, out int cnt)) sh.BookCount = cnt;

}

var catsBySec = categories.GroupBy(c => c.SectionId).ToDictionary(g => g.Key, g => g.ToList());

foreach (var cat in categories)

{

if (categoryCounts.TryGetValue(cat.Id, out int cnt)) cat.BookCount = cnt;

if (shelvesByCat.TryGetValue(cat.Id, out var shList)) cat.Shelves = shList;

}

foreach (var sec in sections)

{

if (sectionCounts.TryGetValue(sec.Id, out int cnt)) sec.BookCount = cnt;

if (catsBySec.TryGetValue(sec.Id, out var catList)) sec.Categories = catList;

}

return sections;

}

public async Task<long> AddSectionAsync(string name, string icon = "📁")

{

await using var conn = CreateConnection();

return await conn.ExecuteScalarAsync<long>("""

INSERT INTO LibrarySections (Name, Icon, SortOrder, CreatedAt)

VALUES (@Name, @Icon, (SELECT COALESCE(MAX(SortOrder), 0) + 1 FROM LibrarySections), @Now);

SELECT last_insert_rowid();

""", new { Name = name.Trim(), Icon = icon, Now = DateTime.Now.ToString("O") });

}

public async Task UpdateSectionAsync(long id, string name, string icon)

{

await using var conn = CreateConnection();

await conn.ExecuteAsync("UPDATE LibrarySections SET Name = @Name, Icon = @Icon WHERE Id = @Id;",

new { Id = id, Name = name.Trim(), Icon = icon });

}

public async Task DeleteSectionAsync(long id)

{

await using var conn = CreateConnection();

await conn.OpenAsync();

await using var tx = await conn.BeginTransactionAsync();

// User rule: books from deleted section fall back to root library as unallocated

await conn.ExecuteAsync("UPDATE Books SET SectionId = NULL, CategoryId = NULL, ShelfId = NULL WHERE SectionId = @Id;", new { Id = id }, tx);

await conn.ExecuteAsync("DELETE FROM LibraryShelves WHERE CategoryId IN (SELECT Id FROM LibraryCategories WHERE SectionId = @Id);", new { Id = id }, tx);

await conn.ExecuteAsync("DELETE FROM LibraryCategories WHERE SectionId = @Id;", new { Id = id }, tx);

await conn.ExecuteAsync("DELETE FROM LibrarySections WHERE Id = @Id;", new { Id = id }, tx);

await tx.CommitAsync();

}

public async Task<long> AddCategoryAsync(long sectionId, string name, string icon = "📂")

{

await using var conn = CreateConnection();

return await conn.ExecuteScalarAsync<long>("""

INSERT INTO LibraryCategories (SectionId, Name, Icon, SortOrder, CreatedAt)

VALUES (@SectionId, @Name, @Icon, (SELECT COALESCE(MAX(SortOrder), 0) + 1 FROM LibraryCategories WHERE SectionId = @SectionId), @Now);

SELECT last_insert_rowid();

""", new { SectionId = sectionId, Name = name.Trim(), Icon = icon, Now = DateTime.Now.ToString("O") });

}

public async Task UpdateCategoryAsync(long id, string name, string icon)

{

await using var conn = CreateConnection();

await conn.ExecuteAsync("UPDATE LibraryCategories SET Name = @Name, Icon = @Icon WHERE Id = @Id;",

new { Id = id, Name = name.Trim(), Icon = icon });

}

public async Task DeleteCategoryAsync(long id)

{

await using var conn = CreateConnection();

await conn.OpenAsync();

await using var tx = await conn.BeginTransactionAsync();

// User rule: books from deleted category fall back to section as unallocated to categories

await conn.ExecuteAsync("UPDATE Books SET CategoryId = NULL, ShelfId = NULL WHERE CategoryId = @Id;", new { Id = id }, tx);

await conn.ExecuteAsync("DELETE FROM LibraryShelves WHERE CategoryId = @Id;", new { Id = id }, tx);

await conn.ExecuteAsync("DELETE FROM LibraryCategories WHERE Id = @Id;", new { Id = id }, tx);

await tx.CommitAsync();

}

public async Task<long> AddShelfAsync(long categoryId, string name, string icon = "📖")

{

await using var conn = CreateConnection();

return await conn.ExecuteScalarAsync<long>("""

INSERT INTO LibraryShelves (CategoryId, Name, Icon, SortOrder, CreatedAt)

VALUES (@CategoryId, @Name, @Icon, (SELECT COALESCE(MAX(SortOrder), 0) + 1 FROM LibraryShelves WHERE CategoryId = @CategoryId), @Now);

SELECT last_insert_rowid();

""", new { CategoryId = categoryId, Name = name.Trim(), Icon = icon, Now = DateTime.Now.ToString("O") });

}

public async Task UpdateShelfAsync(long id, string name, string icon)

{

await using var conn = CreateConnection();

await conn.ExecuteAsync("UPDATE LibraryShelves SET Name = @Name, Icon = @Icon WHERE Id = @Id;",

new { Id = id, Name = name.Trim(), Icon = icon });

}

public async Task DeleteShelfAsync(long id)

{

await using var conn = CreateConnection();

await conn.OpenAsync();

await using var tx = await conn.BeginTransactionAsync();

// User rule: books from deleted shelf remain in category as unallocated to shelves

await conn.ExecuteAsync("UPDATE Books SET ShelfId = NULL WHERE ShelfId = @Id;", new { Id = id }, tx);

await conn.ExecuteAsync("DELETE FROM LibraryShelves WHERE Id = @Id;", new { Id = id }, tx);

await tx.CommitAsync();

}

public async Task AssignBookHierarchyAsync(long bookId, long? sectionId, long? categoryId, long? shelfId)

{

await using var conn = CreateConnection();

await conn.ExecuteAsync("""

UPDATE Books

SET SectionId = @SectionId, CategoryId = @CategoryId, ShelfId = @ShelfId

WHERE Id = @BookId;

""", new { BookId = bookId, SectionId = sectionId, CategoryId = categoryId, ShelfId = shelfId });

}

public async Task BatchAssignBookHierarchyAsync(IEnumerable<long> bookIds, long? sectionId, long? categoryId, long? shelfId)

{

var idList = bookIds.ToList();

if (idList.Count == 0) return;

await using var conn = CreateConnection();

await conn.ExecuteAsync("""

UPDATE Books

SET SectionId = @SectionId, CategoryId = @CategoryId, ShelfId = @ShelfId

WHERE Id IN @BookIds;

""", new { BookIds = idList, SectionId = sectionId, CategoryId = categoryId, ShelfId = shelfId });

}

public async Task DeleteBooksBatchAsync(IEnumerable<long> bookIds, bool deletePhysicalFiles)

{

var idList = bookIds.ToList();

if (idList.Count == 0) return;

await using var conn = CreateConnection();

await conn.OpenAsync();

await using var tx = await conn.BeginTransactionAsync();

foreach (var id in idList)

{

if (deletePhysicalFiles)

{

var path = await conn.ExecuteScalarAsync<string>("SELECT FilePath FROM Books WHERE Id = @Id;", new { Id = id }, tx);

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

}
