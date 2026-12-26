using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using BookHub.Core.Reliability;

namespace BookHub.Core.Plugins.BuiltIn;

/// <summary>
/// Еталонний плагін джерела метаданих (IMetadataSourcePlugin), який здійснює пошук у відкритих реєстрах:
/// 1) Open Library API (ISBN та Назва+Автор),
/// 2) Google Books API (ISBN та Назва+Автор),
/// 3) CrossRef API (DOI для наукових статей та монографій).
/// </summary>
public sealed class OpenLibraryGoogleBooksMetadataPlugin : IMetadataSourcePlugin
{
    private static readonly HttpClient SharedHttpClient = CreateHttpClient();

    private IPluginHostContext? _context;

    public string Id => "bookhub.metadata.online-registries";
    public string Name => "OpenLibrary, Google Books & CrossRef Verifier";
    public string Version => "1.2.0";
    public string Author => "ReaderHub Core Team";
    public string Description => "Верифікація бібліографічних даних книги (Назва, Автор, Рік, Видавництво, ISBN, Опис) через відкриті реєстри OpenLibrary, Google Books та CrossRef.";

    public IReadOnlyList<string> SupportedSources { get; } = ["OpenLibrary", "GoogleBooks", "CrossRef"];

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(7)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ReaderHub/2.0 (Desktop E-Book Catalog; +https://github.com/readerhub)");
        return client;
    }

    public Task InitializeAsync(IPluginHostContext context, CancellationToken ct = default)
    {
        _context = context;
        _context.LogInfo(Id, "Плагін мережевої верифікації метаданих успішно ініціалізовано.");
        return Task.CompletedTask;
    }

    public async Task<OperationResult<IReadOnlyList<OnlineMetadataCandidate>>> SearchMetadataAsync(
        MetadataLookupQuery query,
        CancellationToken ct = default)
    {
        if (query == null)
            return OperationResult<IReadOnlyList<OnlineMetadataCandidate>>.Failure("Запит порожній.");

        var candidates = new List<OnlineMetadataCandidate>();
        string? cleanIsbn = CleanIsbn(query.Isbn);
        string? cleanDoi = CleanDoi(query.Doi);

        try
        {
            var tasks = new List<Task<List<OnlineMetadataCandidate>>>();

            // Крок А: Точний пошук за ISBN або DOI
            if (!string.IsNullOrWhiteSpace(cleanIsbn))
            {
                tasks.Add(QueryGoogleBooksByIsbnAsync(cleanIsbn!, ct));
                tasks.Add(QueryOpenLibraryByIsbnAsync(cleanIsbn!, ct));
            }

            if (!string.IsNullOrWhiteSpace(cleanDoi))
            {
                tasks.Add(QueryCrossRefByDoiAsync(cleanDoi!, ct));
            }

            if (tasks.Count > 0)
            {
                var exactResults = await Task.WhenAll(tasks);
                foreach (var list in exactResults)
                {
                    candidates.AddRange(list);
                }
            }

            // Крок Б: Якщо за ISBN нічого не знайдено або ISBN відсутній — пошук за [Назва] + [Автор]
            if (candidates.Count < 2 && !string.IsNullOrWhiteSpace(query.Title))
            {
                string searchTitle = CleanSearchQuery(query.Title);
                string? searchAuthor = CleanSearchQuery(query.Author);

                if (!string.IsNullOrWhiteSpace(searchTitle))
                {
                    var fallbackTasks = new[]
                    {
                        QueryGoogleBooksByTitleAuthorAsync(searchTitle, searchAuthor, query.MaxResults, ct),
                        QueryOpenLibraryByTitleAuthorAsync(searchTitle, searchAuthor, query.MaxResults, ct)
                    };

                    var fallbackResults = await Task.WhenAll(fallbackTasks);
                    foreach (var list in fallbackResults)
                    {
                        candidates.AddRange(list);
                    }
                }
            }

            // Дедуплікація та базове ранжування кандидатів
            var deduplicated = DeduplicateAndScoreCandidates(candidates, query, cleanIsbn);
            return OperationResult<IReadOnlyList<OnlineMetadataCandidate>>.Success(deduplicated);
        }
        catch (OperationCanceledException)
        {
            return OperationResult<IReadOnlyList<OnlineMetadataCandidate>>.Failure("Пошук у мережі скасовано за таймаутом.");
        }
        catch (Exception ex)
        {
            _context?.LogError(Id, "Помилка під час запиту до відкритих бібліографічних API", ex);
            return OperationResult<IReadOnlyList<OnlineMetadataCandidate>>.Failure($"Помилка мережевого запиту: {ex.Message}");
        }
    }

    private static async Task<List<OnlineMetadataCandidate>> QueryGoogleBooksByIsbnAsync(string isbn, CancellationToken ct)
    {
        string url = $"https://www.googleapis.com/books/v1/volumes?q=isbn:{Uri.EscapeDataString(isbn)}&maxResults=4";
        return await FetchGoogleBooksAsync(url, isExactIsbn: true, ct);
    }

    private static async Task<List<OnlineMetadataCandidate>> QueryGoogleBooksByTitleAuthorAsync(
        string title,
        string? author,
        int maxResults,
        CancellationToken ct)
    {
        string q = $"intitle:{title}";
        if (!string.IsNullOrWhiteSpace(author) &&
            !author.Contains("Невідомий", StringComparison.OrdinalIgnoreCase) &&
            !author.Contains("Unknown", StringComparison.OrdinalIgnoreCase))
        {
            q += $"+inauthor:{author}";
        }

        string url = $"https://www.googleapis.com/books/v1/volumes?q={Uri.EscapeDataString(q)}&maxResults={Math.Clamp(maxResults, 2, 6)}";
        return await FetchGoogleBooksAsync(url, isExactIsbn: false, ct);
    }

    private static async Task<List<OnlineMetadataCandidate>> FetchGoogleBooksAsync(string url, bool isExactIsbn, CancellationToken ct)
    {
        var list = new List<OnlineMetadataCandidate>();
        try
        {
            using var resp = await SharedHttpClient.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode) return list;

            string json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
                return list;

            foreach (var item in items.EnumerateArray())
            {
                if (!item.TryGetProperty("volumeInfo", out var vol))
                    continue;

                string? title = GetString(vol, "title");
                string? subtitle = GetString(vol, "subtitle");
                if (string.IsNullOrWhiteSpace(title))
                    continue;

                string fullTitle = !string.IsNullOrWhiteSpace(subtitle) ? $"{title}: {subtitle}" : title!;

                var authors = new List<string>();
                if (vol.TryGetProperty("authors", out var authArr) && authArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var a in authArr.EnumerateArray())
                    {
                        if (a.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(a.GetString()))
                            authors.Add(a.GetString()!);
                    }
                }

                string? publisher = GetString(vol, "publisher");
                string? pubDate = GetString(vol, "publishedDate");
                int? year = ParseYear(pubDate);
                string? language = GetString(vol, "language");
                string? description = GetString(vol, "description");
                int? pageCount = vol.TryGetProperty("pageCount", out var pc) && pc.TryGetInt32(out int p) ? p : null;

                string? isbn13 = null;
                string? isbn10 = null;
                if (vol.TryGetProperty("industryIdentifiers", out var ids) && ids.ValueKind == JsonValueKind.Array)
                {
                    foreach (var idObj in ids.EnumerateArray())
                    {
                        string? type = GetString(idObj, "type");
                        string? val = GetString(idObj, "identifier");
                        if (type == "ISBN_13" && !string.IsNullOrWhiteSpace(val)) isbn13 = val;
                        else if (type == "ISBN_10" && !string.IsNullOrWhiteSpace(val)) isbn10 = val;
                    }
                }

                string? category = null;
                if (vol.TryGetProperty("categories", out var cats) && cats.ValueKind == JsonValueKind.Array)
                {
                    var firstCat = cats.EnumerateArray().FirstOrDefault();
                    if (firstCat.ValueKind == JsonValueKind.String)
                        category = firstCat.GetString();
                }

                string? coverUrl = null;
                if (vol.TryGetProperty("imageLinks", out var imgLinks) && imgLinks.ValueKind == JsonValueKind.Object)
                {
                    coverUrl = GetString(imgLinks, "thumbnail") ?? GetString(imgLinks, "smallThumbnail");
                    if (coverUrl != null && coverUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                        coverUrl = "https://" + coverUrl.Substring(7);
                }

                list.Add(new OnlineMetadataCandidate
                {
                    SourceId = "google-books",
                    SourceName = "Google Books",
                    Title = fullTitle,
                    Author = authors.Count > 0 ? string.Join(", ", authors) : "Невідомий автор",
                    Publisher = publisher,
                    PublishYear = year,
                    Isbn = isbn13 ?? isbn10,
                    Language = language,
                    CategoryOrSubject = category,
                    Description = TruncateDescription(description),
                    PageCount = pageCount,
                    CoverUrl = coverUrl,
                    InfoUrl = GetString(vol, "infoLink"),
                    Confidence = isExactIsbn ? 0.95 : 0.78,
                    MatchReason = isExactIsbn ? "Точний збіг за ISBN у Google Books" : "Збіг за назвою та автором у Google Books"
                });
            }
        }
        catch (Exception logEx)
        {
            BookHub.Core.Reliability.AppLogger.Debug(logEx, "OpenLibraryGoogleBooksMetadataPlugin.cs catch fallback.");
            // Помилки окремого провайдера не зупиняють інші провайдери
        }

        return list;
    }

    private static async Task<List<OnlineMetadataCandidate>> QueryOpenLibraryByIsbnAsync(string isbn, CancellationToken ct)
    {
        var list = new List<OnlineMetadataCandidate>();
        try
        {
            string bibKey = $"ISBN:{isbn}";
            string url = $"https://openlibrary.org/api/books?bibkeys={Uri.EscapeDataString(bibKey)}&format=json&jscmd=data";
            using var resp = await SharedHttpClient.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode) return list;

            string json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty(bibKey, out var bookObj) || bookObj.ValueKind != JsonValueKind.Object)
                return list;

            string? title = GetString(bookObj, "title");
            string? subtitle = GetString(bookObj, "subtitle");
            if (string.IsNullOrWhiteSpace(title))
                return list;

            string fullTitle = !string.IsNullOrWhiteSpace(subtitle) ? $"{title}: {subtitle}" : title!;

            var authors = new List<string>();
            if (bookObj.TryGetProperty("authors", out var authArr) && authArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in authArr.EnumerateArray())
                {
                    string? name = GetString(a, "name");
                    if (!string.IsNullOrWhiteSpace(name))
                        authors.Add(name!);
                }
            }

            string? publisher = null;
            if (bookObj.TryGetProperty("publishers", out var pubArr) && pubArr.ValueKind == JsonValueKind.Array)
            {
                var firstPub = pubArr.EnumerateArray().FirstOrDefault();
                if (firstPub.ValueKind == JsonValueKind.Object)
                    publisher = GetString(firstPub, "name");
            }

            int? year = ParseYear(GetString(bookObj, "publish_date"));
            int? pages = bookObj.TryGetProperty("number_of_pages", out var np) && np.TryGetInt32(out int p) ? p : null;

            string? subject = null;
            if (bookObj.TryGetProperty("subjects", out var subjArr) && subjArr.ValueKind == JsonValueKind.Array)
            {
                var subjs = subjArr.EnumerateArray()
                    .Select(s => s.ValueKind == JsonValueKind.Object ? GetString(s, "name") : null)
                    .Where(s => !string.IsNullOrWhiteSpace(s))
                    .Take(3);
                subject = string.Join(", ", subjs);
            }

            string? coverUrl = null;
            if (bookObj.TryGetProperty("cover", out var covObj) && covObj.ValueKind == JsonValueKind.Object)
            {
                coverUrl = GetString(covObj, "medium") ?? GetString(covObj, "large") ?? GetString(covObj, "small");
            }

            list.Add(new OnlineMetadataCandidate
            {
                SourceId = "openlibrary",
                SourceName = "Open Library",
                Title = fullTitle,
                Author = authors.Count > 0 ? string.Join(", ", authors) : "Невідомий автор",
                Publisher = publisher,
                PublishYear = year,
                Isbn = isbn,
                CategoryOrSubject = subject,
                PageCount = pages,
                CoverUrl = coverUrl,
                InfoUrl = GetString(bookObj, "url"),
                Confidence = 0.96,
                MatchReason = "Точний бібліографічний запис за ISBN у Open Library"
            });
        }
        catch (Exception logEx)
        {
            BookHub.Core.Reliability.AppLogger.Debug(logEx, "OpenLibraryGoogleBooksMetadataPlugin.cs catch fallback.");
        }

        return list;
    }

    private static async Task<List<OnlineMetadataCandidate>> QueryOpenLibraryByTitleAuthorAsync(
        string title,
        string? author,
        int maxResults,
        CancellationToken ct)
    {
        var list = new List<OnlineMetadataCandidate>();
        try
        {
            var sb = new System.Text.StringBuilder("https://openlibrary.org/search.json?title=");
            sb.Append(Uri.EscapeDataString(title));
            if (!string.IsNullOrWhiteSpace(author) &&
                !author.Contains("Невідомий", StringComparison.OrdinalIgnoreCase) &&
                !author.Contains("Unknown", StringComparison.OrdinalIgnoreCase))
            {
                sb.Append("&author=").Append(Uri.EscapeDataString(author));
            }
            sb.Append("&limit=").Append(Math.Clamp(maxResults, 2, 5));

            using var resp = await SharedHttpClient.GetAsync(sb.ToString(), ct);
            if (!resp.IsSuccessStatusCode) return list;

            string json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("docs", out var docs) || docs.ValueKind != JsonValueKind.Array)
                return list;

            foreach (var d in docs.EnumerateArray())
            {
                string? docTitle = GetString(d, "title");
                if (string.IsNullOrWhiteSpace(docTitle))
                    continue;

                var authors = ReadStringArray(d, "author_name");
                var publishers = ReadStringArray(d, "publisher");
                var isbns = ReadStringArray(d, "isbn");
                var langs = ReadStringArray(d, "language");
                int? firstYear = d.TryGetProperty("first_publish_year", out var fy) && fy.TryGetInt32(out int y) ? y : null;
                int? medianPages = d.TryGetProperty("number_of_pages_median", out var mp) && mp.TryGetInt32(out int p) ? p : null;

                string? coverUrl = null;
                if (d.TryGetProperty("cover_i", out var ci) && ci.TryGetInt64(out long coverId) && coverId > 0)
                {
                    coverUrl = $"https://covers.openlibrary.org/b/id/{coverId}-M.jpg";
                }

                list.Add(new OnlineMetadataCandidate
                {
                    SourceId = "openlibrary",
                    SourceName = "Open Library",
                    Title = docTitle!,
                    Author = authors.Count > 0 ? string.Join(", ", authors.Take(3)) : "Невідомий автор",
                    Publisher = publishers.FirstOrDefault(),
                    PublishYear = firstYear,
                    Isbn = isbns.FirstOrDefault(x => x.Length == 13) ?? isbns.FirstOrDefault(),
                    Language = langs.FirstOrDefault(),
                    PageCount = medianPages,
                    CoverUrl = coverUrl,
                    Confidence = 0.76,
                    MatchReason = "Знайдено у каталозі Open Library за назвою та автором"
                });
            }
        }
        catch (Exception logEx)
        {
            BookHub.Core.Reliability.AppLogger.Debug(logEx, "OpenLibraryGoogleBooksMetadataPlugin.cs catch fallback.");
        }

        return list;
    }

    private static async Task<List<OnlineMetadataCandidate>> QueryCrossRefByDoiAsync(string doi, CancellationToken ct)
    {
        var list = new List<OnlineMetadataCandidate>();
        try
        {
            string url = $"https://api.crossref.org/works/{Uri.EscapeDataString(doi)}";
            using var resp = await SharedHttpClient.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode) return list;

            string json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("message", out var msg) || msg.ValueKind != JsonValueKind.Object)
                return list;

            var titles = ReadStringArray(msg, "title");
            if (titles.Count == 0) return list;

            var authors = new List<string>();
            if (msg.TryGetProperty("author", out var authArr) && authArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in authArr.EnumerateArray())
                {
                    string? given = GetString(a, "given");
                    string? family = GetString(a, "family");
                    string full = $"{given} {family}".Trim();
                    if (!string.IsNullOrWhiteSpace(full))
                        authors.Add(full);
                }
            }

            string? publisher = GetString(msg, "publisher");
            int? year = null;
            if (msg.TryGetProperty("published", out var pub) &&
                pub.TryGetProperty("date-parts", out var dp) &&
                dp.ValueKind == JsonValueKind.Array &&
                dp.GetArrayLength() > 0)
            {
                var firstArr = dp[0];
                if (firstArr.ValueKind == JsonValueKind.Array && firstArr.GetArrayLength() > 0 && firstArr[0].TryGetInt32(out int y))
                    year = y;
            }

            list.Add(new OnlineMetadataCandidate
            {
                SourceId = "crossref",
                SourceName = "CrossRef DOI",
                Title = titles[0],
                Author = authors.Count > 0 ? string.Join(", ", authors) : "Невідомий автор",
                Publisher = publisher,
                PublishYear = year,
                Doi = doi,
                Confidence = 0.97,
                MatchReason = "Точний науковий запис за DOI у CrossRef"
            });
        }
        catch (Exception logEx)
        {
            BookHub.Core.Reliability.AppLogger.Debug(logEx, "OpenLibraryGoogleBooksMetadataPlugin.cs catch fallback.");
        }

        return list;
    }

    private static List<OnlineMetadataCandidate> DeduplicateAndScoreCandidates(
        List<OnlineMetadataCandidate> rawCandidates,
        MetadataLookupQuery query,
        string? cleanIsbn)
    {
        var result = new List<OnlineMetadataCandidate>();
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var c in rawCandidates)
        {
            string key = $"{NormalizeToken(c.Title)}|{NormalizeToken(c.Author)}|{c.PublishYear}|{c.SourceId}";
            if (!seenKeys.Add(key))
                continue;

            double score = c.Confidence;

            if (!string.IsNullOrWhiteSpace(cleanIsbn) &&
                !string.IsNullOrWhiteSpace(c.Isbn) &&
                string.Equals(CleanIsbn(c.Isbn), cleanIsbn, StringComparison.OrdinalIgnoreCase))
            {
                score = Math.Max(score, 0.96);
            }
            else if (!string.IsNullOrWhiteSpace(query.Title))
            {
                double titleSim = ComputeTokenOverlap(query.Title, c.Title);
                double authorSim = !string.IsNullOrWhiteSpace(query.Author)
                    ? ComputeTokenOverlap(query.Author, c.Author)
                    : 0.5;

                score = Math.Clamp(0.45 * titleSim + 0.35 * authorSim + (c.PublishYear == query.Year && query.Year.HasValue ? 0.15 : 0.05), 0.25, 0.94);
            }

            c.Confidence = Math.Round(score, 2);
            result.Add(c);
        }

        return result
            .OrderByDescending(x => x.Confidence)
            .Take(Math.Max(5, query.MaxResults))
            .ToList();
    }

    public static double ComputeTokenOverlap(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b))
            return 0.0;

        var tokensA = Tokenize(a);
        var tokensB = Tokenize(b);
        if (tokensA.Count == 0 || tokensB.Count == 0)
            return 0.0;

        int matches = tokensA.Count(t => tokensB.Any(tb => tb.Equals(t, StringComparison.OrdinalIgnoreCase) || tb.Contains(t, StringComparison.OrdinalIgnoreCase) || t.Contains(tb, StringComparison.OrdinalIgnoreCase)));
        return (double)matches / Math.Max(1, Math.Min(tokensA.Count, tokensB.Count));
    }

    private static List<string> Tokenize(string text)
    {
        return Regex.Matches(text.ToLowerInvariant(), @"[\p{L}\p{N}]{2,}")
            .Select(m => m.Value)
            .Distinct()
            .ToList();
    }

    private static string NormalizeToken(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return string.Empty;
        return Regex.Replace(s.ToLowerInvariant(), @"[^\p{L}\p{N}]+", "");
    }

    public static string? CleanIsbn(string? rawIsbn)
    {
        if (string.IsNullOrWhiteSpace(rawIsbn))
            return null;

        var chars = rawIsbn.Where(c => char.IsDigit(c) || c == 'X' || c == 'x').ToArray();
        string cleaned = new string(chars).ToUpperInvariant();
        return cleaned.Length is 10 or 13 ? cleaned : null;
    }

    public static string? CleanDoi(string? rawDoi)
    {
        if (string.IsNullOrWhiteSpace(rawDoi))
            return null;

        var m = Regex.Match(rawDoi, @"\b(10\.\d{4,9}/[-._;()/:A-Za-z0-9]+)\b");
        return m.Success ? m.Groups[1].Value : null;
    }

    private static string CleanSearchQuery(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return string.Empty;

        string s = Regex.Replace(input, @"[_\.\-]+", " ");
        s = Regex.Replace(s, @"\b(pdf|epub|fb2|djvu|mobi|scan|ocr)\b", "", RegexOptions.IgnoreCase);
        return Regex.Replace(s, @"\s{2,}", " ").Trim();
    }

    private static string? GetString(JsonElement obj, string propName)
    {
        if (obj.ValueKind == JsonValueKind.Object &&
            obj.TryGetProperty(propName, out var prop) &&
            prop.ValueKind == JsonValueKind.String)
        {
            return prop.GetString();
        }
        return null;
    }

    private static List<string> ReadStringArray(JsonElement obj, string propName)
    {
        var list = new List<string>();
        if (obj.ValueKind == JsonValueKind.Object &&
            obj.TryGetProperty(propName, out var arr) &&
            arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arr.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                    list.Add(item.GetString()!);
            }
        }
        return list;
    }

    private static int? ParseYear(string? dateStr)
    {
        if (string.IsNullOrWhiteSpace(dateStr))
            return null;

        var m = Regex.Match(dateStr, @"\b(18\d\d|19\d\d|20[0-3]\d)\b");
        if (m.Success && int.TryParse(m.Groups[1].Value, out int y))
            return y;

        return null;
    }

    private static string? TruncateDescription(string? desc)
    {
        if (string.IsNullOrWhiteSpace(desc))
            return null;

        string clean = HttpUtility.HtmlDecode(Regex.Replace(desc, "<[^>]+>", " ")).Trim();
        clean = Regex.Replace(clean, @"\s{2,}", " ");
        return clean.Length > 700 ? clean.Substring(0, 700) + "..." : clean;
    }

    public ValueTask DisposeAsync()
    {
        return ValueTask.CompletedTask;
    }
}
