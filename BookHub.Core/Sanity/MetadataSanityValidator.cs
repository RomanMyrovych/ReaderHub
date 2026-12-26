using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace BookHub.Core.Sanity;

/// <summary>
/// Robust sanity gatekeeper that detects corrupted, noisy, OCR-hallucinated or library-stamp metadata,
/// ensuring garbage strings like '1 м 2269932 ТОРД)r с~оmс~ни' or 'XVEIOP СIСАЗ~' are never accepted as valid titles or authors.
/// </summary>
public static class MetadataSanityValidator
{
    private static readonly Regex LibraryStampRegex = new(
        @"^(?:\d+\s*[а-яa-z\.\-]\s*\d+|[А-ЯA-Z]\s*\d{5,}|[А-ЯA-Z]\d{5,}|УДК|ББК|ISBN|DOI|ТОРД|ИНВ|ШТАМП|ЦБС|БИБЛИОТЕК)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Checks whether the string contains OCR corruption, unprintable artifacts, library inventory numbers or noise.
    /// </summary>
    public static bool IsGarbageText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return true;
        text = text.Trim();

        if (text.Length < 2) return true;

        // 0. Check for CP1251 / Latin-1 / BOM Mojibake ("ÍÀÖ²ÎÍÀËÜÍÀ...", "ÑºÑ’Microsoft...")
        if (Cp1251MojibakeRepairService.HasMojibake(text))
        {
            return true;
        }

        // 1. Known noise characters that never appear in genuine titles or author names
        if (text.Contains('~') || text.Contains('^') || text.Contains('|') || 
            text.Contains('\\') || text.Contains('_') || text.Contains('=') ||
            text.Contains('{') || text.Contains('}') || text.Contains('`') ||
            text.Contains(']') || text.Contains('['))
        {
            return true;
        }

        // 2. Unbalanced or trailing stray closing parentheses (common OCR artifact like 'ТОРД)r')
        if (text.Contains(')') && !text.Contains('(')) return true;

        // 3. Library inventory stamp, issue version, or date-only line
        if (LibraryStampRegex.IsMatch(text) ||
            text.StartsWith("Выпуск ", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("Випуск ", StringComparison.OrdinalIgnoreCase) ||
            Regex.IsMatch(text, @"^(?:янв|февр|март|апр|май|июн|июл|авг|сент|окт|нояб|дек|січ|лют|бер|квіт|трав|черв|лип|серп|вер|жовт|лист|груд)[а-яіїє\.]*\s+\d", RegexOptions.IgnoreCase))
        {
            return true;
        }

        // 4. Low letter density (allow classic numeric book titles like "1984")
        if (!text.Equals("1984", StringComparison.Ordinal) && !text.StartsWith("1984 ", StringComparison.Ordinal))
        {
            int letterCount = text.Count(char.IsLetter);
            int nonSpaceLen = Math.Max(1, text.Count(c => !char.IsWhiteSpace(c)));
            if (letterCount < 2 || ((double)letterCount / nonSpaceLen) < 0.45)
            {
                return true;
            }
        }

        // 5. Mixed Latin and Cyrillic inside single tokens (corrupted OCR homoglyphs, e.g. "с~оmс~ни", "XVEIOP СIСАЗ")
        var words = text.Split(new[] { ' ', '\t', '\r', '\n', '-', '–', '—', '/' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (var word in words)
        {
            if (word.Length < 2) continue;
            bool hasCyr = word.Any(c => (c >= 'а' && c <= 'я') || (c >= 'А' && c <= 'Я') || "іІїЇєЄґҐ".Contains(c));
            bool hasLat = word.Any(c => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z'));
            if (hasCyr && hasLat)
            {
                return true; // Corrupted mixed-alphabet OCR noise
            }
        }

        // 6. Generic system placeholder titles or TOC dumps
        if (text.StartsWith("Microsoft Word", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("Ñº", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("Untitled", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("Зміст ", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("Оглавление ", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("Содержание ", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("Зміст", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("Оглавление", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("Содержание", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("Unknown", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("User", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("Admin", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("Administrator", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("Owner", StringComparison.OrdinalIgnoreCase) ||
            text.Contains(". . .", StringComparison.Ordinal))
        {
            return true;
        }

        // 7. Concatenated numbered Table-of-Contents lines (e.g. "1 Руководство пользователя 1 2 Справка об API 115")
        if (Regex.IsMatch(text, @"\b1\s+[А-ЯІЇЄA-Z][^\d]{3,40}\s+\d+\s+2\s+[А-ЯІЇЄA-Z]"))
        {
            return true;
        }

        return false;
    }

    /// <summary>
    /// Checks if the candidate author is a genuine human name (and not a default placeholder or AI hallucination template).
    /// </summary>
    public static bool IsValidAuthor(string? author)
    {
        if (string.IsNullOrWhiteSpace(author) || IsGarbageText(author))
            return false;

        author = author.Trim();
        if (author.Length is < 3 or > 70) return false;

        if (author.Equals("Невідомий автор", StringComparison.OrdinalIgnoreCase) ||
            author.Equals("Неизвестный автор", StringComparison.OrdinalIgnoreCase) ||
            author.Equals("Unknown Author", StringComparison.OrdinalIgnoreCase) ||
            author.Equals("Unknown", StringComparison.OrdinalIgnoreCase) ||
            author.Equals("Иванов И. И.", StringComparison.OrdinalIgnoreCase) ||
            author.Equals("Иван Иванов", StringComparison.OrdinalIgnoreCase) ||
            author.Equals("John Doe", StringComparison.OrdinalIgnoreCase) ||
            author.Equals("null", StringComparison.OrdinalIgnoreCase) ||
            author.Equals("none", StringComparison.OrdinalIgnoreCase) ||
            author.Equals("n/a", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var words = author.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length is < 1 or > 4) return false;

        // An author name must contain at least one valid word starting with a capital letter
        return words.Any(w => w.Length >= 2 && char.IsUpper(w[0]) && w.All(c => char.IsLetter(c) || c == '.' || c == '-'));
    }

    /// <summary>
    /// Verifies that an AI-proposed Author or Publisher is grounded in the actual book text or filename,
    /// preventing SLM hallucinations (such as inventing "Владимир Павлов" or "Спецпроект" for anonymous technical docs).
    /// </summary>
    public static bool IsGroundedInSource(string? candidate, string? sourceText, string? fileName = null)
    {
        if (string.IsNullOrWhiteSpace(candidate)) return false;
        string combinedSource = $"{sourceText} {fileName}";
        if (string.IsNullOrWhiteSpace(combinedSource)) return false;

        var tokens = candidate
            .Split(new[] { ' ', '.', ',', '-', '_', '"', '«', '»', '(', ')' }, StringSplitOptions.RemoveEmptyEntries)
            .Where(t => t.Length >= 3)
            .ToList();

        if (tokens.Count == 0) return false;

        foreach (var token in tokens)
        {
            // Check exact or 4-letter stem match (handles Slavic case inflections like "Кригера" -> "Кригер")
            string stem = token.Length >= 5 ? token[..4] : token;
            if (combinedSource.Contains(stem, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Checks whether an ISBN is genuine and not a placeholder/hallucinated pattern (like 978-5-915-0000-0-0 or 978-3-16-148410-0).
    /// </summary>
    public static bool IsValidIsbn(string? isbn, string? sourceText = null)
    {
        if (string.IsNullOrWhiteSpace(isbn)) return false;
        string trimmed = isbn.Trim();
        if (trimmed.Contains("0000", StringComparison.Ordinal) ||
            trimmed.Contains("1111", StringComparison.Ordinal) ||
            trimmed.Contains("12345", StringComparison.Ordinal) ||
            trimmed.Contains("148410", StringComparison.Ordinal)) // Wikipedia example ISBN 978-3-16-148410-0
        {
            return false;
        }

        string digits = Regex.Replace(trimmed, @"[^0-9Xx]", "");
        if (digits.Length is not (10 or 13)) return false;

        if (!string.IsNullOrWhiteSpace(sourceText))
        {
            string sourceDigits = Regex.Replace(sourceText, @"[^0-9Xx]", "");
            string tail = digits.Length >= 6 ? digits[^6..] : digits;
            if (!sourceDigits.Contains(tail, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Checks if the candidate title is a plausible book title.
    /// </summary>
    public static bool IsValidTitle(string? title, string? rawFileName = null)
    {
        if (string.IsNullOrWhiteSpace(title) || IsGarbageText(title))
            return false;

        title = title.Trim();
        if (title.Length is < 2 or > 200) return false;

        if (!string.IsNullOrWhiteSpace(rawFileName) && title.Equals(rawFileName.Trim(), StringComparison.OrdinalIgnoreCase))
            return false; // Still just raw file name

        return true;
    }

    public static bool IsValidYear(int? year)
    {
        return year.HasValue && year.Value >= 1450 && year.Value <= DateTime.UtcNow.Year + 1;
    }
}
