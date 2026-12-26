using System.Diagnostics;
using System.Text.RegularExpressions;
using BookHub.Core.Ai;
using BookHub.Core.Data;
using BookHub.Core.Models;

namespace BookHub.Core.Search;

/// <summary>
/// Сервіс глобального повнотекстового (FTS5 < 50 мс) та гібридного ШІ-пошуку (Qwen2.5-Coder-1.5B) по всій бібліотеці.
/// </summary>
public sealed class GlobalSearchService
{
    private readonly LibraryDatabase _database;
    private readonly ILocalAiInferenceService _aiService;

    public GlobalSearchService(LibraryDatabase database, ILocalAiInferenceService aiService)
    {
        _database = database;
        _aiService = aiService;
    }

    /// <summary>
    /// Режим 1: Класичний миттєвий FTS5-пошук (< 50 мс) з морфологічним префіксингом та BM25-ранжуванням.
    /// </summary>
    public async Task<GlobalSearchResponse> SearchFtsAsync(
        string rawQuery,
        IReadOnlyList<BookRecord> libraryBooks,
        GlobalSearchFilterOptions? filters = null,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        LocalAiInferenceService.PreemptBackgroundAiForUserTask(3500);

        string ftsQuery = FtsQueryBuilder.BuildFtsMatchQuery(rawQuery);
        string highlightTerms = FtsQueryBuilder.ExtractHighlightTerms(rawQuery);

        var response = new GlobalSearchResponse
        {
            OriginalQuery = rawQuery?.Trim() ?? string.Empty,
            ExecutedFtsQuery = ftsQuery,
            HighlightTerms = highlightTerms
        };

        if (string.IsNullOrWhiteSpace(ftsQuery))
        {
            sw.Stop();
            response.ElapsedMilliseconds = sw.ElapsedMilliseconds;
            return response;
        }

        var booksById = FilterLibraryBooks(libraryBooks, filters).ToDictionary(b => b.Id);
        if (booksById.Count == 0)
        {
            sw.Stop();
            response.ElapsedMilliseconds = sw.ElapsedMilliseconds;
            return response;
        }

        var rawHits = await _database.SearchBookPagesFtsRawAsync(ftsQuery, limit: 60, ct);
        PopulateSearchResponseFromHits(response, rawHits, booksById, highlightTerms);

        sw.Stop();
        response.ElapsedMilliseconds = sw.ElapsedMilliseconds;
        return response;
    }

    /// <summary>
    /// Режим 2: Гібридний ШІ-пошук (Hybrid AI Search на базі Qwen2.5-Coder-1.5B):
    /// Етап А — семантичне та крос-мовне розширення запиту (UA/EN/PL) -> FTS5 OR-запит.
    /// Етап Б — семантичне переранжування топ-15 сніпетів за шкалою [0..10].
    /// </summary>
    public async Task<GlobalSearchResponse> SearchHybridAiAsync(
        string rawQuery,
        IReadOnlyList<BookRecord> libraryBooks,
        GlobalSearchFilterOptions? filters = null,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        using var _ = LocalAiInferenceService.BeginUserPriorityScope();

        var booksById = FilterLibraryBooks(libraryBooks, filters).ToDictionary(b => b.Id);
        if (string.IsNullOrWhiteSpace(rawQuery) || booksById.Count == 0)
        {
            sw.Stop();
            return new GlobalSearchResponse
            {
                OriginalQuery = rawQuery?.Trim() ?? string.Empty,
                ElapsedMilliseconds = sw.ElapsedMilliseconds
            };
        }

        // Етап А: Розширення запиту синонімами та перекладами UA/EN/PL (лише для запитів >= 3 символів)
        List<string> expandedTerms = [];
        string cleanTrim = rawQuery.Trim();
        if (cleanTrim.Length >= 3)
        {
            var expandRes = await _aiService.ExpandQueryWithAiAsync(cleanTrim, ct);
            if (expandRes.IsSuccess && expandRes.Value is { Count: > 0 })
            {
                expandedTerms = expandRes.Value;
            }
        }

        string ftsQuery = FtsQueryBuilder.BuildHybridExpandedFtsQuery(rawQuery, expandedTerms);
        string highlightTerms = FtsQueryBuilder.ExtractHighlightTerms(rawQuery, expandedTerms);

        var response = new GlobalSearchResponse
        {
            OriginalQuery = cleanTrim,
            ExecutedFtsQuery = ftsQuery,
            HighlightTerms = highlightTerms,
            AiExpandedTermsDisplay = expandedTerms.Count > 0
                ? string.Join(" • ", expandedTerms)
                : null
        };

        var rawHits = await _database.SearchBookPagesFtsRawAsync(ftsQuery, limit: 60, ct);
        PopulateSearchResponseFromHits(response, rawHits, booksById, highlightTerms);

        // Етап Б: Семантичне переранжування топ-10 сніпетів через Qwen2.5-Coder-1.5B (лише для запитів >= 3 символів)
        if (cleanTrim.Length >= 3 && response.FlatMatches.Count > 1)
        {
            var top15 = response.FlatMatches.Take(10).ToList();
            var snippetInputs = top15
                .Select(m => $"{m.BookTitle} ({m.PageBadgeText}): {m.SnippetText.Replace("【", "").Replace("】", "")}")
                .ToList();

            var rerankRes = await _aiService.RerankSnippetsWithAiAsync(rawQuery, snippetInputs, ct);
            if (rerankRes.IsSuccess && rerankRes.Value is { Count: > 0 })
            {
                foreach (var kv in rerankRes.Value)
                {
                    if (kv.Key >= 0 && kv.Key < top15.Count)
                    {
                        top15[kv.Key].AiRelevanceScore = kv.Value;
                    }
                }

                // Пересортовуємо сніпети всередині кожної книги та самі групи книг за семантичною оцінкою ШІ
                foreach (var group in response.BookGroups)
                {
                    group.AllSnippets.Sort((a, b) =>
                    {
                        int scoreCmp = Nullable.Compare(b.AiRelevanceScore, a.AiRelevanceScore);
                        return scoreCmp != 0 ? scoreCmp : a.Bm25Rank.CompareTo(b.Bm25Rank);
                    });
                    group.BestAiScore = group.AllSnippets.Max(s => s.AiRelevanceScore);
                    group.RebuildDisplayedSnippets();
                }

                response.BookGroups.Sort((a, b) =>
                {
                    int scoreCmp = Nullable.Compare(b.BestAiScore, a.BestAiScore);
                    return scoreCmp != 0 ? scoreCmp : a.BestBm25Rank.CompareTo(b.BestBm25Rank);
                });

                response.FlatMatches.Sort((a, b) =>
                {
                    int scoreCmp = Nullable.Compare(b.AiRelevanceScore, a.AiRelevanceScore);
                    return scoreCmp != 0 ? scoreCmp : a.Bm25Rank.CompareTo(b.Bm25Rank);
                });
            }
        }

        sw.Stop();
        response.ElapsedMilliseconds = sw.ElapsedMilliseconds;
        return response;
    }

    /// <summary>
    /// Етап В: Локальний RAG-синтез зведеної довідки (3–5 речень) за топ-5 знайденими фрагментами
    /// із захистом від галюцинацій (перевірка реальної присутності цитованих книг та сторінок у топ-5).
    /// </summary>
    public async Task<RagSynthesisResult> SynthesizeRagAnswerAsync(
        string userQuery,
        IReadOnlyList<GlobalSearchSnippetMatch> matches,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        if (matches == null || matches.Count == 0)
        {
            return new RagSynthesisResult
            {
                IsSuccess = false,
                SummaryText = "Немає знайдених фрагментів для генерації зведеної відповіді."
            };
        }

        var top5 = matches.Take(5).ToList();
        var sourcesInput = top5
            .Select(m => (m.BookTitle, m.LocationIndex, m.SnippetText))
            .ToList();

        var aiRes = await _aiService.SynthesizeRagAnswerWithAiAsync(userQuery, sourcesInput, ct);
        sw.Stop();

        var verifiedCitations = top5
            .Select(m => new RagCitationItem(
                m.BookId,
                m.BookTitle,
                m.BookAuthor,
                m.BookFilePath,
                m.LocationIndex,
                m.PageBadgeText,
                m.HighlightTerms))
            .GroupBy(c => (c.BookId, c.PageNumber))
            .Select(g => g.First())
            .ToList();

        if (!aiRes.IsSuccess || string.IsNullOrWhiteSpace(aiRes.Value))
        {
            // Евристичний fallback-синтез, якщо модель ШІ не завантажена або недоступна
            var fallbackSb = new System.Text.StringBuilder();
            fallbackSb.AppendLine("Зведена вибірка за найрелевантнішими фрагментами бібліотеки:");
            foreach (var m in top5.Take(3))
            {
                string clean = m.SnippetText.Replace("【", "").Replace("】", "").Trim();
                fallbackSb.AppendLine($"• {clean} [{m.BookTitle}, Стор. {m.LocationIndex}]");
            }

            return new RagSynthesisResult
            {
                IsSuccess = true,
                SummaryText = fallbackSb.ToString().Trim(),
                VerifiedCitations = verifiedCitations,
                ElapsedMilliseconds = sw.ElapsedMilliseconds
            };
        }

        string sanitizedSummary = VerifyAndSanitizeCitations(aiRes.Value, top5);
        return new RagSynthesisResult
        {
            IsSuccess = true,
            SummaryText = sanitizedSummary,
            VerifiedCitations = verifiedCitations,
            ElapsedMilliseconds = sw.ElapsedMilliseconds
        };
    }

    /// <summary>
    /// Захист від галюцинацій: перевіряє цитати [...] у згенерованій відповіді ШІ на відповідність реальному списку топ-5 джерел.
    /// Якщо модель вигадала неіснуючу сторінку чи книгу, підміняє її на найближче реальне джерело з топ-5 або видаляє фейкове посилання.
    /// </summary>
    private static string VerifyAndSanitizeCitations(string rawSummary, IReadOnlyList<GlobalSearchSnippetMatch> allowedTop5)
    {
        if (string.IsNullOrWhiteSpace(rawSummary) || allowedTop5.Count == 0)
            return rawSummary;

        return Regex.Replace(rawSummary, @"\[([^\[\]]+)\]", match =>
        {
            string inside = match.Groups[1].Value.Trim();
            foreach (var src in allowedTop5)
            {
                bool titleMatch = inside.Contains(src.BookTitle, StringComparison.OrdinalIgnoreCase) ||
                                  (src.BookTitle.Length >= 8 && inside.Contains(src.BookTitle[..8], StringComparison.OrdinalIgnoreCase));
                bool pageMatch = inside.Contains(src.LocationIndex.ToString(), StringComparison.Ordinal);

                if (titleMatch && pageMatch)
                {
                    return $"[{src.BookTitle}, Стор. {src.LocationIndex}]";
                }
                if (titleMatch)
                {
                    // Виправляємо галюцинований номер сторінки на реальний із знайденого сніпета цієї книги
                    return $"[{src.BookTitle}, Стор. {src.LocationIndex}]";
                }
            }

            // Якщо в дужках вказано лише номер сторінки, який є в топ-5
            foreach (var src in allowedTop5)
            {
                if (inside.Contains($"Стор. {src.LocationIndex}", StringComparison.OrdinalIgnoreCase) ||
                    inside.Contains($"p. {src.LocationIndex}", StringComparison.OrdinalIgnoreCase) ||
                    inside.Equals(src.LocationIndex.ToString(), StringComparison.Ordinal))
                {
                    return $"[{src.BookTitle}, Стор. {src.LocationIndex}]";
                }
            }

            // Відсікаємо непідтверджену галюциновану цитату
            return string.Empty;
        }).Trim();
    }

    private static void PopulateSearchResponseFromHits(
        GlobalSearchResponse response,
        IReadOnlyList<LibraryDatabase.RawBookPageFtsHit> rawHits,
        Dictionary<long, BookRecord> booksById,
        string highlightTerms)
    {
        var groupsByBookId = new Dictionary<long, GlobalSearchBookGroup>();

        foreach (var hit in rawHits)
        {
            if (!booksById.TryGetValue(hit.BookId, out var book))
                continue;

            string formattedSnippet = FormatOneTwoSentenceSnippet(hit.Snippet);
            if (string.IsNullOrWhiteSpace(formattedSnippet))
                continue;

            int pageNum = Math.Max(1, hit.LocationIndex);
            string label = string.IsNullOrWhiteSpace(hit.LocationLabel)
                ? $"Стор. {pageNum}"
                : hit.LocationLabel.Trim();

            var matchItem = new GlobalSearchSnippetMatch
            {
                BookId = book.Id,
                BookTitle = book.Title,
                BookAuthor = string.IsNullOrWhiteSpace(book.Author) ? "Невідомий автор" : book.Author,
                BookFilePath = book.FilePath,
                BookExtension = book.Extension,
                BookCoverPath = book.CoverPath,
                LocationIndex = pageNum,
                LocationLabel = label,
                SnippetText = formattedSnippet,
                Bm25Rank = hit.Rank,
                HighlightTerms = highlightTerms
            };

            response.FlatMatches.Add(matchItem);

            if (!groupsByBookId.TryGetValue(book.Id, out var group))
            {
                group = new GlobalSearchBookGroup
                {
                    Book = book,
                    BestBm25Rank = hit.Rank
                };
                groupsByBookId[book.Id] = group;
                response.BookGroups.Add(group);
            }

            group.TotalMatchesInBook++;
            if (hit.Rank < group.BestBm25Rank)
            {
                group.BestBm25Rank = hit.Rank;
            }
            group.AllSnippets.Add(matchItem);
        }

        foreach (var g in response.BookGroups)
        {
            g.RebuildDisplayedSnippets();
        }

        response.TotalMatchesCount = response.FlatMatches.Count;
        response.MatchedBooksCount = response.BookGroups.Count;
    }

    private static IEnumerable<BookRecord> FilterLibraryBooks(
        IReadOnlyList<BookRecord> books,
        GlobalSearchFilterOptions? filters)
    {
        IEnumerable<BookRecord> query = books.Where(b => !b.IsIgnored);
        if (filters == null)
            return query;

        if (filters.SectionId.HasValue && filters.SectionId.Value > 0)
            query = query.Where(b => b.SectionId == filters.SectionId.Value);

        if (filters.CategoryId.HasValue && filters.CategoryId.Value > 0)
            query = query.Where(b => b.CategoryId == filters.CategoryId.Value);

        if (filters.ShelfId.HasValue && filters.ShelfId.Value > 0)
            query = query.Where(b => b.ShelfId == filters.ShelfId.Value);

        if (!string.IsNullOrWhiteSpace(filters.FormatExtension) &&
            !filters.FormatExtension.Equals("Усі формати", StringComparison.OrdinalIgnoreCase) &&
            !filters.FormatExtension.Equals("All", StringComparison.OrdinalIgnoreCase))
        {
            string ext = filters.FormatExtension.StartsWith('.')
                ? filters.FormatExtension
                : "." + filters.FormatExtension;
            query = query.Where(b => b.Extension.Equals(ext, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(filters.Language) &&
            !filters.Language.Equals("Усі мови", StringComparison.OrdinalIgnoreCase) &&
            !filters.Language.Equals("All", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(b => string.Equals(b.Language, filters.Language, StringComparison.OrdinalIgnoreCase));
        }

        return query;
    }

    private static string FormatOneTwoSentenceSnippet(string? rawSnippet)
    {
        if (string.IsNullOrWhiteSpace(rawSnippet))
            return string.Empty;

        string cleaned = Regex.Replace(rawSnippet, @"\s+", " ").Trim();
        // Об'єднуємо сусідні маркери 【слово1】 【слово2】 у зручні блоки або залишаємо чіткі межі
        cleaned = cleaned.Replace("】【", " ");
        return cleaned;
    }
}
