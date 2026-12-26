using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using BookHub.Core.Data;
using BookHub.Core.Models;
using BookHub.Core.Observability;
using Dapper;
using Microsoft.Data.Sqlite;

namespace BookHub.Core.Services;

public sealed class BackupCreationOptions
{
    public bool IncludeSettings { get; set; } = true;
    public bool IncludeDatabase { get; set; } = true;
    public bool IncludeHierarchy { get; set; } = true;
    public bool IncludeAnnotations { get; set; } = true;
    public bool IncludeCoverCache { get; set; } = true;
    public bool IncludeBookFiles { get; set; } = false;
    public bool IncludeDiagnosticsDb { get; set; } = false;
    public string TargetZipPath { get; set; } = string.Empty;
}

public sealed class BackupRestoreOptions
{
    public bool RestoreSettings { get; set; }
    public bool RestoreDatabase { get; set; }
    public bool RestoreHierarchy { get; set; }
    public bool RestoreAnnotations { get; set; }
    public bool RestoreCoverCache { get; set; }
    public bool RestoreBookFiles { get; set; }
    public bool RestoreDiagnosticsDb { get; set; }

    /// <summary>
    /// Portable target folder on the current PC where physical book files from the archive will be unpacked
    /// and automatically re-linked in bookhub.db (completely independent of original machine drive letters).
    /// </summary>
    public string BooksUnpackDirectory { get; set; } = string.Empty;
}

public sealed class BackedUpBookFileItem
{
    public long BookId { get; set; }
    public string FileHash { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string CategorySubfolder { get; set; } = string.Empty;
    public string ArchiveEntryName { get; set; } = string.Empty;
    public long FileSizeBytes { get; set; }
}

public sealed class HierarchyDumpDto
{
    public List<LibrarySection> Sections { get; set; } = new();
    public List<VirtualShelfRecord> VirtualShelves { get; set; } = new();
    public List<SmartCollectionRecord> SmartCollections { get; set; } = new();
    public List<BookHierarchyBindingDto> BookBindings { get; set; } = new();
}

public sealed class BookHierarchyBindingDto
{
    public string FileHash { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string? SectionName { get; set; }
    public string? CategoryName { get; set; }
    public string? ShelfName { get; set; }
    public List<string> VirtualShelfNames { get; set; } = new();
}

public sealed class BackupManifest
{
    public string FormatVersion { get; set; } = "2.0";
    public string AppVersion { get; set; } = "ReaderHub v7.0";
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public string MachineName { get; set; } = Environment.MachineName;

    public bool HasSettings { get; set; }
    public bool HasDatabase { get; set; }
    public bool HasHierarchy { get; set; }
    public bool HasAnnotations { get; set; }
    public bool HasCoverCache { get; set; }
    public bool HasBookFiles { get; set; }
    public bool HasDiagnosticsDb { get; set; }

    public int BooksCount { get; set; }
    public int SectionsCount { get; set; }
    public int CategoriesCount { get; set; }
    public int ShelvesCount { get; set; }
    public int AnnotationsCount { get; set; }
    public int ObsidianNotesCount { get; set; }
    public int CoverCacheFilesCount { get; set; }
    public int PhysicalBookFilesCount { get; set; }
    public long TotalPhysicalBooksBytes { get; set; }

    public List<BackedUpBookFileItem> BookFileEntries { get; set; } = new();
}

public sealed class BackupInspectionResult
{
    public bool IsValid { get; set; }
    public string? ErrorMessage { get; set; }
    public string ZipFilePath { get; set; } = string.Empty;
    public long ZipFileSizeBytes { get; set; }
    public BackupManifest Manifest { get; set; } = new();
}

public sealed class BackupSpaceEstimate
{
    public long SettingsBytes { get; set; }
    public long DatabaseBytes { get; set; }
    public long HierarchyBytes { get; set; }
    public long AnnotationsBytes { get; set; }
    public long CoverCacheBytes { get; set; }
    public int CoverCacheCount { get; set; }
    public long BookFilesBytes { get; set; }
    public int BookFilesCount { get; set; }
    public long DiagnosticsDbBytes { get; set; }

    public int TotalBooksInDb { get; set; }
    public int TotalSections { get; set; }
    public int TotalCategories { get; set; }
    public int TotalShelves { get; set; }
    public int TotalAnnotations { get; set; }
}

public static class CatalogBackupService
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static async Task<BackupSpaceEstimate> CalculateSpaceEstimateAsync(LibraryDatabase database)
    {
        var est = new BackupSpaceEstimate();
        string rootDir = LibraryDatabase.DataDirectory;

        try
        {
            string s1 = Path.Combine(rootDir, "settings.json");
            string s2 = Path.Combine(rootDir, "reader_settings.json");
            if (File.Exists(s1)) est.SettingsBytes += new FileInfo(s1).Length;
            if (File.Exists(s2)) est.SettingsBytes += new FileInfo(s2).Length;

            if (File.Exists(database.DatabasePath))
            {
                est.DatabaseBytes = new FileInfo(database.DatabasePath).Length;
            }

            var books = await database.GetAllBooksAsync(includeIgnored: true);
            est.TotalBooksInDb = books.Count;

            var sections = await database.GetSectionsHierarchyAsync();
            int catCount = sections.Sum(s => s.Categories?.Count ?? 0);
            int shelfCount = sections.Sum(s => s.Categories?.Sum(c => c.Shelves?.Count ?? 0) ?? 0);
            est.TotalSections = sections.Count;
            est.TotalCategories = catCount;
            est.TotalShelves = shelfCount;
            est.HierarchyBytes = Math.Max(4096, (sections.Count + catCount + shelfCount + books.Count) * 180L);

            var annotations = await database.GetAllAnnotationsAsync();
            est.TotalAnnotations = annotations.Count;
            est.AnnotationsBytes = Math.Max(2048, annotations.Count * 512L);

            if (Directory.Exists(database.CacheDirectory))
            {
                var coverFiles = Directory.GetFiles(database.CacheDirectory, "*.png");
                est.CoverCacheCount = coverFiles.Length;
                est.CoverCacheBytes = coverFiles.Sum(f => new FileInfo(f).Length);
            }

            foreach (var b in books)
            {
                if (!string.IsNullOrWhiteSpace(b.FilePath) && File.Exists(b.FilePath))
                {
                    try
                    {
                        est.BookFilesBytes += new FileInfo(b.FilePath).Length;
                        est.BookFilesCount++;
                    }
                    catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Debug(logEx, "ExportAndBackupService cleanup/fallback."); }
                }
            }

            string diagPath = DiagnosticsDatabaseService.Instance.DatabasePath;
            if (File.Exists(diagPath))
            {
                est.DiagnosticsDbBytes = new FileInfo(diagPath).Length;
            }
        }
        catch (Exception ex)
        {
            DevObservabilityEngine.Instance.InterceptException(ex, nameof(CalculateSpaceEstimateAsync));
        }

        return est;
    }

    public static async Task<string> CreateOneClickBackupZipAsync(LibraryDatabase database, string? targetZipPath = null)
    {
        string rootDir = LibraryDatabase.DataDirectory;
        string backupsDir = Path.Combine(rootDir, "Backups");
        Directory.CreateDirectory(backupsDir);

        var options = new BackupCreationOptions
        {
            IncludeSettings = true,
            IncludeDatabase = true,
            IncludeHierarchy = true,
            IncludeAnnotations = true,
            IncludeCoverCache = true,
            IncludeBookFiles = false,
            IncludeDiagnosticsDb = false,
            TargetZipPath = targetZipPath ?? Path.Combine(backupsDir, $"ReaderHub_Backup_{DateTime.Now:yyyyMMdd_HHmmss}.zip")
        };

        return await CreateConfigurableBackupZipAsync(database, options);
    }

    public static async Task<string> CreateConfigurableBackupZipAsync(
        LibraryDatabase database,
        BackupCreationOptions options,
        IProgress<(double Percent, string Status)>? progress = null,
        CancellationToken ct = default)
    {
        using var opScope = DevObservabilityEngine.Instance.BeginTrackedOperation("CatalogBackupService.CreateBackup", options.TargetZipPath, warnAfterMs: 30000);
        string rootDir = LibraryDatabase.DataDirectory;
        string backupsDir = Path.Combine(rootDir, "Backups");
        Directory.CreateDirectory(backupsDir);

        string zipPath = string.IsNullOrWhiteSpace(options.TargetZipPath)
            ? Path.Combine(backupsDir, $"ReaderHub_Backup_{DateTime.Now:yyyyMMdd_HHmmss}.zip")
            : options.TargetZipPath;

        string? zipDir = Path.GetDirectoryName(zipPath);
        if (!string.IsNullOrWhiteSpace(zipDir))
        {
            Directory.CreateDirectory(zipDir);
        }

        if (File.Exists(zipPath))
        {
            File.Delete(zipPath);
        }

        progress?.Report((5, "Підготовка даних каталогу та метаданих..."));
        var books = await database.GetAllBooksAsync(includeIgnored: true);
        var allAnnotations = await database.GetAllAnnotationsAsync();
        var sections = await database.GetSectionsHierarchyAsync();
        int catCount = sections.Sum(s => s.Categories?.Count ?? 0);
        int shelfCount = sections.Sum(s => s.Categories?.Sum(c => c.Shelves?.Count ?? 0) ?? 0);
        var virtualShelves = await database.GetVirtualShelvesAsync();
        var smartCollections = await database.GetSmartCollectionsAsync();

        var manifest = new BackupManifest
        {
            CreatedAtUtc = DateTime.UtcNow,
            BooksCount = books.Count,
            SectionsCount = sections.Count,
            CategoriesCount = catCount,
            ShelvesCount = shelfCount,
            AnnotationsCount = allAnnotations.Count
        };

        await Task.Run(() =>
        {
            using var fs = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None);
            using var archive = new ZipArchive(fs, ZipArchiveMode.Create);

            // 1. Налаштування (settings.json + reader_settings.json)
            if (options.IncludeSettings)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report((12, "Збереження файлів налаштувань (settings.json)..."));
                string settingsPath = Path.Combine(rootDir, "settings.json");
                string readerSettingsPath = Path.Combine(rootDir, "reader_settings.json");
                if (File.Exists(settingsPath))
                {
                    AddFileSharedToArchive(archive, settingsPath, "settings.json");
                    manifest.HasSettings = true;
                }
                if (File.Exists(readerSettingsPath))
                {
                    AddFileSharedToArchive(archive, readerSettingsPath, "reader_settings.json");
                    manifest.HasSettings = true;
                }
            }

            // 2. База даних каталогу (bookhub.db) через чистий консистентний SQLite Backup
            if (options.IncludeDatabase && File.Exists(database.DatabasePath))
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report((24, "Створення консистентної копії бази даних SQLite (bookhub.db)..."));
                string tempDbSnap = Path.Combine(rootDir, ".temp_backup_bookhub.db");
                try
                {
                    if (File.Exists(tempDbSnap)) File.Delete(tempDbSnap);
                    using (var srcConn = new SqliteConnection($"Data Source={database.DatabasePath};Mode=ReadOnly;Cache=Shared;"))
                    using (var dstConn = new SqliteConnection($"Data Source={tempDbSnap};Mode=ReadWriteCreate;"))
                    {
                        srcConn.Open();
                        dstConn.Open();
                        srcConn.BackupDatabase(dstConn);
                    }
                    SqliteConnection.ClearPool(new SqliteConnection($"Data Source={tempDbSnap};Mode=ReadWriteCreate;"));
                    AddFileSharedToArchive(archive, tempDbSnap, "bookhub.db");
                    manifest.HasDatabase = true;
                }
                catch (Exception logEx)
                {
                    BookHub.Core.Reliability.AppLogger.Debug(logEx, "ExportAndBackupService.Backup.cs catch fallback.");
                    // Fallback to direct shared read if BackupDatabase is busy
                    AddFileSharedToArchive(archive, database.DatabasePath, "bookhub.db");
                    manifest.HasDatabase = true;
                }
                finally
                {
                    try { if (File.Exists(tempDbSnap)) File.Delete(tempDbSnap); } catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Debug(logEx, "ExportAndBackupService cleanup/fallback."); }
                }
            }

            // 3. Ієрархія каталогу та полиці (hierarchy_dump.json)
            if (options.IncludeHierarchy)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report((36, "Експорт структури розділів, категорій та віртуальних полиць..."));
                var dump = new HierarchyDumpDto
                {
                    Sections = sections,
                    VirtualShelves = virtualShelves,
                    SmartCollections = smartCollections
                };

                foreach (var b in books)
                {
                    if (!string.IsNullOrWhiteSpace(b.SectionName) ||
                        !string.IsNullOrWhiteSpace(b.CategoryName) ||
                        !string.IsNullOrWhiteSpace(b.ShelfName))
                    {
                        var binding = new BookHierarchyBindingDto
                        {
                            FileHash = b.FileHash,
                            Title = b.Title,
                            SectionName = b.SectionName,
                            CategoryName = b.CategoryName,
                            ShelfName = b.ShelfName
                        };
                        dump.BookBindings.Add(binding);
                    }
                }

                WriteJsonEntryToArchive(archive, "hierarchy_dump.json", dump);
                manifest.HasHierarchy = true;
            }

            // 4. Нотатки, закладки та Obsidian Markdown конспекти
            if (options.IncludeAnnotations)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report((48, "Експорт закладок, цитат та конспектів Obsidian Markdown..."));
                WriteJsonEntryToArchive(archive, "annotations_dump.json", allAnnotations);
                manifest.HasAnnotations = true;

                var grouped = allAnnotations.GroupBy(a => a.BookId).ToDictionary(g => g.Key, g => g.ToList());
                string tempDir = Path.Combine(rootDir, ".temp_notes");
                Directory.CreateDirectory(tempDir);
                try
                {
                    foreach (var b in books)
                    {
                        if (grouped.TryGetValue(b.Id, out var anns) && anns.Count > 0)
                        {
                            string safeName = SanitizeFileName(b.Title, 60);
                            string tempMd = Path.Combine(tempDir, $"note_{b.Id}.md");
                            ExportAndBackupService.ExportAnnotationsToMarkdown(b, anns, tempMd);
                            AddFileSharedToArchive(archive, tempMd, $"ObsidianNotes/{safeName}_{b.Id}.md");
                            File.Delete(tempMd);
                            manifest.ObsidianNotesCount++;
                        }
                    }
                }
                finally
                {
                    try { Directory.Delete(tempDir, true); } catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Debug(logEx, "ExportAndBackupService cleanup/fallback."); }
                }
            }

            // 5. Кеш обкладинок (cache/*.png)
            if (options.IncludeCoverCache && Directory.Exists(database.CacheDirectory))
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report((60, "Пакування кешу обкладинок книг (cache/*.png)..."));
                foreach (var coverFile in Directory.EnumerateFiles(database.CacheDirectory, "*.png"))
                {
                    ct.ThrowIfCancellationRequested();
                    AddFileSharedToArchive(archive, coverFile, $"cache/{Path.GetFileName(coverFile)}");
                    manifest.CoverCacheFilesCount++;
                }
                manifest.HasCoverCache = manifest.CoverCacheFilesCount > 0;
            }

            // 6. Фізичні файли книг (переносна структура books/<Category>/<FileHash_8>_<FileName> без прив'язки до диска D:\ чи E:\)
            if (options.IncludeBookFiles)
            {
                var existingBooks = books.Where(b => !string.IsNullOrWhiteSpace(b.FilePath) && File.Exists(b.FilePath)).ToList();
                int total = existingBooks.Count;
                for (int i = 0; i < total; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var b = existingBooks[i];
                    double pct = 65.0 + (total > 0 ? (i + 1) * 28.0 / total : 28.0);
                    string fileName = Path.GetFileName(b.FilePath);
                    progress?.Report((pct, $"Пакування книги [{i + 1}/{total}]: {fileName}..."));

                    string categoryFolder = SanitizeFileName(
                        !string.IsNullOrWhiteSpace(b.SectionName) ? b.SectionName : (!string.IsNullOrWhiteSpace(b.Category) ? b.Category : "Library"),
                        40);
                    string shortHash = !string.IsNullOrWhiteSpace(b.FileHash) && b.FileHash.Length >= 8
                        ? b.FileHash[..8]
                        : b.Id.ToString();
                    string portableRelativeName = $"{shortHash}_{fileName}";
                    string entryPath = $"books/{categoryFolder}/{portableRelativeName}";

                    try
                    {
                        var fi = new FileInfo(b.FilePath);
                        AddFileSharedToArchive(archive, b.FilePath, entryPath);
                        manifest.BookFileEntries.Add(new BackedUpBookFileItem
                        {
                            BookId = b.Id,
                            FileHash = b.FileHash,
                            FileName = fileName,
                            CategorySubfolder = categoryFolder,
                            ArchiveEntryName = entryPath,
                            FileSizeBytes = fi.Length
                        });
                        manifest.PhysicalBookFilesCount++;
                        manifest.TotalPhysicalBooksBytes += fi.Length;
                    }
                    catch (Exception ex)
                    {
                        DevObservabilityEngine.Instance.InterceptException(ex, nameof(CreateConfigurableBackupZipAsync), b.FilePath, true);
                    }
                }
                manifest.HasBookFiles = manifest.PhysicalBookFilesCount > 0;
            }

            // 7. База даних Системи Моніторингу (diagnostics.db)
            if (options.IncludeDiagnosticsDb)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report((95, "Пакування бази даних Системи Моніторингу (diagnostics.db)..."));
                string diagPath = DiagnosticsDatabaseService.Instance.DatabasePath;
                if (File.Exists(diagPath))
                {
                    AddFileSharedToArchive(archive, diagPath, "diagnostics/diagnostics.db");
                    manifest.HasDiagnosticsDb = true;
                }
            }

            // 8. Запис паспорта бекапу backup_manifest.json
            progress?.Report((98, "Запис паспорта архіву (backup_manifest.json)..."));
            WriteJsonEntryToArchive(archive, "backup_manifest.json", manifest);
        }, ct);

        var finalFi = new FileInfo(zipPath);
        DevObservabilityEngine.Instance.RecordIntegrityAudit(
            "BackupArchiveCreated",
            zipPath,
            finalFi.Exists && finalFi.Length > 0,
            $"Size={finalFi.Length}, DB={manifest.HasDatabase}, Books={manifest.PhysicalBookFilesCount}, Covers={manifest.CoverCacheFilesCount}",
            "PASSED");

        progress?.Report((100, $"Резервну копію успішно створено ({finalFi.Length / (1024.0 * 1024.0):F1} МБ)."));
        return zipPath;
    }

    /// <summary>
    /// Reads and inspects a backup .zip file before restoration so the UI only enables
    /// checkboxes for components that actually exist inside the selected archive.
    /// </summary>
    public static async Task<BackupInspectionResult> InspectBackupArchiveAsync(string zipFilePath)
    {
        return await Task.Run(() =>
        {
            var result = new BackupInspectionResult
            {
                ZipFilePath = zipFilePath
            };

            try
            {
                if (string.IsNullOrWhiteSpace(zipFilePath) || !File.Exists(zipFilePath))
                {
                    result.ErrorMessage = "Вибраний файл архіву не існує.";
                    return result;
                }

                var fi = new FileInfo(zipFilePath);
                result.ZipFileSizeBytes = fi.Length;
                if (fi.Length < 22)
                {
                    result.ErrorMessage = "Файл архіву пошкоджений або порожній.";
                    return result;
                }

                using var fs = new FileStream(zipFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var archive = new ZipArchive(fs, ZipArchiveMode.Read);

                BackupManifest? manifest = null;
                var manifestEntry = archive.GetEntry("backup_manifest.json");
                if (manifestEntry != null)
                {
                    using var stream = manifestEntry.Open();
                    manifest = JsonSerializer.Deserialize<BackupManifest>(stream, JsonOpts);
                }

                manifest ??= new BackupManifest
                {
                    FormatVersion = "1.0 (Legacy)",
                    CreatedAtUtc = fi.LastWriteTimeUtc
                };

                // Always verify actual entries in the archive so flags match physical reality 100%
                bool hasSettingsEntry = archive.Entries.Any(e =>
                    e.FullName.Equals("settings.json", StringComparison.OrdinalIgnoreCase) ||
                    e.FullName.Equals("reader_settings.json", StringComparison.OrdinalIgnoreCase));
                bool hasDbEntry = archive.Entries.Any(e =>
                    e.FullName.Equals("bookhub.db", StringComparison.OrdinalIgnoreCase));
                bool hasHierarchyEntry = archive.Entries.Any(e =>
                    e.FullName.Equals("hierarchy_dump.json", StringComparison.OrdinalIgnoreCase)) || hasDbEntry;
                var obsidianEntries = archive.Entries.Where(e =>
                    e.FullName.StartsWith("ObsidianNotes/", StringComparison.OrdinalIgnoreCase) && e.Length > 0).ToList();
                bool hasAnnotationsEntry = archive.Entries.Any(e =>
                    e.FullName.Equals("annotations_dump.json", StringComparison.OrdinalIgnoreCase)) || obsidianEntries.Count > 0 || hasDbEntry;
                var coverEntries = archive.Entries.Where(e =>
                    e.FullName.StartsWith("cache/", StringComparison.OrdinalIgnoreCase) && e.Length > 0).ToList();
                var bookEntries = archive.Entries.Where(e =>
                    e.FullName.StartsWith("books/", StringComparison.OrdinalIgnoreCase) && e.Length > 0).ToList();
                bool hasDiagEntry = archive.Entries.Any(e =>
                    e.FullName.Equals("diagnostics/diagnostics.db", StringComparison.OrdinalIgnoreCase));

                manifest.HasSettings = hasSettingsEntry;
                manifest.HasDatabase = hasDbEntry;
                manifest.HasHierarchy = hasHierarchyEntry;
                manifest.HasAnnotations = hasAnnotationsEntry;
                manifest.HasCoverCache = coverEntries.Count > 0;
                manifest.CoverCacheFilesCount = coverEntries.Count;
                manifest.HasBookFiles = bookEntries.Count > 0;
                manifest.PhysicalBookFilesCount = bookEntries.Count;
                manifest.TotalPhysicalBooksBytes = bookEntries.Sum(e => e.Length);
                manifest.ObsidianNotesCount = obsidianEntries.Count;
                manifest.HasDiagnosticsDb = hasDiagEntry;

                result.Manifest = manifest;
                result.IsValid = hasSettingsEntry || hasDbEntry || hasHierarchyEntry || hasAnnotationsEntry ||
                                 manifest.HasCoverCache || manifest.HasBookFiles || manifest.HasDiagnosticsDb;

                if (!result.IsValid)
                {
                    result.ErrorMessage = "Цей ZIP-архів не містить жодних даних резервної копії ReaderHub.";
                }
            }
            catch (Exception ex)
            {
                DevObservabilityEngine.Instance.InterceptException(ex, nameof(InspectBackupArchiveAsync), zipFilePath, true);
                result.IsValid = false;
                result.ErrorMessage = $"Не вдалося прочитати архів бекапу: {ex.Message}";
            }

            return result;
        });
    }

    public static async Task<string> RestoreFromBackupArchiveAsync(
        LibraryDatabase database,
        string zipFilePath,
        BackupRestoreOptions options,
        IProgress<(double Percent, string Status)>? progress = null,
        CancellationToken ct = default)
    {
        using var opScope = DevObservabilityEngine.Instance.BeginTrackedOperation("CatalogBackupService.RestoreBackup", zipFilePath, warnAfterMs: 30000);
        var inspection = await InspectBackupArchiveAsync(zipFilePath);
        if (!inspection.IsValid)
        {
            throw new InvalidOperationException(inspection.ErrorMessage ?? "Некоректний файл бекапу.");
        }

        string rootDir = LibraryDatabase.DataDirectory;
        string backupsDir = Path.Combine(rootDir, "Backups");
        Directory.CreateDirectory(backupsDir);

        // 1. Автоматичний страховий знімок перед відновленням
        progress?.Report((5, "Створення страхової точки відкату перед відновленням..."));
        string safetyZip = Path.Combine(backupsDir, $"PreRestore_AutoSafety_{DateTime.Now:yyyyMMdd_HHmmss}.zip");
        try
        {
            using var sfs = new FileStream(safetyZip, FileMode.Create, FileAccess.Write, FileShare.None);
            using var sArch = new ZipArchive(sfs, ZipArchiveMode.Create);
            if (File.Exists(database.DatabasePath)) AddFileSharedToArchive(sArch, database.DatabasePath, "bookhub.db");
            string sPath = Path.Combine(rootDir, "settings.json");
            if (File.Exists(sPath)) AddFileSharedToArchive(sArch, sPath, "settings.json");
        }
        catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Debug(logEx, "ExportAndBackupService cleanup/fallback."); }

        var restoredSummary = new List<string>();
        var bookIdToNewPath = new Dictionary<long, string>();
        var fileHashToNewPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        await Task.Run(() =>
        {
            using var fs = new FileStream(zipFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var archive = new ZipArchive(fs, ZipArchiveMode.Read);

            // A. Відновлення налаштувань
            if (options.RestoreSettings && inspection.Manifest.HasSettings)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report((15, "Відновлення файлів налаштувань програми..."));
                var sEntry = archive.GetEntry("settings.json");
                if (sEntry != null)
                {
                    sEntry.ExtractToFile(Path.Combine(rootDir, "settings.json"), overwrite: true);
                }
                var rsEntry = archive.GetEntry("reader_settings.json");
                if (rsEntry != null)
                {
                    rsEntry.ExtractToFile(Path.Combine(rootDir, "reader_settings.json"), overwrite: true);
                }
                restoredSummary.Add("Налаштування");
            }

            // B. Відновлення кешу обкладинок
            if (options.RestoreCoverCache && inspection.Manifest.HasCoverCache)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report((30, "Відновлення кешу обкладинок (cache/*.png)..."));
                Directory.CreateDirectory(database.CacheDirectory);
                int coversCount = 0;
                foreach (var entry in archive.Entries.Where(e => e.FullName.StartsWith("cache/", StringComparison.OrdinalIgnoreCase) && e.Length > 0))
                {
                    ct.ThrowIfCancellationRequested();
                    string destCover = Path.Combine(database.CacheDirectory, Path.GetFileName(entry.FullName));
                    entry.ExtractToFile(destCover, overwrite: true);
                    coversCount++;
                }
                restoredSummary.Add($"Обкладинки ({coversCount} шт.)");
            }

            // C. Відновлення основної бази даних (bookhub.db)
            if (options.RestoreDatabase && inspection.Manifest.HasDatabase)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report((48, "Відновлення бази даних каталогу (bookhub.db)..."));
                var dbEntry = archive.GetEntry("bookhub.db");
                if (dbEntry != null)
                {
                    SqliteConnection.ClearAllPools();
                    string walPath = database.DatabasePath + "-wal";
                    string shmPath = database.DatabasePath + "-shm";
                    try { if (File.Exists(walPath)) File.Delete(walPath); } catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Debug(logEx, "ExportAndBackupService cleanup/fallback."); }
                    try { if (File.Exists(shmPath)) File.Delete(shmPath); } catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Debug(logEx, "ExportAndBackupService cleanup/fallback."); }

                    dbEntry.ExtractToFile(database.DatabasePath, overwrite: true);
                    restoredSummary.Add("База даних каталогу (bookhub.db)");
                }
            }

            // D. Розпакування фізичних файлів книг у вказану користувачем папку (незалежно від старих шляхів D:\ чи E:\)
            if (options.RestoreBookFiles && inspection.Manifest.HasBookFiles)
            {
                ct.ThrowIfCancellationRequested();
                string unpackRoot = string.IsNullOrWhiteSpace(options.BooksUnpackDirectory)
                    ? Path.Combine(rootDir, "RestoredLibrary")
                    : Path.GetFullPath(options.BooksUnpackDirectory);
                Directory.CreateDirectory(unpackRoot);

                var manifestMap = inspection.Manifest.BookFileEntries
                    .ToDictionary(x => x.ArchiveEntryName, x => x, StringComparer.OrdinalIgnoreCase);

                var bookEntries = archive.Entries
                    .Where(e => e.FullName.StartsWith("books/", StringComparison.OrdinalIgnoreCase) && e.Length > 0)
                    .ToList();

                for (int i = 0; i < bookEntries.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var entry = bookEntries[i];
                    double pct = 55.0 + (bookEntries.Count > 0 ? (i + 1) * 30.0 / bookEntries.Count : 30.0);

                    manifestMap.TryGetValue(entry.FullName, out var meta);
                    string cleanFileName = meta != null && !string.IsNullOrWhiteSpace(meta.FileName)
                        ? meta.FileName
                        : Path.GetFileName(entry.FullName);
                    string subFolder = meta != null && !string.IsNullOrWhiteSpace(meta.CategorySubfolder)
                        ? meta.CategorySubfolder
                        : string.Empty;

                    progress?.Report((pct, $"Розпакування книги [{i + 1}/{bookEntries.Count}]: {cleanFileName}..."));

                    string targetDir = string.IsNullOrWhiteSpace(subFolder)
                        ? unpackRoot
                        : Path.Combine(unpackRoot, subFolder);
                    Directory.CreateDirectory(targetDir);

                    string destFilePath = Path.Combine(targetDir, cleanFileName);
                    entry.ExtractToFile(destFilePath, overwrite: true);

                    if (meta != null)
                    {
                        if (meta.BookId > 0) bookIdToNewPath[meta.BookId] = destFilePath;
                        if (!string.IsNullOrWhiteSpace(meta.FileHash)) fileHashToNewPath[meta.FileHash] = destFilePath;
                    }
                }

                restoredSummary.Add($"Файли книг ({bookEntries.Count} шт. -> {unpackRoot})");
            }

            // E. Відновлення конспектів ObsidianNotes
            if (options.RestoreAnnotations && inspection.Manifest.HasAnnotations)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report((88, "Відновлення конспектів та нотаток..."));
                var obsEntries = archive.Entries
                    .Where(e => e.FullName.StartsWith("ObsidianNotes/", StringComparison.OrdinalIgnoreCase) && e.Length > 0)
                    .ToList();
                if (obsEntries.Count > 0)
                {
                    string obsDir = Path.Combine(rootDir, "ObsidianNotes");
                    Directory.CreateDirectory(obsDir);
                    foreach (var entry in obsEntries)
                    {
                        entry.ExtractToFile(Path.Combine(obsDir, Path.GetFileName(entry.FullName)), overwrite: true);
                    }
                }
                restoredSummary.Add("Нотатки та конспекти");
            }

            // F. Відновлення бази діагностики
            if (options.RestoreDiagnosticsDb && inspection.Manifest.HasDiagnosticsDb)
            {
                var diagEntry = archive.GetEntry("diagnostics/diagnostics.db");
                if (diagEntry != null)
                {
                    string diagDir = Path.Combine(rootDir, "logs", "diagnostics");
                    Directory.CreateDirectory(diagDir);
                    string restoredDiagPath = Path.Combine(diagDir, $"diagnostics_restored_{DateTime.Now:yyyyMMdd_HHmmss}.db");
                    diagEntry.ExtractToFile(restoredDiagPath, overwrite: true);
                    restoredSummary.Add("База даних моніторингу");
                }
            }
        }, ct);

        // Ініціалізувати та переприв'язати шляхи у відновленій або поточній БД
        await database.InitializeAsync();

        // Якщо користувач відновлював ієрархію окремо (без повної заміни БД), імпортуємо hierarchy_dump.json
        if (options.RestoreHierarchy && !options.RestoreDatabase && inspection.Manifest.HasHierarchy)
        {
            progress?.Report((92, "Імпорт ієрархії розділів, категорій та полиць у базу даних..."));
            await RestoreStandaloneHierarchyFromArchiveAsync(database, zipFilePath);
            restoredSummary.Add("Ієрархія та полиці");
        }
        else if (options.RestoreHierarchy && options.RestoreDatabase)
        {
            restoredSummary.Add("Ієрархія та полиці");
        }

        // Оновити шляхи розпакованих книг та обкладинок у bookhub.db під поточний ПК
        progress?.Report((96, "Оновлення та переприв'язка шляхів книг у базі даних під поточний ПК..."));
        string unpackDir = string.IsNullOrWhiteSpace(options.BooksUnpackDirectory)
            ? Path.Combine(rootDir, "RestoredLibrary")
            : Path.GetFullPath(options.BooksUnpackDirectory);
        int relinked = await database.RelinkRestoredBooksPathsAsync(
            bookIdToNewPath,
            fileHashToNewPath,
            options.RestoreBookFiles ? unpackDir : string.Empty);

        if (relinked > 0)
        {
            restoredSummary.Add($"Переприв'язано шляхів книг у БД: {relinked}");
        }

        string summaryText = restoredSummary.Count > 0
            ? string.Join(", ", restoredSummary)
            : "Жодних змін не застосовано";

        DevObservabilityEngine.Instance.RecordIntegrityAudit(
            "BackupArchiveRestored",
            zipFilePath,
            true,
            $"Restored: {summaryText}",
            "PASSED");

        progress?.Report((100, $"Відновлення успішно завершено: {summaryText}"));
        return summaryText;
    }

    private static async Task RestoreStandaloneHierarchyFromArchiveAsync(LibraryDatabase database, string zipFilePath)
    {
        try
        {
            HierarchyDumpDto? dump = null;
            using (var fs = new FileStream(zipFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var archive = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                var entry = archive.GetEntry("hierarchy_dump.json");
                if (entry != null)
                {
                    using var s = entry.Open();
                    dump = await JsonSerializer.DeserializeAsync<HierarchyDumpDto>(s, JsonOpts);
                }
            }

            if (dump == null) return;

            foreach (var sec in dump.Sections)
            {
                long newSecId = await database.AddSectionAsync(sec.Name, sec.Icon);
                if (sec.Categories != null)
                {
                    foreach (var cat in sec.Categories)
                    {
                        long newCatId = await database.AddCategoryAsync(newSecId, cat.Name, cat.Icon);
                        if (cat.Shelves != null)
                        {
                            foreach (var sh in cat.Shelves)
                            {
                                await database.AddShelfAsync(newCatId, sh.Name, sh.Icon);
                            }
                        }
                    }
                }
            }

            foreach (var vs in dump.VirtualShelves)
            {
                await database.CreateVirtualShelfAsync(vs.Name, vs.Icon);
            }
        }
        catch (Exception ex)
        {
            DevObservabilityEngine.Instance.InterceptException(ex, nameof(RestoreStandaloneHierarchyFromArchiveAsync), zipFilePath, true);
        }
    }

    private static void AddFileSharedToArchive(ZipArchive archive, string sourceFilePath, string entryName)
    {
        var entry = archive.CreateEntry(entryName, CompressionLevel.Fastest);
        using var srcStream = new FileStream(sourceFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var destStream = entry.Open();
        srcStream.CopyTo(destStream);
    }

    private static void WriteJsonEntryToArchive<T>(ZipArchive archive, string entryName, T data)
    {
        var entry = archive.CreateEntry(entryName, CompressionLevel.Fastest);
        using var destStream = entry.Open();
        JsonSerializer.Serialize(destStream, data, JsonOpts);
    }

    private static string SanitizeFileName(string rawName, int maxLen = 60)
    {
        if (string.IsNullOrWhiteSpace(rawName)) return "Item";
        string clean = string.Join("_", rawName.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries)).Trim();
        if (string.IsNullOrWhiteSpace(clean)) clean = "Item";
        return clean.Length > maxLen ? clean[..maxLen] : clean;
    }
}
