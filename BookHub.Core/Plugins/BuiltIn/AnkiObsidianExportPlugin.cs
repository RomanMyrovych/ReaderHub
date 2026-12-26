using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using BookHub.Core.Reliability;

namespace BookHub.Core.Plugins.BuiltIn;

/// <summary>
/// Еталонний плагін експорту (IExportPlugin), який експортує виділені цитати, нотатки та закладки книги:
/// 1) У формат навчальних флеш-карток Anki (.tsv),
/// 2) У розширений конспект Obsidian Callouts (.md),
/// 3) У структурований JSON-пакет для Notion / Readwise.
/// </summary>
public sealed class AnkiObsidianExportPlugin : IExportPlugin
{
    private IPluginHostContext? _context;

    public string Id => "bookhub.export.study-cards";
    public string Name => "Anki Flashcards, Obsidian Callouts & Readwise JSON Exporter";
    public string Version => "1.1.0";
    public string Author => "ReaderHub Core Team";
    public string Description => "Експорт цитат, конспектів і закладок книги у флеш-картки Anki (.tsv), структуровані Callout-нотатки Obsidian (.md) та JSON для Readwise/Notion.";

    public IReadOnlyList<ExportFormatDescriptor> SupportedFormats { get; } =
    [
        new ExportFormatDescriptor(
            "anki-tsv",
            "Anki Flashcards (.tsv)",
            ".tsv",
            "Таблиця флеш-карток (Питання/Коментар -> Цитата + Джерело) для імпорту в Anki"),
        new ExportFormatDescriptor(
            "obsidian-callouts",
            "Obsidian Study Callouts (.md)",
            ".md",
            "Розширений конспект із YAML-фронтматером та кольоровими блоками [!quote] / [!note]"),
        new ExportFormatDescriptor(
            "readwise-json",
            "Readwise / Notion Highlights (.json)",
            ".json",
            "Структурований JSON-файл з усіма цитатами, сторінками та метаданими книги")
    ];

    public Task InitializeAsync(IPluginHostContext context, CancellationToken ct = default)
    {
        _context = context;
        _context.LogInfo(Id, "Плагін експорту навчальних карток Anki/Obsidian ініціалізовано.");
        return Task.CompletedTask;
    }

    public async Task<OperationResult<BookExportResult>> ExportAsync(
        BookExportPayload payload,
        CancellationToken ct = default)
    {
        if (payload?.Book == null)
            return OperationResult<BookExportResult>.Failure("Не передано книгу для експорту.");

        try
        {
            string targetDir = string.IsNullOrWhiteSpace(payload.TargetDirectory)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ReaderHub_Exports")
                : payload.TargetDirectory;

            Directory.CreateDirectory(targetDir);

            string safeTitle = SanitizeFileName(string.IsNullOrWhiteSpace(payload.Book.Title)
                ? Path.GetFileNameWithoutExtension(payload.Book.FilePath)
                : payload.Book.Title);

            string formatId = string.IsNullOrWhiteSpace(payload.ExportFormatId) ? "obsidian-callouts" : payload.ExportFormatId.ToLowerInvariant();
            var annotations = payload.Annotations ?? [];

            switch (formatId)
            {
                case "anki-tsv":
                {
                    string filePath = Path.Combine(targetDir, $"{safeTitle}_anki_cards.tsv");
                    var sb = new StringBuilder();
                    sb.AppendLine("#separator:tab");
                    sb.AppendLine("#html:true");
                    sb.AppendLine("#tags column:4");

                    int count = 0;
                    foreach (var ann in annotations)
                    {
                        string front = !string.IsNullOrWhiteSpace(ann.CommentText)
                            ? EscapeTsv(ann.CommentText)
                            : $"Ключова теза з «{EscapeTsv(payload.Book.Title)}» (стор. {ann.PageNumber})";

                        string back = !string.IsNullOrWhiteSpace(ann.QuoteText)
                            ? $"<blockquote>{EscapeTsv(ann.QuoteText)}</blockquote><br><small>— {EscapeTsv(payload.Book.Author)}, «{EscapeTsv(payload.Book.Title)}», стор. {ann.PageNumber}</small>"
                            : EscapeTsv(ann.CommentText);

                        string source = $"{EscapeTsv(payload.Book.Title)} (p. {ann.PageNumber})";
                        string tags = $"ReaderHub {SanitizeTag(payload.Book.Category)}";

                        sb.AppendLine($"{front}\t{back}\t{source}\t{tags}");
                        count++;
                    }

                    if (count == 0)
                    {
                        sb.AppendLine($"Про що книга «{EscapeTsv(payload.Book.Title)}»?\tАвтор: {EscapeTsv(payload.Book.Author)}. Категорія: {EscapeTsv(payload.Book.Category)}\t{EscapeTsv(payload.Book.Title)}\tReaderHub");
                        count = 1;
                    }

                    await File.WriteAllTextAsync(filePath, sb.ToString(), new UTF8Encoding(false), ct);
                    return OperationResult<BookExportResult>.Success(new BookExportResult
                    {
                        OutputFilePath = filePath,
                        ExportedItemsCount = count,
                        Summary = $"Експортовано {count} флеш-карток Anki у файл {Path.GetFileName(filePath)}"
                    });
                }

                case "readwise-json":
                {
                    string filePath = Path.Combine(targetDir, $"{safeTitle}_highlights.json");
                    var exportObj = new
                    {
                        book = new
                        {
                            title = payload.Book.Title,
                            author = payload.Book.Author,
                            category = payload.Book.Category,
                            isbn = payload.Book.Isbn,
                            publishYear = payload.Book.PublishYear,
                            publisher = payload.Book.Publisher
                        },
                        exportedAt = DateTime.UtcNow.ToString("O"),
                        highlights = annotations.Select(a => new
                        {
                            page = a.PageNumber,
                            quote = a.QuoteText,
                            note = a.CommentText,
                            color = a.HighlightColor,
                            isBookmark = a.IsBookmark,
                            createdAt = a.CreatedAt.ToString("O")
                        }).ToList()
                    };

                    string json = JsonSerializer.Serialize(exportObj, new JsonSerializerOptions { WriteIndented = true });
                    await File.WriteAllTextAsync(filePath, json, Encoding.UTF8, ct);
                    return OperationResult<BookExportResult>.Success(new BookExportResult
                    {
                        OutputFilePath = filePath,
                        ExportedItemsCount = annotations.Count,
                        Summary = $"Експортовано {annotations.Count} записів у JSON ({Path.GetFileName(filePath)})"
                    });
                }

                default: // obsidian-callouts
                {
                    string filePath = Path.Combine(targetDir, $"{safeTitle}_study_notes.md");
                    var sb = new StringBuilder();
                    sb.AppendLine("---");
                    sb.AppendLine($"title: \"{payload.Book.Title.Replace("\"", "\\\"")}\"");
                    sb.AppendLine($"author: \"{payload.Book.Author.Replace("\"", "\\\"")}\"");
                    sb.AppendLine($"category: \"{payload.Book.Category}\"");
                    if (payload.Book.PublishYear.HasValue) sb.AppendLine($"year: {payload.Book.PublishYear.Value}");
                    if (!string.IsNullOrWhiteSpace(payload.Book.Isbn)) sb.AppendLine($"isbn: \"{payload.Book.Isbn}\"");
                    sb.AppendLine($"exported: {DateTime.Now:yyyy-MM-dd HH:mm}");
                    sb.AppendLine("tags: [readerhub, book-notes]");
                    sb.AppendLine("---");
                    sb.AppendLine();
                    sb.AppendLine($"# 📚 {payload.Book.Title}");
                    sb.AppendLine($"**Автор:** {payload.Book.Author} | **Категорія:** `{payload.Book.Category}`");
                    sb.AppendLine();

                    if (annotations.Count == 0)
                    {
                        sb.AppendLine("> [!info] Нотатки відсутні");
                        sb.AppendLine("> Додайте виділення або закладки під час читання книги у ReaderHub.");
                    }
                    else
                    {
                        foreach (var ann in annotations.OrderBy(a => a.PageNumber))
                        {
                            string calloutType = ann.IsBookmark ? "bookmark" : "quote";
                            sb.AppendLine($"> [!{calloutType}] Сторінка {ann.PageNumber} ({ann.CreatedAt:yyyy-MM-dd})");
                            if (!string.IsNullOrWhiteSpace(ann.QuoteText))
                            {
                                foreach (var line in ann.QuoteText.Split('\n'))
                                    sb.AppendLine($"> {line.TrimEnd('\r')}");
                            }
                            if (!string.IsNullOrWhiteSpace(ann.CommentText))
                            {
                                sb.AppendLine(">");
                                sb.AppendLine($"> **💡 Коментар:** {ann.CommentText.Trim()}");
                            }
                            sb.AppendLine();
                        }
                    }

                    await File.WriteAllTextAsync(filePath, sb.ToString(), Encoding.UTF8, ct);
                    return OperationResult<BookExportResult>.Success(new BookExportResult
                    {
                        OutputFilePath = filePath,
                        ExportedItemsCount = annotations.Count,
                        Summary = $"Експортовано конспект Obsidian ({annotations.Count} цитат/нотаток)"
                    });
                }
            }
        }
        catch (Exception ex)
        {
            _context?.LogError(Id, "Помилка експорту нотаток", ex);
            return OperationResult<BookExportResult>.Failure($"Помилка експорту: {ex.Message}");
        }
    }

    private static string EscapeTsv(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;
        return input.Replace("\t", " ").Replace("\r", "").Replace("\n", "<br>").Trim();
    }

    private static string SanitizeTag(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return "General";
        return Regex.Replace(input.Trim(), @"\s+", "_");
    }

    private static string SanitizeFileName(string name)
    {
        foreach (char c in Path.GetInvalidFileNameChars())
        {
            name = name.Replace(c, '_');
        }
        return name.Length > 80 ? name.Substring(0, 80).Trim() : name.Trim();
    }

    public ValueTask DisposeAsync()
    {
        return ValueTask.CompletedTask;
    }
}
