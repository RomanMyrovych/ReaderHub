using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using BookHub.Core.Models;

namespace BookHub.Core.Search;

public enum GlobalSearchMode
{
    Metadata = 0,
    FullTextFts = 1,
    HybridAi = 2
}

public sealed record BookPageIndexEntry(
    int LocationIndex,
    string LocationLabel,
    string PageContent);

public sealed class GlobalSearchFilterOptions
{
    public long? SectionId { get; init; }
    public long? CategoryId { get; init; }
    public long? ShelfId { get; init; }
    public string? FormatExtension { get; init; }
    public string? Language { get; init; }
}

/// <summary>
/// Окремий знайдений фрагмент (сніпет) на конкретній сторінці або в розділі книги.
/// Містить повну інформацію: назву книги, автора, номер сторінки, контекст з 1–2 речень із маркерами 【...】
/// та пошукові терміни для Deep-Link відкриття й підсвічування в AllReaderBook.
/// </summary>
public sealed class GlobalSearchSnippetMatch : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    private void Raise([CallerMemberName] string? prop = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));

    public long BookId { get; init; }
    public string BookTitle { get; init; } = string.Empty;
    public string BookAuthor { get; init; } = "Невідомий автор";
    public string BookFilePath { get; init; } = string.Empty;
    public string BookExtension { get; init; } = string.Empty;
    public string? BookCoverPath { get; init; }

    /// <summary>
    /// 1-based номер сторінки (для PDF/DJVU) або індекс блоку/сторінки (для EPUB/FB2/MD/TXT/DOCX).
    /// </summary>
    public int LocationIndex { get; init; } = 1;

    /// <summary>
    /// Людиночитабельна мітка місця: наприклад "Стор. 42" або "Глава 3: Архітектура • Стор. 18".
    /// </summary>
    public string LocationLabel { get; init; } = "Стор. 1";

    /// <summary>
    /// Очищений сніпет з 1–2 речень контексту, де знайдені слова обгорнуті в маркери 【...】.
    /// </summary>
    public string SnippetText { get; set; } = string.Empty;

    /// <summary>
    /// Оцінка BM25 з FTS5 (менше значення у SQLite FTS5 = вища релевантність).
    /// </summary>
    public double Bm25Rank { get; init; }

    private double? _aiRelevanceScore;
    /// <summary>
    /// Семантична оцінка від ШІ Qwen2.5-Coder-1.5B [0..10] у режимі гібридного пошуку.
    /// </summary>
    public double? AiRelevanceScore
    {
        get => _aiRelevanceScore;
        set
        {
            if (_aiRelevanceScore != value)
            {
                _aiRelevanceScore = value;
                Raise();
                Raise(nameof(HasAiScore));
                Raise(nameof(AiScoreBadgeText));
            }
        }
    }

    public bool HasAiScore => AiRelevanceScore.HasValue;
    public string AiScoreBadgeText => AiRelevanceScore.HasValue ? $"✨ ШІ {AiRelevanceScore.Value:0.0}/10" : string.Empty;

    /// <summary>
    /// Рядок токенів для передачі у --highlight при відкритті AllReaderBook.exe.
    /// </summary>
    public string HighlightTerms { get; set; } = string.Empty;

    public string FormatBadge => BookExtension.TrimStart('.').ToUpperInvariant();
    public string PageBadgeText => string.IsNullOrWhiteSpace(LocationLabel) ? $"Стор. {LocationIndex}" : LocationLabel;
}

/// <summary>
/// Картка книги в результатах глобального повнотекстового пошуку з топ-3 сніпетами та можливістю розгорнути всі збіги.
/// </summary>
public sealed class GlobalSearchBookGroup : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    private void Raise([CallerMemberName] string? prop = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));

    public BookRecord Book { get; init; } = new();
    public int TotalMatchesInBook { get; set; }
    public double BestBm25Rank { get; set; }
    public double? BestAiScore { get; set; }

    public List<GlobalSearchSnippetMatch> AllSnippets { get; init; } = [];
    public ObservableCollection<GlobalSearchSnippetMatch> DisplayedSnippets { get; } = [];

    private bool _isExpanded;
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded != value)
            {
                _isExpanded = value;
                RebuildDisplayedSnippets();
                Raise();
                Raise(nameof(ExpandButtonText));
            }
        }
    }

    public bool HasMoreThanThreeSnippets => AllSnippets.Count > 3;

    public string ExpandButtonText => IsExpanded
        ? "▲ Згорнути до топ-3 збігів"
        : $"▼ Показати всі збіги у цій книзі ({AllSnippets.Count})";

    public string MatchesCountBadge => $"Збігів у книзі: {TotalMatchesInBook}";

    public void RebuildDisplayedSnippets()
    {
        DisplayedSnippets.Clear();
        var source = IsExpanded ? AllSnippets : AllSnippets.Take(3);
        foreach (var item in source)
        {
            DisplayedSnippets.Add(item);
        }
        Raise(nameof(HasMoreThanThreeSnippets));
        Raise(nameof(ExpandButtonText));
        Raise(nameof(MatchesCountBadge));
    }
}

public sealed record RagCitationItem(
    long BookId,
    string BookTitle,
    string BookAuthor,
    string BookFilePath,
    int PageNumber,
    string LocationLabel,
    string HighlightTerms)
{
    public string DisplayTag => $"[{BookTitle}, Стор. {PageNumber}]";
}

public sealed class RagSynthesisResult
{
    public bool IsSuccess { get; init; }
    public string SummaryText { get; init; } = string.Empty;
    public List<RagCitationItem> VerifiedCitations { get; init; } = [];
    public long ElapsedMilliseconds { get; init; }
}

public sealed class GlobalSearchResponse
{
    public string OriginalQuery { get; init; } = string.Empty;
    public string ExecutedFtsQuery { get; init; } = string.Empty;
    public string HighlightTerms { get; init; } = string.Empty;
    public string? AiExpandedTermsDisplay { get; set; }
    public long ElapsedMilliseconds { get; set; }
    public int TotalMatchesCount { get; set; }
    public int MatchedBooksCount { get; set; }
    public List<GlobalSearchBookGroup> BookGroups { get; init; } = [];
    public List<GlobalSearchSnippetMatch> FlatMatches { get; init; } = [];
}
