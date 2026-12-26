using System.IO;
using Dapper;
using Microsoft.Data.Sqlite;
using BookHub.Core.Models;
using BookHub.Core.Search;

namespace BookHub.Core.Data;

public partial class LibraryDatabase
{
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
