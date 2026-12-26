using BookHub.Core.Sanity;
using BookHub.Core.Services;
using BookHub.Core.Observability;

using System.Drawing;

using System.Drawing.Drawing2D;

using System.Drawing.Imaging;

using System.IO;

using System.Security.Cryptography;

using System.Text;

using BookHub.Core.Data;

using BookHub.Core.Models;

using BookHub.Core.Parsers;

namespace BookHub.Core.Services;

public record ScanProgressInfo(int ProcessedCount, int TotalDiscovered, string CurrentFile, bool IsCompleted);

public sealed class FileScannerService : IDisposable

{

    private readonly LibraryDatabase _database;

    private readonly List<FileSystemWatcher> _watchers = [];

    private readonly SemaphoreSlim _scanLock = new(1, 1);

    private bool _disposed;

public bool ScanEbooksEnabled { get; set; } = true;

    public bool ScanDocumentsEnabled { get; set; } = true;

    public bool EnableBackgroundFileWatcher { get; set; } = true;

// Managed Library (\libofbooks) configuration

    public bool IsManagedLibraryEnabled { get; set; }

    public bool ManagedLibraryMoveFiles { get; set; }

    public string ManagedLibraryPath { get; set; } = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "libofbooks");

private static readonly HashSet<string> EbookExtensions = new(StringComparer.OrdinalIgnoreCase)

    {

        ".pdf", ".epub", ".fb2", ".cbz"

    };

private static readonly HashSet<string> DocumentExtensions = new(StringComparer.OrdinalIgnoreCase)

    {

        ".docx", ".odt", ".rtf", ".txt", ".md", ".html", ".htm"

    };

public event Action<BookRecord>? BookAddedOrUpdated;

    public event Action<ScanProgressInfo>? ScanProgressChanged;

public FileScannerService(LibraryDatabase database)

    {

        _database = database;

    }

public bool IsExtensionAllowedByFilter(string ext)

    {

        if (string.IsNullOrWhiteSpace(ext)) return false;

        if (ScanEbooksEnabled && EbookExtensions.Contains(ext)) return true;

        if (ScanDocumentsEnabled && DocumentExtensions.Contains(ext)) return true;

        return ScanEbooksEnabled && ScanDocumentsEnabled && BookFormatParser.SupportedExtensions.Contains(ext);

    }

public async Task RefreshWatchersAsync()

    {

        ClearWatchers();

        if (!EnableBackgroundFileWatcher)

            return;

var folders = await _database.GetRootFoldersAsync();

        foreach (var folder in folders.Where(f => f.IsEnabled && Directory.Exists(f.Path)))

        {

            try

            {

                var watcher = new FileSystemWatcher(folder.Path)

                {

                    IncludeSubdirectories = true,

                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite,

                    EnableRaisingEvents = true

                };

watcher.Created += OnFileCreatedOrRenamed;

                watcher.Renamed += OnFileCreatedOrRenamed;

                _watchers.Add(watcher);

            }

            catch (Exception logEx)

            {
                BookHub.Core.Reliability.AppLogger.Debug(logEx, "FileScannerService.cs catch fallback.");

                // Ignore inaccessible directory watcher failure

            }

        }

    }

private void OnFileCreatedOrRenamed(object sender, FileSystemEventArgs e)

    {

        if (!EnableBackgroundFileWatcher || string.IsNullOrWhiteSpace(e.FullPath)) return;

        var ext = Path.GetExtension(e.FullPath);

        if (!IsExtensionAllowedByFilter(ext)) return;

// Run background import after a brief delay so file copy finishes

        _ = Task.Run(async () =>

        {

            await Task.Delay(1200);

            if (File.Exists(e.FullPath))

            {

                var book = await ProcessSingleFileAsync(e.FullPath);

                if (book != null)

                {

                    BookAddedOrUpdated?.Invoke(book);

                }

            }

        });

    }

public async Task ScanAllFoldersAsync(CancellationToken ct = default)
    {
        if (!await _scanLock.WaitAsync(0, ct).ConfigureAwait(false))
            return;

        try
        {
            var folders = await _database.GetRootFoldersAsync().ConfigureAwait(false);
            var candidateFiles = new List<string>();

            foreach (var folder in folders.Where(f => f.IsEnabled && Directory.Exists(f.Path)))
            {
                await Task.Run(() => CollectSupportedFilesRecursive(folder.Path, candidateFiles, ct), ct).ConfigureAwait(false);
            }

            if (IsManagedLibraryEnabled && !string.IsNullOrWhiteSpace(ManagedLibraryPath))
            {
                try { Directory.CreateDirectory(ManagedLibraryPath); } catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Warn(logEx, "FileScannerService filesystem operation failed."); }

                var existingBooks = await _database.GetAllBooksAsync().ConfigureAwait(false);
                foreach (var eb in existingBooks)
                {
                    if (!string.IsNullOrWhiteSpace(eb.FilePath) && File.Exists(eb.FilePath))
                    {
                        candidateFiles.Add(eb.FilePath);
                    }
                }

                if (Directory.Exists(ManagedLibraryPath))
                {
                    await Task.Run(() => CollectSupportedFilesRecursive(ManagedLibraryPath, candidateFiles, ct), ct).ConfigureAwait(false);
                }
            }

            candidateFiles = candidateFiles
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            int total = candidateFiles.Count;
            int processed = 0;
            DevObservabilityEngine.Instance.StartScanSession(total);

            foreach (var filePath in candidateFiles)
            {
                ct.ThrowIfCancellationRequested();
                processed++;
                ScanProgressChanged?.Invoke(new ScanProgressInfo(processed, total, Path.GetFileName(filePath), false));

                var added = await ProcessSingleFileAsync(filePath, ct).ConfigureAwait(false);
                if (added != null)
                {
                    BookAddedOrUpdated?.Invoke(added);

                    if (processed % 50 == 0)
                    {
                        await _database.ExecuteWalCheckpointPassiveAsync().ConfigureAwait(false);
                        await Task.Delay(15, ct).ConfigureAwait(false);
                        GC.Collect(1, GCCollectionMode.Optimized, false);
                    }
                }
            }

            foreach (var folder in folders)
            {
                await _database.UpdateFolderScanTimeAsync(folder.Id).ConfigureAwait(false);
            }

            ScanProgressChanged?.Invoke(new ScanProgressInfo(processed, total, string.Empty, true));
        }
        finally
        {
            DevObservabilityEngine.Instance.EndScanSession();
            _scanLock.Release();
        }
    }

private void CollectSupportedFilesRecursive(string rootPath, List<string> targetList, CancellationToken ct)

    {

        var stack = new Stack<string>();

        stack.Push(rootPath);

while (stack.Count > 0)

        {

            ct.ThrowIfCancellationRequested();

            var currentDir = stack.Pop();

// Skip internal cache/packages folders

            var dirName = Path.GetFileName(currentDir);

            if (dirName.Equals("cache", StringComparison.OrdinalIgnoreCase) ||

                dirName.Equals("packages", StringComparison.OrdinalIgnoreCase) ||

                dirName.Equals("bin", StringComparison.OrdinalIgnoreCase) ||

                dirName.Equals("obj", StringComparison.OrdinalIgnoreCase) ||

                dirName.StartsWith('.'))

            {

                continue;

            }

try

            {

                foreach (var file in Directory.EnumerateFiles(currentDir))

                {

                    var ext = Path.GetExtension(file);

                    if (IsExtensionAllowedByFilter(ext))

                    {

                        targetList.Add(file);

                    }

                }

foreach (var subDir in Directory.EnumerateDirectories(currentDir))

                {

                    stack.Push(subDir);

                }

            }

            catch (Exception logEx)

            {
                BookHub.Core.Reliability.AppLogger.Debug(logEx, "FileScannerService.cs catch fallback.");

                // Ignore permission denied on system subfolders

            }

        }

    }

public async Task<string> ConsolidateFileToManagedLibraryAsync(string sourceFilePath, CancellationToken ct = default)

    {

        if (!IsManagedLibraryEnabled || string.IsNullOrWhiteSpace(ManagedLibraryPath) || string.IsNullOrWhiteSpace(sourceFilePath))

            return sourceFilePath;

try

        {

            if (!File.Exists(sourceFilePath))

                return sourceFilePath;

string libDir = Path.GetFullPath(ManagedLibraryPath);

            Directory.CreateDirectory(libDir);

string fullSource = Path.GetFullPath(sourceFilePath);

            string libDirWithSep = libDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

            if (fullSource.StartsWith(libDirWithSep, StringComparison.OrdinalIgnoreCase))

            {

                return fullSource;

            }

string fileName = Path.GetFileName(fullSource);

            string destPath = Path.Combine(libDir, fileName);

if (File.Exists(destPath))

            {

                var srcInfo = new FileInfo(fullSource);

                var dstInfo = new FileInfo(destPath);

                string srcHash = await Task.Run(() => ComputeFastPartialHash(fullSource, srcInfo.Length), ct);

                string dstHash = await Task.Run(() => ComputeFastPartialHash(destPath, dstInfo.Length), ct);

if (!string.Equals(srcHash, dstHash, StringComparison.OrdinalIgnoreCase))

                {

                    string stem = Path.GetFileNameWithoutExtension(fileName);

                    string ext = Path.GetExtension(fileName);

                    string shortHash = srcHash.Length >= 6 ? srcHash[..6] : "copy";

                    destPath = Path.Combine(libDir, $"{stem}_{shortHash}{ext}");

                }

            }

if (!File.Exists(destPath))

            {

                if (ManagedLibraryMoveFiles)

                {

                    await Task.Run(() =>

                    {

                        try

                        {

                            File.Move(fullSource, destPath);

                        }

                        catch (Exception logEx)

                        {
                            BookHub.Core.Reliability.AppLogger.Debug(logEx, "FileScannerService.cs catch fallback.");

                            File.Copy(fullSource, destPath, overwrite: false);

                            try { File.Delete(fullSource); } catch (Exception innerLogEx) { BookHub.Core.Reliability.AppLogger.Warn(innerLogEx, "FileScannerService filesystem operation failed."); }

                        }

                    }, ct);

                }

                else

                {

                    await Task.Run(() => File.Copy(fullSource, destPath, overwrite: false), ct);

                }

            }

            else if (ManagedLibraryMoveFiles && !string.Equals(fullSource, destPath, StringComparison.OrdinalIgnoreCase))

            {

                try { File.Delete(fullSource); } catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Warn(logEx, "FileScannerService filesystem operation failed."); }

            }

var existingOld = await _database.GetBookByPathAsync(sourceFilePath)

                              ?? await _database.GetBookByPathAsync(fullSource);

            if (existingOld != null && !string.Equals(existingOld.FilePath, destPath, StringComparison.OrdinalIgnoreCase))

            {

                await _database.UpdateBookFilePathAsync(existingOld.Id, destPath);

            }

return destPath;

        }

        catch (Exception logEx)

        {
            BookHub.Core.Reliability.AppLogger.Debug(logEx, "FileScannerService.cs catch fallback.");

            return sourceFilePath;

        }

    }

public async Task<BookRecord?> ProcessSingleFileAsync(string filePath, CancellationToken ct = default)
    {
        PipelineStepProfiler? profiler = null;
        using var opScope = DevObservabilityEngine.Instance.BeginTrackedOperation("FileScanner.ProcessSingleFile", filePath, warnAfterMs: 12000);
        try
        {
            var initialFi = new FileInfo(filePath);
            if (!initialFi.Exists || initialFi.Length == 0) return null;

            profiler = new PipelineStepProfiler(filePath, initialFi.Length);
            profiler.StartStep(FileScanStep.SignatureValidation);

            if (!BookFormatParser.ValidateFileFormatSignature(filePath, out _))
                return null;

            if (IsManagedLibraryEnabled)
            {
                filePath = await ConsolidateFileToManagedLibraryAsync(filePath, ct).ConfigureAwait(false);
            }

            var fi = new FileInfo(filePath);
            if (!fi.Exists || fi.Length == 0) return null;

            // Fast check if already indexed with same LastWriteTime & Size
            var existing = await _database.GetBookByPathAsync(filePath).ConfigureAwait(false);
            if (existing != null && existing.IsIgnored)
            {
                return null;
            }
            if (existing != null &&
                existing.FileSize == fi.Length &&
                Math.Abs((existing.FileModifiedAt - fi.LastWriteTime).TotalSeconds) < 2 &&
                !string.IsNullOrWhiteSpace(existing.CoverPath) &&
                File.Exists(existing.CoverPath) &&
                !MetadataSanityValidator.IsGarbageText(existing.Title) &&
                !MetadataSanityValidator.IsGarbageText(existing.Author))
            {
                return null; // Genuinely Unchanged and clean
            }

            profiler.StartStep(FileScanStep.HashComputation);
            string fileHash = await Task.Run(() => ComputeFastPartialHash(filePath, fi.Length), ct).ConfigureAwait(false);
            if (await _database.IsPathOrHashIgnoredAsync(filePath, fileHash).ConfigureAwait(false))
            {
                return null;
            }

            profiler.StartStep(FileScanStep.MetadataExtraction);
            var parsed = await Task.Run(() => BookFormatParser.ParseMetadataAndCover(filePath), ct).ConfigureAwait(false);
            profiler.SetPageCount(parsed.PageCount);

            profiler.StartStep(FileScanStep.CoverRendering);
            string coverFilePath = Path.Combine(_database.CacheDirectory, $"{fileHash}.png");
            if (!File.Exists(coverFilePath))
            {
                await Task.Run(() => SaveOrGenerateCoverImage(coverFilePath, parsed.CoverImageBytes, parsed.Title, parsed.Author, fi.Extension), ct).ConfigureAwait(false);
            }

            string resolvedTitle = (existing != null && existing.IsMetadataEnriched == 1 && !MetadataSanityValidator.IsGarbageText(existing.Title))
                ? existing.Title
                : (string.IsNullOrWhiteSpace(parsed.Title) ? Path.GetFileNameWithoutExtension(filePath) : parsed.Title);

            string resolvedAuthor = (existing != null && existing.IsMetadataEnriched == 1 && !string.IsNullOrWhiteSpace(existing.Author) && !MetadataSanityValidator.IsGarbageText(existing.Author))
                ? existing.Author
                : (string.IsNullOrWhiteSpace(parsed.Author) ? "Невідомий автор" : parsed.Author);

            var record = new BookRecord
            {
                Id = existing?.Id ?? 0,
                FilePath = filePath,
                FileHash = fileHash,
                Title = resolvedTitle,
                Author = resolvedAuthor,
                Category = existing != null && existing.Category != "Загальне" ? existing.Category : parsed.Category,
                Tags = existing != null && !string.IsNullOrWhiteSpace(existing.Tags) ? existing.Tags : parsed.Tags,
                Extension = fi.Extension.ToLowerInvariant(),
                FileSize = fi.Length,
                PageCount = Math.Max(1, parsed.PageCount),
                CoverPath = coverFilePath,
                Status = existing?.Status ?? ReadingStatus.None,
                CurrentPage = existing?.CurrentPage ?? 1,
                ReadingProgress = existing?.ReadingProgress ?? 0,
                FileModifiedAt = fi.LastWriteTime,
                AddedAt = existing?.AddedAt ?? DateTime.Now,
                LastOpenedAt = existing?.LastOpenedAt,
                Description = parsed.Description,
                PublishYear = existing?.PublishYear ?? parsed.PublishYear,
                Isbn = existing?.Isbn ?? parsed.Isbn,
                Doi = existing?.Doi ?? parsed.Doi,
                Publisher = existing?.Publisher ?? parsed.Publisher,
                Language = existing?.Language ?? parsed.Language ?? "uk",
                Series = existing?.Series ?? parsed.Series,
                VolumeNumber = existing?.VolumeNumber ?? parsed.VolumeNumber,
                DetectedEncoding = parsed.DetectedEncoding ?? "UTF-8",
                IsFtsIndexed = 1,
                IsMetadataEnriched = existing?.IsMetadataEnriched ?? 0
            };

            profiler.StartStep(FileScanStep.DatabaseUpsert);
            record.Id = await _database.UpsertBookAsync(record).ConfigureAwait(false);

            // Index text content in SQLite FTS5 virtual table
            profiler.StartStep(FileScanStep.FtsExtraction);
            string ftsText = await Task.Run(() => BookFormatParser.ExtractTextForFtsIndex(filePath), ct).ConfigureAwait(false);
            await _database.IndexBookFtsContentAsync(record.Id, record.Title, record.Author, record.Tags, ftsText).ConfigureAwait(false);

            // Enqueue background Qwen2.5-Coder-1.5B semantic metadata audit ONLY if not yet enriched and metadata looks suspect
            string rawFileNameNoExt = Path.GetFileNameWithoutExtension(filePath);
            if (record.IsMetadataEnriched == 0 &&
                (record.Author == "Невідомий автор" ||
                 record.Author.Equals("User", StringComparison.OrdinalIgnoreCase) ||
                 record.Title == rawFileNameNoExt ||
                 record.Author.Contains("пер.", StringComparison.OrdinalIgnoreCase) ||
                 record.Author.Contains("ред.", StringComparison.OrdinalIgnoreCase)))
            {
                var capturedRecord = record;
                var frontmatterSnippet = ftsText.Length > 750 ? ftsText.Substring(0, 750) : ftsText;
                DevObservabilityEngine.Instance.EnqueueAiObservabilityJob(async auditCt =>
                {
                    var auditRes = await DevObservabilityEngine.Instance.PerformSemanticMetadataAuditAsync(
                        capturedRecord.Id,
                        capturedRecord.FilePath,
                        capturedRecord.Title,
                        capturedRecord.Author,
                        capturedRecord.PublishYear,
                        frontmatterSnippet,
                        applyCorrectionCallback: (newTitle, newAuthor, newYear) =>
                        {
                            if (!string.IsNullOrWhiteSpace(newTitle)) capturedRecord.Title = newTitle;
                            if (!string.IsNullOrWhiteSpace(newAuthor)) capturedRecord.Author = newAuthor;
                            if (newYear.HasValue) capturedRecord.PublishYear = newYear;
                            capturedRecord.IsMetadataEnriched = 1;
                            _ = _database.UpdateBookFullMetadataAsync(capturedRecord);
                        },
                        ct: auditCt);

                    if (auditRes != null && capturedRecord.IsMetadataEnriched == 0)
                    {
                        capturedRecord.IsMetadataEnriched = 1;
                        _ = _database.UpdateBookFullMetadataAsync(capturedRecord);
                    }
                });
            }

            return record;
        }
        catch (Exception ex)
        {
            profiler?.MarkFailed(ex);
            DevObservabilityEngine.Instance.InterceptException(
                ex, "FileScannerService.ProcessSingleFileAsync", filePath, "MARKED_TRACE_FAILED");
            return null;
        }
        finally
        {
            if (profiler != null)
            {
                var trace = profiler.Complete();
                DevObservabilityEngine.Instance.RecordFileTrace(trace);
            }
        }
    }

/// <summary>

    /// Computes SHA-256 of the first 2 MB + file size to avoid blocking I/O on huge 500MB+ PDFs while preventing duplicates.

    /// </summary>

    public static string ComputeFastPartialHash(string filePath, long fileSize)

    {

        const int maxBytesToHash = 2 * 1024 * 1024; // 2 MB

        using var sha = SHA256.Create();

        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536);

int toRead = (int)Math.Min(fileSize, maxBytesToHash);

        byte[] buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(toRead);

        try

        {

            int read = fs.Read(buffer, 0, toRead);

            sha.TransformBlock(buffer, 0, read, null, 0);

            byte[] sizeBytes = BitConverter.GetBytes(fileSize);

            sha.TransformFinalBlock(sizeBytes, 0, sizeBytes.Length);

            return Convert.ToHexString(sha.Hash!)[..24].ToLowerInvariant();

        }

        finally

        {

            System.Buffers.ArrayPool<byte>.Shared.Return(buffer);

        }

    }

private static void SaveOrGenerateCoverImage(string targetPath, byte[]? rawCoverBytes, string title, string author, string extension)

    {

        if (rawCoverBytes is { Length: > 64 })

        {

            try

            {

                using var ms = new MemoryStream(rawCoverBytes);

                using var srcBmp = Image.FromStream(ms);

                int targetW = 280;

                int targetH = (int)Math.Clamp(Math.Round((double)srcBmp.Height / srcBmp.Width * targetW), 200, 440);

                using var resized = new Bitmap(targetW, targetH);

                using (var g = Graphics.FromImage(resized))

                {

                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;

                    g.SmoothingMode = SmoothingMode.HighQuality;

                    g.DrawImage(srcBmp, 0, 0, targetW, targetH);

                }

                resized.Save(targetPath, ImageFormat.Png);

                return;

            }

            catch (Exception logEx)

            {
                BookHub.Core.Reliability.AppLogger.Debug(logEx, "FileScannerService.cs catch fallback.");

                // Fallback to procedural cover generator below

            }

        }

// Generate deterministic procedural book cover thumbnail

        try

        {

            byte[] generated = ProceduralCoverGenerator.GenerateCoverBytes(title, author, extension.TrimStart('.'));

            File.WriteAllBytes(targetPath, generated);

        }

        catch (Exception logEx)

        {
            BookHub.Core.Reliability.AppLogger.Debug(logEx, "FileScannerService.cs catch fallback.");

            // Graceful fallback

        }

    }

private void ClearWatchers()

    {

        foreach (var w in _watchers)

        {

            try

            {

                w.EnableRaisingEvents = false;

                w.Dispose();

            }

            catch (Exception logEx)

            {
                BookHub.Core.Reliability.AppLogger.Debug(logEx, "FileScannerService.cs catch fallback.");

                // Ignore

            }

        }

        _watchers.Clear();

    }

public void Dispose()

    {

        if (_disposed) return;

        _disposed = true;

        ClearWatchers();

        _scanLock.Dispose();

    }

}

