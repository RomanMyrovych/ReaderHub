using System.Diagnostics;
using System.IO;
using System.Threading.Channels;
using BookHub.Core.Ai;
using BookHub.Core.Data;
using BookHub.Core.Models;
using BookHub.Core.Observability;
using BookHub.Core.Ocr;
using BookHub.Core.Parsers;
using BookHub.Core.Pdf;
using BookHub.Core.Search;

namespace BookHub.Core.Services.Indexing;

/// <summary>
/// Фоновий конвеєр глибокої посторінкової індексації книг у BookPagesFts (FTS5).
/// Працює на базі Channel&lt;long&gt; з низьким пріоритетом, миттєвим витісненням при активності користувача,
/// прямим витягненням тексту з PDFium без рендерингу Bitmap та Idle OCR чергою (<= 1 стор. / 300 мс).
/// </summary>
public sealed class BackgroundTextIndexWorker : IDisposable
{
    private readonly LibraryDatabase _database;
    private readonly Channel<long> _queue;
    private readonly CancellationTokenSource _cts = new();
    private readonly HashSet<long> _queuedIds = [];
    private readonly object _sync = new();
    private Task? _workerTask;
    private bool _disposed;

    private int _indexedInSession;
    private int _totalPendingInSession;

    public event Action<int, int, string>? IndexingProgressChanged;

    public BackgroundTextIndexWorker(LibraryDatabase database)
    {
        _database = database;
        _queue = Channel.CreateUnbounded<long>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });
    }

    public void Start()
    {
        if (_workerTask != null)
            return;

        _workerTask = Task.Factory.StartNew(
            () => RunWorkerLoopAsync(_cts.Token),
            _cts.Token,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default).Unwrap();
    }

    public void EnqueueBook(long bookId)
    {
        if (bookId <= 0 || _disposed)
            return;

        lock (_sync)
        {
            if (!_queuedIds.Add(bookId))
                return;
            _totalPendingInSession++;
        }

        _queue.Writer.TryWrite(bookId);
    }

    public void EnqueueBooks(IEnumerable<long> bookIds)
    {
        if (bookIds == null || _disposed)
            return;

        foreach (long id in bookIds)
        {
            EnqueueBook(id);
        }
    }

    public async Task ScheduleUnindexedLibraryBooksAsync()
    {
        if (_disposed)
            return;

        try
        {
            var unindexed = await _database.GetUnindexedDeepFtsBooksAsync(limit: 500);
            foreach (var b in unindexed)
            {
                EnqueueBook(b.Id);
            }
        }
        catch (Exception ex)
        {
            DevObservabilityEngine.Instance.InterceptException(ex, nameof(ScheduleUnindexedLibraryBooksAsync), null, true);
        }
    }

    private async Task RunWorkerLoopAsync(CancellationToken ct)
    {
        try
        {
            // Даємо головному вікну завантажитися без конкуренції за диск та CPU
            await Task.Delay(1800, ct);
            await ScheduleUnindexedLibraryBooksAsync();

            while (!ct.IsCancellationRequested)
            {
                // 1. Обробка основної черги швидкої текстової індексації
                while (_queue.Reader.TryRead(out long bookId))
                {
                    ct.ThrowIfCancellationRequested();
                    await WaitWhileUserTaskActiveAsync(ct);

                    try
                    {
                        await IndexSingleBookFastAsync(bookId, ct);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        // Якщо файл захищений паролем або пошкоджений, позначаємо IsDeepFtsIndexed = 1,
                        // щоб він не блокував чергу при кожному старті і не викликав важкий AI CodeAutopsy
                        try
                        {
                            await _database.ReplaceBookPagesIndexAsync(bookId, [], isDeepIndexed: true, needsOcr: false, CancellationToken.None);
                        }
                        catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Debug(logEx, "BackgroundTextIndexWorker fallback."); }
                        System.Diagnostics.Debug.WriteLine($"[BackgroundTextIndexWorker] Skipped BookId={bookId}: {ex.Message}");
                    }
                    finally
                    {
                        lock (_sync)
                        {
                            _queuedIds.Remove(bookId);
                            _indexedInSession++;
                        }
                    }

                    // Короткий перепочинок між книгами для чуйності інтерфейсу
                    await Task.Delay(45, ct);
                }

                // 2. Коли основна черга порожня — перевіряємо Idle Queue для книг, що потребують Windows OCR (не більше 1 стор. / 300 мс)
                if (!LocalAiInferenceService.IsUserTaskActive)
                {
                    var ocrBooks = await _database.GetBooksNeedingIdleOcrIndexAsync(limit: 2);
                    if (ocrBooks.Count > 0)
                    {
                        foreach (var ocrBook in ocrBooks)
                        {
                            bool hasFastQueueItems;
                            lock (_sync)
                            {
                                hasFastQueueItems = _queuedIds.Count > 0;
                            }

                            if (ct.IsCancellationRequested || hasFastQueueItems || LocalAiInferenceService.IsUserTaskActive)
                                break;

                            await ProcessSingleScannedBookIdleOcrAsync(ocrBook, ct);
                        }
                    }
                }

                // Очікуємо нових книг у черзі або періодичної перевірки
                using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                waitCts.CancelAfter(TimeSpan.FromSeconds(15));
                try
                {
                    await _queue.Reader.WaitToReadAsync(waitCts.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    // Тайм-аут очікування — перевіряємо чи не з'явилися нові непроіндексовані книги
                    await ScheduleUnindexedLibraryBooksAsync();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Штатна зупинка воркера
        }
        catch (Exception ex)
        {
            DevObservabilityEngine.Instance.InterceptException(ex, nameof(RunWorkerLoopAsync), null, true);
        }
    }

    private static async Task WaitWhileUserTaskActiveAsync(CancellationToken ct)
    {
        while (LocalAiInferenceService.IsUserTaskActive && !ct.IsCancellationRequested)
        {
            await Task.Delay(250, ct);
        }
    }

    /// <summary>
    /// Індексує одну книгу синхронно або за запитом (використовується як у фоновому воркері, так і у --verify).
    /// </summary>
    public async Task<int> IndexSingleBookFastAsync(long bookId, CancellationToken ct = default)
    {
        var book = await _database.GetBookByIdAsync(bookId);
        if (book == null || string.IsNullOrWhiteSpace(book.FilePath) || !File.Exists(book.FilePath))
        {
            await _database.ReplaceBookPagesIndexAsync(bookId, [], isDeepIndexed: true, needsOcr: false, ct);
            return 0;
        }

        IndexingProgressChanged?.Invoke(_indexedInSession, Math.Max(_indexedInSession + 1, _totalPendingInSession), book.Title);

        string ext = Path.GetExtension(book.FilePath).ToLowerInvariant();
        if (ext == ".pdf")
        {
            return await IndexPdfBookNativeAsync(book, ct);
        }
        else if (ext == ".djvu")
        {
            return await IndexDjvuBookFastOrScheduleOcrAsync(book, ct);
        }
        else if (ext is ".cbz" or ".cbr")
        {
            await _database.ReplaceBookPagesIndexAsync(book.Id, [], isDeepIndexed: true, needsOcr: false, ct);
            return 0;
        }
        else
        {
            return await IndexStreamingTextContainerBookAsync(book, ct);
        }
    }

    /// <summary>
    /// Пряме витягнення тексту з PDF через нативний PDFium (FPDF_LoadPage -> FPDFText_LoadPage -> FPDFText_GetText)
    /// без рендерингу BitmapSource та з гарантованим звільненням дескрипторів у блоці finally.
    /// </summary>
    private async Task<int> IndexPdfBookNativeAsync(BookRecord book, CancellationToken ct)
    {
        var entries = new List<BookPageIndexEntry>();
        int totalCharsExtracted = 0;
        int pageCount = 0;

        await Task.Run(() =>
        {
            using var session = new PdfDocumentSession(book.FilePath);
            pageCount = session.PageCount;
            var toc = session.GetTableOfContents();
            var tocByPage = BuildPageHeadingMap(toc);

            int maxPagesToIndex = Math.Min(pageCount, 2500);
            for (int pageNum = 1; pageNum <= maxPagesToIndex; pageNum++)
            {
                ct.ThrowIfCancellationRequested();

                string rawPageText = session.ExtractPageText(pageNum);
                string cleaned = FtsQueryBuilder.NormalizeWhitespaceForIndex(rawPageText);
                if (cleaned.Length < 3)
                    continue;

                totalCharsExtracted += cleaned.Length;
                string label = tocByPage.TryGetValue(pageNum, out string? secTitle) && !string.IsNullOrWhiteSpace(secTitle)
                    ? $"{secTitle} • Стор. {pageNum}"
                    : $"Стор. {pageNum}";

                foreach (string chunk in SplitIntoBoundedChunks(cleaned, maxChunkChars: 2600))
                {
                    entries.Add(new BookPageIndexEntry(pageNum, label, chunk));
                }
            }
        }, ct);

        // Якщо PDF має сторінки, але сумарно майже не містить текстового шару — це скан, позначаємо NeedsOcrForIndex = 1
        if (pageCount > 0 && totalCharsExtracted < 45)
        {
            await _database.ReplaceBookPagesIndexAsync(book.Id, [], isDeepIndexed: false, needsOcr: true, ct);
            return 0;
        }

        await _database.ReplaceBookPagesIndexAsync(book.Id, entries, isDeepIndexed: true, needsOcr: false, ct);
        return entries.Count;
    }

    /// <summary>
    /// Стрімінговий парсинг текстових та XML-контейнерів (.epub, .fb2, .md, .txt, .docx, .rtf, .odt)
    /// без побудови FlowDocument. LocationIndex відповідає 1-based індексу сторінки/розділу в AllReaderBook.
    /// </summary>
    private async Task<int> IndexStreamingTextContainerBookAsync(BookRecord book, CancellationToken ct)
    {
        var entries = new List<BookPageIndexEntry>();

        await Task.Run(() =>
        {
            var doc = BookFormatParser.LoadFormattedDocument(book.FilePath);
            var tocByPage = BuildPageHeadingMap(doc.Toc);

            for (int i = 0; i < doc.Chapters.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                int pageNumber = i + 1;
                var chapter = doc.Chapters[i];

                string rawText = chapter.PlainText;
                if (string.IsNullOrWhiteSpace(rawText))
                    continue;

                string cleaned = FtsQueryBuilder.NormalizeWhitespaceForIndex(rawText);
                if (cleaned.Length < 3)
                    continue;

                string? heading = !string.IsNullOrWhiteSpace(chapter.Title)
                    ? chapter.Title.Trim()
                    : (tocByPage.TryGetValue(pageNumber, out string? t) ? t : null);

                if (heading != null && heading.Length > 55)
                    heading = heading[..52].TrimEnd() + "...";

                string label = !string.IsNullOrWhiteSpace(heading) &&
                               !heading.StartsWith("Сторінка", StringComparison.OrdinalIgnoreCase) &&
                               !heading.StartsWith("Стор.", StringComparison.OrdinalIgnoreCase)
                    ? $"{heading} • Стор. {pageNumber}"
                    : $"Стор. {pageNumber}";

                foreach (string chunk in SplitIntoBoundedChunks(cleaned, maxChunkChars: 2500))
                {
                    entries.Add(new BookPageIndexEntry(pageNumber, label, chunk));
                }
            }
        }, ct);

        await _database.ReplaceBookPagesIndexAsync(book.Id, entries, isDeepIndexed: true, needsOcr: false, ct);
        return entries.Count;
    }

    private async Task<int> IndexDjvuBookFastOrScheduleOcrAsync(BookRecord book, CancellationToken ct)
    {
        var entries = new List<BookPageIndexEntry>();
        await Task.Run(() =>
        {
            var doc = BookFormatParser.LoadFormattedDocument(book.FilePath);
            for (int i = 0; i < doc.Chapters.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                int pageNumber = i + 1;
                string cleaned = FtsQueryBuilder.NormalizeWhitespaceForIndex(doc.Chapters[i].PlainText);
                // Ігноруємо службові плейсхолдери DJVU без реального тексту
                if (cleaned.Length < 25 || cleaned.Contains("DjVu-документ відкрито", StringComparison.OrdinalIgnoreCase))
                    continue;

                foreach (string chunk in SplitIntoBoundedChunks(cleaned, maxChunkChars: 2500))
                {
                    entries.Add(new BookPageIndexEntry(pageNumber, $"Стор. {pageNumber}", chunk));
                }
            }
        }, ct);

        if (entries.Count == 0)
        {
            // Відправляємо в Idle Queue для фонового Windows OCR
            await _database.ReplaceBookPagesIndexAsync(book.Id, [], isDeepIndexed: false, needsOcr: true, ct);
            return 0;
        }

        await _database.ReplaceBookPagesIndexAsync(book.Id, entries, isDeepIndexed: true, needsOcr: false, ct);
        return entries.Count;
    }

    /// <summary>
    /// Фонове розпізнавання сканованих PDF/DJVU без текстового шару через нативний Windows OCR
    /// виключно в режимі простою з лімітом не більше 1 сторінки на 300 мс.
    /// </summary>
    private async Task ProcessSingleScannedBookIdleOcrAsync(BookRecord book, CancellationToken ct)
    {
        if (!File.Exists(book.FilePath))
        {
            await _database.MarkBookNeedsOcrForIndexAsync(book.Id, false);
            return;
        }

        string ext = Path.GetExtension(book.FilePath).ToLowerInvariant();
        if (ext != ".pdf")
        {
            // Для форматів без підтримки швидкого растрового OCR знімаємо прапорець, щоб не зациклювати чергу
            await _database.ReplaceBookPagesIndexAsync(book.Id, [], isDeepIndexed: true, needsOcr: false, ct);
            return;
        }

        var entries = new List<BookPageIndexEntry>();
        try
        {
            using var session = new PdfDocumentSession(book.FilePath);
            // Для фонової індексації сканів обмежуємо до перших 60 сторінок за сесію, щоб не перегрівати CPU
            int pagesToOcr = Math.Min(session.PageCount, 60);

            for (int pageNum = 1; pageNum <= pagesToOcr; pageNum++)
            {
                ct.ThrowIfCancellationRequested();
                await WaitWhileUserTaskActiveAsync(ct);

                var buf = session.RenderPageBgra(pageNum, zoom: 1.25, maxWidthPx: 1100, backgroundArgb: 0xFFFFFFFFu, smartThemeFilter: false, isDarkTheme: false);
                if (buf.Pixels.Length > 0)
                {
                    var ocrRes = await WindowsOcrService.Instance.RecognizeAsync(buf.Pixels, buf.Width, buf.Height, preferredLanguageTag: null);
                    if (ocrRes.Success && !string.IsNullOrWhiteSpace(ocrRes.Text))
                    {
                        string cleaned = FtsQueryBuilder.NormalizeWhitespaceForIndex(ocrRes.Text);
                        if (cleaned.Length >= 5)
                        {
                            entries.Add(new BookPageIndexEntry(pageNum, $"Стор. {pageNum} (OCR)", cleaned));
                        }
                    }
                }

                // Суворий ліміт згідно з ТЗ: не більше 1 сторінки на 300 мс у режимі простою
                await Task.Delay(320, ct);
            }

            await _database.ReplaceBookPagesIndexAsync(book.Id, entries, isDeepIndexed: true, needsOcr: false, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            DevObservabilityEngine.Instance.InterceptException(ex, nameof(ProcessSingleScannedBookIdleOcrAsync), book.FilePath, true);
            await _database.MarkBookNeedsOcrForIndexAsync(book.Id, false);
        }
    }

    private static Dictionary<int, string> BuildPageHeadingMap(IReadOnlyList<TocItem>? toc)
    {
        var map = new Dictionary<int, string>();
        if (toc == null || toc.Count == 0)
            return map;

        void Traverse(IEnumerable<TocItem> items)
        {
            foreach (var item in items)
            {
                if (item.PageNumber > 0 && !string.IsNullOrWhiteSpace(item.Title) && !map.ContainsKey(item.PageNumber))
                {
                    map[item.PageNumber] = item.Title.Trim();
                }
                if (item.Children is { Count: > 0 })
                {
                    Traverse(item.Children);
                }
            }
        }

        Traverse(toc);
        return map;
    }

    private static IEnumerable<string> SplitIntoBoundedChunks(string text, int maxChunkChars = 2500)
    {
        if (string.IsNullOrWhiteSpace(text))
            yield break;

        if (text.Length <= maxChunkChars)
        {
            yield return text;
            yield break;
        }

        int pos = 0;
        while (pos < text.Length)
        {
            int len = Math.Min(maxChunkChars, text.Length - pos);
            if (pos + len < text.Length)
            {
                int lastPeriod = text.LastIndexOfAny(['.', '!', '?', '\n'], pos + len - 1, Math.Min(len, 450));
                if (lastPeriod > pos + (maxChunkChars / 2))
                {
                    len = lastPeriod - pos + 1;
                }
                else
                {
                    int lastSpace = text.LastIndexOf(' ', pos + len - 1, Math.Min(len, 250));
                    if (lastSpace > pos + (maxChunkChars / 2))
                    {
                        len = lastSpace - pos + 1;
                    }
                }
            }

            string slice = text.Substring(pos, len).Trim();
            if (!string.IsNullOrWhiteSpace(slice))
            {
                yield return slice;
            }
            pos += len;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        try
        {
            _cts.Cancel();
            _queue.Writer.TryComplete();
        }
        catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Debug(logEx, "BackgroundTextIndexWorker fallback."); }
        _cts.Dispose();
    }
}
