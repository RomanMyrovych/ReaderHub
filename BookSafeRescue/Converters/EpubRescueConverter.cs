using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace BookSafeRescue.Converters
{
    public static class EpubRescueConverter
    {
        public static async Task ConvertAsync(
            string inputPath,
            string outputPath,
            Action<double, string>? onProgress,
            CancellationToken ct = default)
        {
            onProgress?.Invoke(0.05, "Аналіз EPUB контейнера...");

            using var inStream = new FileStream(inputPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var archive = new ZipArchive(inStream, ZipArchiveMode.Read, leaveOpen: false);

            var sb = new StringBuilder();
            var title = Path.GetFileNameWithoutExtension(inputPath);
            sb.AppendLine($"# {title}");
            sb.AppendLine();
            sb.AppendLine($"> *Врятовано за допомогою BookSafeRescue CLI з пошкодженого або нестандартного EPUB*");
            sb.AppendLine();

            var entries = archive.Entries;
            var htmlEntries = new System.Collections.Generic.List<ZipArchiveEntry>();

            foreach (var entry in entries)
            {
                var ext = Path.GetExtension(entry.FullName).ToLowerInvariant();
                if (ext is ".xhtml" or ".html" or ".htm")
                {
                    htmlEntries.Add(entry);
                }
            }

            // Сортуємо ентріси за ім'ям або шляхом для логічної послідовності розділів
            htmlEntries.Sort((a, b) => string.Compare(a.FullName, b.FullName, StringComparison.OrdinalIgnoreCase));

            int total = htmlEntries.Count;
            if (total == 0)
            {
                throw new InvalidOperationException("В EPUB архіві не знайдено жодного HTML/XHTML розділу з текстом.");
            }

            for (int i = 0; i < total; i++)
            {
                ct.ThrowIfCancellationRequested();
                var entry = htmlEntries[i];
                var pct = 0.10 + (0.85 * (i + 1) / total);
                onProgress?.Invoke(pct, $"Видобування розділу {i + 1}/{total} ({entry.Name})...");

                try
                {
                    using var entryStream = entry.Open();
                    using var reader = new StreamReader(entryStream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                    var html = await reader.ReadToEndAsync(ct);

                    var md = CleanHtmlToMarkdown(html);
                    if (!string.IsNullOrWhiteSpace(md))
                    {
                        sb.AppendLine(md);
                        sb.AppendLine();
                        sb.AppendLine("---");
                        sb.AppendLine();
                    }
                }
                catch (Exception ex)
                {
                    sb.AppendLine();
                    sb.AppendLine($"> [!WARNING] Не вдалося повністю прочитати розділ '{entry.Name}': {ex.Message}");
                    sb.AppendLine();
                }
            }

            onProgress?.Invoke(0.98, "Запис результуючого Markdown файлу...");
            await File.WriteAllTextAsync(outputPath, sb.ToString(), Encoding.UTF8, ct);
            onProgress?.Invoke(1.0, "EPUB успішно врятовано!");
        }

        private static string CleanHtmlToMarkdown(string html)
        {
            if (string.IsNullOrWhiteSpace(html))
                return string.Empty;

            // Видаляємо скрипти, стилі та коментарі
            html = Regex.Replace(html, @"<!--.*?-->", string.Empty, RegexOptions.Singleline);
            html = Regex.Replace(html, @"<style[^>]*>.*?</style>", string.Empty, RegexOptions.Singleline | RegexOptions.IgnoreCase);
            html = Regex.Replace(html, @"<script[^>]*>.*?</script>", string.Empty, RegexOptions.Singleline | RegexOptions.IgnoreCase);
            html = Regex.Replace(html, @"<head[^>]*>.*?</head>", string.Empty, RegexOptions.Singleline | RegexOptions.IgnoreCase);

            // Заголовки h1-h6
            html = Regex.Replace(html, @"<h1[^>]*>(.*?)</h1>", "\n\n# $1\n\n", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            html = Regex.Replace(html, @"<h2[^>]*>(.*?)</h2>", "\n\n## $1\n\n", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            html = Regex.Replace(html, @"<h3[^>]*>(.*?)</h3>", "\n\n### $1\n\n", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            html = Regex.Replace(html, @"<h4[^>]*>(.*?)</h4>", "\n\n#### $1\n\n", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            html = Regex.Replace(html, @"<h5[^>]*>(.*?)</h5>", "\n\n##### $1\n\n", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            html = Regex.Replace(html, @"<h6[^>]*>(.*?)</h6>", "\n\n###### $1\n\n", RegexOptions.Singleline | RegexOptions.IgnoreCase);

            // Абзаци та переноси
            html = Regex.Replace(html, @"<p[^>]*>(.*?)</p>", "\n\n$1\n\n", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            html = Regex.Replace(html, @"<br\s*/?>", "\n", RegexOptions.IgnoreCase);
            html = Regex.Replace(html, @"<blockquote[^>]*>(.*?)</blockquote>", "\n\n> $1\n\n", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            html = Regex.Replace(html, @"<li[^>]*>(.*?)</li>", "\n* $1", RegexOptions.Singleline | RegexOptions.IgnoreCase);

            // Жирний / Курсив
            html = Regex.Replace(html, @"<(strong|b)[^>]*>(.*?)</\1>", "**$2**", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            html = Regex.Replace(html, @"<(em|i)[^>]*>(.*?)</\1>", "*$2*", RegexOptions.Singleline | RegexOptions.IgnoreCase);

            // Видаляємо всі інші залишені HTML-теги
            html = Regex.Replace(html, @"<[^>]+>", string.Empty);

            // Розкодовуємо HTML сутності
            html = System.Net.WebUtility.HtmlDecode(html);

            // Нормалізація численних порожніх рядків
            html = Regex.Replace(html, @"\n{3,}", "\n\n");

            return html.Trim();
        }
    }
}
