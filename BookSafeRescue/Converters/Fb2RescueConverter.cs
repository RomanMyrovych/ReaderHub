using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using BookHub.Core.Services;

namespace BookSafeRescue.Converters;

/// <summary>
/// Resilient FB2 to Markdown converter.
/// Recovers maximum possible readable text even from cut-off, malformed,
/// or binary-polluted FictionBook documents without failing on XML exceptions.
/// </summary>
public static partial class Fb2RescueConverter
{
    public static Task ConvertAsync(string inputPath, string outputPath, Action<double, string>? onProgress, System.Threading.CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            ConvertToMarkdown(inputPath, outputPath, (pct, status) =>
            {
                ct.ThrowIfCancellationRequested();
                onProgress?.Invoke(pct / 100.0, status);
            });
        }, ct);
    }

    public static void ConvertToMarkdown(string inputPath, string outputPath, Action<int, string>? progressCallback = null)
    {
        progressCallback?.Invoke(10, "Зчитування та очищення байтового потоку FB2...");

        // 1. Read raw text with auto-detected encoding (UTF-8 or Windows-1251)
        string? rawText = null;
        try
        {
            var (t, _) = EncodingAndTagWriterService.ReadTextWithAutoEncoding(inputPath);
            rawText = t;
        }
        catch { }

        if (string.IsNullOrWhiteSpace(rawText))
        {
            try
            {
                rawText = File.ReadAllText(inputPath, Encoding.UTF8);
            }
            catch { }
        }

        if (string.IsNullOrWhiteSpace(rawText))
        {
            throw new InvalidDataException("Файл FB2 порожній або не містить текстових символів.");
        }

        progressCallback?.Invoke(30, "Фільтрація невалідних XML символів та заголовків...");

        // 2. Sanitize raw text: strip control characters (except tab, LF, CR)
        var sanitized = new StringBuilder(rawText.Length);
        foreach (char c in rawText)
        {
            if (c == '\t' || c == '\n' || c == '\r' || (c >= 0x20 && c != 0xFFFE && c != 0xFFFF))
            {
                sanitized.Append(c);
            }
        }
        string cleanXml = sanitized.ToString();

        progressCallback?.Invoke(50, "Видобуток текстових блоків, розділів та віршів...");

        // 3. Extract metadata title/author if available
        string docTitle = Path.GetFileNameWithoutExtension(inputPath);
        var titleMatch = BookTitleRegex().Match(cleanXml);
        if (titleMatch.Success && !string.IsNullOrWhiteSpace(titleMatch.Groups[1].Value))
        {
            docTitle = StripXmlTags(titleMatch.Groups[1].Value).Trim();
        }

        string docAuthor = string.Empty;
        var firstMatch = FirstNameRegex().Match(cleanXml);
        var lastMatch = LastNameRegex().Match(cleanXml);
        if (lastMatch.Success)
        {
            docAuthor = $"{firstMatch.Groups[1].Value} {lastMatch.Groups[1].Value}".Trim();
        }

        var sb = new StringBuilder();
        sb.AppendLine($"# {docTitle}");
        if (!string.IsNullOrWhiteSpace(docAuthor))
        {
            sb.AppendLine($"**Автор:** {docAuthor}");
        }
        sb.AppendLine();
        sb.AppendLine("---");
        sb.AppendLine();

        // 4. Extract body content resiliently using tag streaming / regex
        // We find all <title>, <subtitle>, <p>, <v>, <cite>, <epigraph>, <empty-line> blocks in order
        var matches = ContentBlocksRegex().Matches(cleanXml);
        int totalMatches = matches.Count;
        int processed = 0;

        foreach (Match match in matches)
        {
            processed++;
            if (processed % 150 == 0 && totalMatches > 0)
            {
                int pct = 50 + (int)(45.0 * processed / totalMatches);
                progressCallback?.Invoke(pct, $"Конвертація параграфів ({processed}/{totalMatches})...");
            }

            string rawTag = match.Value;

            if (rawTag.StartsWith("<empty-line", StringComparison.OrdinalIgnoreCase))
            {
                sb.AppendLine();
                continue;
            }

            if (rawTag.StartsWith("<title", StringComparison.OrdinalIgnoreCase))
            {
                string text = ExtractInnerMarkdown(rawTag);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    sb.AppendLine();
                    sb.AppendLine($"## {text}");
                    sb.AppendLine();
                }
                continue;
            }

            if (rawTag.StartsWith("<subtitle", StringComparison.OrdinalIgnoreCase))
            {
                string text = ExtractInnerMarkdown(rawTag);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    sb.AppendLine();
                    sb.AppendLine($"### {text}");
                    sb.AppendLine();
                }
                continue;
            }

            if (rawTag.StartsWith("<epigraph", StringComparison.OrdinalIgnoreCase) ||
                rawTag.StartsWith("<cite", StringComparison.OrdinalIgnoreCase))
            {
                string text = ExtractInnerMarkdown(rawTag);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    foreach (var line in text.Split('\n'))
                    {
                        if (!string.IsNullOrWhiteSpace(line))
                            sb.AppendLine($"> {line.Trim()}");
                    }
                    sb.AppendLine();
                }
                continue;
            }

            if (rawTag.StartsWith("<v", StringComparison.OrdinalIgnoreCase))
            {
                string text = ExtractInnerMarkdown(rawTag);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    sb.AppendLine($"  *{text}*  ");
                }
                continue;
            }

            if (rawTag.StartsWith("<p", StringComparison.OrdinalIgnoreCase))
            {
                string text = ExtractInnerMarkdown(rawTag);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    sb.AppendLine(text);
                    sb.AppendLine();
                }
            }
        }

        progressCallback?.Invoke(95, "Збереження відновленого файлу Markdown (.md)...");

        // Write final markdown output in UTF-8
        File.WriteAllText(outputPath, sb.ToString().TrimEnd() + "\n", Encoding.UTF8);
        progressCallback?.Invoke(100, "Конвертацію FB2 завершено успішно.");
    }

    private static string ExtractInnerMarkdown(string tagWithContent)
    {
        // Strip opening tag
        int openEnd = tagWithContent.IndexOf('>');
        if (openEnd == -1) return string.Empty;
        string inner = tagWithContent[(openEnd + 1)..];

        // Strip closing tag
        int closeStart = inner.LastIndexOf('<');
        if (closeStart != -1)
        {
            inner = inner[..closeStart];
        }

        // Convert inline styles:
        // <emphasis>...</emphasis> -> *...*
        inner = Regex.Replace(inner, @"<emphasis[^>]*>(.*?)</emphasis>", "*$1*", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        // <strong>...</strong> -> **...**
        inner = Regex.Replace(inner, @"<strong[^>]*>(.*?)</strong>", "**$1**", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        // <code>...</code> -> `...`
        inner = Regex.Replace(inner, @"<code[^>]*>(.*?)</code>", "`$1`", RegexOptions.IgnoreCase | RegexOptions.Singleline);

        // Strip any remaining internal tags
        inner = StripXmlTags(inner);

        // Decode XML entities
        inner = System.Net.WebUtility.HtmlDecode(inner);

        return inner.Trim();
    }

    private static string StripXmlTags(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return string.Empty;
        return Regex.Replace(xml, @"<[^>]+>", " ");
    }

    [GeneratedRegex(@"<book-title[^>]*>(.*?)</book-title>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex BookTitleRegex();

    [GeneratedRegex(@"<first-name[^>]*>(.*?)</first-name>", RegexOptions.IgnoreCase)]
    private static partial Regex FirstNameRegex();

    [GeneratedRegex(@"<last-name[^>]*>(.*?)</last-name>", RegexOptions.IgnoreCase)]
    private static partial Regex LastNameRegex();

    [GeneratedRegex(@"<(title|subtitle|p|v|cite|epigraph|empty-line)[^>]*>.*?</\1>|<empty-line\s*/>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ContentBlocksRegex();
}
