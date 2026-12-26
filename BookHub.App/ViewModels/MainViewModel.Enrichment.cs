using BookHub.Core.Sanity;

using BookHub.Core.Observability;

using BookHub.Core.Parsers;

using BookHub.Core.Pdf;

using BookHub.App.Views;

using System.Collections.ObjectModel;

using System.Diagnostics;

using System.IO;

using System.Text;

using System.Windows;

using BookHub.App.Services;
using BookHub.Core.Services.Indexing;
using BookHub.Core.Data;
using BookHub.Core.Models;
using BookHub.Core.Ai;
using BookHub.Core.Search;
using BookHub.Core.Services;

using CommunityToolkit.Mvvm.ComponentModel;

using CommunityToolkit.Mvvm.Input;

using Microsoft.Win32;

namespace BookHub.App.ViewModels;

public partial class MainViewModel : ObservableObject, IDisposable

{

private CancellationTokenSource? _enrichmentCts;

private bool _isEnrichmentRunning;

[RelayCommand]
private void CancelSmartEnrichment()

{

DevObservabilityEngine.Instance.RecordTesterAction("CancelSmartEnrichment");

if (_enrichmentCts != null && !_enrichmentCts.IsCancellationRequested)

{

_enrichmentCts.Cancel();

StatusMessage = "🛑 Збагачення метаданих зупинено користувачем.";

}

}

[RelayCommand]

private async Task SmartEnrichMetadataAsync(BookRecord? targetBook = null)

{

if (_isEnrichmentRunning)

{

CancelSmartEnrichment();

return;

}

List<BookRecord> targets;

if (targetBook != null)

{

targets = [targetBook];

}

else

{

targets = GetTargetBooksForHierarchy();

}

if (targets.Count == 0)

{

// If no explicit selection, target ONLY books that haven't been enriched yet or have invalid/garbage metadata

targets = _allBooks.Where(b => 

(b.IsMetadataEnriched == 0 ||

MetadataSanityValidator.IsGarbageText(b.Author) ||

MetadataSanityValidator.IsGarbageText(b.Title)) &&

(b.Author == "Невідомий автор" || 

string.IsNullOrWhiteSpace(b.Author) ||

b.Title == Path.GetFileNameWithoutExtension(b.FilePath) ||

MetadataSanityValidator.IsGarbageText(b.Author) ||

MetadataSanityValidator.IsGarbageText(b.Title))).ToList();

}

if (targets.Count == 0)

{

StatusMessage = "✨ Всі книги мають заповнені метадані та обкладинки";

return;

}

StatusMessage = $"✨ Збагачення метаданих для {targets.Count} книг(и)... (натисніть знову для зупинки)";

int enrichedCount = 0;

int currentIdx = 0;

_isEnrichmentRunning = true;

_enrichmentCts = new CancellationTokenSource();

var token = _enrichmentCts.Token;

DevObservabilityEngine.Instance.PreemptBackgroundAiForUserTask(true);

try

{

await Task.Run(async () =>

{

foreach (var book in targets)

{

if (token.IsCancellationRequested) break;

currentIdx++;

System.Windows.Application.Current?.Dispatcher.Invoke(() =>

{

StatusMessage = $"⏳ [{currentIdx}/{targets.Count}] Аналіз «{Path.GetFileName(book.FilePath)}»...";

});

bool modified = false;

string oldTitle = book.Title;

string oldAuthor = book.Author;

int? oldYear = book.PublishYear;

string rawName = Path.GetFileNameWithoutExtension(book.FilePath);

// 1. File name heuristics parser

if (book.Author == "Невідомий автор" || book.Title == rawName || book.Title.Length < 3 || book.Title.StartsWith("Microsoft Word", StringComparison.OrdinalIgnoreCase))

{

if (FileNameMetadataParser.TryExtract(rawName, out var fnMeta))

{

if (!string.IsNullOrWhiteSpace(fnMeta.Author) && fnMeta.Author != book.Author)

{

book.Author = fnMeta.Author;

modified = true;

}

if (!string.IsNullOrWhiteSpace(fnMeta.Title) && fnMeta.Title != book.Title)

{

book.Title = fnMeta.Title;

modified = true;

}

if (!book.PublishYear.HasValue && fnMeta.Year.HasValue)

{

book.PublishYear = fnMeta.Year;

modified = true;

}

if (string.IsNullOrWhiteSpace(book.Series) && !string.IsNullOrWhiteSpace(fnMeta.Series))

{

book.Series = fnMeta.Series;

modified = true;

}

if (!book.VolumeNumber.HasValue && fnMeta.VolumeNumber.HasValue)

{

book.VolumeNumber = fnMeta.VolumeNumber;

modified = true;

}

}

}

// 2. Multi-page scanning (pages 1..4) for PDF, EPUB, FB2, DJVU (Author, Title, Publisher, Year, ISBN, DOI)

bool needsMetadataScan = book.Author == "Невідомий автор" ||

string.IsNullOrWhiteSpace(book.Author) ||

book.Title == rawName ||

book.Title.Length < 3 ||

book.Title.StartsWith("Microsoft Word", StringComparison.OrdinalIgnoreCase) ||

string.IsNullOrWhiteSpace(book.Publisher) ||

string.IsNullOrWhiteSpace(book.Isbn) ||

!book.PublishYear.HasValue;

if (needsMetadataScan && File.Exists(book.FilePath))

{

try

{

var sbPages = new StringBuilder();

if (book.Extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase))

{

using var session = new PdfDocumentSession(book.FilePath);

int maxScan = Math.Min(2, Math.Max(1, session.PageCount));

for (int p = 1; p <= maxScan; p++)

{

string pText = session.ExtractPageText(p);

if (!string.IsNullOrWhiteSpace(pText))

{

sbPages.AppendLine(pText);

sbPages.AppendLine();

}

}

}

else if (book.Extension.Equals(".epub", StringComparison.OrdinalIgnoreCase) ||

book.Extension.Equals(".fb2", StringComparison.OrdinalIgnoreCase) ||

book.Extension.Equals(".djvu", StringComparison.OrdinalIgnoreCase))

{

if (!string.IsNullOrWhiteSpace(book.Description))

{

sbPages.AppendLine(book.Description);

}

}

string sampleText = sbPages.ToString();

if (!string.IsNullOrWhiteSpace(sampleText))

{

var pageMeta = BookPageMetadataExtractor.Extract(sampleText);

if ((book.Author == "Невідомий автор" || string.IsNullOrWhiteSpace(book.Author)) &&

!string.IsNullOrWhiteSpace(pageMeta.Author))

{

book.Author = pageMeta.Author;

modified = true;

}

if ((book.Title == rawName || book.Title.Length < 3 || book.Title.StartsWith("Microsoft Word", StringComparison.OrdinalIgnoreCase)) &&

!string.IsNullOrWhiteSpace(pageMeta.Title))

{

book.Title = pageMeta.Title;

modified = true;

}

if (string.IsNullOrWhiteSpace(book.Publisher) && !string.IsNullOrWhiteSpace(pageMeta.Publisher))

{

book.Publisher = pageMeta.Publisher;

modified = true;

}

if (!book.PublishYear.HasValue && pageMeta.Year.HasValue)

{

book.PublishYear = pageMeta.Year;

modified = true;

}

if (string.IsNullOrWhiteSpace(book.Isbn) && !string.IsNullOrWhiteSpace(pageMeta.Isbn))

{

book.Isbn = pageMeta.Isbn;

modified = true;

}

if (string.IsNullOrWhiteSpace(book.Doi) && !string.IsNullOrWhiteSpace(pageMeta.Doi))

{

book.Doi = pageMeta.Doi;

modified = true;

}

// AI-Powered Semantic Metadata Extraction fallback (Qwen2.5 SLM)

if ((book.Author == "Невідомий автор" || string.IsNullOrWhiteSpace(book.Author) || book.Title == rawName) &&

_aiService.GetStatus().IsModelPresent)

{

System.Windows.Application.Current?.Dispatcher.Invoke(() =>

{

StatusMessage = $"⏳ [{currentIdx}/{targets.Count}] ШІ Qwen2.5-Coder-1.5B: {Path.GetFileName(book.FilePath)}...";

});

try

{

long aiStart = System.Diagnostics.Stopwatch.GetTimestamp();

var aiRes = await _aiService.ExtractBookMetadataAsync(sampleText, Path.GetFileName(book.FilePath), token);

double elapsedAiMs = System.Diagnostics.Stopwatch.GetElapsedTime(aiStart).TotalMilliseconds;

var mResult = aiRes.Value;

DevObservabilityEngine.Instance.RecordAiInference(

filePath: book.FilePath,

elapsedMs: elapsedAiMs,

isSuccess: aiRes.IsSuccess,

error: aiRes.ErrorMessage,

author: mResult?.Author,

title: mResult?.Title,

year: mResult?.Year,

publisher: mResult?.Publisher,

isbn: mResult?.Isbn,

outputPreview: mResult != null ? $"{mResult.Author} - {mResult.Title} ({mResult.Year})" : null,

modelName: _aiService.GetStatus().ModelFileName,

taskType: "MetadataExtraction");

if (aiRes.IsSuccess && aiRes.Value != null)

{

var m = aiRes.Value;

if ((book.Author == "Невідомий автор" || string.IsNullOrWhiteSpace(book.Author)) && !string.IsNullOrWhiteSpace(m.Author) && BookHub.Core.Sanity.MetadataSanityValidator.IsValidAuthor(m.Author))

{

book.Author = m.Author;

modified = true;

}

if ((book.Title == rawName || book.Title.Length < 3 || book.Title.StartsWith("Microsoft Word", StringComparison.OrdinalIgnoreCase)) && !string.IsNullOrWhiteSpace(m.Title) && BookHub.Core.Sanity.MetadataSanityValidator.IsValidTitle(m.Title))

{

book.Title = m.Title;

modified = true;

}

if (string.IsNullOrWhiteSpace(book.Publisher) && !string.IsNullOrWhiteSpace(m.Publisher))

{

book.Publisher = m.Publisher;

modified = true;

}

if (!book.PublishYear.HasValue && m.Year.HasValue && BookHub.Core.Sanity.MetadataSanityValidator.IsValidYear(m.Year))

{

book.PublishYear = m.Year;

modified = true;

}

if (string.IsNullOrWhiteSpace(book.Isbn) && !string.IsNullOrWhiteSpace(m.Isbn))

{

book.Isbn = m.Isbn;

modified = true;

}

if (string.IsNullOrWhiteSpace(book.Series) && !string.IsNullOrWhiteSpace(m.Series))

{

book.Series = m.Series;

modified = true;

}

if (string.IsNullOrWhiteSpace(book.Description) && !string.IsNullOrWhiteSpace(m.Description))

{

book.Description = m.Description;

modified = true;

}

if ((string.IsNullOrWhiteSpace(book.Tags) || book.Tags == "книга") && m.Tags is { Count: > 0 })

{

book.Tags = string.Join(", ", m.Tags);

modified = true;

}

}

}

catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Debug(logEx, "MainViewModel fallback."); }

}

}

}

catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Debug(logEx, "MainViewModel fallback."); }

}

// 3. Procedural Cover generation if cover is missing or zero-length

string expectedCoverPath = Path.Combine(_database.CacheDirectory, $"{book.FileHash}.png");

if (string.IsNullOrWhiteSpace(book.CoverPath) || !File.Exists(book.CoverPath) || new FileInfo(book.CoverPath).Length < 64)

{

try

{

byte[] coverBytes = ProceduralCoverGenerator.GenerateCoverBytes(book.Title, book.Author, book.Extension.TrimStart('.'));

File.WriteAllBytes(expectedCoverPath, coverBytes);

book.CoverPath = expectedCoverPath;

modified = true;

}

catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Debug(logEx, "MainViewModel fallback."); }

}

if (modified)

                {

                    book.IsMetadataEnriched = 1;

                    await _database.UpdateBookFullMetadataAsync(book);

                    enrichedCount++;

DevObservabilityEngine.Instance.RecordMetadataCorrection(

                        book.Id, book.FilePath, oldTitle, book.Title, oldAuthor, book.Author, oldYear, book.PublishYear, "SmartEnrich");

System.Windows.Application.Current?.Dispatcher.Invoke(() =>

                    {

                        StatusMessage = $"✨ Збагачено [{currentIdx}/{targets.Count}]: {book.Title} ({book.Author})";

                    });

                }

                else

                {

                    book.IsMetadataEnriched = 1;

                    await _database.UpdateBookFullMetadataAsync(book);
                }
            }
        });

        await ReloadLibraryFromDatabaseAsync();

StatusMessage = token.IsCancellationRequested

? $"🛑 Збагачення зупинено на [{currentIdx}/{targets.Count}]. Оновлено {enrichedCount} книг."

: $"✨ Збагачення завершено! Оновлено {enrichedCount} з {targets.Count} книг.";

}

finally

{

DevObservabilityEngine.Instance.PreemptBackgroundAiForUserTask(false);

_isEnrichmentRunning = false;

_enrichmentCts?.Dispose();

_enrichmentCts = null;

}

}

[RelayCommand]

private void OpenSettings()

{

OpenSettingsRequested?.Invoke();

}

[RelayCommand]

private void OpenAboutWindow()

{

OpenAboutWindowRequested?.Invoke();

}

[RelayCommand]

private void OpenWelcomeWizard()

{

OpenWelcomeWizardRequested?.Invoke();

}

private void OnScannerBookAddedOrUpdated(BookRecord book)

{

if (book.IsIgnored || IsShowingIgnoredBooks) return;

_pendingScannerBooks.Enqueue(book);

var now = DateTime.UtcNow;

if ((now - _lastScannerUiFlush).TotalMilliseconds >= 400 || _pendingScannerBooks.Count >= 25)

{

_lastScannerUiFlush = now;

Application.Current?.Dispatcher.InvokeAsync(FlushPendingScannerBooksAsync);

}

}

private void OnScannerProgressChanged(ScanProgressInfo info)
{
    if (!info.IsCompleted)
    {
        var now = DateTime.UtcNow;
        if ((now - _lastScannerProgressUiUpdate).TotalMilliseconds < 150 && info.ProcessedCount < info.TotalDiscovered)
            return;
        _lastScannerProgressUiUpdate = now;
    }

    Application.Current?.Dispatcher.InvokeAsync(async () =>
    {
        if (!info.IsCompleted)
        {
            StatusMessage = $"Сканування та FTS5 [{info.ProcessedCount}/{info.TotalDiscovered}]: {info.CurrentFile}";
        }
        else
        {
            await FlushPendingScannerBooksAsync();
            StatusMessage = $"Сканування завершено. Усього в бібліотеці: {_allBooks.Count} книг";
        }
    }, System.Windows.Threading.DispatcherPriority.Background);
}

private async Task FlushPendingScannerBooksAsync()

{

if (_pendingScannerBooks.IsEmpty) return;

bool modified = false;

while (_pendingScannerBooks.TryDequeue(out var book))

{

var existingIdx = _allBooks.FindIndex(b => b.Id == book.Id || b.FilePath.Equals(book.FilePath, StringComparison.OrdinalIgnoreCase));

if (existingIdx >= 0)

{

_allBooks[existingIdx] = book;

}

else

{

_allBooks.Insert(0, book);

}

modified = true;

}

if (modified)

{

TotalBooksCount = _allBooks.Count;

RebuildFacetFilters();

await ApplyFilterAsync();

}

}

}
