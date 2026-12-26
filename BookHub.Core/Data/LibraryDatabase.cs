using System.IO;

using Dapper;

using Microsoft.Data.Sqlite;

using BookHub.Core.Models;
using BookHub.Core.Search;

namespace BookHub.Core.Data;

public partial class LibraryDatabase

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

}
