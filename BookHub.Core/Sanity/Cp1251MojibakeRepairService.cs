using System;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace BookHub.Core.Sanity;

/// <summary>
/// Автоматичний детектор та відновлювач CP1251/Latin-1/Windows-1252 кракозябрів (mojibake),
/// зокрема українських та російських метаданих PDF/DjVu/FB2 (наприклад:
/// "ÍÀÖ²ÎÍÀËÜÍÀ ÀÊÀÄÅÌ²ß ÍÀÓÊ ÓÊÐÀ¯ÍÈ" -> "НАЦІОНАЛЬНА АКАДЕМІЯ НАУК УКРАЇНИ",
/// "ÑºÑ’Microsoft Word - ..." -> очищення префікса BOM та Microsoft Word).
/// </summary>
public static class Cp1251MojibakeRepairService
{
    private static readonly Encoding Win1251;
    private static readonly Encoding Win1252;
    private static readonly Encoding Latin1 = Encoding.Latin1;

    static Cp1251MojibakeRepairService()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Win1251 = Encoding.GetEncoding(1251);
        Win1252 = Encoding.GetEncoding(1252);
    }

    /// <summary>
    /// Перевіряє, чи містить рядок типові символи CP1251-in-Latin1 кракозябрів
    /// (діапазон 0xC0..0xFF: À-ÿ, а також українські ² ³ ¯ ¿ ª º ¥ ´ ¨ ¸).
    /// </summary>
    public static bool HasMojibake(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;

        int mojibakeCount = 0;
        foreach (char c in text)
        {
            if (IsMojibakeChar(c))
            {
                mojibakeCount++;
                if (mojibakeCount >= 2) return true;
            }
        }

        // Одиночний символ кракозябри у короткому токені або BOM-префікс
        if (text.StartsWith("Ñº", StringComparison.Ordinal) ||
            text.StartsWith("ï»¿", StringComparison.Ordinal) ||
            text.StartsWith("þÿ", StringComparison.Ordinal) ||
            text.StartsWith("ÿþ", StringComparison.Ordinal))
        {
            return true;
        }

        return false;
    }

    private static bool IsMojibakeChar(char c)
    {
        // Латиниця з діакритикою 0xC0..0xFF (А..я у Windows-1251)
        if (c >= '\u00C0' && c <= '\u00FF' && c != '\u00D7' && c != '\u00F7')
            return true;

        // Українські літери І, і, Ї, ї, Є, є, Ґ, ґ, Ё, ё у позиціях Windows-1251, прочитаних як Latin-1/Win1252
        return c is '\u00B2' or '\u00B3' or '\u00AF' or '\u00BF'
                 or '\u00AA' or '\u00BA' or '\u00A5' or '\u00B4'
                 or '\u00A8' or '\u00B8';
    }

    private static bool IsCyrillicChar(char c)
    {
        return (c >= '\u0400' && c <= '\u04FF');
    }

    /// <summary>
    /// Намагається відновити пошкоджений текст із кракозябрами CP1251 -> UTF-8 (підтримує гібридні рядки,
    /// де частина слів вже є кирилицею, а частина — у Latin-1/CP1251 mojibake), а також очищує технічні
    /// префікси "ÑºÑ’Microsoft Word - " або "Microsoft Word - ".
    /// </summary>
    public static string Repair(string? input, out bool wasRepaired)
    {
        wasRepaired = false;
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;

        string working = input.Trim();

        // 1. Очищення BOM-артефактів на початку рядка ("ÑºÑ’", "ï»¿", "þÿ", "ÿþ")
        string[] bomPrefixes = ["ÑºÑ’", "ÑºÑ'", "ï»¿", "þÿ", "ÿþ", "Ã¯Â»Â¿"];
        foreach (var prefix in bomPrefixes)
        {
            if (working.StartsWith(prefix, StringComparison.Ordinal))
            {
                working = working.Substring(prefix.Length).TrimStart();
                wasRepaired = true;
            }
        }

        // 2. Якщо є префікс "Microsoft Word - ", знімаємо його та суфікс .doc/.docx
        if (working.StartsWith("Microsoft Word - ", StringComparison.OrdinalIgnoreCase))
        {
            working = working.Substring("Microsoft Word - ".Length).Trim();
            if (working.EndsWith(".docx", StringComparison.OrdinalIgnoreCase))
                working = working[..^5].Trim();
            else if (working.EndsWith(".doc", StringComparison.OrdinalIgnoreCase))
                working = working[..^4].Trim();
            wasRepaired = true;
        }

        if (!HasMojibake(working))
        {
            return working;
        }

        // 3. Потокенне відновлення (дозволяє коректно обробляти гібридні рядки на кшталт "Зміст 1 ÍÀÖ²ÎÍÀËÜÍÀ...")
        var parts = Regex.Split(working, @"(\s+)");
        var sb = new StringBuilder(working.Length);

        foreach (var part in parts)
        {
            if (string.IsNullOrEmpty(part) || string.IsNullOrWhiteSpace(part))
            {
                sb.Append(part);
                continue;
            }

            if (ContainsMojibakeToken(part))
            {
                string decoded = DecodeMojibakeToken(part);
                if (!string.Equals(decoded, part, StringComparison.Ordinal))
                {
                    wasRepaired = true;
                    sb.Append(decoded);
                    continue;
                }
            }

            sb.Append(part);
        }

        string result = sb.ToString().Trim();

        // Повторна перевірка на "Microsoft Word - " після розкодування
        if (result.StartsWith("Microsoft Word - ", StringComparison.OrdinalIgnoreCase))
        {
            result = result.Substring("Microsoft Word - ".Length).Trim();
            if (result.EndsWith(".docx", StringComparison.OrdinalIgnoreCase))
                result = result[..^5].Trim();
            else if (result.EndsWith(".doc", StringComparison.OrdinalIgnoreCase))
                result = result[..^4].Trim();
            wasRepaired = true;
        }

        return result;
    }

    private static bool ContainsMojibakeToken(string token)
    {
        int mojibakeChars = 0;
        foreach (char c in token)
        {
            if (IsMojibakeChar(c))
                mojibakeChars++;
        }
        return mojibakeChars >= 1;
    }

    private static string DecodeMojibakeToken(string token)
    {
        try
        {
            // Перетворюємо кожен символ у байт за таблицею Windows-1252 / Latin-1
            byte[] rawBytes = new byte[token.Length];
            for (int i = 0; i < token.Length; i++)
            {
                char c = token[i];
                if (c <= '\u00FF')
                {
                    rawBytes[i] = (byte)c;
                }
                else
                {
                    // Пробуємо закодувати через Windows-1252 (для символів 0x80..0x9F, напр. ’ ‚ “ ” • – —)
                    byte[] b1252 = Win1252.GetBytes(new[] { c });
                    rawBytes[i] = b1252.Length > 0 ? b1252[0] : (byte)'?';
                }
            }

            string candidate = Win1251.GetString(rawBytes);

            int cyrCount = candidate.Count(IsCyrillicChar);
            if (cyrCount > 0)
            {
                return candidate;
            }
        }
        catch (Exception logEx)
        {
            BookHub.Core.Reliability.AppLogger.Debug(logEx, "Cp1251MojibakeRepairService.cs catch fallback.");
            // Якщо не вдалося, повертаємо оригінал
        }

        return token;
    }
}
