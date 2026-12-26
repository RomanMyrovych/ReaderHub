using System;
using System.Collections.Generic;

namespace BookHub.Core.Conversion;

/// <summary>
/// Тип блоку у проміжному дереві документа BookDocumentAst.
/// </summary>
public enum BookBlockKind
{
    Paragraph,
    SubHeading,
    QuoteOrEpigraph,
    CodeBlock,
    PoemStanza,
    Divider
}

/// <summary>
/// Елемент тексту або блоку всередині розділу книги.
/// </summary>
public sealed class BookBlockNode
{
    public BookBlockKind Kind { get; set; } = BookBlockKind.Paragraph;
    public string Text { get; set; } = string.Empty;
    public int SubHeadingLevel { get; set; } = 2; // H2 або H3
}

/// <summary>
/// Розділ або глава книги у проміжному AST.
/// </summary>
public sealed class BookSectionNode
{
    public int Level { get; set; } = 1; // 1 = H1 (Глава), 2 = H2 (Підрозділ)
    public string Title { get; set; } = string.Empty;
    public List<BookBlockNode> Blocks { get; set; } = [];
}

/// <summary>
/// Універсальне проміжне представлення книги (BookDocumentAst) для взаємної конвертації
/// між FB2, EPUB, MOBI/AZW3, Markdown, TXT, PDF та E-Ink PDF зі збереженням структури.
/// </summary>
public sealed class BookDocumentAst
{
    public string Title { get; set; } = "Без назви";
    public string Author { get; set; } = "Невідомий автор";
    public string Language { get; set; } = "uk";
    public int? PublishYear { get; set; }
    public string? Publisher { get; set; }
    public string? Isbn { get; set; }
    public string? Description { get; set; }
    public byte[]? CoverImageBytes { get; set; }
    public string CoverMimeType { get; set; } = "image/jpeg";

    public List<BookSectionNode> Sections { get; set; } = [];

    /// <summary>
    /// Статистика очищення (колонтитули, відновлені заголовки) під час побудови AST.
    /// </summary>
    public int StrippedHeadersFootersCount { get; set; }
    public int ReconstructedHeadingsCount { get; set; }
}
