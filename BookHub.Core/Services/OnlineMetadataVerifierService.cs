using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BookHub.Core.Ai;
using BookHub.Core.Models;
using BookHub.Core.Parsers;
using BookHub.Core.Pdf;
using BookHub.Core.Plugins;
using BookHub.Core.Plugins.BuiltIn;
using BookHub.Core.Reliability;

namespace BookHub.Core.Services;

/// <summary>
/// Повний результат мережевої верифікації книги із кандидатами, обраним виданням та оцінкою впевненості.
/// </summary>
public sealed class OnlineMetadataVerificationReport
{
    public List<OnlineMetadataCandidate> Candidates { get; set; } = [];
    public int RecommendedIndex { get; set; }
    public string DisambiguationSummary { get; set; } = string.Empty;
    public bool UsedAiDisambiguation { get; set; }
    public string ExtractedFrontmatterPreview { get; set; } = string.Empty;

    public OnlineMetadataCandidate? RecommendedCandidate =>
        Candidates.Count > 0 && RecommendedIndex >= 0 && RecommendedIndex < Candidates.Count
            ? Candidates[RecommendedIndex]
            : Candidates.FirstOrDefault();
}

/// <summary>
/// Конвеєр мережевої верифікації метаданих (Етап 3):
/// Крок А: Витягнення ISBN/DOI та перших 350–400 слів титульної сторінки з локального файлу.
/// Крок Б: Пошук кандидатів через усі активні плагіни IMetadataSourcePlugin (OpenLibrary, Google Books, CrossRef).
/// Крок В: Точковий семантичний арбітраж між знайденими виданнями та титульною сторінкою через Qwen2.5-Coder-1.5B.
/// </summary>
public sealed class OnlineMetadataVerifierService
{
    public static OnlineMetadataVerifierService Shared { get; } = new();

    public async Task<OperationResult<OnlineMetadataVerificationReport>> VerifyBookOnlineAsync(
        BookRecord book,
        Action<string>? onStatus = null,
        CancellationToken ct = default)
    {
        if (book == null)
            return OperationResult<OnlineMetadataVerificationReport>.Failure("Книгу не обрано.");

        var activePlugins = PluginManagerService.Shared.GetActiveMetadataPlugins();
        if (activePlugins.Count == 0)
        {
            return OperationResult<OnlineMetadataVerificationReport>.Failure(
                "Немає активних плагінів джерел метаданих (IMetadataSourcePlugin). Увімкніть плагін у Налаштуваннях -> Плагіни.");
        }

        onStatus?.Invoke("Видобування титульної сторінки та ISBN/DOI з файлу книги...");
        string frontmatter = await Task.Run(() => ExtractFrontmatterTextSafe(book.FilePath, maxWords: 420), ct);
        var pageExtracted = BookPageMetadataExtractor.Extract(frontmatter);

        string? isbn = !string.IsNullOrWhiteSpace(book.Isbn) ? book.Isbn : pageExtracted.Isbn;
        string? doi = !string.IsNullOrWhiteSpace(book.Doi) ? book.Doi : pageExtracted.Doi;
        string? title = !string.IsNullOrWhiteSpace(book.Title) && !IsRawFileNameTitle(book.Title, book.FilePath)
            ? book.Title
            : (!string.IsNullOrWhiteSpace(pageExtracted.Title) ? pageExtracted.Title : book.Title);

        string? author = !string.IsNullOrWhiteSpace(book.Author) && !book.Author.Contains("Невідомий", StringComparison.OrdinalIgnoreCase)
            ? book.Author
            : pageExtracted.Author;

        int? year = book.PublishYear ?? pageExtracted.Year;

        var query = new MetadataLookupQuery
        {
            Isbn = isbn,
            Doi = doi,
            Title = title,
            Author = author,
            Year = year,
            FileName = Path.GetFileName(book.FilePath),
            MaxResults = 5
        };

        var allCandidates = new List<OnlineMetadataCandidate>();
        foreach (var plugin in activePlugins)
        {
            ct.ThrowIfCancellationRequested();
            onStatus?.Invoke($"Запит до реєстру «{plugin.Name}»...");
            var res = await plugin.SearchMetadataAsync(query, ct);
            if (res.IsSuccess && res.Value != null)
            {
                allCandidates.AddRange(res.Value);
            }
        }

        if (allCandidates.Count == 0)
        {
            return OperationResult<OnlineMetadataVerificationReport>.Failure(
                "У відкритих бібліографічних реєстрах (Open Library, Google Books, CrossRef) не знайдено збігів для цієї книги.");
        }

        // Якщо маємо декілька кандидатів — виконуємо точковий семантичний арбітраж через Qwen2.5-Coder-1.5B
        int bestIdx = 0;
        bool usedAi = false;
        string summary = allCandidates[0].MatchReason;

        var ai = LocalAiInferenceService.Shared;
        if (allCandidates.Count > 1 && ai.GetStatus().IsModelPresent)
        {
            onStatus?.Invoke("Локальний ШІ Qwen2.5-Coder-1.5B порівнює знайдені видання з титульною сторінкою...");
            var aiDisambig = await ai.DisambiguateOnlineMetadataAsync(book.FilePath, frontmatter, allCandidates, ct);
            if (aiDisambig.IsSuccess && aiDisambig.Value != null &&
                aiDisambig.Value.BestCandidateIndex >= 0 &&
                aiDisambig.Value.BestCandidateIndex < allCandidates.Count)
            {
                bestIdx = aiDisambig.Value.BestCandidateIndex;
                usedAi = true;
                var chosen = allCandidates[bestIdx];
                if (aiDisambig.Value.Confidence > 0.1)
                {
                    chosen.Confidence = Math.Clamp(Math.Max(chosen.Confidence, aiDisambig.Value.Confidence), 0.35, 0.99);
                }
                if (!string.IsNullOrWhiteSpace(aiDisambig.Value.MatchReason))
                {
                    chosen.MatchReason = aiDisambig.Value.MatchReason;
                    summary = $"🤖 ШІ Qwen2.5-Coder: {aiDisambig.Value.MatchReason}";
                }
            }
        }

        if (!usedAi)
        {
            // Евристичний вибір найкращого кандидата з урахуванням збігу видавництва, року та ISBN із титулкою
            for (int i = 0; i < allCandidates.Count; i++)
            {
                var c = allCandidates[i];
                double bonus = 0;
                if (!string.IsNullOrWhiteSpace(isbn) &&
                    string.Equals(OpenLibraryGoogleBooksMetadataPlugin.CleanIsbn(c.Isbn), OpenLibraryGoogleBooksMetadataPlugin.CleanIsbn(isbn), StringComparison.OrdinalIgnoreCase))
                {
                    bonus += 0.15;
                }
                if (year.HasValue && c.PublishYear == year)
                {
                    bonus += 0.08;
                }
                if (!string.IsNullOrWhiteSpace(pageExtracted.Publisher) &&
                    !string.IsNullOrWhiteSpace(c.Publisher) &&
                    OpenLibraryGoogleBooksMetadataPlugin.ComputeTokenOverlap(pageExtracted.Publisher, c.Publisher) > 0.4)
                {
                    bonus += 0.08;
                }
                c.Confidence = Math.Clamp(Math.Round(c.Confidence + bonus, 2), 0.25, 0.98);
            }

            allCandidates = allCandidates.OrderByDescending(x => x.Confidence).ToList();
            bestIdx = 0;
            summary = allCandidates[0].MatchReason;
        }

        return OperationResult<OnlineMetadataVerificationReport>.Success(new OnlineMetadataVerificationReport
        {
            Candidates = allCandidates,
            RecommendedIndex = bestIdx,
            DisambiguationSummary = summary,
            UsedAiDisambiguation = usedAi,
            ExtractedFrontmatterPreview = frontmatter
        });
    }

    private static bool IsRawFileNameTitle(string title, string filePath)
    {
        if (string.IsNullOrWhiteSpace(title)) return true;
        string fn = Path.GetFileNameWithoutExtension(filePath);
        return string.Equals(title.Trim(), fn.Trim(), StringComparison.OrdinalIgnoreCase) ||
               title.Contains('_') ||
               title.Length < 4;
    }

    public static string ExtractFrontmatterTextSafe(string filePath, int maxWords = 400)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return string.Empty;

        try
        {
            string ext = Path.GetExtension(filePath).ToLowerInvariant();
            string full = string.Empty;

            if (ext == ".pdf")
            {
                using var session = new PdfDocumentSession(filePath);
                var sb = new StringBuilder();
                int pagesToRead = Math.Min(4, session.PageCount);
                for (int p = 1; p <= pagesToRead; p++)
                {
                    string pageText = session.ExtractPageText(p);
                    if (!string.IsNullOrWhiteSpace(pageText))
                    {
                        sb.AppendLine(pageText.Trim());
                    }
                }
                full = sb.ToString().Trim();
            }
            else
            {
                full = BookFormatParser.ExtractTextForFtsIndex(filePath, enableOcrHeuristic: false) ?? string.Empty;
            }

            if (string.IsNullOrWhiteSpace(full))
                return string.Empty;

            var words = full.Split([' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (words.Length <= maxWords)
                return full;

            return string.Join(" ", words.Take(maxWords));
        }
        catch (Exception logEx)
        {
            BookHub.Core.Reliability.AppLogger.Debug(logEx, "OnlineMetadataVerifierService.cs catch fallback.");
            return string.Empty;
        }
    }
}
