using System.Text;
using System.Text.RegularExpressions;

namespace BookHub.Core.Search;

/// <summary>
/// Безпечний генератор запитів SQLite FTS5 з морфологічним префіксингом для української, англійської та польської мов.
/// Забезпечує захист від синтаксичних винятків FTS5 та автоматичне обрізання закінчень слів довжиною >= 4 символів.
/// </summary>
public static partial class FtsQueryBuilder
{
    private static readonly string[] MultiCharInflections =
    [
        // Українські та слов'янські типові закінчення (від довших до коротших)
        "анням", "енням", "ування", "ювання", "аннях", "еннях",
        "ований", "ована", "оване", "овані", "увати", "ювати",
        "ами", "ями", "ові", "еві", "єві", "ого", "ому", "ими", "іми",
        "ання", "ення", "ття", "ість", "ості", "остей",
        "ний", "ній", "ська", "ський", "ське", "ські",
        "ція", "ції", "цію", "ціях", "ціями",
        "ах", "ях", "ам", "ям", "ом", "ем", "єм", "ів", "їв", "ей",
        "ий", "ій", "ая", "яя", "оє", "еє", "іє", "ую", "юю", "ою", "ею", "єю",
        // Польські типові закінчення
        "ach", "ami", "owi", "iem", "ego", "emu", "ych", "ich", "ość", "ości", "enie", "anie",
        // Англійські типові закінчення
        "ings", "tion", "tions", "ment", "ments", "ness", "able", "ible", "ing", "ies", "ed", "es", "er", "ers", "ly"
    ];

    private static readonly HashSet<char> TrailingSingleVowelsAndInflections =
    [
        'а', 'я', 'о', 'е', 'є', 'и', 'і', 'ї', 'у', 'ю', 'ь', 'й',
        'a', 'e', 'i', 'o', 'u', 'y', 's', 'ę', 'ą'
    ];

    [GeneratedRegex("\"([^\"]+)\"", RegexOptions.Compiled)]
    private static partial Regex QuotedPhraseRegex();

    [GeneratedRegex(@"[\p{L}\p{N}_#\+]+", RegexOptions.Compiled)]
    private static partial Regex WordTokenRegex();

    /// <summary>
    /// Нормалізує пробіли перед записом у BookPagesFts (зменшує обсяг FTS5-індексу на ~20%).
    /// </summary>
    public static string NormalizeWhitespaceForIndex(string? rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText))
            return string.Empty;

        return Regex.Replace(rawText, @"\s+", " ").Trim();
    }

    /// <summary>
    /// Перетворює користувацький пошуковий запит у безпечний вираз SQLite FTS5.
    /// Слова >= 4 символів без лапок автоматично перетворюються на префіксні морфологічні токени (напр., "нейронні мережі" -> нейрон* AND мереж*).
    /// </summary>
    public static string BuildFtsMatchQuery(string? rawQuery)
    {
        if (string.IsNullOrWhiteSpace(rawQuery))
            return string.Empty;

        string input = rawQuery.Trim();
        var clauses = new List<string>();

        // 1. Виділяємо точні фрази в лапках "..." (якщо кількість лапок парна або є закриті фрази)
        var quotedMatches = QuotedPhraseRegex().Matches(input);
        foreach (Match m in quotedMatches)
        {
            string phrase = SanitizePhraseContent(m.Groups[1].Value);
            if (!string.IsNullOrWhiteSpace(phrase))
            {
                clauses.Add($"\"{phrase}\"");
            }
        }

        // Видаляємо оброблені лапкові фрази з решти рядка
        string remainder = QuotedPhraseRegex().Replace(input, " ");

        // 2. Розбираємо окремі слова та застосовуємо морфологічний префіксинг
        var wordMatches = WordTokenRegex().Matches(remainder);
        foreach (Match wm in wordMatches)
        {
            string token = wm.Value.Trim('_');
            if (string.IsNullOrWhiteSpace(token))
                continue;

            // Ігноруємо зарезервовані булеві оператори FTS5, якщо користувач написав їх великими літерами
            if (token.Equals("AND", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("OR", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("NOT", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("NEAR", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // Якщо токен містить спецсимволи типу C# або C++, огортаємо в лапки
            if (token.Contains('#') || token.Contains('+'))
            {
                clauses.Add($"\"{SanitizePhraseContent(token)}\"");
                continue;
            }

            string cleanAlphaNum = SanitizeWordToken(token);
            if (string.IsNullOrEmpty(cleanAlphaNum))
                continue;

            if (cleanAlphaNum.Length >= 4 && cleanAlphaNum.All(char.IsLetter))
            {
                string stem = StemWordForPrefixSearch(cleanAlphaNum);
                clauses.Add($"{stem}*");
            }
            else if (cleanAlphaNum.Length == 3)
            {
                clauses.Add($"{cleanAlphaNum}*");
            }
            else
            {
                clauses.Add($"\"{cleanAlphaNum}\"");
            }
        }

        if (clauses.Count == 0)
        {
            string fallback = SanitizeWordToken(input);
            return string.IsNullOrEmpty(fallback) ? string.Empty : $"\"{fallback}\"";
        }

        return string.Join(" AND ", clauses.Distinct(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Комбінує базовий запит користувача з розширеними ШІ-термінами (синоніми та переклади UA/EN/PL) через оператор OR.
    /// </summary>
    public static string BuildHybridExpandedFtsQuery(string originalQuery, IEnumerable<string>? aiCandidatePhrases)
    {
        string baseFts = BuildFtsMatchQuery(originalQuery);
        if (string.IsNullOrWhiteSpace(baseFts))
            return string.Empty;

        var orGroups = new List<string> { $"({baseFts})" };

        if (aiCandidatePhrases != null)
        {
            foreach (string candidate in aiCandidatePhrases)
            {
                if (string.IsNullOrWhiteSpace(candidate))
                    continue;

                string candidateFts = BuildFtsMatchQuery(candidate);
                if (!string.IsNullOrWhiteSpace(candidateFts) &&
                    !string.Equals(candidateFts, baseFts, StringComparison.OrdinalIgnoreCase))
                {
                    string wrapped = $"({candidateFts})";
                    if (!orGroups.Contains(wrapped, StringComparer.OrdinalIgnoreCase))
                    {
                        orGroups.Add(wrapped);
                    }
                }

                if (orGroups.Count >= 8)
                    break;
            }
        }

        return orGroups.Count == 1 ? baseFts : string.Join(" OR ", orGroups);
    }

    /// <summary>
    /// Витягує чисті корені/слова для підсвічування знайденого тексту на сторінці в AllReaderBook (--highlight).
    /// </summary>
    public static string ExtractHighlightTerms(string? rawQuery, IEnumerable<string>? aiTerms = null)
    {
        var terms = new List<string>();
        if (!string.IsNullOrWhiteSpace(rawQuery))
        {
            foreach (Match m in WordTokenRegex().Matches(rawQuery))
            {
                string word = m.Value.Trim();
                if (word.Length >= 2)
                {
                    string stem = word.Length >= 4 && word.All(char.IsLetter)
                        ? StemWordForPrefixSearch(word)
                        : word;
                    if (!terms.Contains(stem, StringComparer.OrdinalIgnoreCase))
                        terms.Add(stem);
                }
            }
        }

        if (aiTerms != null)
        {
            foreach (string aiPhrase in aiTerms.Take(4))
            {
                foreach (Match m in WordTokenRegex().Matches(aiPhrase))
                {
                    string word = m.Value.Trim();
                    if (word.Length >= 3)
                    {
                        string stem = word.Length >= 5 && word.All(char.IsLetter)
                            ? StemWordForPrefixSearch(word)
                            : word;
                        if (!terms.Contains(stem, StringComparer.OrdinalIgnoreCase))
                            terms.Add(stem);
                    }
                }
            }
        }

        return terms.Count > 0 ? string.Join(" ", terms.Take(6)) : (rawQuery?.Trim() ?? string.Empty);
    }

    /// <summary>
    /// Обрізає типові закінчення слів довжиною >= 4 символів, залишаючи корінь >= 3 символів.
    /// </summary>
    public static string StemWordForPrefixSearch(string word)
    {
        if (string.IsNullOrWhiteSpace(word) || word.Length < 4)
            return word;

        string lower = word.ToLowerInvariant();

        foreach (string suffix in MultiCharInflections)
        {
            if (lower.EndsWith(suffix, StringComparison.Ordinal) && lower.Length - suffix.Length >= 3)
            {
                string candidate = lower[..^suffix.Length];
                // Додатково обрізаємо прикінцеву голосну або м'який знак, якщо корінь лишається >= 3 символів (напр. "нейронні" -> "нейронн" -> "нейрон")
                if (candidate.Length >= 5 && candidate[^1] == candidate[^2])
                {
                    candidate = candidate[..^1];
                }
                return candidate;
            }
        }

        // Якщо слово закінчується на типову флексію (голосну або -й/-ь), відсікаємо 1–2 символи зі збереженням >= 3 символів
        int trimCount = 0;
        while (lower.Length - trimCount > 3 &&
               trimCount < 2 &&
               TrailingSingleVowelsAndInflections.Contains(lower[lower.Length - 1 - trimCount]))
        {
            trimCount++;
        }

        string result = trimCount > 0 ? lower[..^trimCount] : lower;
        if (result.Length >= 5 && result[^1] == result[^2])
        {
            result = result[..^1];
        }

        return result;
    }

    private static string SanitizePhraseContent(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        var sb = new StringBuilder(raw.Length);
        foreach (char c in raw)
        {
            if (char.IsLetterOrDigit(c) || c == ' ' || c == '#' || c == '+' || c == '.' || c == '_')
                sb.Append(c);
            else
                sb.Append(' ');
        }

        return Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
    }

    private static string SanitizeWordToken(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (char c in raw)
        {
            if (char.IsLetterOrDigit(c))
                sb.Append(c);
        }
        return sb.ToString();
    }
}
