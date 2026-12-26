using System.IO;

using Dapper;

using Microsoft.Data.Sqlite;

using BookHub.Core.Models;
using BookHub.Core.Search;

namespace BookHub.Core.Data;

public class LibraryDatabase

{

private readonly string _connectionString;

public string DatabasePath { get; }

public string CacheDirectory { get; }

/// <summary>

/// Directory that hosts the running executable. All runtime data (bookhub.db, cache/,

/// settings.json, Backups/) lives here so installed and portable builds stay self-contained,

/// even when launched from a Desktop shortcut whose Working Directory is C:\Windows\System32.

/// </summary>

public static string DataDirectory => AppDomain.CurrentDomain.BaseDirectory;

public LibraryDatabase(string? baseDirectory = null)

{

if (!string.IsNullOrWhiteSpace(baseDirectory) &&

(baseDirectory.EndsWith(".db", StringComparison.OrdinalIgnoreCase) ||

baseDirectory.EndsWith(".sqlite", StringComparison.OrdinalIgnoreCase) ||

File.Exists(baseDirectory)))

{

string fullDbPath = Path.GetFullPath(baseDirectory);

string rootDir = Path.GetDirectoryName(fullDbPath) ?? DataDirectory;

Directory.CreateDirectory(rootDir);

DatabasePath = fullDbPath;

CacheDirectory = Path.Combine(rootDir, "cache");

Directory.CreateDirectory(CacheDirectory);

}

else

{

var rootDir = baseDirectory ?? DataDirectory;

Directory.CreateDirectory(rootDir);

DatabasePath = Path.Combine(rootDir, "bookhub.db");

CacheDirectory = Path.Combine(rootDir, "cache");

Directory.CreateDirectory(CacheDirectory);

}

_connectionString = new SqliteConnectionStringBuilder

{

DataSource = DatabasePath,

Mode = SqliteOpenMode.ReadWriteCreate,

Cache = SqliteCacheMode.Shared

}.ToString();

}

/// <summary>

/// Resolves a read-only directory that ships with the app (e.g. SampleLibrary). Prefers the

/// folder next to the executable and only falls back to the repository root during development.

/// </summary>

public static string ResolveResourceDirectory(string directoryName)

{

var local = Path.Combine(DataDirectory, directoryName);

if (Directory.Exists(local)) return local;

return Path.Combine(ResolveProjectRoot(), directoryName);

}

/// <summary>

/// Resolves a read-only file that ships with the app (e.g. LICENSE, THIRD_PARTY_LICENSES.txt).

/// Prefers the folder next to the executable and only falls back to the repository root during development.

/// </summary>

public static string ResolveResourceFile(string fileName)

{

var local = Path.Combine(DataDirectory, fileName);

if (File.Exists(local)) return local;

return Path.Combine(ResolveProjectRoot(), fileName);

}

/// <summary>

/// Development-only helper: locates the source repository root. Never used for runtime data paths.

/// </summary>

public static string ResolveProjectRoot()

{

if (HasProjectMarker(DataDirectory)) return DataDirectory;

var dir = new DirectoryInfo(DataDirectory);

while (dir != null)

{

if (HasProjectMarker(dir.FullName))

{

return dir.FullName;

}

dir = dir.Parent;

}

return DataDirectory;

}

private static bool HasProjectMarker(string directory) =>

File.Exists(Path.Combine(directory, "BookHub.sln")) ||

File.Exists(Path.Combine(directory, "nuget.config"));

private SqliteConnection CreateConnection() => new(_connectionString);

public async Task InitializeAsync()

{

await using var conn = CreateConnection();

await conn.OpenAsync();

var sql = """

PRAGMA journal_mode = WAL;

PRAGMA synchronous = NORMAL;

PRAGMA foreign_keys = ON;

PRAGMA busy_timeout = 5000;

PRAGMA auto_vacuum = INCREMENTAL;

CREATE TABLE IF NOT EXISTS RootFolders (

Id INTEGER PRIMARY KEY AUTOINCREMENT,

Path TEXT NOT NULL UNIQUE,

IsEnabled INTEGER NOT NULL DEFAULT 1,

AddedAt TEXT NOT NULL,

LastScannedAt TEXT NULL

);

CREATE TABLE IF NOT EXISTS Books (

Id INTEGER PRIMARY KEY AUTOINCREMENT,

FilePath TEXT NOT NULL UNIQUE,

FileHash TEXT NOT NULL,

Title TEXT NOT NULL,

Author TEXT NOT NULL,

Category TEXT NOT NULL DEFAULT 'Загальне',

Tags TEXT NOT NULL DEFAULT '',

Extension TEXT NOT NULL,

FileSize INTEGER NOT NULL,

PageCount INTEGER NOT NULL DEFAULT 0,

CoverPath TEXT NULL,

Status INTEGER NOT NULL DEFAULT 0,

CurrentPage INTEGER NOT NULL DEFAULT 1,

ReadingProgress REAL NOT NULL DEFAULT 0,

FileModifiedAt TEXT NOT NULL,

AddedAt TEXT NOT NULL,

LastOpenedAt TEXT NULL,

Description TEXT NULL,

PublishYear INTEGER NULL,

Isbn TEXT NULL,

Doi TEXT NULL,

Publisher TEXT NULL,

Language TEXT NULL DEFAULT 'uk',

Series TEXT NULL,

VolumeNumber INTEGER NULL,

DetectedEncoding TEXT NULL DEFAULT 'UTF-8',

IsFtsIndexed INTEGER NOT NULL DEFAULT 0,

IsIgnored INTEGER NOT NULL DEFAULT 0,

IsCorrupted INTEGER NOT NULL DEFAULT 0,

CorruptedReason TEXT NULL,

IsMetadataEnriched INTEGER NOT NULL DEFAULT 0,

IsDeepFtsIndexed INTEGER NOT NULL DEFAULT 0,

NeedsOcrForIndex INTEGER NOT NULL DEFAULT 0

);

CREATE INDEX IF NOT EXISTS IX_Books_FileHash ON Books(FileHash);

CREATE INDEX IF NOT EXISTS IX_Books_Extension ON Books(Extension);

CREATE INDEX IF NOT EXISTS IX_Books_Status ON Books(Status);

CREATE INDEX IF NOT EXISTS IX_Books_Author ON Books(Author);

CREATE INDEX IF NOT EXISTS IX_Books_Category ON Books(Category);

CREATE INDEX IF NOT EXISTS IX_Books_IsIgnored ON Books(IsIgnored);

CREATE INDEX IF NOT EXISTS IX_Books_IsCorrupted ON Books(IsCorrupted);

CREATE VIRTUAL TABLE IF NOT EXISTS BooksFts USING fts5(

BookId UNINDEXED,

Title,

Author,

Tags,

Content,

tokenize='unicode61'

);

CREATE VIRTUAL TABLE IF NOT EXISTS BookPagesFts USING fts5(
    BookId UNINDEXED,
    LocationIndex UNINDEXED,
    LocationLabel UNINDEXED,
    PageContent,
    tokenize = 'unicode61 remove_diacritics 2'
);

CREATE TABLE IF NOT EXISTS VirtualShelves (

Id INTEGER PRIMARY KEY AUTOINCREMENT,

Name TEXT NOT NULL UNIQUE,

Icon TEXT NOT NULL DEFAULT '📁',

CreatedAt TEXT NOT NULL

);

CREATE TABLE IF NOT EXISTS BookShelves (

BookId INTEGER NOT NULL,

ShelfId INTEGER NOT NULL,

PRIMARY KEY (BookId, ShelfId)

);

CREATE TABLE IF NOT EXISTS SmartCollections (

Id INTEGER PRIMARY KEY AUTOINCREMENT,

Name TEXT NOT NULL UNIQUE,

KeywordRule TEXT NULL,

FormatRule TEXT NULL,

StatusRule INTEGER NULL,

AddedThisYearOnly INTEGER NULL,

Icon TEXT NOT NULL DEFAULT '⚡'

);

CREATE TABLE IF NOT EXISTS RelatedItems (

Id INTEGER PRIMARY KEY AUTOINCREMENT,

BookId INTEGER NOT NULL,

RelatedBookId INTEGER NULL,

Title TEXT NOT NULL,

RelationType TEXT NOT NULL,

TargetPathOrNote TEXT NOT NULL,

CreatedAt TEXT NOT NULL

);

CREATE TABLE IF NOT EXISTS Annotations (

Id INTEGER PRIMARY KEY AUTOINCREMENT,

BookId INTEGER NOT NULL,

PageNumber INTEGER NOT NULL DEFAULT 1,

ScrollOffset REAL NOT NULL DEFAULT 0,

QuoteText TEXT NOT NULL DEFAULT '',

CommentText TEXT NOT NULL DEFAULT '',

HighlightColor TEXT NOT NULL DEFAULT '#FACC15',

IsBookmark INTEGER NOT NULL DEFAULT 0,

CreatedAt TEXT NOT NULL

);

CREATE TABLE IF NOT EXISTS LibrarySections (

Id INTEGER PRIMARY KEY AUTOINCREMENT,

Name TEXT NOT NULL UNIQUE,

Icon TEXT NOT NULL DEFAULT '📁',

SortOrder INTEGER NOT NULL DEFAULT 0,

CreatedAt TEXT NOT NULL

);

CREATE TABLE IF NOT EXISTS LibraryCategories (

Id INTEGER PRIMARY KEY AUTOINCREMENT,

SectionId INTEGER NOT NULL,

Name TEXT NOT NULL,

Icon TEXT NOT NULL DEFAULT '📂',

SortOrder INTEGER NOT NULL DEFAULT 0,

CreatedAt TEXT NOT NULL,

FOREIGN KEY(SectionId) REFERENCES LibrarySections(Id) ON DELETE CASCADE,

UNIQUE(SectionId, Name)

);

CREATE TABLE IF NOT EXISTS LibraryShelves (

Id INTEGER PRIMARY KEY AUTOINCREMENT,

CategoryId INTEGER NOT NULL,

Name TEXT NOT NULL,

Icon TEXT NOT NULL DEFAULT '📖',

SortOrder INTEGER NOT NULL DEFAULT 0,

CreatedAt TEXT NOT NULL,

FOREIGN KEY(CategoryId) REFERENCES LibraryCategories(Id) ON DELETE CASCADE,

UNIQUE(CategoryId, Name)

);

CREATE TABLE IF NOT EXISTS TaxonomyLearningRules (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    RuleType TEXT NOT NULL,
    Pattern TEXT NOT NULL,
    TargetSection TEXT NOT NULL,
    TargetCategory TEXT NULL,
    TargetShelf TEXT NULL,
    HitCount INTEGER NOT NULL DEFAULT 1,
    ConfidenceBoost REAL NOT NULL DEFAULT 0.25,
    UpdatedAt TEXT NOT NULL,
    UNIQUE(RuleType, Pattern)
);

CREATE INDEX IF NOT EXISTS IX_TaxonomyRules_Pattern ON TaxonomyLearningRules(Pattern);

""";

await conn.ExecuteAsync(sql);

// Migrate existing Books table if columns were created in an earlier schema version

string[] alterColumns =

[

"ALTER TABLE Books ADD COLUMN PublishYear INTEGER NULL;",

"ALTER TABLE Books ADD COLUMN Isbn TEXT NULL;",

"ALTER TABLE Books ADD COLUMN Doi TEXT NULL;",

"ALTER TABLE Books ADD COLUMN Publisher TEXT NULL;",

"ALTER TABLE Books ADD COLUMN Language TEXT NULL DEFAULT 'uk';",

"ALTER TABLE Books ADD COLUMN Series TEXT NULL;",

"ALTER TABLE Books ADD COLUMN VolumeNumber INTEGER NULL;",

"ALTER TABLE Books ADD COLUMN DetectedEncoding TEXT NULL DEFAULT 'UTF-8';",

"ALTER TABLE Books ADD COLUMN IsFtsIndexed INTEGER NOT NULL DEFAULT 0;",

"ALTER TABLE Books ADD COLUMN SectionId INTEGER NULL;",

"ALTER TABLE Books ADD COLUMN CategoryId INTEGER NULL;",

"ALTER TABLE Books ADD COLUMN ShelfId INTEGER NULL;",

"ALTER TABLE Books ADD COLUMN IsIgnored INTEGER NOT NULL DEFAULT 0;",

"ALTER TABLE Books ADD COLUMN IsCorrupted INTEGER NOT NULL DEFAULT 0;",

"ALTER TABLE Books ADD COLUMN CorruptedReason TEXT NULL;",

"ALTER TABLE Books ADD COLUMN IsMetadataEnriched INTEGER NOT NULL DEFAULT 0;",

"ALTER TABLE Books ADD COLUMN IsDeepFtsIndexed INTEGER NOT NULL DEFAULT 0;",

"ALTER TABLE Books ADD COLUMN NeedsOcrForIndex INTEGER NOT NULL DEFAULT 0;",

"ALTER TABLE Annotations ADD COLUMN ScrollOffset REAL NOT NULL DEFAULT 0;",

"ALTER TABLE Annotations ADD COLUMN PrefixContext TEXT NULL;",

"ALTER TABLE Annotations ADD COLUMN SuffixContext TEXT NULL;",

"ALTER TABLE Annotations ADD COLUMN BoundingBoxJson TEXT NULL;",

"ALTER TABLE Annotations ADD COLUMN AnchorStatus INTEGER NOT NULL DEFAULT 0;"

];

foreach (var alter in alterColumns)

{

try { await conn.ExecuteAsync(alter); } catch { /* Already exists */ }

}

// Seed default Virtual Shelves and Smart Collections if empty

var shelfCount = await conn.ExecuteScalarAsync<int>("SELECT COUNT(1) FROM VirtualShelves;");

if (shelfCount == 0)

{

string now = DateTime.Now.ToString("O");

await conn.ExecuteAsync("INSERT INTO VirtualShelves (Name, Icon, CreatedAt) VALUES ('Системна архітектура', '🏛', @Now), ('Високонавантажені системи', '🚀', @Now), ('Улюблене та Шпаргалки', '⭐', @Now);", new { Now = now });

}

var smartCount = await conn.ExecuteScalarAsync<int>("SELECT COUNT(1) FROM SmartCollections;");

if (smartCount == 0)

{

await conn.ExecuteAsync("""

INSERT INTO SmartCollections (Name, KeywordRule, FormatRule, StatusRule, AddedThisYearOnly, Icon)

VALUES

('.NET + Не прочитано + Цього року', '.NET', NULL, 0, 1, '🔥'),

('Важкі тех-книги PDF', NULL, '.pdf', NULL, 0, '📕'),

('Активне читання (Читаю)', NULL, NULL, 1, 0, '📖');

""");

}

try

        {

            await conn.ExecuteAsync(@"

                CREATE TABLE IF NOT EXISTS LibrarySections (

                    Id INTEGER PRIMARY KEY AUTOINCREMENT,

                    Name TEXT NOT NULL UNIQUE,

                    Icon TEXT NOT NULL DEFAULT '📁',

                    SortOrder INTEGER NOT NULL DEFAULT 0,

                    CreatedAt TEXT NOT NULL

                );

                CREATE TABLE IF NOT EXISTS LibraryCategories (

                    Id INTEGER PRIMARY KEY AUTOINCREMENT,

                    SectionId INTEGER NOT NULL,

                    Name TEXT NOT NULL,

                    Icon TEXT NOT NULL DEFAULT '📂',

                    SortOrder INTEGER NOT NULL DEFAULT 0,

                    CreatedAt TEXT NOT NULL,

                    FOREIGN KEY(SectionId) REFERENCES LibrarySections(Id) ON DELETE CASCADE,

                    UNIQUE(SectionId, Name)

                );

                CREATE TABLE IF NOT EXISTS LibraryShelves (

                    Id INTEGER PRIMARY KEY AUTOINCREMENT,

                    CategoryId INTEGER NOT NULL,

                    Name TEXT NOT NULL,

                    Icon TEXT NOT NULL DEFAULT '📖',

                    SortOrder INTEGER NOT NULL DEFAULT 0,

                    CreatedAt TEXT NOT NULL,

                    FOREIGN KEY(CategoryId) REFERENCES LibraryCategories(Id) ON DELETE CASCADE,

                    UNIQUE(CategoryId, Name)

                );

            ");

// Seed 4-Level Hierarchy (Sections -> Categories -> Shelves) if empty

var sectionCount = await conn.ExecuteScalarAsync<int>("SELECT COUNT(1) FROM LibrarySections;");

if (sectionCount == 0)

{

string now = DateTime.Now.ToString("O");

long sTech = await conn.ExecuteScalarAsync<long>("INSERT INTO LibrarySections (Name, Icon, SortOrder, CreatedAt) VALUES ('Технічна література', '💻', 1, @Now); SELECT last_insert_rowid();", new { Now = now });

long cProg = await conn.ExecuteScalarAsync<long>("INSERT INTO LibraryCategories (SectionId, Name, Icon, SortOrder, CreatedAt) VALUES (@S, 'Програмування', '⚙️', 1, @Now); SELECT last_insert_rowid();", new { S = sTech, Now = now });

await conn.ExecuteAsync(@"

INSERT INTO LibraryShelves (CategoryId, Name, Icon, SortOrder, CreatedAt) VALUES

(@C, 'Мова Go', '🐹', 1, @Now),

(@C, 'C# & .NET 9', '🟣', 2, @Now),

(@C, 'Python & Data Science', '🐍', 3, @Now),

(@C, 'TypeScript / Frontend', '🌐', 4, @Now),

(@C, 'Rust / Системне програмування', '🦀', 5, @Now);", new { C = cProg, Now = now });

long cDb = await conn.ExecuteScalarAsync<long>("INSERT INTO LibraryCategories (SectionId, Name, Icon, SortOrder, CreatedAt) VALUES (@S, 'Бази даних & Сховища', '🗄️', 2, @Now); SELECT last_insert_rowid();", new { S = sTech, Now = now });

await conn.ExecuteAsync(@"

INSERT INTO LibraryShelves (CategoryId, Name, Icon, SortOrder, CreatedAt) VALUES

(@C, 'SQLite & FTS5', '🔍', 1, @Now),

(@C, 'PostgreSQL / Реляційні БД', '🐘', 2, @Now),

(@C, 'NoSQL & Розподілені системи', '⚡', 3, @Now);", new { C = cDb, Now = now });

long cArch = await conn.ExecuteScalarAsync<long>("INSERT INTO LibraryCategories (SectionId, Name, Icon, SortOrder, CreatedAt) VALUES (@S, 'Архітектура систем & DevOps', '🏛️', 3, @Now); SELECT last_insert_rowid();", new { S = sTech, Now = now });

await conn.ExecuteAsync(@"

INSERT INTO LibraryShelves (CategoryId, Name, Icon, SortOrder, CreatedAt) VALUES

(@C, 'Мікросервіси та Патерни', '🧩', 1, @Now),

(@C, 'Docker & Kubernetes', '🐳', 2, @Now),

(@C, 'Кібербезпека & Мережі', '🛡️', 3, @Now);", new { C = cArch, Now = now });

long sFiction = await conn.ExecuteScalarAsync<long>("INSERT INTO LibrarySections (Name, Icon, SortOrder, CreatedAt) VALUES ('Художня література', '🎨', 2, @Now); SELECT last_insert_rowid();", new { Now = now });

long cProse = await conn.ExecuteScalarAsync<long>("INSERT INTO LibraryCategories (SectionId, Name, Icon, SortOrder, CreatedAt) VALUES (@S, 'Проза', '📖', 1, @Now); SELECT last_insert_rowid();", new { S = sFiction, Now = now });

await conn.ExecuteAsync(@"

INSERT INTO LibraryShelves (CategoryId, Name, Icon, SortOrder, CreatedAt) VALUES

(@C, 'Класична проза', '📜', 1, @Now),

(@C, 'Сучасна література', '☕', 2, @Now);", new { C = cProse, Now = now });

long cSciFi = await conn.ExecuteScalarAsync<long>("INSERT INTO LibraryCategories (SectionId, Name, Icon, SortOrder, CreatedAt) VALUES (@S, 'Фантастика & Фентезі', '🚀', 2, @Now); SELECT last_insert_rowid();", new { S = sFiction, Now = now });

await conn.ExecuteAsync(@"

INSERT INTO LibraryShelves (CategoryId, Name, Icon, SortOrder, CreatedAt) VALUES

(@C, 'Наукова фантастика (Sci-Fi)', '🌌', 1, @Now),

(@C, 'Героїчне фентезі & Казки', '🐉', 2, @Now),

(@C, 'Кіберпанк & Антиутопії', '🤖', 3, @Now);", new { C = cSciFi, Now = now });

long cPoetry = await conn.ExecuteScalarAsync<long>("INSERT INTO LibraryCategories (SectionId, Name, Icon, SortOrder, CreatedAt) VALUES (@S, 'Поезія & Драматургія', '✒️', 3, @Now); SELECT last_insert_rowid();", new { S = sFiction, Now = now });

await conn.ExecuteAsync(@"

INSERT INTO LibraryShelves (CategoryId, Name, Icon, SortOrder, CreatedAt) VALUES

(@C, 'Збірки віршів', '📜', 1, @Now),

(@C, 'П''єси та сценарії', '🎭', 2, @Now);", new { C = cPoetry, Now = now });

long sEdu = await conn.ExecuteScalarAsync<long>("INSERT INTO LibrarySections (Name, Icon, SortOrder, CreatedAt) VALUES ('Навчальна література', '🎓', 3, @Now); SELECT last_insert_rowid();", new { Now = now });

long cTextbooks = await conn.ExecuteScalarAsync<long>("INSERT INTO LibraryCategories (SectionId, Name, Icon, SortOrder, CreatedAt) VALUES (@S, 'Підручники & Посібники', '📚', 1, @Now); SELECT last_insert_rowid();", new { S = sEdu, Now = now });

await conn.ExecuteAsync(@"

INSERT INTO LibraryShelves (CategoryId, Name, Icon, SortOrder, CreatedAt) VALUES

(@C, 'Університетські курси', '🏫', 1, @Now),

(@C, 'Шкільна програма', '🎒', 2, @Now);", new { C = cTextbooks, Now = now });

long cManuals = await conn.ExecuteScalarAsync<long>("INSERT INTO LibraryCategories (SectionId, Name, Icon, SortOrder, CreatedAt) VALUES (@S, 'Довідники & Шпаргалки', '📋', 2, @Now); SELECT last_insert_rowid();", new { S = sEdu, Now = now });

await conn.ExecuteAsync(@"

INSERT INTO LibraryShelves (CategoryId, Name, Icon, SortOrder, CreatedAt) VALUES

(@C, 'Cheat Sheets & Шпаргалки', '💡', 1, @Now),

(@C, 'Енциклопедії & Словники', '📖', 2, @Now);", new { C = cManuals, Now = now });

long sScience = await conn.ExecuteScalarAsync<long>("INSERT INTO LibrarySections (Name, Icon, SortOrder, CreatedAt) VALUES ('Наукова література', '🔬', 4, @Now); SELECT last_insert_rowid();", new { Now = now });

long cExactSci = await conn.ExecuteScalarAsync<long>("INSERT INTO LibraryCategories (SectionId, Name, Icon, SortOrder, CreatedAt) VALUES (@S, 'Природничі & Точні науки', '📐', 1, @Now); SELECT last_insert_rowid();", new { S = sScience, Now = now });

await conn.ExecuteAsync(@"

INSERT INTO LibraryShelves (CategoryId, Name, Icon, SortOrder, CreatedAt) VALUES

(@C, 'Математика & Алгоритми', '🔢', 1, @Now),

(@C, 'Фізика & Астрономія', '🔭', 2, @Now);", new { C = cExactSci, Now = now });

long sBiz = await conn.ExecuteScalarAsync<long>("INSERT INTO LibrarySections (Name, Icon, SortOrder, CreatedAt) VALUES ('Бізнес та саморозвиток', '📈', 5, @Now); SELECT last_insert_rowid();", new { Now = now });

long cMgmt = await conn.ExecuteScalarAsync<long>("INSERT INTO LibraryCategories (SectionId, Name, Icon, SortOrder, CreatedAt) VALUES (@S, 'Менеджмент & Продуктивність', '💼', 1, @Now); SELECT last_insert_rowid();", new { S = sBiz, Now = now });

await conn.ExecuteAsync(@"

INSERT INTO LibraryShelves (CategoryId, Name, Icon, SortOrder, CreatedAt) VALUES

(@C, 'Управління проектами (Agile/Scrum)', '🎯', 1, @Now),

(@C, 'Особиста ефективність', '⏳', 2, @Now);", new { C = cMgmt, Now = now });

long sDocs = await conn.ExecuteScalarAsync<long>("INSERT INTO LibrarySections (Name, Icon, SortOrder, CreatedAt) VALUES ('Документи та конспекти', '📝', 6, @Now); SELECT last_insert_rowid();", new { Now = now });

long cNotes = await conn.ExecuteScalarAsync<long>("INSERT INTO LibraryCategories (SectionId, Name, Icon, SortOrder, CreatedAt) VALUES (@S, 'Робочі нотатки', '🗂️', 1, @Now); SELECT last_insert_rowid();", new { S = sDocs, Now = now });

await conn.ExecuteAsync(@"

INSERT INTO LibraryShelves (CategoryId, Name, Icon, SortOrder, CreatedAt) VALUES

(@C, 'Конспекти Obsidian Markdown', '🔮', 1, @Now),

(@C, 'Специфікації & Техдокументація', '📑', 2, @Now);", new { C = cNotes, Now = now });

}

            await SanitizeExistingBooksMetadataAsync();
        }

        catch (Exception ex)

        {

            BookHub.Core.Observability.DevObservabilityEngine.Instance.InterceptException(
                ex, "LibraryDatabase.InitializeAsync", DatabasePath, "LOGGED_INIT_EXCEPTION");
            System.Diagnostics.Debug.WriteLine($"[LibraryDatabase] Hierarchy init safe fallback: {ex.Message}");

        }

    }

public async Task<List<RootFolderRecord>> GetRootFoldersAsync()

{

await using var conn = CreateConnection();

var rows = await conn.QueryAsync<RootFolderRecord>("SELECT * FROM RootFolders ORDER BY Path;");

return rows.ToList();

}

public async Task AddRootFolderAsync(string path)

{

var normalized = Path.GetFullPath(path.Trim());

await using var conn = CreateConnection();

await conn.ExecuteAsync("""

INSERT INTO RootFolders (Path, IsEnabled, AddedAt)

VALUES (@Path, 1, @AddedAt)

ON CONFLICT(Path) DO UPDATE SET IsEnabled = 1;

""", new { Path = normalized, AddedAt = DateTime.Now.ToString("O") });

}

public async Task RemoveRootFolderAsync(long id, string path)
{
    await using var conn = CreateConnection();
    await conn.OpenAsync();
    await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync();

    string prefix = path.TrimEnd('\\', '/') + "%";
    var bookIds = (await conn.QueryAsync<long>(
        "SELECT Id FROM Books WHERE FilePath LIKE @Prefix;",
        new { Prefix = prefix },
        tx)).AsList();

    foreach (long bookId in bookIds)
    {
        string bookIdStr = bookId.ToString();
        await conn.ExecuteAsync("DELETE FROM BooksFts WHERE BookId = @BookId;", new { BookId = bookIdStr }, tx);
        await conn.ExecuteAsync("DELETE FROM BookPagesFts WHERE BookId = @BookId;", new { BookId = bookIdStr }, tx);
        await conn.ExecuteAsync("DELETE FROM BookShelves WHERE BookId = @Id;", new { Id = bookId }, tx);
        await conn.ExecuteAsync("DELETE FROM Annotations WHERE BookId = @Id;", new { Id = bookId }, tx);
        await conn.ExecuteAsync("DELETE FROM RelatedItems WHERE BookId = @Id OR RelatedBookId = @Id;", new { Id = bookId }, tx);
    }

    await conn.ExecuteAsync("DELETE FROM RootFolders WHERE Id = @Id;", new { Id = id }, tx);
    await conn.ExecuteAsync("DELETE FROM Books WHERE FilePath LIKE @Prefix;", new { Prefix = prefix }, tx);

    await tx.CommitAsync();
}

public async Task UpdateFolderScanTimeAsync(long id)

{

await using var conn = CreateConnection();

await conn.ExecuteAsync(

"UPDATE RootFolders SET LastScannedAt = @Now WHERE Id = @Id;",

new { Id = id, Now = DateTime.Now.ToString("O") });

}

public async Task<BookRecord?> GetBookByPathAsync(string filePath)

{

await using var conn = CreateConnection();

return await conn.QueryFirstOrDefaultAsync<BookRecord>(

"SELECT * FROM Books WHERE FilePath = @FilePath;",

new { FilePath = filePath });

}

public async Task<BookRecord?> GetBookByIdAsync(long id)

{

await using var conn = CreateConnection();

return await conn.QueryFirstOrDefaultAsync<BookRecord>(

"SELECT * FROM Books WHERE Id = @Id;",

new { Id = id });

}

public async Task UpdateBookCorruptedStateAsync(long bookId, bool isCorrupted)

{

await using var conn = CreateConnection();

await conn.ExecuteAsync("UPDATE Books SET IsCorrupted = @IsCorrupted WHERE Id = @Id;",

new { Id = bookId, IsCorrupted = isCorrupted ? 1 : 0 });

}

public async Task UpdateBookRescuedAsync(long bookId, string newFilePath, string newExtension, long newFileSize)

{

await using var conn = CreateConnection();

var conflictId = await conn.ExecuteScalarAsync<long?>(

"SELECT Id FROM Books WHERE FilePath = @FilePath AND Id <> @Id;",

new { FilePath = newFilePath, Id = bookId });

if (conflictId.HasValue)

{

await conn.ExecuteAsync("DELETE FROM Books WHERE Id = @ConflictId;", new { ConflictId = conflictId.Value });

}

await conn.ExecuteAsync("""

UPDATE Books 

SET FilePath = @FilePath, 

Extension = @Extension, 

FileSize = @FileSize, 

IsCorrupted = 0 

WHERE Id = @Id;

""",

new { Id = bookId, FilePath = newFilePath, Extension = newExtension, FileSize = newFileSize });

}

public async Task UpdateBookFilePathAsync(long bookId, string newFilePath)

{

await using var conn = CreateConnection();

var conflictId = await conn.ExecuteScalarAsync<long?>(

"SELECT Id FROM Books WHERE FilePath = @FilePath AND Id <> @Id;",

new { FilePath = newFilePath, Id = bookId });

if (conflictId.HasValue)

{

await conn.ExecuteAsync("DELETE FROM Books WHERE Id = @ConflictId;", new { ConflictId = conflictId.Value });

}

await conn.ExecuteAsync(

"UPDATE Books SET FilePath = @FilePath WHERE Id = @Id;",

new { FilePath = newFilePath, Id = bookId });

}

public async Task<long> UpsertBookAsync(BookRecord book)

{

await using var conn = CreateConnection();

var sql = """

INSERT INTO Books (

FilePath, FileHash, Title, Author, Category, Tags, Extension,

FileSize, PageCount, CoverPath, Status, CurrentPage, ReadingProgress,

FileModifiedAt, AddedAt, LastOpenedAt, Description,

PublishYear, Isbn, Doi, Publisher, Language, Series, VolumeNumber, DetectedEncoding, IsFtsIndexed, IsIgnored, IsCorrupted, IsMetadataEnriched

) VALUES (

@FilePath, @FileHash, @Title, @Author, @Category, @Tags, @Extension,

@FileSize, @PageCount, @CoverPath, @Status, @CurrentPage, @ReadingProgress,

@FileModifiedAt, @AddedAt, @LastOpenedAt, @Description,

@PublishYear, @Isbn, @Doi, @Publisher, @Language, @Series, @VolumeNumber, @DetectedEncoding, @IsFtsIndexed, @IsIgnored, @IsCorrupted, @IsMetadataEnriched

)

ON CONFLICT(FilePath) DO UPDATE SET

FileHash = excluded.FileHash,

Title = excluded.Title,

Author = excluded.Author,

Category = CASE WHEN Books.Category = 'Загальне' THEN excluded.Category ELSE Books.Category END,

PageCount = excluded.PageCount,

FileSize = excluded.FileSize,

CoverPath = COALESCE(excluded.CoverPath, Books.CoverPath),

FileModifiedAt = excluded.FileModifiedAt,

Description = COALESCE(excluded.Description, Books.Description),

PublishYear = COALESCE(excluded.PublishYear, Books.PublishYear),

Isbn = COALESCE(excluded.Isbn, Books.Isbn),

Doi = COALESCE(excluded.Doi, Books.Doi),

Publisher = COALESCE(excluded.Publisher, Books.Publisher),

Language = COALESCE(excluded.Language, Books.Language),

Series = COALESCE(excluded.Series, Books.Series),

VolumeNumber = COALESCE(excluded.VolumeNumber, Books.VolumeNumber),

DetectedEncoding = COALESCE(excluded.DetectedEncoding, Books.DetectedEncoding),

IsIgnored = Books.IsIgnored,

IsMetadataEnriched = CASE WHEN excluded.IsMetadataEnriched = 1 THEN 1 ELSE Books.IsMetadataEnriched END

RETURNING Id;

""";

return await conn.ExecuteScalarAsync<long>(sql, new

{

book.FilePath,

book.FileHash,

book.Title,

book.Author,

book.Category,

book.Tags,

book.Extension,

book.FileSize,

book.PageCount,

book.CoverPath,

Status = (int)book.Status,

book.CurrentPage,

book.ReadingProgress,

FileModifiedAt = book.FileModifiedAt.ToString("O"),

AddedAt = book.AddedAt.ToString("O"),

LastOpenedAt = book.LastOpenedAt?.ToString("O"),

book.Description,

book.PublishYear,

book.Isbn,

book.Doi,

book.Publisher,

book.Language,

book.Series,

book.VolumeNumber,

book.DetectedEncoding,

book.IsFtsIndexed,

IsIgnored = book.IsIgnored ? 1 : 0,

IsCorrupted = book.IsCorrupted ? 1 : 0,

book.IsMetadataEnriched

});

}

public async Task UpdateBookFullMetadataAsync(BookRecord book)

{

await using var conn = CreateConnection();

await conn.ExecuteAsync("""

UPDATE Books

SET Title = @Title,

Author = @Author,

Category = @Category,

Tags = @Tags,

Status = @Status,

Description = @Description,

PublishYear = @PublishYear,

Isbn = @Isbn,

Doi = @Doi,

Publisher = @Publisher,

Language = @Language,

Series = @Series,

VolumeNumber = @VolumeNumber,

DetectedEncoding = @DetectedEncoding,

IsMetadataEnriched = @IsMetadataEnriched

WHERE Id = @Id;

""", new

{

book.Id,

book.Title,

book.Author,

book.Category,

book.Tags,

Status = (int)book.Status,

book.Description,

book.PublishYear,

book.Isbn,

book.Doi,

book.Publisher,

book.Language,

book.Series,

book.VolumeNumber,

book.DetectedEncoding,

book.IsMetadataEnriched

});

// Also update FTS metadata entry if indexed

await conn.ExecuteAsync("""

UPDATE BooksFts

SET Title = @Title, Author = @Author, Tags = @Tags

WHERE BookId = @BookId;

""", new { BookId = book.Id.ToString(), book.Title, book.Author, book.Tags });

}

public async Task BatchUpdateBooksAsync(IEnumerable<long> bookIds, string? author, string? category, string? tagsToAppend, ReadingStatus? status, string? series)

{

var ids = bookIds.ToList();

if (ids.Count == 0) return;

await using var conn = CreateConnection();

await conn.OpenAsync();

await using var tx = await conn.BeginTransactionAsync();

foreach (long id in ids)

{

var current = await conn.QueryFirstOrDefaultAsync<BookRecord>("SELECT * FROM Books WHERE Id = @Id;", new { Id = id }, tx);

if (current == null) continue;

string newAuthor = !string.IsNullOrWhiteSpace(author) ? author.Trim() : current.Author;

string newCat = !string.IsNullOrWhiteSpace(category) ? category.Trim() : current.Category;

string newSeries = !string.IsNullOrWhiteSpace(series) ? series.Trim() : (current.Series ?? string.Empty);

ReadingStatus newStatus = status ?? current.Status;

string newTags = current.Tags;

if (!string.IsNullOrWhiteSpace(tagsToAppend))

{

var merged = (current.Tags + "," + tagsToAppend)

.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)

.Distinct(StringComparer.OrdinalIgnoreCase);

newTags = string.Join(", ", merged);

}

await conn.ExecuteAsync("""

UPDATE Books

SET Author = @Author,

Category = @Category,

Tags = @Tags,

Status = @Status,

Series = @Series

WHERE Id = @Id;

""", new

{

Id = id,

Author = newAuthor,

Category = newCat,

Tags = newTags,

Status = (int)newStatus,

Series = string.IsNullOrWhiteSpace(newSeries) ? null : newSeries

}, tx);

}

await tx.CommitAsync();

}

// FTS5 Full-Text Indexing & Querying

public async Task IndexBookFtsContentAsync(long bookId, string title, string author, string tags, string fullTextContent)

{

await using var conn = CreateConnection();

await conn.OpenAsync();

await using var tx = await conn.BeginTransactionAsync();

await conn.ExecuteAsync("DELETE FROM BooksFts WHERE BookId = @BookId;", new { BookId = bookId.ToString() }, tx);

await conn.ExecuteAsync("""

INSERT INTO BooksFts (BookId, Title, Author, Tags, Content)

VALUES (@BookId, @Title, @Author, @Tags, @Content);

""", new

{

BookId = bookId.ToString(),

Title = title ?? string.Empty,

Author = author ?? string.Empty,

Tags = tags ?? string.Empty,

Content = fullTextContent ?? string.Empty

}, tx);

await conn.ExecuteAsync("UPDATE Books SET IsFtsIndexed = 1 WHERE Id = @Id;", new { Id = bookId }, tx);

await tx.CommitAsync();

}

public async Task<HashSet<long>> SearchFtsBookIdsAsync(string ftsQuery)

{

var result = new HashSet<long>();

if (string.IsNullOrWhiteSpace(ftsQuery)) return result;

await using var conn = CreateConnection();

try

{

var rows = await conn.QueryAsync<string>(

"SELECT BookId FROM BooksFts WHERE BooksFts MATCH @Query LIMIT 500;",

new { Query = ftsQuery });

foreach (var r in rows)

{

if (long.TryParse(r, out long id))

result.Add(id);

}

}

catch (Exception logEx)

{
    BookHub.Core.Reliability.AppLogger.Debug(logEx, "LibraryDatabase.cs catch fallback.");

// Fallback if user typed unbalanced quotes during live typing

string safeQuery = "\"" + ftsQuery.Replace("\"", "") + "\"*";

try

{

var rows = await conn.QueryAsync<string>(

"SELECT BookId FROM BooksFts WHERE BooksFts MATCH @Query LIMIT 500;",

new { Query = safeQuery });

foreach (var r in rows)

{

if (long.TryParse(r, out long id))

result.Add(id);

}

}

catch (Exception innerLogEx)

{
    BookHub.Core.Reliability.AppLogger.Debug(innerLogEx, "LibraryDatabase.cs catch fallback.");

// Ignore invalid FTS syntax

}

}

return result;

}

// Virtual Shelves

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

public async Task ExecuteWalCheckpointPassiveAsync()

    {

        try

        {

            await using var conn = CreateConnection();

            await conn.OpenAsync();

            await conn.ExecuteAsync("PRAGMA wal_checkpoint(PASSIVE);");

        }

        catch (Exception logEx)

        {
            BookHub.Core.Reliability.AppLogger.Debug(logEx, "LibraryDatabase.cs catch fallback.");

            // Non-critical background maintenance

        }

    }

public async Task<LibraryHealthReport> GetDetailedHealthReportAsync(bool runDeepIntegrityCheck = false)
{
    var report = new LibraryHealthReport
    {
        IsDeepIntegrityCheckPerformed = runDeepIntegrityCheck
    };

    try
    {
        if (File.Exists(DatabasePath))
        {
            report.DatabaseFileSizeBytes = new FileInfo(DatabasePath).Length;
        }
    }
    catch (Exception ex) { BookHub.Core.Reliability.AppLogger.Warn(ex, "Health check query failed in LibraryDatabase."); }

    await using var conn = CreateConnection();
    await conn.OpenAsync();

    try
    {
        if (runDeepIntegrityCheck)
        {
            var checkResults = (await conn.QueryAsync<string>("PRAGMA quick_check;")).AsList();
            report.IsDatabaseHealthy = checkResults.Count > 0 && checkResults[0].Equals("ok", StringComparison.OrdinalIgnoreCase);
            report.IntegrityMessage = report.IsDatabaseHealthy ? "OK (B-Tree перевірено)" : string.Join("; ", checkResults);
        }
        else
        {
            long tableCount = await conn.ExecuteScalarAsync<long>("SELECT COUNT(1) FROM sqlite_master WHERE type = 'table';");
            report.IsDatabaseHealthy = tableCount > 0;
            report.IntegrityMessage = report.IsDatabaseHealthy ? "OK (Швидка перевірка)" : "Схема БД порожня";
        }
    }
    catch (Exception ex)
    {
        report.IsDatabaseHealthy = false;
        report.IntegrityMessage = ex.Message;
    }

    report.TotalBooksCount = await conn.ExecuteScalarAsync<long>("SELECT COUNT(1) FROM Books WHERE IsIgnored = 0;");

    try
    {
        report.FtsIndexCount = await conn.ExecuteScalarAsync<long>("SELECT COUNT(1) FROM BooksFts_docsize;");
    }
    catch (Exception logEx)
    {
        BookHub.Core.Reliability.AppLogger.Debug(logEx, "LibraryDatabase.cs catch fallback.");
        report.FtsIndexCount = await conn.ExecuteScalarAsync<long>("SELECT COUNT(1) FROM BooksFts;");
    }

    try
    {
        report.BookPagesFtsCount = await conn.ExecuteScalarAsync<long>("SELECT COUNT(1) FROM BookPagesFts_docsize;");
        report.OrphanedBooksFtsCount = await conn.ExecuteScalarAsync<long>(
            "SELECT COUNT(1) FROM BooksFts WHERE CAST(BookId AS INTEGER) NOT IN (SELECT Id FROM Books);");
        report.OrphanedBookPagesFtsCount = await conn.ExecuteScalarAsync<long>(
            "SELECT COUNT(1) FROM BookPagesFts WHERE CAST(BookId AS INTEGER) NOT IN (SELECT Id FROM Books);");
    }
    catch (Exception ex) { BookHub.Core.Reliability.AppLogger.Warn(ex, "Health check query failed in LibraryDatabase."); }

// 1. Missing files, corrupted books and unknown authors

        bool hasCorruptedReason = false;

        try

        {

            var cols = await conn.QueryAsync<dynamic>("PRAGMA table_info(Books);");

            hasCorruptedReason = cols.Any(c => string.Equals((string)c.name, "CorruptedReason", StringComparison.OrdinalIgnoreCase));

        }

        catch (Exception ex) { BookHub.Core.Reliability.AppLogger.Warn(ex, "Health check query failed in LibraryDatabase."); }

string booksHealthQuery = hasCorruptedReason

            ? "SELECT Id, Title, Author, FilePath, IsCorrupted, COALESCE(CorruptedReason, '') AS CorruptedReason FROM Books WHERE IsIgnored = 0;"

            : "SELECT Id, Title, Author, FilePath, IsCorrupted, '' AS CorruptedReason FROM Books WHERE IsIgnored = 0;";

var allBooks = (await conn.QueryAsync<(long Id, string Title, string Author, string FilePath, bool IsCorrupted, string CorruptedReason)>(

            booksHealthQuery)).AsList();

var knownCoverPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

foreach (var b in allBooks)

        {

            if (!File.Exists(b.FilePath))

            {

                report.MissingFiles.Add(new LibraryHealthIssue

                {

                    BookId = b.Id,

                    Title = string.IsNullOrWhiteSpace(b.Title) ? Path.GetFileName(b.FilePath) : b.Title,

                    FilePath = b.FilePath,

                    IssueType = "MissingFile",

                    Details = "Файл відсутній за вказаним шляхом на диску"

                });

            }

if (b.IsCorrupted)

            {

                report.CorruptedBooks.Add(new LibraryHealthIssue

                {

                    BookId = b.Id,

                    Title = string.IsNullOrWhiteSpace(b.Title) ? Path.GetFileName(b.FilePath) : b.Title,

                    FilePath = b.FilePath,

                    IssueType = "Corrupted",

                    Details = string.IsNullOrWhiteSpace(b.CorruptedReason) ? "Пошкоджена структура файлу" : b.CorruptedReason

                });

            }

if (string.IsNullOrWhiteSpace(b.Author) || b.Author.Equals("Невідомий автор", StringComparison.OrdinalIgnoreCase) || b.Author.Equals("Unknown", StringComparison.OrdinalIgnoreCase))

            {

                report.NoAuthorBooks.Add(new LibraryHealthIssue

                {

                    BookId = b.Id,

                    Title = string.IsNullOrWhiteSpace(b.Title) ? Path.GetFileName(b.FilePath) : b.Title,

                    FilePath = b.FilePath,

                    IssueType = "NoAuthor",

                    Details = "Автор не визначений або відсутній у метаданих"

                });

            }

        }

// 2. Scan orphaned cache files

        try

        {

            var coversInDb = (await conn.QueryAsync<string>("SELECT CoverPath FROM Books WHERE CoverPath IS NOT NULL AND CoverPath != '';")).AsList();

            foreach (var cp in coversInDb)

            {

                if (!string.IsNullOrWhiteSpace(cp))

                {

                    try { knownCoverPaths.Add(Path.GetFullPath(cp)); } catch (Exception ex) { BookHub.Core.Reliability.AppLogger.Debug(ex, $"Invalid cover path '{cp}'."); }

                }

            }

if (Directory.Exists(CacheDirectory))

            {

                var cacheFiles = Directory.GetFiles(CacheDirectory, "*.*", SearchOption.TopDirectoryOnly);

                long orphanBytes = 0;

                long orphanCount = 0;

                foreach (var cf in cacheFiles)

                {

                    try

                    {

                        string fullCf = Path.GetFullPath(cf);

                        if (!knownCoverPaths.Contains(fullCf))

                        {

                            orphanCount++;

                            orphanBytes += new FileInfo(fullCf).Length;

                        }

                    }

                    catch (Exception ex) { BookHub.Core.Reliability.AppLogger.Warn(ex, "Health check query failed in LibraryDatabase."); }

                }

                report.OrphanedCacheCount = orphanCount;

                report.OrphanedCacheBytes = orphanBytes;

            }

        }

        catch (Exception logEx)

        {
            BookHub.Core.Reliability.AppLogger.Debug(logEx, "LibraryDatabase.cs catch fallback.");

            // Cache scan is non-fatal

        }

return report;

    }

public async Task<int> RemoveMissingBookRecordsAsync(IEnumerable<long> ids)

    {

        var idList = ids?.Distinct().ToList();

        if (idList == null || idList.Count == 0) return 0;

await using var conn = CreateConnection();

        await conn.OpenAsync();

        using var tx = (SqliteTransaction)await conn.BeginTransactionAsync();

int removed = 0;

        foreach (var id in idList)

        {

            await conn.ExecuteAsync("DELETE FROM BooksFts WHERE BookId = @BookId;", new { BookId = id.ToString() }, tx);
            await conn.ExecuteAsync("DELETE FROM BookPagesFts WHERE BookId = @BookId;", new { BookId = id.ToString() }, tx);

            await conn.ExecuteAsync("DELETE FROM BookShelves WHERE BookId = @Id;", new { Id = id }, tx);

            await conn.ExecuteAsync("DELETE FROM Annotations WHERE BookId = @Id;", new { Id = id }, tx);

            await conn.ExecuteAsync("DELETE FROM RelatedItems WHERE BookId = @Id OR RelatedBookId = @Id;", new { Id = id }, tx);

            removed += await conn.ExecuteAsync("DELETE FROM Books WHERE Id = @Id;", new { Id = id }, tx);

        }

await tx.CommitAsync();

        return removed;

    }

public async Task<int> RelocateDirectoryPrefixAsync(string oldPrefix, string newPrefix)

    {

        if (string.IsNullOrWhiteSpace(oldPrefix) || string.IsNullOrWhiteSpace(newPrefix)) return 0;

oldPrefix = oldPrefix.TrimEnd('\\', '/');

        newPrefix = newPrefix.TrimEnd('\\', '/');

await using var conn = CreateConnection();

        await conn.OpenAsync();

var books = (await conn.QueryAsync<(long Id, string FilePath)>("SELECT Id, FilePath FROM Books;")).AsList();

        int updated = 0;

using var tx = (SqliteTransaction)await conn.BeginTransactionAsync();

        foreach (var b in books)

        {

            if (b.FilePath.StartsWith(oldPrefix, StringComparison.OrdinalIgnoreCase))

            {

                string rel = b.FilePath.Substring(oldPrefix.Length).TrimStart('\\', '/');

                string newPath = Path.Combine(newPrefix, rel);

                if (File.Exists(newPath))

                {

                    await conn.ExecuteAsync("UPDATE Books SET FilePath = @NewPath WHERE Id = @Id;", new { NewPath = newPath, Id = b.Id }, tx);

                    updated++;

                }

            }

        }

await tx.CommitAsync();

        return updated;

    }

public async Task<(int CleanedCount, long FreedBytes)> CleanOrphanedCacheFilesAsync()

    {

        await using var conn = CreateConnection();

        await conn.OpenAsync();

var coversInDb = (await conn.QueryAsync<string>("SELECT CoverPath FROM Books WHERE CoverPath IS NOT NULL AND CoverPath != '';")).AsList();

        var knownCoverPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var cp in coversInDb)

        {

            if (!string.IsNullOrWhiteSpace(cp))

            {

                try { knownCoverPaths.Add(Path.GetFullPath(cp)); } catch (Exception ex) { BookHub.Core.Reliability.AppLogger.Debug(ex, $"Invalid cover path '{cp}'."); }

            }

        }

int count = 0;

        long bytes = 0;

if (Directory.Exists(CacheDirectory))

        {

            var cacheFiles = Directory.GetFiles(CacheDirectory, "*.*", SearchOption.TopDirectoryOnly);

            foreach (var cf in cacheFiles)

            {

                try

                {

                    string fullCf = Path.GetFullPath(cf);

                    if (!knownCoverPaths.Contains(fullCf))

                    {

                        var len = new FileInfo(fullCf).Length;

                        File.Delete(fullCf);

                        count++;

                        bytes += len;

                    }

                }

                catch (Exception ex) { BookHub.Core.Reliability.AppLogger.Warn(ex, "Health check query failed in LibraryDatabase."); }

            }

        }

return (count, bytes);

    }

    /// <summary>
    /// Автоматична ревізія та відновлення метаданих існуючих книг у БД:
    /// усуває кракозябри CP1251/Latin-1, бібліотечні штампи, OCR-сміття, а також
    /// перевіряє книги з прапорцем IsCorrupted або .bak-відновленням.
    /// </summary>
    public async Task<int> SanitizeExistingBooksMetadataAsync()
    {
        int repairedCount = 0;
        await using var conn = CreateConnection();
        await conn.OpenAsync();

        var books = (await conn.QueryAsync<BookRecord>("SELECT * FROM Books;")).ToList();
        foreach (var b in books)
        {
            bool changed = false;
            string oldTitle = b.Title ?? string.Empty;
            string oldAuthor = b.Author ?? string.Empty;

            // 0. Якщо поруч із бінарним файлом (.pdf/.djvu/.epub) є не-текстовий .bak, а основний файл був пошкоджений UTF-8 перекодуванням — відновлюємо з .bak
            if (!string.IsNullOrWhiteSpace(b.FilePath) && File.Exists(b.FilePath))
            {
                string ext = Path.GetExtension(b.FilePath).ToLowerInvariant();
                string bakPath = b.FilePath + ".bak";
                if (ext is ".pdf" or ".djvu" or ".epub" or ".cbz" && File.Exists(bakPath))
                {
                    if (!BookHub.Core.Parsers.BookFormatParser.ValidateReaderFileSignature(b.FilePath, out _) &&
                        BookHub.Core.Parsers.BookFormatParser.ValidateReaderFileSignature(bakPath, out _))
                    {
                        File.Copy(bakPath, b.FilePath, overwrite: true);
                        BookHub.Core.Observability.DevObservabilityEngine.Instance.RecordIntegrityAudit(
                            "BinaryRestoredFromBak", b.FilePath, true,
                            $"Automatically restored binary {ext} from intact .bak backup.", "RESTORED_FROM_BAK");
                        changed = true;
                    }
                }

                // Якщо книга була позначена IsCorrupted=1, але файл зараз валідний — знімаємо IsCorrupted і оновлюємо обкладинку/сторінки
                if (b.IsCorrupted && BookHub.Core.Parsers.BookFormatParser.ValidateReaderFileSignature(b.FilePath, out _))
                {
                    b.IsCorrupted = false;
                    b.FileSize = new FileInfo(b.FilePath).Length;
                    changed = true;
                }
            }

            // 1. Відновлення кракозябрів CP1251 у Title, Author, Description
            string repTitle = BookHub.Core.Sanity.Cp1251MojibakeRepairService.Repair(b.Title, out bool titleMojibakeFixed);
            if (titleMojibakeFixed && !string.IsNullOrWhiteSpace(repTitle))
            {
                b.Title = repTitle;
                changed = true;
            }

            string repAuthor = BookHub.Core.Sanity.Cp1251MojibakeRepairService.Repair(b.Author, out bool authorMojibakeFixed);
            if (authorMojibakeFixed && !string.IsNullOrWhiteSpace(repAuthor))
            {
                b.Author = repAuthor;
                changed = true;
            }

            if (!string.IsNullOrWhiteSpace(b.Description))
            {
                string repDesc = BookHub.Core.Sanity.Cp1251MojibakeRepairService.Repair(b.Description, out bool descMojibakeFixed);
                if (descMojibakeFixed)
                {
                    b.Description = repDesc;
                    changed = true;
                }
            }

            // 2. Перевірка на OCR-сміття / штампи / "Зміст 1 ..." / "User" / галюциновані ISBN чи авторів
            if (!string.IsNullOrWhiteSpace(b.Isbn) && !BookHub.Core.Sanity.MetadataSanityValidator.IsValidIsbn(b.Isbn, b.Description))
            {
                b.Isbn = null;
                changed = true;
            }

            if (!string.IsNullOrWhiteSpace(b.Publisher) &&
                (b.Publisher.Equals("Спецпроект", StringComparison.OrdinalIgnoreCase) ||
                 b.Publisher.Equals("Издательство", StringComparison.OrdinalIgnoreCase)) &&
                !BookHub.Core.Sanity.MetadataSanityValidator.IsGroundedInSource(b.Publisher, b.Description, b.FilePath))
            {
                b.Publisher = null;
                changed = true;
            }

            if (!string.IsNullOrWhiteSpace(b.Author) &&
                !string.Equals(b.Author, "Невідомий автор", StringComparison.OrdinalIgnoreCase) &&
                (!BookHub.Core.Sanity.MetadataSanityValidator.IsValidAuthor(b.Author) ||
                 (b.Author.Equals("Владимир Павлов", StringComparison.OrdinalIgnoreCase) &&
                  !BookHub.Core.Sanity.MetadataSanityValidator.IsGroundedInSource(b.Author, b.Description, b.FilePath))))
            {
                b.Author = "Невідомий автор";
                changed = true;
            }

            bool titleIsGarbage = BookHub.Core.Sanity.MetadataSanityValidator.IsGarbageText(b.Title);
            bool authorIsGarbage = BookHub.Core.Sanity.MetadataSanityValidator.IsGarbageText(b.Author) ||
                                   string.Equals(b.Author, "Невідомий автор", StringComparison.OrdinalIgnoreCase);

            if (titleIsGarbage || authorIsGarbage)
            {
                // Спершу пробуємо витягти з тексту перших сторінок (Description)
                if (!string.IsNullOrWhiteSpace(b.Description))
                {
                    var pageMeta = BookHub.Core.Parsers.BookPageMetadataExtractor.Extract(b.Description);
                    if (titleIsGarbage && !string.IsNullOrWhiteSpace(pageMeta.Title) && !BookHub.Core.Sanity.MetadataSanityValidator.IsGarbageText(pageMeta.Title))
                    {
                        if (!string.Equals(b.Title, pageMeta.Title, StringComparison.Ordinal))
                        {
                            b.Title = pageMeta.Title;
                            changed = true;
                        }
                        titleIsGarbage = false;
                    }
                    if (authorIsGarbage && !string.IsNullOrWhiteSpace(pageMeta.Author) && BookHub.Core.Sanity.MetadataSanityValidator.IsValidAuthor(pageMeta.Author))
                    {
                        if (!string.Equals(b.Author, pageMeta.Author, StringComparison.Ordinal))
                        {
                            b.Author = pageMeta.Author;
                            changed = true;
                        }
                        authorIsGarbage = false;
                    }
                    if (!b.PublishYear.HasValue && pageMeta.Year.HasValue)
                    {
                        b.PublishYear = pageMeta.Year;
                        changed = true;
                    }
                    if (string.IsNullOrWhiteSpace(b.Publisher) && !string.IsNullOrWhiteSpace(pageMeta.Publisher))
                    {
                        b.Publisher = pageMeta.Publisher;
                        changed = true;
                    }
                }

                // Далі пробуємо з імені файлу
                if ((titleIsGarbage || authorIsGarbage) && !string.IsNullOrWhiteSpace(b.FilePath))
                {
                    string rawName = Path.GetFileNameWithoutExtension(b.FilePath);
                    if (BookHub.Core.Parsers.FileNameMetadataParser.TryExtract(rawName, out var fnMeta))
                    {
                        if (titleIsGarbage && !string.IsNullOrWhiteSpace(fnMeta.Title) && !BookHub.Core.Sanity.MetadataSanityValidator.IsGarbageText(fnMeta.Title))
                        {
                            if (!string.Equals(b.Title, fnMeta.Title, StringComparison.Ordinal))
                            {
                                b.Title = fnMeta.Title;
                                changed = true;
                            }
                            titleIsGarbage = false;
                        }
                        if (authorIsGarbage && !string.IsNullOrWhiteSpace(fnMeta.Author) && BookHub.Core.Sanity.MetadataSanityValidator.IsValidAuthor(fnMeta.Author))
                        {
                            if (!string.Equals(b.Author, fnMeta.Author, StringComparison.Ordinal))
                            {
                                b.Author = fnMeta.Author;
                                changed = true;
                            }
                            authorIsGarbage = false;
                        }
                        if (!b.PublishYear.HasValue && fnMeta.Year.HasValue)
                        {
                            b.PublishYear = fnMeta.Year;
                            changed = true;
                        }
                    }
                }

                // Якщо назва все ще сміттєва — беремо очищене ім'я файлу
                if (titleIsGarbage && !string.IsNullOrWhiteSpace(b.FilePath))
                {
                    string fallbackTitle = Path.GetFileNameWithoutExtension(b.FilePath).Replace('_', ' ').Trim();
                    if (!string.Equals(b.Title, fallbackTitle, StringComparison.Ordinal))
                    {
                        b.Title = fallbackTitle;
                        changed = true;
                    }
                }
                if (authorIsGarbage && BookHub.Core.Sanity.MetadataSanityValidator.IsGarbageText(b.Author))
                {
                    if (!string.Equals(b.Author, "Невідомий автор", StringComparison.Ordinal))
                    {
                        b.Author = "Невідомий автор";
                        changed = true;
                    }
                }
            }

            if (changed)
            {
                repairedCount++;
                b.IsMetadataEnriched = 1;

                await conn.ExecuteAsync("""
                    UPDATE Books
                    SET Title = @Title,
                        Author = @Author,
                        Description = @Description,
                        PublishYear = @PublishYear,
                        Publisher = @Publisher,
                        Isbn = @Isbn,
                        FileSize = @FileSize,
                        IsCorrupted = @IsCorrupted,
                        IsMetadataEnriched = 1
                    WHERE Id = @Id;
                    """, new
                {
                    b.Id,
                    b.Title,
                    b.Author,
                    b.Description,
                    b.PublishYear,
                    b.Publisher,
                    b.Isbn,
                    b.FileSize,
                    IsCorrupted = b.IsCorrupted ? 1 : 0
                });

                await conn.ExecuteAsync("""
                    UPDATE BooksFts
                    SET Title = @Title, Author = @Author
                    WHERE BookId = @BookId;
                    """, new { BookId = b.Id.ToString(), b.Title, b.Author });

                BookHub.Core.Observability.DevObservabilityEngine.Instance.RecordMetadataCorrection(
                    b.Id,
                    b.FilePath,
                    oldTitle,
                    b.Title,
                    oldAuthor,
                    b.Author,
                    null,
                    b.PublishYear,
                    "SanitizeExistingBooksMetadataAsync");
            }
        }

        return repairedCount;
    }

    public async Task<LibraryFormatBreakdown> GetLibraryFormatBreakdownAsync()
    {
        await using var conn = CreateConnection();
        await conn.OpenAsync();

        var books = (await conn.QueryAsync<(string Extension, long? SectionId)>(
            "SELECT Extension, SectionId FROM Books WHERE (IsIgnored = 0 OR IsIgnored IS NULL);")).ToList();

        int rulesCount = await conn.ExecuteScalarAsync<int>("SELECT COUNT(1) FROM TaxonomyLearningRules;");

        var breakdown = new LibraryFormatBreakdown
        {
            TotalBooks = books.Count,
            LearnedRulesCount = rulesCount
        };

        foreach (var b in books)
        {
            if (b.SectionId.HasValue && b.SectionId.Value > 0)
                breakdown.AssignedBooks++;
            else
                breakdown.UnassignedBooks++;

            string ext = (b.Extension ?? string.Empty).Trim().ToUpperInvariant().TrimStart('.');
            switch (ext)
            {
                case "PDF":
                    breakdown.PdfCount++;
                    break;
                case "EPUB":
                    breakdown.EpubCount++;
                    break;
                case "FB2":
                    breakdown.Fb2Count++;
                    break;
                case "DJVU":
                case "CBZ":
                case "CBR":
                    breakdown.DjvuCbzCount++;
                    break;
                case "MOBI":
                case "AZW":
                case "AZW3":
                    breakdown.MobiCount++;
                    break;
                default:
                    breakdown.DocsCount++;
                    break;
            }
        }

        return breakdown;
    }

    public async Task<List<TaxonomyLearningRule>> GetTaxonomyLearningRulesAsync()
    {
        await using var conn = CreateConnection();
        await conn.OpenAsync();
        var list = await conn.QueryAsync<TaxonomyLearningRule>(
            "SELECT * FROM TaxonomyLearningRules ORDER BY HitCount DESC, UpdatedAt DESC;");
        return list.ToList();
    }

    public async Task UpsertTaxonomyLearningRuleAsync(
        string ruleType,
        string pattern,
        string targetSection,
        string? targetCategory,
        string? targetShelf,
        int incrementHit = 1,
        double confidenceBoost = 0.25)
    {
        if (string.IsNullOrWhiteSpace(pattern) || string.IsNullOrWhiteSpace(targetSection))
            return;

        string normPattern = pattern.Trim().ToLowerInvariant();
        string normType = string.IsNullOrWhiteSpace(ruleType) ? "KeywordRoute" : ruleType.Trim();
        string sec = targetSection.Trim();
        string? cat = string.IsNullOrWhiteSpace(targetCategory) ? null : targetCategory.Trim();
        string? sh = string.IsNullOrWhiteSpace(targetShelf) ? null : targetShelf.Trim();

        await using var conn = CreateConnection();
        await conn.OpenAsync();

        await conn.ExecuteAsync("""
            INSERT INTO TaxonomyLearningRules (RuleType, Pattern, TargetSection, TargetCategory, TargetShelf, HitCount, ConfidenceBoost, UpdatedAt)
            VALUES (@RuleType, @Pattern, @TargetSection, @TargetCategory, @TargetShelf, @HitCount, @ConfidenceBoost, @UpdatedAt)
            ON CONFLICT(RuleType, Pattern) DO UPDATE SET
                TargetSection = excluded.TargetSection,
                TargetCategory = excluded.TargetCategory,
                TargetShelf = excluded.TargetShelf,
                HitCount = TaxonomyLearningRules.HitCount + excluded.HitCount,
                ConfidenceBoost = MAX(TaxonomyLearningRules.ConfidenceBoost, excluded.ConfidenceBoost),
                UpdatedAt = excluded.UpdatedAt;
            """, new
        {
            RuleType = normType,
            Pattern = normPattern,
            TargetSection = sec,
            TargetCategory = cat,
            TargetShelf = sh,
            HitCount = Math.Max(1, incrementHit),
            ConfidenceBoost = confidenceBoost,
            UpdatedAt = DateTime.UtcNow.ToString("O")
        });
    }

    public async Task ClearTaxonomyLearningRulesAsync()
    {
        await using var conn = CreateConnection();
        await conn.OpenAsync();
        await conn.ExecuteAsync("DELETE FROM TaxonomyLearningRules;");
    }

    /// <summary>
    /// Атомарне збереження затвердженого користувачем дерева автокласифікації та розподілу книг.
    /// </summary>
    public async Task<(int CreatedNodesCount, int AssignedBooksCount, int SavedRulesCount)> CommitAutoClassificationAsync(
        IReadOnlyList<StagingTreeNode> rootNodes,
        IReadOnlyList<BookClassificationProposal> proposals,
        AutoClassificationApplyMode applyMode,
        IReadOnlyList<TaxonomyLearningRule>? sessionLearnedRules = null)
    {
        int createdNodes = 0;
        int assignedBooks = 0;
        int savedRules = 0;

        await using var conn = CreateConnection();
        await conn.OpenAsync();
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync();

        string nowIso = DateTime.UtcNow.ToString("O");

        // 1. Завантажуємо існуючу структуру для уникнення дублювання
        var existingSections = (await conn.QueryAsync<LibrarySection>("SELECT * FROM LibrarySections;", transaction: tx)).ToList();
        var existingCategories = (await conn.QueryAsync<LibraryCategory>("SELECT * FROM LibraryCategories;", transaction: tx)).ToList();
        var existingShelves = (await conn.QueryAsync<LibraryShelf>("SELECT * FROM LibraryShelves;", transaction: tx)).ToList();

        var sectionIdByName = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in existingSections) sectionIdByName[s.Name.Trim()] = s.Id;

        var categoryIdBySecAndName = new Dictionary<(long SectionId, string Name), long>();
        foreach (var c in existingCategories) categoryIdBySecAndName[(c.SectionId, c.Name.Trim().ToLowerInvariant())] = c.Id;

        var shelfIdByCatAndName = new Dictionary<(long CategoryId, string Name), long>();
        foreach (var sh in existingShelves) shelfIdByCatAndName[(sh.CategoryId, sh.Name.Trim().ToLowerInvariant())] = sh.Id;

        async Task<long> EnsureSectionIdAsync(string sectionName)
        {
            string clean = sectionName.Trim();
            if (sectionIdByName.TryGetValue(clean, out long secId))
                return secId;

            long newId = await conn.ExecuteScalarAsync<long>("""
                INSERT INTO LibrarySections (Name, Icon, SortOrder, CreatedAt)
                VALUES (@Name, '📁', (SELECT COALESCE(MAX(SortOrder), 0) + 1 FROM LibrarySections), @Now);
                SELECT last_insert_rowid();
                """, new { Name = clean, Now = nowIso }, tx);
            sectionIdByName[clean] = newId;
            createdNodes++;
            return newId;
        }

        async Task<long> EnsureCategoryIdAsync(long secId, string categoryName)
        {
            string clean = categoryName.Trim();
            var key = (secId, clean.ToLowerInvariant());
            if (categoryIdBySecAndName.TryGetValue(key, out long catId))
                return catId;

            long newId = await conn.ExecuteScalarAsync<long>("""
                INSERT INTO LibraryCategories (SectionId, Name, Icon, SortOrder, CreatedAt)
                VALUES (@SectionId, @Name, '📂', (SELECT COALESCE(MAX(SortOrder), 0) + 1 FROM LibraryCategories WHERE SectionId = @SectionId), @Now);
                SELECT last_insert_rowid();
                """, new { SectionId = secId, Name = clean, Now = nowIso }, tx);
            categoryIdBySecAndName[key] = newId;
            createdNodes++;
            return newId;
        }

        async Task<long> EnsureShelfIdAsync(long catId, string shelfName)
        {
            string clean = shelfName.Trim();
            var key = (catId, clean.ToLowerInvariant());
            if (shelfIdByCatAndName.TryGetValue(key, out long shId))
                return shId;

            long newId = await conn.ExecuteScalarAsync<long>("""
                INSERT INTO LibraryShelves (CategoryId, Name, Icon, SortOrder, CreatedAt)
                VALUES (@CategoryId, @Name, '📖', (SELECT COALESCE(MAX(SortOrder), 0) + 1 FROM LibraryShelves WHERE CategoryId = @CategoryId), @Now);
                SELECT last_insert_rowid();
                """, new { CategoryId = catId, Name = clean, Now = nowIso }, tx);
            shelfIdByCatAndName[key] = newId;
            createdNodes++;
            return newId;
        }

        // 2. Створюємо всі вузли з дерева StagingTreeNode
        foreach (var secNode in rootNodes.Where(n => n.Level == StagingNodeLevel.Section && !string.IsNullOrWhiteSpace(n.Name)))
        {
            long secId = await EnsureSectionIdAsync(secNode.Name);
            foreach (var catNode in secNode.Children.Where(c => c.Level == StagingNodeLevel.Category && !string.IsNullOrWhiteSpace(c.Name)))
            {
                long catId = await EnsureCategoryIdAsync(secId, catNode.Name);
                foreach (var shNode in catNode.Children.Where(s => s.Level == StagingNodeLevel.Shelf && !string.IsNullOrWhiteSpace(s.Name)))
                {
                    await EnsureShelfIdAsync(catId, shNode.Name);
                }
            }
        }

        // 3. Розкладаємо книги відповідно до обраного режиму
        if (applyMode != AutoClassificationApplyMode.StructureOnly)
        {
            foreach (var p in proposals)
            {
                if (p.Tier == ConfidenceTier.Unassigned || string.IsNullOrWhiteSpace(p.Section))
                {
                    if (p.IsManuallyConfirmed)
                    {
                        await conn.ExecuteAsync(
                            "UPDATE Books SET SectionId = NULL, CategoryId = NULL, ShelfId = NULL WHERE Id = @Id;",
                            new { Id = p.BookId }, tx);
                    }
                    continue;
                }

                bool shouldAssign = applyMode == AutoClassificationApplyMode.StructureAndAllBooks ||
                                    p.Tier == ConfidenceTier.High ||
                                    p.IsManuallyConfirmed;

                if (!shouldAssign)
                    continue;

                long secId = await EnsureSectionIdAsync(p.Section);
                long? catId = null;
                long? shId = null;

                if (!string.IsNullOrWhiteSpace(p.Category))
                {
                    catId = await EnsureCategoryIdAsync(secId, p.Category);
                    if (!string.IsNullOrWhiteSpace(p.Shelf))
                    {
                        shId = await EnsureShelfIdAsync(catId.Value, p.Shelf);
                    }
                }

                string displayCategory = !string.IsNullOrWhiteSpace(p.Category) ? p.Category.Trim() : p.Section.Trim();
                await conn.ExecuteAsync("""
                    UPDATE Books
                    SET SectionId = @SectionId,
                        CategoryId = @CategoryId,
                        ShelfId = @ShelfId,
                        Category = @CategoryName
                    WHERE Id = @Id;
                    """, new
                {
                    Id = p.BookId,
                    SectionId = (long?)secId,
                    CategoryId = catId,
                    ShelfId = shId,
                    CategoryName = displayCategory
                }, tx);

                assignedBooks++;
            }
        }

        // 4. Зберігаємо накопичені правила персональної таксономії
        if (sessionLearnedRules != null)
        {
            foreach (var rule in sessionLearnedRules)
            {
                if (string.IsNullOrWhiteSpace(rule.Pattern) || string.IsNullOrWhiteSpace(rule.TargetSection))
                    continue;

                await conn.ExecuteAsync("""
                    INSERT INTO TaxonomyLearningRules (RuleType, Pattern, TargetSection, TargetCategory, TargetShelf, HitCount, ConfidenceBoost, UpdatedAt)
                    VALUES (@RuleType, @Pattern, @TargetSection, @TargetCategory, @TargetShelf, @HitCount, @ConfidenceBoost, @UpdatedAt)
                    ON CONFLICT(RuleType, Pattern) DO UPDATE SET
                        TargetSection = excluded.TargetSection,
                        TargetCategory = excluded.TargetCategory,
                        TargetShelf = excluded.TargetShelf,
                        HitCount = TaxonomyLearningRules.HitCount + excluded.HitCount,
                        ConfidenceBoost = MAX(TaxonomyLearningRules.ConfidenceBoost, excluded.ConfidenceBoost),
                        UpdatedAt = excluded.UpdatedAt;
                    """, new
                {
                    RuleType = string.IsNullOrWhiteSpace(rule.RuleType) ? "KeywordRoute" : rule.RuleType.Trim(),
                    Pattern = rule.Pattern.Trim().ToLowerInvariant(),
                    TargetSection = rule.TargetSection.Trim(),
                    TargetCategory = string.IsNullOrWhiteSpace(rule.TargetCategory) ? null : rule.TargetCategory.Trim(),
                    TargetShelf = string.IsNullOrWhiteSpace(rule.TargetShelf) ? null : rule.TargetShelf.Trim(),
                    HitCount = Math.Max(1, rule.HitCount),
                    ConfidenceBoost = rule.ConfidenceBoost,
                    UpdatedAt = nowIso
                }, tx);

                savedRules++;
            }
        }

        await tx.CommitAsync();
        return (createdNodes, assignedBooks, savedRules);
    }

    // ========================================================================================
    // Підсистема глобального посторінкового повнотекстового пошуку (BookPagesFts)
    // ========================================================================================

    public sealed class RawBookPageFtsHit
    {
        public long BookId { get; set; }
        public int LocationIndex { get; set; }
        public string LocationLabel { get; set; } = string.Empty;
        public string Snippet { get; set; } = string.Empty;
        public double Rank { get; set; }
    }

    /// <summary>
    /// Транзакційний запис усіх сторінок/блоків однієї книги в BookPagesFts (BEGIN TRANSACTION ... COMMIT)
    /// із попередньою нормалізацією пробілів та очищенням старих записів цієї книги.
    /// </summary>
    public async Task ReplaceBookPagesIndexAsync(
        long bookId,
        IReadOnlyList<BookPageIndexEntry> pages,
        bool isDeepIndexed = true,
        bool needsOcr = false,
        CancellationToken ct = default)
    {
        await using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);

        string bookIdStr = bookId.ToString();
        await conn.ExecuteAsync(
            "DELETE FROM BookPagesFts WHERE BookId = @BookId;",
            new { BookId = bookIdStr },
            tx);

        if (pages != null && pages.Count > 0)
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO BookPagesFts (BookId, LocationIndex, LocationLabel, PageContent)
                VALUES ($bookId, $locIndex, $locLabel, $content);
                """;

            var pBookId = cmd.CreateParameter();
            pBookId.ParameterName = "$bookId";
            cmd.Parameters.Add(pBookId);

            var pLocIndex = cmd.CreateParameter();
            pLocIndex.ParameterName = "$locIndex";
            cmd.Parameters.Add(pLocIndex);

            var pLocLabel = cmd.CreateParameter();
            pLocLabel.ParameterName = "$locLabel";
            cmd.Parameters.Add(pLocLabel);

            var pContent = cmd.CreateParameter();
            pContent.ParameterName = "$content";
            cmd.Parameters.Add(pContent);

            await cmd.PrepareAsync(ct);

            foreach (var page in pages)
            {
                ct.ThrowIfCancellationRequested();
                string normalized = FtsQueryBuilder.NormalizeWhitespaceForIndex(page.PageContent);
                if (string.IsNullOrWhiteSpace(normalized))
                    continue;

                if (normalized.Length > 3200)
                {
                    normalized = normalized[..3200];
                }

                pBookId.Value = bookIdStr;
                pLocIndex.Value = Math.Max(1, page.LocationIndex);
                pLocLabel.Value = string.IsNullOrWhiteSpace(page.LocationLabel)
                    ? $"Стор. {Math.Max(1, page.LocationIndex)}"
                    : page.LocationLabel.Trim();
                pContent.Value = normalized;

                await cmd.ExecuteNonQueryAsync(ct);
            }
        }

        await conn.ExecuteAsync("""
            UPDATE Books
            SET IsDeepFtsIndexed = @IsIndexed,
                NeedsOcrForIndex = @NeedsOcr
            WHERE Id = @Id;
            """,
            new
            {
                Id = bookId,
                IsIndexed = isDeepIndexed ? 1 : 0,
                NeedsOcr = needsOcr ? 1 : 0
            },
            tx);

        await tx.CommitAsync(ct);
    }

    public async Task MarkBookNeedsOcrForIndexAsync(long bookId, bool needsOcr)
    {
        await using var conn = CreateConnection();
        await conn.ExecuteAsync("""
            UPDATE Books
            SET NeedsOcrForIndex = @NeedsOcr,
                IsDeepFtsIndexed = CASE WHEN @NeedsOcr = 1 THEN 0 ELSE IsDeepFtsIndexed END
            WHERE Id = @Id;
            """,
            new { Id = bookId, NeedsOcr = needsOcr ? 1 : 0 });
    }

    public async Task<List<BookRecord>> GetUnindexedDeepFtsBooksAsync(int limit = 250)
    {
        await using var conn = CreateConnection();
        var rows = await conn.QueryAsync<BookRecord>("""
            SELECT * FROM Books
            WHERE (IsIgnored = 0 OR IsIgnored IS NULL)
              AND (IsCorrupted = 0 OR IsCorrupted IS NULL)
              AND (IsDeepFtsIndexed = 0 OR IsDeepFtsIndexed IS NULL)
              AND (NeedsOcrForIndex = 0 OR NeedsOcrForIndex IS NULL)
            ORDER BY COALESCE(LastOpenedAt, AddedAt) DESC
            LIMIT @Limit;
            """,
            new { Limit = Math.Max(1, limit) });
        return rows.ToList();
    }

    public async Task<List<BookRecord>> GetBooksNeedingIdleOcrIndexAsync(int limit = 50)
    {
        await using var conn = CreateConnection();
        var rows = await conn.QueryAsync<BookRecord>("""
            SELECT * FROM Books
            WHERE (IsIgnored = 0 OR IsIgnored IS NULL)
              AND (IsCorrupted = 0 OR IsCorrupted IS NULL)
              AND NeedsOcrForIndex = 1
              AND (IsDeepFtsIndexed = 0 OR IsDeepFtsIndexed IS NULL)
            ORDER BY COALESCE(LastOpenedAt, AddedAt) DESC
            LIMIT @Limit;
            """,
            new { Limit = Math.Max(1, limit) });
        return rows.ToList();
    }

    /// <summary>
    /// Виконує високошвидкісний пошук по BookPagesFts (&lt; 30-50 мс) із генерацією сніпетів з 1–2 речень.
    /// Відсутність блокуючого ORDER BY bm25(BookPagesFts) на 60 000+ сторінках дозволяє SQLite FTS5
    /// миттєво повертати перші релевантні збіги без повного сканування постінг-листів.
    /// </summary>
    public async Task<List<RawBookPageFtsHit>> SearchBookPagesFtsRawAsync(
        string ftsMatchQuery,
        int limit = 60,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(ftsMatchQuery))
            return [];

        await using var conn = CreateConnection();
        await conn.OpenAsync(ct);

        const string sql = """
            SELECT CAST(BookId AS INTEGER) AS BookId,
                   CAST(LocationIndex AS INTEGER) AS LocationIndex,
                   COALESCE(LocationLabel, '') AS LocationLabel,
                   snippet(BookPagesFts, 3, '【', '】', '...', 22) AS Snippet,
                   0.0 AS Rank
            FROM BookPagesFts
            WHERE BookPagesFts MATCH @FtsQuery
            LIMIT @Limit;
            """;

        try
        {
            var hits = await conn.QueryAsync<RawBookPageFtsHit>(
                new CommandDefinition(sql, new { FtsQuery = ftsMatchQuery, Limit = Math.Clamp(limit, 1, 150) }, cancellationToken: ct));
            return hits.ToList();
        }
        catch (Exception logEx)
        {
            BookHub.Core.Reliability.AppLogger.Debug(logEx, "LibraryDatabase.cs catch fallback.");
            return [];
        }
    }

    public async Task<long> GetBookPagesFtsCountAsync()
    {
        try
        {
            await using var conn = CreateConnection();
            return await conn.ExecuteScalarAsync<long>("SELECT COUNT(1) FROM BookPagesFts_docsize;");
        }
        catch (Exception logEx)
        {
            BookHub.Core.Reliability.AppLogger.Debug(logEx, "LibraryDatabase.cs catch fallback.");
            return 0;
        }
    }

    public async Task ExecuteIncrementalVacuumAsync(int pages = 500)
    {
        try
        {
            await using var conn = CreateConnection();
            await conn.OpenAsync();
            await conn.ExecuteAsync($"PRAGMA incremental_vacuum({Math.Max(50, pages)});");
        }
        catch (Exception logEx)
        {
            BookHub.Core.Reliability.AppLogger.Debug(logEx, "LibraryDatabase.cs catch fallback.");
            // Non-fatal storage maintenance
        }
    }

    /// <summary>
    /// Очищує осиротілі FTS5-записи (від видалених книг у BooksFts та BookPagesFts),
    /// вмикає PRAGMA auto_vacuum = INCREMENTAL і виконує VACUUM для реального стиснення файлу bookhub.db.
    /// </summary>
    public async Task<(long RemovedBooksFts, long RemovedBookPagesFts, long SizeBeforeBytes, long SizeAfterBytes)> PurgeOrphanedFtsAndCompactDatabaseAsync()
    {
        long sizeBefore = File.Exists(DatabasePath) ? new FileInfo(DatabasePath).Length : 0;
        long removedBooksFts = 0;
        long removedPagesFts = 0;

        await using (var conn = CreateConnection())
        {
            await conn.OpenAsync();

            removedBooksFts = await conn.ExecuteAsync(
                "DELETE FROM BooksFts WHERE CAST(BookId AS INTEGER) NOT IN (SELECT Id FROM Books);");
            removedPagesFts = await conn.ExecuteAsync(
                "DELETE FROM BookPagesFts WHERE CAST(BookId AS INTEGER) NOT IN (SELECT Id FROM Books);");

            await conn.ExecuteAsync("PRAGMA auto_vacuum = INCREMENTAL;");
            await conn.ExecuteAsync("VACUUM;");
            await conn.ExecuteAsync("PRAGMA wal_checkpoint(TRUNCATE);");
        }

        long sizeAfter = File.Exists(DatabasePath) ? new FileInfo(DatabasePath).Length : 0;
        return (removedBooksFts, removedPagesFts, sizeBefore, sizeAfter);
    }

}

