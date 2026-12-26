using System;
using System.IO;
using System.Threading.Tasks;
using BookHub.Core.Data;
using BookHub.Core.Models;
using Xunit;

namespace BookHub.Tests;

public class LibraryDatabaseTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public LibraryDatabaseTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"bookhub_tests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "bookhub.db");
    }

    [Fact]
    public async Task InitializeAsync_CreatesSchemaAndSupportsBookCrud()
    {
        var db = new LibraryDatabase(_dbPath);
        await db.InitializeAsync();

        Assert.True(File.Exists(_dbPath));

        var book = new BookRecord
        {
            Title = "Clean Architecture",
            Author = "Robert C. Martin",
            FilePath = Path.Combine(_tempDir, "clean_arch.pdf"),
            Extension = ".pdf",
            FileSize = 1024,
            PageCount = 432,
            CurrentPage = 1
        };

        long id = await db.UpsertBookAsync(book);
        Assert.True(id > 0);

        var loaded = await db.GetBookByIdAsync(id);
        Assert.NotNull(loaded);
        Assert.Equal("Clean Architecture", loaded!.Title);
        Assert.Equal("Robert C. Martin", loaded.Author);
        Assert.Equal(432, loaded.PageCount);
    }

    [Fact]
    public async Task ProgressSnapshot_RoundTripsViaLibraryDatabase()
    {
        var db = new LibraryDatabase(_dbPath);
        await db.InitializeAsync();

        string filePath = Path.Combine(_tempDir, "pragmatic.pdf");
        var book = new BookRecord
        {
            Title = "The Pragmatic Programmer",
            Author = "David Thomas",
            FilePath = filePath,
            Extension = ".pdf",
            FileSize = 2048,
            PageCount = 352,
            CurrentPage = 1
        };

        long id = await db.UpsertBookAsync(book);
        DateTime savedAt = DateTime.Now;

        LibraryDatabase.TryWriteProgressSnapshot(_dbPath, filePath, id, 128, 352, savedAt);

        var snap = LibraryDatabase.TryReadProgressSnapshot(_dbPath, filePath, id);
        Assert.NotNull(snap);
        Assert.Equal(id, snap!.Value.BookId);
        Assert.Equal(128, snap.Value.CurrentPage);
        Assert.Equal(352, snap.Value.TotalPages);
        Assert.InRange(snap.Value.ReadingProgress, 36.0, 36.8);
        Assert.NotNull(snap.Value.LastOpenedAt);
    }

    [Fact]
    public void TryReadProgressSnapshot_MissingDatabase_ReturnsNullSafely()
    {
        string missingDb = Path.Combine(_tempDir, "does_not_exist.db");
        var snap = LibraryDatabase.TryReadProgressSnapshot(missingDb, "missing.pdf", 0);
        Assert.Null(snap);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch (IOException)
        {
            // Ignore temp lock on Windows test runner teardown
        }
    }
}
