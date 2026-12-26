using BookHub.Core.Sanity;

using BookHub.Core.Observability;

using BookHub.Core.Parsers;

using BookHub.Core.Pdf;

using BookHub.App.Views;

using System.Collections.ObjectModel;

using System.Diagnostics;

using System.IO;

using System.Text;

using System.Windows;

using BookHub.App.Services;
using BookHub.Core.Services.Indexing;
using BookHub.Core.Data;
using BookHub.Core.Models;
using BookHub.Core.Ai;
using BookHub.Core.Search;
using BookHub.Core.Services;

using CommunityToolkit.Mvvm.ComponentModel;

using CommunityToolkit.Mvvm.Input;

using Microsoft.Win32;

namespace BookHub.App.ViewModels;

public partial class MainViewModel : ObservableObject, IDisposable

{

public async Task ApplyFilterAsync()

{

int filterVersion = ++_filterApplicationVersion;

IEnumerable<BookRecord> query = _allBooks;

// 1. Virtual Shelf filter

if (_activeShelfBookIds != null)

{

query = query.Where(b => _activeShelfBookIds.Contains(b.Id));

}

// 2. Smart Collection dynamic rule filter

if (_activeSmartCollection != null)

{

var sc = _activeSmartCollection;

if (!string.IsNullOrWhiteSpace(sc.KeywordRule))

{

query = query.Where(b =>

b.Title.Contains(sc.KeywordRule, StringComparison.OrdinalIgnoreCase) ||

b.Tags.Contains(sc.KeywordRule, StringComparison.OrdinalIgnoreCase) ||

b.Category.Contains(sc.KeywordRule, StringComparison.OrdinalIgnoreCase));

}

if (!string.IsNullOrWhiteSpace(sc.FormatRule))

{

query = query.Where(b => b.Extension.Equals(sc.FormatRule, StringComparison.OrdinalIgnoreCase));

}

if (sc.StatusRule.HasValue)

{

query = query.Where(b => (int)b.Status == sc.StatusRule.Value);

}

if (sc.AddedThisYearOnly == 1)

{

int currentYear = DateTime.Now.Year;

query = query.Where(b => b.AddedAt.Year == currentYear);

}

}

// 3. Format filter (Default: ALL formats active; if none selected or ALL, show all books)

bool hasFormatFilter = !string.IsNullOrWhiteSpace(SelectedFormat) &&

!SelectedFormat.Equals("ALL", StringComparison.OrdinalIgnoreCase) &&

!SelectedFormat.Equals("Усі", StringComparison.OrdinalIgnoreCase) &&

!SelectedFormat.Equals("Усі (All)", StringComparison.OrdinalIgnoreCase);

if (hasFormatFilter)

{

if (SelectedFormat.Equals("DOCX", StringComparison.OrdinalIgnoreCase))

{

query = query.Where(b => b.Extension is ".docx" or ".doc" or ".odt" or ".rtf" or ".txt" or ".html" or ".htm" or ".md" or ".pptx" or ".xlsx");

}

else if (SelectedFormat.Equals("MOBI", StringComparison.OrdinalIgnoreCase))

{

query = query.Where(b => b.Extension is ".mobi" or ".azw" or ".azw3");

}

else if (SelectedFormat.Equals("CBZ", StringComparison.OrdinalIgnoreCase))

{

query = query.Where(b => b.Extension is ".cbz" or ".cbr" or ".djvu");

}

else

{

string extTarget = "." + SelectedFormat.ToLowerInvariant().TrimStart('.');

query = query.Where(b => b.Extension.Equals(extTarget, StringComparison.OrdinalIgnoreCase));

}

}

// 4. Reading Status filter (Default: ALL statuses active; show Reading, Plan, Completed, and None)

bool hasStatusFilter = !string.IsNullOrWhiteSpace(SelectedStatusFilter) &&

!SelectedStatusFilter.Equals("ALL", StringComparison.OrdinalIgnoreCase) &&

!SelectedStatusFilter.Equals("Усі", StringComparison.OrdinalIgnoreCase);

if (hasStatusFilter)

{

ReadingStatus targetStatus = SelectedStatusFilter switch

{

"Reading" => ReadingStatus.Reading,

"Completed" => ReadingStatus.Completed,

"Plan" => ReadingStatus.Plan,

_ => ReadingStatus.None

};

query = query.Where(b => b.Status == targetStatus);

}

// 5. Category, Author, Tag filters

if (!string.IsNullOrWhiteSpace(SelectedCategory) &&

!SelectedCategory.Equals("Усі категорії", StringComparison.OrdinalIgnoreCase) &&

!SelectedCategory.Equals("ALL", StringComparison.OrdinalIgnoreCase) &&

!SelectedCategory.Equals("All Categories", StringComparison.OrdinalIgnoreCase))

{

query = query.Where(b => string.Equals(b.Category, SelectedCategory, StringComparison.OrdinalIgnoreCase));

}

if (!string.IsNullOrWhiteSpace(SelectedAuthor) &&

!SelectedAuthor.Equals("Усі автори", StringComparison.OrdinalIgnoreCase) &&

!SelectedAuthor.Equals("ALL", StringComparison.OrdinalIgnoreCase) &&

!SelectedAuthor.Equals("All Authors", StringComparison.OrdinalIgnoreCase))

{

query = query.Where(b => string.Equals(b.Author, SelectedAuthor, StringComparison.OrdinalIgnoreCase));

}

if (!string.IsNullOrWhiteSpace(SelectedTag) &&

!SelectedTag.Equals("Усі теги", StringComparison.OrdinalIgnoreCase) &&

!SelectedTag.Equals("ALL", StringComparison.OrdinalIgnoreCase) &&

!SelectedTag.Equals("All Tags", StringComparison.OrdinalIgnoreCase))

{

query = query.Where(b => !string.IsNullOrWhiteSpace(b.Tags) &&

b.Tags.Contains(SelectedTag, StringComparison.OrdinalIgnoreCase));

}

// 5b. Strict 4-Level Hierarchy Filter (Library -> Section -> Category -> Shelf)

if (SelectedFilterShelf != null && SelectedFilterShelf.Id > 0)

{

query = query.Where(b => b.ShelfId == SelectedFilterShelf.Id);

}

else if (SelectedFilterCategory != null && SelectedFilterCategory.Id > 0)

{

query = query.Where(b => b.CategoryId == SelectedFilterCategory.Id);

}

else if (SelectedFilterSection != null && SelectedFilterSection.Id == -2)

{

query = query.Where(b => !b.SectionId.HasValue || b.SectionId.Value <= 0);

}

else if (SelectedFilterSection != null && SelectedFilterSection.Id > 0)

{

query = query.Where(b => b.SectionId == SelectedFilterSection.Id);

}

// 5c. Multi-Criteria Advanced Filters (Management Mode)

if (IsManagementMode)

{

if (!string.IsNullOrWhiteSpace(AdvSearchTitle))

{

string titleTrim = AdvSearchTitle.Trim();

query = query.Where(b => b.Title.Contains(titleTrim, StringComparison.OrdinalIgnoreCase));

}

if (!string.IsNullOrWhiteSpace(AdvSearchAuthor))

{

string authTrim = AdvSearchAuthor.Trim();

query = query.Where(b => b.Author.Contains(authTrim, StringComparison.OrdinalIgnoreCase));

}

if (!string.IsNullOrWhiteSpace(AdvSearchFormat) && !AdvSearchFormat.Equals("ALL", StringComparison.OrdinalIgnoreCase))

{

string extTarget = "." + AdvSearchFormat.ToLowerInvariant().TrimStart('.');

query = query.Where(b => b.Extension.Equals(extTarget, StringComparison.OrdinalIgnoreCase));

}

if (!string.IsNullOrWhiteSpace(AdvSearchTag))

{

string tagTrim = AdvSearchTag.Trim();

query = query.Where(b => !string.IsNullOrWhiteSpace(b.Tags) && b.Tags.Contains(tagTrim, StringComparison.OrdinalIgnoreCase));

}

if (AdvPageValue.HasValue && AdvPageValue.Value > 0)

{

int val = AdvPageValue.Value;

if (AdvPageOp == ">")

{

query = query.Where(b => b.PageCount > val);

}

else if (AdvPageOp == "<=")

{

query = query.Where(b => b.PageCount <= val);

}

else if (AdvPageOp == ">=")

{

query = query.Where(b => b.PageCount >= val);

}

}

if (AdvSizeMbValue.HasValue && AdvSizeMbValue.Value > 0)

{

long bytesThreshold = (long)(AdvSizeMbValue.Value * 1024 * 1024);

if (AdvSizeOp == ">")

{

query = query.Where(b => b.FileSize > bytesThreshold);

}

else if (AdvSizeOp == "<=")

{

query = query.Where(b => b.FileSize <= bytesThreshold);

}

}

}

// 6. Search Query (Disabled if empty or contains placeholder text)

bool hasActiveSearch = !string.IsNullOrWhiteSpace(SearchQuery) && !IsSearchPlaceholder(SearchQuery);

if (hasActiveSearch)

{

string q = SearchQuery.Trim();

_activeFtsMatchedIds = null;

query = query.Where(b =>

b.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||

b.Author.Contains(q, StringComparison.OrdinalIgnoreCase) ||

b.Category.Contains(q, StringComparison.OrdinalIgnoreCase) ||

b.Tags.Contains(q, StringComparison.OrdinalIgnoreCase) ||

(b.Series != null && b.Series.Contains(q, StringComparison.OrdinalIgnoreCase)) ||

(b.Isbn != null && b.Isbn.Contains(q, StringComparison.OrdinalIgnoreCase)) ||

b.FilePath.Contains(q, StringComparison.OrdinalIgnoreCase));

}

else

{

_activeFtsMatchedIds = null;

}

// 7. Sort Order (Default: Recently Opened first, then alphabetical by Title A-Z; or single / multi-level group sort)
if (_activeSortCriteria.Count == 0)
{
    query = query
        .OrderByDescending(b => b.LastOpenedAt.HasValue)
        .ThenByDescending(b => b.LastOpenedAt ?? DateTime.MinValue)
        .ThenBy(b => b.Title ?? string.Empty, StringComparer.CurrentCultureIgnoreCase);
}
else
{
    IOrderedEnumerable<BookRecord>? ordered = null;
    foreach (var criterion in _activeSortCriteria)
    {
        ordered = ApplySortCriterion(query, ordered, criterion);
    }

    query = (ordered ?? query.OrderBy(b => b.Title, StringComparer.CurrentCultureIgnoreCase))
        .ThenBy(b => b.Title, StringComparer.CurrentCultureIgnoreCase);
}

var resultList = query.ToList();

if (filterVersion != _filterApplicationVersion) return;

var previousSelected = SelectedBook;

_isUpdatingFilteredBooks = true;

try

{

FilteredBooks.Clear();

foreach (var item in resultList)

{

FilteredBooks.Add(item);

}

}

finally

{

_isUpdatingFilteredBooks = false;

}

if (previousSelected != null)

{

SelectedBook = resultList.FirstOrDefault(b => b.Id == previousSelected.Id) ?? previousSelected;

}

FilteredBooksCount = FilteredBooks.Count;

OnPropertyChanged(nameof(FilteredBooks));

OnPropertyChanged(nameof(FilteredBooksCount));

OnPropertyChanged(nameof(TotalBooksCount));

if (!IsScanning)

{

StatusMessage = $"Показано {FilteredBooksCount} з {TotalBooksCount} книг • FTS5 індекс активний • Тема: {SelectedThemeName}";

}

}

private static bool IsSearchPlaceholder(string? text)

{

if (string.IsNullOrWhiteSpace(text)) return true;

string t = text.Trim();

if (t.Length == 0) return true;

if (t.Contains("FTS5", StringComparison.OrdinalIgnoreCase) &&

(t.Contains("запит", StringComparison.OrdinalIgnoreCase) ||

t.Contains("query", StringComparison.OrdinalIgnoreCase) ||

t.Contains("zapytanie", StringComparison.OrdinalIgnoreCase) ||

t.Contains("Abfrage", StringComparison.OrdinalIgnoreCase) ||

t.Contains("requête", StringComparison.OrdinalIgnoreCase) ||

t.Contains("consulta", StringComparison.OrdinalIgnoreCase) ||

t.Contains("クエリ", StringComparison.OrdinalIgnoreCase) ||

t.Contains("查询", StringComparison.OrdinalIgnoreCase)))

{

return true;

}

if ((t.StartsWith("Пошук", StringComparison.OrdinalIgnoreCase) || t.StartsWith("Search", StringComparison.OrdinalIgnoreCase))

&& (t.EndsWith("...") || t.Contains("AND net*")))

{

return true;

}

return false;

}

[RelayCommand]

private void SetFormatFilter(string? format)

{

string target = string.IsNullOrWhiteSpace(format) ? "ALL" : format;

if (target.Equals("ALL", StringComparison.OrdinalIgnoreCase))

{

SelectedFormat = "ALL";

}

else if (string.Equals(SelectedFormat, target, StringComparison.OrdinalIgnoreCase))

{

SelectedFormat = "ALL";

}

else

{

SelectedFormat = target;

}

}

[RelayCommand]

private void SetStatusFilter(string? status)

{

string target = string.IsNullOrWhiteSpace(status) ? "ALL" : status;

if (target.Equals("ALL", StringComparison.OrdinalIgnoreCase))

{

SelectedStatusFilter = "ALL";

}

else if (string.Equals(SelectedStatusFilter, target, StringComparison.OrdinalIgnoreCase))

{

SelectedStatusFilter = "ALL";

}

else

{

SelectedStatusFilter = target;

}

}

[RelayCommand]

private void ToggleViewMode() => IsTableViewMode = !IsTableViewMode;

[RelayCommand]

private async Task ClearFilters()

{

_suppressAutoFilter = true;

_suppressSidebarFilterSelectionChanges = true;

try

{

SearchQuery = string.Empty;

SelectedFormat = "ALL";

SelectedStatusFilter = "ALL";

NotifyFormatProperties();

NotifyStatusProperties();

if (IsShowingIgnoredBooks)

{

IsShowingIgnoredBooks = false;

await ReloadLibraryFromDatabaseAsync();

}

SelectedCategory = "Усі категорії";

SelectedAuthor = "Усі автори";

SelectedTag = "Усі теги";

SelectedShelf = VirtualShelves.FirstOrDefault();

SelectedSmartCollection = null;

_activeShelfBookIds = null;

_activeSmartCollection = null;

// Reset 4-level hierarchy filters (Library -> Section -> Category -> Shelf)

SelectedFilterSection = FilterSections.FirstOrDefault();

RebuildFilterCategories();

SelectedFilterCategory = FilterCategories.FirstOrDefault();

RebuildFilterShelves();

SelectedFilterShelf = FilterShelves.FirstOrDefault();

// Reset multi-criteria advanced search filters

AdvSearchTitle = string.Empty;

AdvSearchAuthor = string.Empty;

AdvSearchFormat = "ALL";

AdvSearchTag = string.Empty;

AdvPageOp = "Всі";

AdvPageValue = null;

AdvSizeOp = "Всі";

AdvSizeMbValue = null;

// Reset sort order

SelectedSortOrder = "Recent";

_settingsService.Current.SelectedFormat = "ALL";

_settingsService.Current.SelectedStatusFilter = "ALL";

_settingsService.Current.SelectedCategory = "Усі категорії";

_settingsService.Current.SelectedAuthor = "Усі автори";

_settingsService.Current.SelectedTag = "Усі теги";

_settingsService.Current.SortOrder = "Recent";

_settingsService.Save();

}

finally

{

_suppressSidebarFilterSelectionChanges = false;

_suppressAutoFilter = false;

}

++_sidebarFilterSelectionVersion;

await ApplyFilterAsync();

}

[RelayCommand]

private async Task CreateShelfAsync()

{

if (string.IsNullOrWhiteSpace(NewShelfNameInput)) return;

await _database.CreateVirtualShelfAsync(NewShelfNameInput.Trim());

NewShelfNameInput = string.Empty;

await ReloadShelvesAndSmartCollectionsAsync();

}

[RelayCommand]

private async Task AddSelectedBookToShelfAsync(VirtualShelfRecord? shelf)

{

if (SelectedBook == null || shelf == null) return;

var book = SelectedBook;

await _database.AssignBookToShelfAsync(book.Id, shelf.Id);

var freshShelves = await _database.GetVirtualShelvesAsync();

foreach (var fresh in freshShelves)

{

var existing = VirtualShelves.FirstOrDefault(s => s.Id == fresh.Id);

if (existing != null) existing.BookCount = fresh.BookCount;

}

SelectedBook = book;

StatusMessage = $"Книгу «{book.Title}» додано на полицю «{shelf.Name}»";

}

[RelayCommand]

private async Task AddRelatedItemToBookAsync()

{

if (SelectedBook == null || string.IsNullOrWhiteSpace(NewRelatedTitleInput)) return;

var item = new RelatedItemRecord

{

BookId = SelectedBook.Id,

Title = NewRelatedTitleInput.Trim(),

RelationType = NewRelatedTypeInput,

TargetPathOrNote = NewRelatedTargetInput.Trim()

};

await _database.AddRelatedItemAsync(item);

NewRelatedTitleInput = string.Empty;

NewRelatedTargetInput = string.Empty;

await LoadRelatedItemsForSelectedBookAsync(SelectedBook);

}

[RelayCommand]

private void OpenRelatedItem(RelatedItemRecord? item)

{

if (item == null || string.IsNullOrWhiteSpace(item.TargetPathOrNote)) return;

if (File.Exists(item.TargetPathOrNote) || Directory.Exists(item.TargetPathOrNote))

{

try

{

Process.Start(new ProcessStartInfo { FileName = item.TargetPathOrNote, UseShellExecute = true });

}

catch { /* Ignore */ }

}

else

{

MessageBox.Show($"{item.Title} ({item.RelationType}):\n\n{item.TargetPathOrNote}", "Пов'язаний елемент", MessageBoxButton.OK, MessageBoxImage.Information);

}

}

[RelayCommand]

private async Task DeleteRelatedItemAsync(RelatedItemRecord? item)

{

if (item == null || SelectedBook == null) return;

await _database.DeleteRelatedItemAsync(item.Id);

await LoadRelatedItemsForSelectedBookAsync(SelectedBook);

}

[RelayCommand]

public async Task RunFullScanAsync()

{

if (IsScanning) return;

var s = _settingsService.Current;

_scanner.ScanEbooksEnabled = s.ScanEbooksEnabled;

_scanner.ScanDocumentsEnabled = s.ScanDocumentsEnabled;

_scanner.EnableBackgroundFileWatcher = s.EnableBackgroundFileWatcher;

_scanner.IsManagedLibraryEnabled = s.IsManagedLibraryEnabled;

_scanner.ManagedLibraryMoveFiles = s.ManagedLibraryMoveFiles;

_scanner.ManagedLibraryPath = s.GetResolvedManagedLibraryPath();

_scanCts?.Cancel();

_scanCts = new CancellationTokenSource();

IsScanning = true;

StatusMessage = "Фонове сканування та індексація SQLite FTS5...";

try

{

await Task.Run(() => _scanner.ScanAllFoldersAsync(_scanCts.Token), _scanCts.Token);

await ReloadLibraryFromDatabaseAsync();

}

catch (OperationCanceledException)

{

StatusMessage = "Сканування скасовано.";

}

catch (Exception ex)

{

StatusMessage = $"Помилка сканування: {ex.Message}";

}

finally

{

IsScanning = false;

StatusMessage = $"Показано {FilteredBooksCount} з {TotalBooksCount} книг • FTS5 індекс готовий";
_ = RefreshDeepIndexingStateAndStartAsync();

}

}

[RelayCommand]

private void OpenBook(BookRecord? book)

{

var target = book ?? SelectedBook;

if (target == null) return;

OpenReaderRequested?.Invoke(target);

}

[RelayCommand]

private void OpenBookExternal(BookRecord? book)

{

var target = book ?? SelectedBook;

if (target == null || !File.Exists(target.FilePath)) return;

try

{

Process.Start(new ProcessStartInfo

{

FileName = target.FilePath,

UseShellExecute = true

});

}

catch (Exception ex)

{

MessageBox.Show($"Не вдалося відкрити файл у системній програмі:\n{ex.Message}", "Помилка", MessageBoxButton.OK, MessageBoxImage.Error);

}

}

[RelayCommand]

private void OpenMetadataEditorForSelected()

{

if (SelectedBook == null) return;

OpenMetadataEditorRequested?.Invoke([SelectedBook]);

}

public void RequestBatchMetadataEditor(List<BookRecord> selectedBooks)

{

if (selectedBooks.Count == 0) return;

OpenMetadataEditorRequested?.Invoke(selectedBooks);

}

[RelayCommand]

private void OpenLibraryHealthCenter()

{

OpenHealthCenterWindowRequested?.Invoke();

}

[RelayCommand]

private void OpenDuplicatesDialog()

{

OpenDuplicatesWindowRequested?.Invoke();

}

[RelayCommand]

private void CreateOneClickBackup()

{

OpenBackupRestoreWindowRequested?.Invoke();

}

[RelayCommand]

private async Task ChangeBookStatusAsync(string? statusParam)

{

if (SelectedBook == null || string.IsNullOrWhiteSpace(statusParam)) return;

ReadingStatus newStatus = statusParam switch

{

"Reading" => ReadingStatus.Reading,

"Completed" => ReadingStatus.Completed,

"Plan" => ReadingStatus.Plan,

_ => ReadingStatus.None

};

var book = SelectedBook;

book.Status = newStatus;

await _database.UpdateBookStatusAsync(book.Id, newStatus);

SelectedBook = book;

StatusMessage = $"Статус «{book.Title}»: {book.StatusDisplay}";

}

public void UpdateBookProgressFromReader(BookRecord readBook)

{

if (readBook == null) return;

var target = _allBooks.FirstOrDefault(b => b.Id == readBook.Id) ?? readBook;

target.CurrentPage = readBook.CurrentPage;

target.PageCount = readBook.PageCount;

target.ReadingProgress = readBook.ReadingProgress;

target.Status = readBook.Status;

target.LastOpenedAt = readBook.LastOpenedAt ?? DateTime.Now;

SelectedBook = target;

StatusMessage = $"Збережено прогрес «{target.Title}»: {target.CurrentPage}/{target.PageCount} ({target.ReadingProgress:0.0}%)";

if (_activeSortCriteria.Count == 0)
{
    _ = ApplyFilterAsync();
}

}

private static IOrderedEnumerable<BookRecord> ApplySortCriterion(
    IEnumerable<BookRecord> source,
    IOrderedEnumerable<BookRecord>? ordered,
    BookSortCriterion criterion)
{
    var cmp = StringComparer.CurrentCultureIgnoreCase;
    string field = criterion.Field ?? string.Empty;
    bool desc = criterion.IsDescending;

    if (ordered == null)
    {
        return field switch
        {
            "Title" => desc ? source.OrderByDescending(b => b.Title ?? string.Empty, cmp) : source.OrderBy(b => b.Title ?? string.Empty, cmp),
            "Author" => desc ? source.OrderByDescending(b => b.Author ?? string.Empty, cmp) : source.OrderBy(b => b.Author ?? string.Empty, cmp),
            "Year" => desc ? source.OrderByDescending(b => b.PublishYear ?? 0) : source.OrderBy(b => b.PublishYear ?? int.MaxValue),
            "Pages" => desc ? source.OrderByDescending(b => b.PageCount) : source.OrderBy(b => b.PageCount),
            "Size" => desc ? source.OrderByDescending(b => b.FileSize) : source.OrderBy(b => b.FileSize),
            _ => source.OrderByDescending(b => b.LastOpenedAt ?? b.AddedAt)
        };
    }

    return field switch
    {
        "Title" => desc ? ordered.ThenByDescending(b => b.Title ?? string.Empty, cmp) : ordered.ThenBy(b => b.Title ?? string.Empty, cmp),
        "Author" => desc ? ordered.ThenByDescending(b => b.Author ?? string.Empty, cmp) : ordered.ThenBy(b => b.Author ?? string.Empty, cmp),
        "Year" => desc ? ordered.ThenByDescending(b => b.PublishYear ?? 0) : ordered.ThenBy(b => b.PublishYear ?? int.MaxValue),
        "Pages" => desc ? ordered.ThenByDescending(b => b.PageCount) : ordered.ThenBy(b => b.PageCount),
        "Size" => desc ? ordered.ThenByDescending(b => b.FileSize) : ordered.ThenBy(b => b.FileSize),
        _ => ordered.ThenByDescending(b => b.LastOpenedAt ?? b.AddedAt)
    };
}

[RelayCommand]

private async Task SaveSelectedBookMetadataAsync()

{

if (SelectedBook == null) return;

await _database.UpdateBookFullMetadataAsync(SelectedBook);

await ReloadLibraryFromDatabaseAsync();

StatusMessage = $"Збережено метадані для «{SelectedBook.Title}»";

}

}
