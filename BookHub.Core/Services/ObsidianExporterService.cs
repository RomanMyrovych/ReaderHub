using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using BookHub.Core.Models;
using BookHub.Core.Reliability;

namespace BookHub.Core.Services;

/// <summary>
/// Fault-tolerant export service for transmitting recognized OCR text snippets, quotes,
/// and reading notes directly into local Obsidian vaults according to user-customizable templates.
/// </summary>
public static class ObsidianExporterService
{
    public const string DefaultTemplate =
@"> {quote}

— **{title}** ({author})
- 📖 Сторінка: {page} / {total_pages}
- 📁 Файл: `{filename}`
- 🔗 Посилання: [{title}]({link})
- 📅 Додано: {date}";

    public static readonly string[] KnownObsidianPaths =
    [
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Obsidian\Obsidian.exe"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Obsidian\Obsidian.exe"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Obsidian\Obsidian.exe"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Obsidian\Obsidian.exe")
    ];

    public static string DetectObsidianExecutablePath(string? preferredPath = null)
    {
        if (!string.IsNullOrWhiteSpace(preferredPath))
        {
            if (File.Exists(preferredPath)) return preferredPath;
            if (Directory.Exists(preferredPath))
            {
                string exeInDir = Path.Combine(preferredPath, "Obsidian.exe");
                if (File.Exists(exeInDir)) return exeInDir;
            }
        }

        foreach (var path in KnownObsidianPaths)
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path)) return path;
        }

        // Пошук у системному PATH
        string? envPath = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(envPath))
        {
            foreach (string rawDir in envPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                try
                {
                    string candidate = Path.Combine(rawDir, "Obsidian.exe");
                    if (File.Exists(candidate)) return candidate;
                }
                catch (Exception logEx)
                {
                    BookHub.Core.Reliability.AppLogger.Debug(logEx, "ObsidianExporterService.cs catch fallback.");
                    // Skip invalid PATH entry
                }
            }
        }

        return string.Empty;
    }

    public static string FormatTemplate(
        string? template,
        string quote,
        string title,
        string author,
        int page,
        int totalPages,
        string fileName,
        string filePath,
        string? isbn = null,
        string? doi = null,
        string? publisher = null,
        int? year = null,
        string? fileHash = null)
    {
        string tpl = string.IsNullOrWhiteSpace(template) ? DefaultTemplate : template;

        string safeQuote = quote.Trim();
        string safeTitle = string.IsNullOrWhiteSpace(title) ? Path.GetFileNameWithoutExtension(fileName) : title;
        string safeAuthor = string.IsNullOrWhiteSpace(author) ? "Невідомий автор" : author;
        string safePage = Math.Max(1, page).ToString();
        string safeTotalPages = Math.Max(1, totalPages).ToString();
        string safeFileName = string.IsNullOrWhiteSpace(fileName) ? Path.GetFileName(filePath) : fileName;
        string safeFilePath = filePath ?? string.Empty;
        string safeIsbn = isbn ?? "—";
        string safeDoi = doi ?? "—";
        string safePublisher = publisher ?? "—";
        string safeYear = year.HasValue ? year.Value.ToString() : "—";
        string dateFormatted = DateTime.Now.ToString("yyyy-MM-dd HH:mm");

        // readerhub:// deep link
        string deepLink = !string.IsNullOrWhiteSpace(fileHash)
            ? $"readerhub://open?hash={Uri.EscapeDataString(fileHash)}&page={safePage}"
            : $"file:///{safeFilePath.Replace('\\', '/')}#page={safePage}";

        return tpl
            .Replace("{quote}", safeQuote)
            .Replace("{title}", safeTitle)
            .Replace("{author}", safeAuthor)
            .Replace("{page}", safePage)
            .Replace("{total_pages}", safeTotalPages)
            .Replace("{filename}", safeFileName)
            .Replace("{filepath}", safeFilePath)
            .Replace("{isbn}", safeIsbn)
            .Replace("{doi}", safeDoi)
            .Replace("{publisher}", safePublisher)
            .Replace("{year}", safeYear)
            .Replace("{date}", dateFormatted)
            .Replace("{link}", deepLink);
    }

    public static OperationResult<string> ExportNote(
        string? vaultPath,
        string? template,
        string quote,
        BookRecord? book,
        int pageNumber,
        int totalPages,
        string? exportMode = "Append")
    {
        if (string.IsNullOrWhiteSpace(vaultPath))
        {
            return OperationResult<string>.Failure("Шлях до сховища Obsidian (Vault) не налаштовано. Будь ласка, вкажіть папку в налаштуваннях.");
        }

        try
        {
            if (!Directory.Exists(vaultPath))
            {
                Directory.CreateDirectory(vaultPath);
            }

            string title = book?.Title ?? "Цитати з книг";
            string author = book?.Author ?? "Невідомий автор";
            string filePath = book?.FilePath ?? string.Empty;
            string fileName = string.IsNullOrWhiteSpace(filePath) ? $"{title}.pdf" : Path.GetFileName(filePath);
            string? hash = book?.FileHash;

            string formattedText = FormatTemplate(
                template,
                quote,
                title,
                author,
                pageNumber,
                totalPages,
                fileName,
                filePath,
                book?.Isbn,
                book?.Doi,
                book?.Publisher,
                book?.PublishYear,
                hash);

            string safeBaseName = SanitizeFileName(title);
            if (string.IsNullOrWhiteSpace(safeBaseName))
            {
                safeBaseName = "Нотатка_ReaderHub";
            }

            string targetFile;
            bool isAppend = !string.Equals(exportMode, "NewNote", StringComparison.OrdinalIgnoreCase);

            if (isAppend)
            {
                targetFile = Path.Combine(vaultPath, $"{safeBaseName}.md");
                bool fileAlreadyExists = File.Exists(targetFile);

                var sb = new StringBuilder();
                if (!fileAlreadyExists)
                {
                    sb.AppendLine($"# {title}");
                    sb.AppendLine($"**Автор:** {author}");
                    if (!string.IsNullOrWhiteSpace(book?.Publisher))
                        sb.AppendLine($"**Видавництво:** {book.Publisher}");
                    if (book?.PublishYear.HasValue == true)
                        sb.AppendLine($"**Рік:** {book.PublishYear.Value}");
                    if (!string.IsNullOrWhiteSpace(book?.Isbn))
                        sb.AppendLine($"**ISBN:** {book.Isbn}");
                    sb.AppendLine();
                    sb.AppendLine("## Нотатки та розпізнані цитати");
                    sb.AppendLine();
                }
                else
                {
                    sb.AppendLine();
                    sb.AppendLine("---");
                    sb.AppendLine();
                }

                sb.AppendLine(formattedText);
                sb.AppendLine();

                var writeRes = SafeFileOperations.SafeAppendText(targetFile, sb.ToString());
                if (!writeRes.IsSuccess)
                {
                    return OperationResult<string>.Failure($"Не вдалося записати в файл нотатки: {writeRes.ErrorMessage}", writeRes.Exception);
                }
            }
            else
            {
                string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                targetFile = Path.Combine(vaultPath, $"{safeBaseName}_{timestamp}.md");

                var sb = new StringBuilder();
                sb.AppendLine($"# {title}");
                sb.AppendLine($"**Автор:** {author}");
                sb.AppendLine();
                sb.AppendLine(formattedText);
                sb.AppendLine();

                var writeRes = SafeFileOperations.SafeWriteAllText(targetFile, sb.ToString());
                if (!writeRes.IsSuccess)
                {
                    return OperationResult<string>.Failure($"Не вдалося зберегти нотатку: {writeRes.ErrorMessage}", writeRes.Exception);
                }
            }

            return OperationResult<string>.Success(targetFile);
        }
        catch (Exception ex)
        {
            return OperationResult<string>.Failure($"Помилка експорту в Obsidian: {ex.Message}", ex);
        }
    }

    public static string SanitizeFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Note";
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        return clean.Trim(' ', '.', '_');
    }
}
