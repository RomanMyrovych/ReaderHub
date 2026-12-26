using BookHub.Core.Sanity;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace BookHub.Core.Parsers;

public sealed record PageExtractedMetadata(
    string? Author,
    string? Title,
    string? Publisher,
    int? Year,
    string? Isbn,
    string? Doi,
    int? PageCount);

/// <summary>
/// Heuristic bibliographic extractor for pages 1–4 of books (title page, imprint, and CIP card).
/// Extracts Author, Title, Publisher, Year, ISBN, and PageCount when standard file metadata is missing.
/// </summary>
public static class BookPageMetadataExtractor
{
    private static readonly Regex IsbnRegex = new(
        @"ISBN(?:-1[03])?:?\s*([0-9Xx\- ]{10,17})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex DoiRegex = new(
        @"\b(10\.\d{4,9}/[-._;()/:A-Za-z0-9]+)\b",
        RegexOptions.Compiled);

    private static readonly Regex CopyrightRegex = new(
        @"(?:©|\(c\)|copyright)\s*(?:[A-Za-zА-Яа-яІіЇїЄєҐґ\s,\.]+)?\b(19[5-9]\d|20[0-2]\d)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex YearNearCityOrPubRegex = new(
        @"\b(?:СПб|СПб\.|Київ|Харків|Москва|Львів|Одеса|New\s+York|London|Berlin|Boston)\s*[:,\-]\s*(?:.+?,\s*)?\b(19[5-9]\d|20[0-2]\d)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex KnownPublishersRegex = new(
        @"(?:«(?<pub>[^»\r\n]{3,40})»|(?:\b(?:БХВ-Петербург|БХВ|Питер|Вильямс|Диалектика|ДМК Пресс|Ранок|Фабула|Наш Формат|КМ-Букс|А-БА-БА-ГА-ЛА-МА-ГА|O'Reilly|Manning|Packt|Addison-Wesley|Wiley|Springer|Apress|No Starch Press|Pragmatic Bookshelf|Pearson|McGraw-Hill)\b))",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // CIP / Library Catalog card pattern:
    // e.g.: "П58 Go: разработка приложений в микросервисной архитектуре с нуля. - СПб.: БХВ-Петербург, 2026. - 320 с."
    private static readonly Regex CipCardLineRegex = new(
        @"(?m)^(?<cutter>[А-ЯA-Z]\d{2,3})\s+(?<title>[^–—\r\n]+?)\s*[\.\-—–\s]*[-—–]\s*(?<city>[А-Яа-яA-Za-z\.\s«»]+?)\s*:\s*(?<publisher>[^,]+),\s*(?<year>19\d\d|20\d\d)(?:\.\s*[-—–]\s*(?<pages>\d+)\s*с)?",
        RegexOptions.Compiled);

    // Author line preceding CIP cutter, e.g.: "Попова Ю.Ю." or "Попова Ю." or "Freeman A."
    private static readonly Regex AuthorAboveCipRegex = new(
        @"(?m)^(?<author>[А-ЯІЇЄA-Z][а-яіїєa-z]+(?:\s+[А-ЯІЇЄA-Z]\.\s*[А-ЯІЇЄA-Z]\.|\s+[А-ЯІЇЄA-Z][а-яіїєa-z]+))\s*$(?=\r?\n^[А-ЯA-Z]\d{2,3}\s+)",
        RegexOptions.Compiled);

    // English Library of Congress cataloging: "Names: Bodner, Jon, author."
    private static readonly Regex EnglishNamesRegex = new(
        @"(?i)\bNames:\s*(?<author>[^,\r\n]+(?:,\s*[^,\r\n]+)?),\s*author",
        RegexOptions.Compiled);

    // English Title line: "Title: Learning Go / Jon Bodner."
    private static readonly Regex EnglishTitleRegex = new(
        @"(?i)\bTitle:\s*(?<title>[^/\r\n]+?)(?:\s*/\s*(?<author>[^\r\n\.]+))?",
        RegexOptions.Compiled);

    public static PageExtractedMetadata Extract(string pageText)
    {
        if (string.IsNullOrWhiteSpace(pageText))
        {
            return new PageExtractedMetadata(null, null, null, null, null, null, null);
        }

        pageText = Cp1251MojibakeRepairService.Repair(pageText, out _);

        string? isbn = ExtractIsbn(pageText);
        string? doi = ExtractDoi(pageText);
        int? year = ExtractYear(pageText);
        string? publisher = ExtractPublisher(pageText);
        int? pageCount = null;

        string? author = null;
        string? title = null;

        // 1. Check CIP card (Standard library catalog record on imprint page)
        var cipMatch = CipCardLineRegex.Match(pageText);
        if (cipMatch.Success)
        {
            string rawTitle = cipMatch.Groups["title"].Value.Trim();
            if (rawTitle.Length > 2)
            {
                title = CleanExtractedTitle(rawTitle);
            }

            if (string.IsNullOrWhiteSpace(publisher) && cipMatch.Groups["publisher"].Success)
            {
                publisher = cipMatch.Groups["publisher"].Value.Trim(' ', '«', '»', '"', '.', '-');
            }

            if (!year.HasValue && cipMatch.Groups["year"].Success && int.TryParse(cipMatch.Groups["year"].Value, out int y))
            {
                year = y;
            }

            if (cipMatch.Groups["pages"].Success && int.TryParse(cipMatch.Groups["pages"].Value, out int p))
            {
                pageCount = p;
            }

            var authorAboveMatch = AuthorAboveCipRegex.Match(pageText);
            if (authorAboveMatch.Success)
            {
                author = authorAboveMatch.Groups["author"].Value.Trim();
            }
        }

        // 2. Check English Library of Congress cataloging format
        if (string.IsNullOrWhiteSpace(author))
        {
            var engNameMatch = EnglishNamesRegex.Match(pageText);
            if (engNameMatch.Success)
            {
                string rawName = engNameMatch.Groups["author"].Value.Trim();
                author = NormalizeEnglishName(rawName);
            }
        }

        if (string.IsNullOrWhiteSpace(title))
        {
            var engTitleMatch = EnglishTitleRegex.Match(pageText);
            if (engTitleMatch.Success)
            {
                title = CleanExtractedTitle(engTitleMatch.Groups["title"].Value.Trim());
                if (string.IsNullOrWhiteSpace(author) && engTitleMatch.Groups["author"].Success)
                {
                    author = engTitleMatch.Groups["author"].Value.Trim();
                }
            }
        }

        // 3. Title Page Layout Heuristic (Top of page 1 / title page)
        // If author or title is still missing, look at the visual layout of lines
        var (layoutAuthor, layoutTitle) = ExtractFromTitlePageLayout(pageText);
        if (string.IsNullOrWhiteSpace(author) && !string.IsNullOrWhiteSpace(layoutAuthor))
        {
            author = layoutAuthor;
        }
        if (string.IsNullOrWhiteSpace(title) && !string.IsNullOrWhiteSpace(layoutTitle))
        {
            title = layoutTitle;
        }

        // If author in CIP was abbreviated like "Попова Ю.Ю.", but layout had full name "Юлия Попова", prefer full name!
        if (!string.IsNullOrWhiteSpace(author) && author.Contains('.'))
        {
            if (!string.IsNullOrWhiteSpace(layoutAuthor) && !layoutAuthor.Contains('.') &&
                layoutAuthor.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 2)
            {
                author = layoutAuthor;
            }
        }

        return new PageExtractedMetadata(author, title, publisher, year, isbn, doi, pageCount);
    }

    private static (string? Author, string? Title) ExtractFromTitlePageLayout(string text)
    {
        var rawLines = text.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None)
                           .Select(l => l.Trim())
                           .Where(l => !string.IsNullOrWhiteSpace(l))
                           .ToList();

        if (rawLines.Count == 0) return (null, null);

        var contentLines = new List<string>();
        foreach (var line in rawLines)
        {
            if (line.StartsWith("УДК", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("ББК", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("ISBN", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("DOI", StringComparison.OrdinalIgnoreCase) ||
                line.Equals("Оглавление", StringComparison.OrdinalIgnoreCase) ||
                line.Equals("Содержание", StringComparison.OrdinalIgnoreCase) ||
                line.Equals("Зміст", StringComparison.OrdinalIgnoreCase) ||
                line.Equals("Contents", StringComparison.OrdinalIgnoreCase) ||
                line.Equals("Table of Contents", StringComparison.OrdinalIgnoreCase) ||
                line.Contains(". . .", StringComparison.Ordinal) ||
                Regex.IsMatch(line, @"^\d+(?:\.\d+)*\s+\S+.+\s+\d+$"))
            {
                break;
            }

            // Filter out garbage / OCR noise / library stamps
            if (!MetadataSanityValidator.IsGarbageText(line) && !line.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                contentLines.Add(line);
            }
        }

        if (contentLines.Count == 0) return (null, null);

        string? author = null;
        string? title = null;

        // Find candidate author line
        int authorIdx = -1;
        for (int i = 0; i < Math.Min(contentLines.Count, 6); i++)
        {
            string line = contentLines[i];
            if (IsLikelyAuthorName(line) && MetadataSanityValidator.IsValidAuthor(line))
            {
                author = line;
                authorIdx = i;
                break;
            }
        }

        if (authorIdx >= 0)
        {
            // Case A: Book Title typically follows author (e.g. Line 0: George Orwell, Line 1: Animal Farm)
            var postAuthorTitleParts = new List<string>();
            for (int i = authorIdx + 1; i < Math.Min(contentLines.Count, authorIdx + 5); i++)
            {
                string line = contentLines[i];
                if (IsPublisherOrCityLine(line))
                    break;
                if (!MetadataSanityValidator.IsGarbageText(line))
                {
                    postAuthorTitleParts.Add(line);
                }
            }

            if (postAuthorTitleParts.Count > 0)
            {
                string candidate = CleanExtractedTitle(string.Join(" ", postAuthorTitleParts));
                if (MetadataSanityValidator.IsValidTitle(candidate))
                {
                    title = candidate;
                }
            }

            // Case B: If no valid title followed author, check lines preceding author
            if (string.IsNullOrWhiteSpace(title) && authorIdx > 0)
            {
                var preAuthorTitleParts = new List<string>();
                for (int i = 0; i < authorIdx; i++)
                {
                    string line = contentLines[i];
                    if (!MetadataSanityValidator.IsGarbageText(line))
                    {
                        preAuthorTitleParts.Add(line);
                    }
                }
                if (preAuthorTitleParts.Count > 0)
                {
                    string candidate = CleanExtractedTitle(string.Join(" ", preAuthorTitleParts));
                    if (MetadataSanityValidator.IsValidTitle(candidate))
                    {
                        title = candidate;
                    }
                }
            }
        }
        else
        {
            // Case C: No author found on title page; look for prominent title at top
            var titleParts = new List<string>();
            for (int i = 0; i < Math.Min(contentLines.Count, 4); i++)
            {
                string line = contentLines[i];
                if (IsPublisherOrCityLine(line)) break;
                if (!MetadataSanityValidator.IsGarbageText(line))
                {
                    titleParts.Add(line);
                }
            }
            if (titleParts.Count > 0)
            {
                string candidate = CleanExtractedTitle(string.Join(" ", titleParts));
                if (MetadataSanityValidator.IsValidTitle(candidate))
                {
                    title = candidate;
                }
            }
        }

        return (author, title);
    }

    private static bool IsLikelyAuthorName(string line)
    {
        if (string.IsNullOrWhiteSpace(line) || line.Length > 50 || line.Contains(':') || line.Contains(';'))
            return false;

        string cleaned = Regex.Replace(line, @"^(?:Д-р|Проф\.|Dr\.|Prof\.)\s+", "", RegexOptions.IgnoreCase).Trim();
        var words = cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        if (words.Length is 2 or 3)
        {
            bool allCapitalized = words.All(w => w.Length > 0 && char.IsUpper(w[0]));
            if (allCapitalized)
            {
                string lower = cleaned.ToLowerInvariant();
                if (!lower.Contains("книга") && !lower.Contains("том") && !lower.Contains("часть") &&
                    !lower.Contains("издание") && !lower.Contains("edition") && !lower.Contains("volume") &&
                    !lower.Contains("guide") && !lower.Contains("handbook") && !lower.Contains("сервер") &&
                    !lower.Contains("программ") && !lower.Contains("архитектур") && !lower.Contains("разработк"))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsPublisherOrCityLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return false;

        if (Regex.IsMatch(line, @"^\b(19[5-9]\d|20[0-2]\d)\b$")) return true;

        string lower = line.ToLowerInvariant().Trim();
        if (lower is "сказка" or "роман" or "повесть" or "рассказы" or "эссе" or "очерки" or "монографія" or "монография" or "посев" or "зміст" or "оглавление" or "содержание")
            return true;

        return lower.Contains("петербург") || lower.Contains("москва") || lower.Contains("київ") ||
               lower.Contains("харків") || lower.Contains("бхв") || lower.Contains("питер") ||
               lower.Contains("посев") || lower.Contains("інститут історії") || lower.Contains("національна академія") ||
               lower.Contains("видавництв") || lower.Contains("издательств") || lower.Contains("publishing") ||
               lower.Contains("press") || lower.Contains("o'reilly") || lower.Contains("manning");
    }

    private static string CleanExtractedTitle(string raw)
    {
        string t = raw.Trim();
        t = Regex.Replace(t, @"\s*[\.\-—–:,]+$", "").Trim();
        t = Regex.Replace(t, @"\s{2,}", " ");
        return t;
    }

    private static string NormalizeEnglishName(string raw)
    {
        if (raw.Contains(','))
        {
            var parts = raw.Split(',', 2);
            if (parts.Length == 2)
            {
                return $"{parts[1].Trim()} {parts[0].Trim()}".Trim();
            }
        }
        return raw.Trim();
    }

    public static string? ExtractIsbn(string text)
    {
        var match = IsbnRegex.Match(text);
        if (match.Success)
        {
            string raw = match.Groups[1].Value.Trim();
            string digitsOnly = Regex.Replace(raw, @"[^0-9Xx]", "");
            if (digitsOnly.Length is 10 or 13)
            {
                return raw;
            }
        }
        return null;
    }

    public static string? ExtractDoi(string text)
    {
        var match = DoiRegex.Match(text);
        return match.Success ? match.Groups[1].Value.Trim() : null;
    }

    public static int? ExtractYear(string text)
    {
        var crMatch = CopyrightRegex.Match(text);
        if (crMatch.Success && int.TryParse(crMatch.Groups[1].Value, out int crYear))
        {
            return crYear;
        }

        var cityMatch = YearNearCityOrPubRegex.Match(text);
        if (cityMatch.Success && int.TryParse(cityMatch.Groups[1].Value, out int cityYear))
        {
            return cityYear;
        }

        var pubYearMatch = Regex.Match(text, @"(?:«[^»]+»|БХВ|Питер|Вильямс|O'Reilly|Manning)\s*[,.\-]?\s*\b(19[7-9]\d|20[0-2]\d)\b", RegexOptions.IgnoreCase);
        if (pubYearMatch.Success && int.TryParse(pubYearMatch.Groups[1].Value, out int py))
        {
            return py;
        }

        return null;
    }

    public static string? ExtractPublisher(string text)
    {
        var match = KnownPublishersRegex.Match(text);
        if (match.Success)
        {
            string raw = match.Groups["pub"].Success ? match.Groups["pub"].Value : match.Value;
            raw = raw.Trim(' ', '«', '»', '"', '.', '-');
            if (raw.Length > 2)
                return raw;
        }
        return null;
    }
}
