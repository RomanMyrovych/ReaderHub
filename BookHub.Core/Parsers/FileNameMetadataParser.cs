using System;
using System.Text.RegularExpressions;

namespace BookHub.Core.Parsers;

public sealed record FileNameMetadata(
    string? Author,
    string? Title,
    int? Year,
    string? Series,
    int? VolumeNumber);

/// <summary>
/// High-speed heuristics parser for extracting book metadata (Author, Title, Year, Series)
/// directly from file names when internal document metadata tags are missing or generic.
/// </summary>
public static partial class FileNameMetadataParser
{
    // Common noise patterns from popular online libraries and digital repositories
    private static readonly Regex LibraryNoiseRegex = new(
        @"(?:_royallib_ru|_royallib\.com|_royallib|\[royallib(?:\.ru|\.com)?\]|_litres|\[litres\]|_twirpx|\[knigogo\]|\(z-lib\.org\)|\(Либрусек\)|\(Флибуста\)|_flibusta|\(Modern Library\)|_e-reading|_e-puzzle)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex YearInParensRegex = new(
        @"[\(\[]\s*(?<year>19[3-9]\d|20[0-2]\d)\s*[\)\]]",
        RegexOptions.Compiled);

    private static readonly Regex LeadingYearRegex = new(
        @"^(?<year>19[3-9]\d|20[0-2]\d)[\s\.\-_]+(?<rest>.+)$",
        RegexOptions.Compiled);

    private static readonly Regex TrailingYearRegex = new(
        @"[-—–\s]\s*(?<year>19[3-9]\d|20[0-2]\d)\s*$",
        RegexOptions.Compiled);

    public static FileNameMetadata TryExtract(string filePathOrName)
    {
        string raw = System.IO.Path.HasExtension(filePathOrName)
            ? System.IO.Path.GetFileNameWithoutExtension(filePathOrName)
            : filePathOrName;
        TryExtract(raw, out var meta);
        return meta;
    }

    public static bool TryExtract(string rawFileNameWithoutExt, out FileNameMetadata metadata)
    {
        metadata = new FileNameMetadata(null, null, null, null, null);

        if (string.IsNullOrWhiteSpace(rawFileNameWithoutExt))
            return false;

        // 1. Sanitize string: strip common digital library noise and normalize separators
        string cleaned = LibraryNoiseRegex.Replace(rawFileNameWithoutExt, string.Empty).Trim();
        if (cleaned.Length < 3)
            return false;

        int? detectedYear = null;

        // Check leading year (e.g., "2007.ЯковлеваТ.Мазепа" or "2014.СтарченкоН...")
        var leadMatch = LeadingYearRegex.Match(cleaned);
        if (leadMatch.Success && int.TryParse(leadMatch.Groups["year"].Value, out int lYr))
        {
            detectedYear = lYr;
            cleaned = leadMatch.Groups["rest"].Value.Trim();
        }

        // Check year in parentheses / brackets e.g. "(2016)"
        var yearMatch = YearInParensRegex.Match(cleaned);
        if (yearMatch.Success && int.TryParse(yearMatch.Groups["year"].Value, out int yr))
        {
            detectedYear ??= yr;
            cleaned = cleaned.Remove(yearMatch.Index, yearMatch.Length).Trim();
        }

        // Check trailing dash year e.g. " - 2016"
        var trailMatch = TrailingYearRegex.Match(cleaned);
        if (trailMatch.Success && int.TryParse(trailMatch.Groups["year"].Value, out int tYr))
        {
            // Do not treat as year if string is e.g. "1984" alone
            if (trailMatch.Index > 3)
            {
                detectedYear ??= tYr;
                cleaned = cleaned.Remove(trailMatch.Index, trailMatch.Length).Trim();
            }
        }

        cleaned = cleaned.Replace('_', ' ');
        cleaned = Regex.Replace(cleaned, @"\s+", " ").Trim();

        if (cleaned.Length < 3)
        {
            if (detectedYear.HasValue)
            {
                metadata = new FileNameMetadata(null, null, detectedYear, null, null);
                return true;
            }
            return false;
        }

        // Pattern 1: [Author] Title
        // Example: "[Джордж Оруелл] 1984" or "[Ерік Фрімен] Патерни проєктування"
        var mBracket = BracketAuthorRegex().Match(cleaned);
        if (mBracket.Success)
        {
            string author = CleanAuthor(mBracket.Groups["author"].Value);
            string title = CleanTitle(mBracket.Groups["title"].Value);
            if (!string.IsNullOrWhiteSpace(author) && !string.IsNullOrWhiteSpace(title))
            {
                metadata = new FileNameMetadata(author, title, detectedYear, null, null);
                return true;
            }
        }

        // Pattern 2: Author - Series ## - Title
        // Example: "Анджей Сапковський - Відьмак 01 - Останнє бажання"
        var mSeries = AuthorSeriesTitleRegex().Match(cleaned);
        if (mSeries.Success)
        {
            string author = CleanAuthor(mSeries.Groups["author"].Value);
            string series = CleanTitle(mSeries.Groups["series"].Value);
            string title = CleanTitle(mSeries.Groups["title"].Value);
            int.TryParse(mSeries.Groups["vol"].Value, out int vol);

            if (!string.IsNullOrWhiteSpace(author) && !string.IsNullOrWhiteSpace(title))
            {
                metadata = new FileNameMetadata(author, title, detectedYear, series, vol > 0 ? vol : null);
                return true;
            }
        }

        // Pattern 3: Author - Title
        // Example: "Джордж Оруэлл - 1984" or "Стівен Кінґ - Сяйво"
        var mDash = AuthorDashTitleRegex().Match(cleaned);
        if (mDash.Success)
        {
            string author = CleanAuthor(mDash.Groups["author"].Value);
            string title = CleanTitle(mDash.Groups["title"].Value);
            if (!string.IsNullOrWhiteSpace(author) && !string.IsNullOrWhiteSpace(title))
            {
                metadata = new FileNameMetadata(author, title, detectedYear, null, null);
                return true;
            }
        }

        // Pattern 4: Joined surname + initial(s) with dot or space e.g. "ЯковлеваТ.Мазепа" or "ЧухлібТ.Укр.гетьманат"
        var mJoined = JoinedSurnameInitialRegex().Match(cleaned);
        if (mJoined.Success)
        {
            string author = $"{mJoined.Groups["author"].Value.Trim()} {mJoined.Groups["init"].Value.Trim()}.";
            string title = CleanTitle(mJoined.Groups["title"].Value.Replace('.', ' '));
            if (!string.IsNullOrWhiteSpace(author) && !string.IsNullOrWhiteSpace(title))
            {
                metadata = new FileNameMetadata(author, title, detectedYear, null, null);
                return true;
            }
        }

        // Pattern 5: Author with initials (e.g., "Шевченко Т.Г. Кобзар" or "Толстой Л. Н. Война и мир" or "Старченко Н Українські світи")
        var mDot = AuthorInitialsTitleRegex().Match(cleaned);
        if (mDot.Success)
        {
            string author = CleanAuthor(mDot.Groups["author"].Value);
            string title = CleanTitle(mDot.Groups["title"].Value.Replace('.', ' '));
            if (!string.IsNullOrWhiteSpace(author) && !string.IsNullOrWhiteSpace(title))
            {
                metadata = new FileNameMetadata(author, title, detectedYear, null, null);
                return true;
            }
        }

        // If only year was detected
        if (detectedYear.HasValue)
        {
            metadata = new FileNameMetadata(null, CleanTitle(cleaned), detectedYear, null, null);
            return true;
        }

        return false;
    }

    private static string CleanAuthor(string author)
    {
        string s = author.Trim(' ', '-', ',', ';', '_', '—', '–');
        s = Regex.Replace(s, @"\s+", " ");
        // Add dot to trailing single/double letter initial if missing (e.g. "Оруэлл Дж" -> "Оруэлл Дж.")
        s = Regex.Replace(s, @"(\b[A-ZА-ЯІЇЄҐ][a-zа-яіїєґ]?)$", "$1.");
        return s;
    }

    private static string CleanTitle(string title)
    {
        string s = title.Trim(' ', '-', '.', ',', ';', '_', '—', '–');
        return Regex.Replace(s, @"\s+", " ");
    }

    [GeneratedRegex(@"^\[(?<author>[^\]]+)\]\s*(?<title>.+)$", RegexOptions.Compiled)]
    private static partial Regex BracketAuthorRegex();

    [GeneratedRegex(@"^(?<author>[^\-]+?)\s+[-—–]\s+(?<series>[^\-]+?)\s+(?<vol>\d{1,3})\s+[-—–]\s+(?<title>.+)$", RegexOptions.Compiled)]
    private static partial Regex AuthorSeriesTitleRegex();

    [GeneratedRegex(@"^(?<author>[^\-]+?)\s+[-—–]\s+(?<title>[^\-]+.+)$", RegexOptions.Compiled)]
    private static partial Regex AuthorDashTitleRegex();

    [GeneratedRegex(@"^(?<author>[\p{L}]{3,})(?<init>[A-ZА-ЯІЇЄҐ]{1,2})[\.\s]+(?<title>.+)$", RegexOptions.Compiled)]
    private static partial Regex JoinedSurnameInitialRegex();

    [GeneratedRegex(@"^(?<author>[\p{L}]{2,}(?:\s*[\.\s]\s*[A-ZА-ЯІЇЄҐ]\.?){1,2})\s+(?<title>.+)$", RegexOptions.Compiled)]
    private static partial Regex AuthorInitialsTitleRegex();
}
