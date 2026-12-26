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

private readonly LibraryDatabase _database;

private readonly FileScannerService _scanner;

private readonly ILocalAiInferenceService _aiService;

private readonly UserSettingsService _settingsService;

private readonly BackgroundTextIndexWorker _deepIndexWorker;

private readonly GlobalSearchService _globalSearchService;

private CancellationTokenSource? _globalSearchDebounceCts;
private CancellationTokenSource? _metadataFilterDebounceCts;
private CancellationTokenSource? _ragCts;
private GlobalSearchResponse? _lastGlobalSearchResponse;
private bool _hasCheckedInitialDeepIndex;

public BackgroundTextIndexWorker DeepIndexWorker => _deepIndexWorker;
public GlobalSearchService GlobalSearch => _globalSearchService;

[ObservableProperty] private GlobalSearchMode _selectedSearchMode = GlobalSearchMode.Metadata;
[ObservableProperty] private bool _isGlobalSearchBusy;
[ObservableProperty] private string _globalSearchStatusText = "Введіть пошуковий запит...";
[ObservableProperty] private string _aiExpandedQueryText = string.Empty;
[ObservableProperty] private string _deepIndexStatusText = "Посторінковий індекс FTS5 готовий";
[ObservableProperty] private bool _hasUnindexedDeepBooks;
[ObservableProperty] private bool _isRagPanelVisible;
[ObservableProperty] private bool _isRagSynthesizing;
[ObservableProperty] private string _ragSummaryText = string.Empty;
[ObservableProperty] private string _ragStatusBadgeText = string.Empty;

public ObservableCollection<GlobalSearchBookGroup> GlobalSearchBookGroups { get; } = [];
public ObservableCollection<GlobalSearchSnippetMatch> GlobalSearchFlatMatches { get; } = [];
public ObservableCollection<RagCitationItem> RagVerifiedCitations { get; } = [];

public bool IsMetadataSearchMode => SelectedSearchMode == GlobalSearchMode.Metadata;
public bool IsFullTextFtsSearchMode => SelectedSearchMode == GlobalSearchMode.FullTextFts;
public bool IsHybridAiSearchMode => SelectedSearchMode == GlobalSearchMode.HybridAi;

public bool IsGlobalSearchViewVisible =>
    SelectedSearchMode != GlobalSearchMode.Metadata &&
    !IsSearchPlaceholder(SearchQuery);

public bool HasAiExpandedQueryText => !string.IsNullOrWhiteSpace(AiExpandedQueryText);

public bool HasZeroGlobalSearchResults =>
    IsGlobalSearchViewVisible &&
    !IsGlobalSearchBusy &&
    (SearchQuery?.Trim().Length ?? 0) >= 2 &&
    GlobalSearchBookGroups.Count == 0;

public bool CanSynthesizeRagAnswer =>
    !IsRagSynthesizing &&
    GlobalSearchFlatMatches.Count > 0;

private readonly List<BookRecord> _allBooks = [];

private HashSet<long>? _activeFtsMatchedIds;

private HashSet<long>? _activeShelfBookIds;

private SmartCollectionRecord? _activeSmartCollection;

private int _sidebarFilterSelectionVersion;

private int _filterApplicationVersion;

private CancellationTokenSource? _scanCts;

private bool _suppressAutoFilter;

private bool _suppressSidebarFilterSelectionChanges;

private bool _isUpdatingFilteredBooks;

private bool _disposed;

public LibraryDatabase Database => _database;

public FileScannerService Scanner => _scanner;

public UserSettingsService SettingsService => _settingsService;

public ObservableCollection<BookRecord> FilteredBooks { get; } = [];

public ObservableCollection<string> Categories { get; } = ["Усі категорії"];

public ObservableCollection<string> Authors { get; } = ["Усі автори"];

public ObservableCollection<string> AvailableTags { get; } = ["Усі теги"];

public ObservableCollection<VirtualShelfRecord> VirtualShelves { get; } = [];

public ObservableCollection<VirtualShelfRecord> AssignableShelves { get; } = [];

public ObservableCollection<SmartCollectionRecord> SmartCollections { get; } = [];

// Strict 4-Level Library Hierarchy (Library -> Section -> Category -> Shelf)

public ObservableCollection<LibrarySection> SectionsHierarchy { get; } = [];

public ObservableCollection<LibrarySection> FilterSections { get; } = [];

public ObservableCollection<LibraryCategory> FilterCategories { get; } = [];

public ObservableCollection<LibraryShelf> FilterShelves { get; } = [];

[ObservableProperty] private LibrarySection? _selectedFilterSection;

[ObservableProperty] private LibraryCategory? _selectedFilterCategory;

[ObservableProperty] private LibraryShelf? _selectedFilterShelf;

public ObservableCollection<LibrarySection> AssignableSections { get; } = [];

public ObservableCollection<LibraryCategory> AssignableCategories { get; } = [];

public ObservableCollection<LibraryShelf> AssignableShelvesNew { get; } = [];

[ObservableProperty] private LibrarySection? _selectedBookSection;

[ObservableProperty] private LibraryCategory? _selectedBookCategory;

[ObservableProperty] private LibraryShelf? _selectedBookShelfNew;

private bool _isUpdatingBookHierarchy;

public ObservableCollection<BookRecord> SelectedBooksList { get; } = [];

public int SelectedBooksCount => SelectedBooksList.Count;

public bool HasMultipleBooksSelected => SelectedBooksCount > 1;

public string SelectedBooksCountText => SelectedBooksCount > 1 ? $"Виділено книг: {SelectedBooksCount} (пакетне призначення)" : string.Empty;

private List<BookRecord> GetTargetBooksForHierarchy()

{

if (SelectedBooksList.Count > 1) return SelectedBooksList.ToList();

if (SelectedBook != null) return [SelectedBook];

return [];

}

public void UpdateMultiSelectedBooks(IEnumerable<BookRecord> selected)

{

var list = selected.ToList();

SelectedBooksList.Clear();

foreach (var b in list) SelectedBooksList.Add(b);

OnPropertyChanged(nameof(SelectedBooksCount));

OnPropertyChanged(nameof(HasMultipleBooksSelected));

OnPropertyChanged(nameof(SelectedBooksCountText));

if (list.Count == 1)

{

if (SelectedBook != list[0])

{

SelectedBook = list[0];

}

}

else if (list.Count > 1)

{

_isUpdatingBookHierarchy = true;

try

{

var firstSec = list[0].SectionId;

if (firstSec.HasValue && list.All(b => b.SectionId == firstSec))

{

SelectedBookSection = AssignableSections.FirstOrDefault(s => s.Id == firstSec.Value);

RebuildAssignableCategories(SelectedBookSection);

var firstCat = list[0].CategoryId;

if (firstCat.HasValue && list.All(b => b.CategoryId == firstCat))

{

SelectedBookCategory = AssignableCategories.FirstOrDefault(c => c.Id == firstCat.Value);

RebuildAssignableShelves(SelectedBookCategory);

var firstShelf = list[0].ShelfId;

if (firstShelf.HasValue && list.All(b => b.ShelfId == firstShelf))

{

SelectedBookShelfNew = AssignableShelvesNew.FirstOrDefault(sh => sh.Id == firstShelf.Value);

}

else

{

SelectedBookShelfNew = null;

}

}

else

{

SelectedBookCategory = null;

AssignableShelvesNew.Clear();

SelectedBookShelfNew = null;

}

}

else

{

SelectedBookSection = null;

AssignableCategories.Clear();

SelectedBookCategory = null;

AssignableShelvesNew.Clear();

SelectedBookShelfNew = null;

}

}

finally

{

_isUpdatingBookHierarchy = false;

}

}

}

// Management Mode & Batch Selection

[ObservableProperty] private bool _isManagementMode;

[ObservableProperty] private int _selectedForEditCount;

public bool HasSelectedForEdit => SelectedForEditCount > 0;

[ObservableProperty] private double _managementZoomScale = 1.0;

public string ManagementZoomPercent => $"{(int)Math.Round(ManagementZoomScale * 100)}%";

// Multi-Criteria Advanced Search Filters

[ObservableProperty] private string _advSearchTitle = string.Empty;

[ObservableProperty] private string _advSearchAuthor = string.Empty;

[ObservableProperty] private string _advSearchFormat = "ALL";

[ObservableProperty] private string _advSearchTag = string.Empty;

public string[] AllAdvFormatOptions { get; } = ["ALL", "PDF", "EPUB", "FB2", "MOBI", "DOCX", "CBZ", "DJVU"];

public string[] AdvPageOperators { get; } = ["Всі", ">", "<=", ">="];

[ObservableProperty] private string _advPageOp = "Всі";

[ObservableProperty] private int? _advPageValue;

public string[] AdvSizeOperators { get; } = ["Всі", ">", "<="];

[ObservableProperty] private string _advSizeOp = "Всі";

[ObservableProperty] private double? _advSizeMbValue;

public ObservableCollection<RelatedItemRecord> SelectedBookRelatedItems { get; } = [];

public IReadOnlyList<string> ThemeNames { get; } = ThemeManagerService.Presets.Select(p => p.Name).ToList();

public string[] SortOptions { get; } = ["Recent", "Title", "Author", "Pages", "Size", "Year"];

private readonly List<BookSortCriterion> _activeSortCriteria = [];

[ObservableProperty] private bool _isGroupSortMode;
[ObservableProperty] private double _gridZoomScale = 1.0;
[ObservableProperty] private double _tableZoomScale = 1.0;

public double ActiveWorkspaceZoomScale => IsTableViewMode ? TableZoomScale : GridZoomScale;

public bool HasCustomSort => _activeSortCriteria.Count > 0;
public bool IsDefaultRecentSort => _activeSortCriteria.Count == 0;
public bool CanResetSort => _activeSortCriteria.Count > 0 || IsGroupSortMode;

public bool IsSortTitleActive => _activeSortCriteria.Any(c => c.Field.Equals("Title", StringComparison.OrdinalIgnoreCase));
public bool IsSortAuthorActive => _activeSortCriteria.Any(c => c.Field.Equals("Author", StringComparison.OrdinalIgnoreCase));
public bool IsSortYearActive => _activeSortCriteria.Any(c => c.Field.Equals("Year", StringComparison.OrdinalIgnoreCase));
public bool IsSortPagesActive => _activeSortCriteria.Any(c => c.Field.Equals("Pages", StringComparison.OrdinalIgnoreCase));
public bool IsSortSizeActive => _activeSortCriteria.Any(c => c.Field.Equals("Size", StringComparison.OrdinalIgnoreCase));

public string SortTitleIndicator => GetSortFieldIndicator("Title");
public string SortAuthorIndicator => GetSortFieldIndicator("Author");
public string SortYearIndicator => GetSortFieldIndicator("Year");
public string SortPagesIndicator => GetSortFieldIndicator("Pages");
public string SortSizeIndicator => GetSortFieldIndicator("Size");

private string GetSortFieldIndicator(string field)
{
    int idx = _activeSortCriteria.FindIndex(c => c.Field.Equals(field, StringComparison.OrdinalIgnoreCase));
    if (idx < 0) return string.Empty;
    string arrow = _activeSortCriteria[idx].IsDescending ? "↓" : "↑";
    return _activeSortCriteria.Count > 1 ? $" {idx + 1}{arrow}" : $" {arrow}";
}

private void NotifySortPropertiesChanged()
{
    OnPropertyChanged(nameof(HasCustomSort));
    OnPropertyChanged(nameof(IsDefaultRecentSort));
    OnPropertyChanged(nameof(CanResetSort));
    OnPropertyChanged(nameof(IsSortTitleActive));
    OnPropertyChanged(nameof(IsSortAuthorActive));
    OnPropertyChanged(nameof(IsSortYearActive));
    OnPropertyChanged(nameof(IsSortPagesActive));
    OnPropertyChanged(nameof(IsSortSizeActive));
    OnPropertyChanged(nameof(SortTitleIndicator));
    OnPropertyChanged(nameof(SortAuthorIndicator));
    OnPropertyChanged(nameof(SortYearIndicator));
    OnPropertyChanged(nameof(SortPagesIndicator));
    OnPropertyChanged(nameof(SortSizeIndicator));
}

partial void OnIsGroupSortModeChanged(bool value)
{
    _settingsService.Current.IsGroupSortMode = value;
    _settingsService.Save();
    OnPropertyChanged(nameof(CanResetSort));
}

[RelayCommand]
private void ToggleSortCriterion(string? field)
{
    if (string.IsNullOrWhiteSpace(field)) return;

    bool groupMode = IsGroupSortMode || System.Windows.Input.Keyboard.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Control);
    int idx = _activeSortCriteria.FindIndex(c => c.Field.Equals(field, StringComparison.OrdinalIgnoreCase));

    if (!groupMode)
    {
        if (idx < 0)
        {
            _activeSortCriteria.Clear();
            _activeSortCriteria.Add(new BookSortCriterion { Field = field, IsDescending = false });
        }
        else if (!_activeSortCriteria[idx].IsDescending)
        {
            var current = _activeSortCriteria[idx];
            _activeSortCriteria.Clear();
            _activeSortCriteria.Add(new BookSortCriterion { Field = current.Field, IsDescending = true });
        }
        else
        {
            // Третій клік знімає сортування і повертає «Останні відкриті»
            _activeSortCriteria.Clear();
        }
    }
    else
    {
        if (idx < 0)
        {
            _activeSortCriteria.Add(new BookSortCriterion { Field = field, IsDescending = false });
        }
        else if (!_activeSortCriteria[idx].IsDescending)
        {
            _activeSortCriteria[idx].IsDescending = true;
        }
        else
        {
            _activeSortCriteria.RemoveAt(idx);
        }
    }

    PersistSortCriteria();
    NotifySortPropertiesChanged();
    _ = ApplyFilterAsync();
}

[RelayCommand]
private void ResetSortFilters()
{
    _activeSortCriteria.Clear();
    IsGroupSortMode = false;
    bool prevSuppress = _suppressAutoFilter;
    _suppressAutoFilter = true;
    try
    {
        SelectedSortOrder = "Recent";
    }
    finally
    {
        _suppressAutoFilter = prevSuppress;
    }
    PersistSortCriteria();
    NotifySortPropertiesChanged();
    _ = ApplyFilterAsync();
}

private void PersistSortCriteria()
{
    _settingsService.Current.ActiveSortCriteria = _activeSortCriteria
        .Select(c => new BookSortCriterion { Field = c.Field, IsDescending = c.IsDescending })
        .ToList();
    _settingsService.Current.SortOrder = _activeSortCriteria.Count > 0 ? _activeSortCriteria[0].Field : "Recent";
    _settingsService.Current.IsGroupSortMode = IsGroupSortMode;
    _settingsService.Save();
}

public string[] RelationTypes { get; } = ["Конспект", "Код / Репозиторій", "Шпаргалка", "Пов'язана книга"];

[ObservableProperty] private BookRecord? _selectedBook;

[ObservableProperty] private VirtualShelfRecord? _selectedBookShelf;

private bool _isUpdatingSelectedBookShelf;

[ObservableProperty] private string _searchQuery = string.Empty;

[ObservableProperty] private bool _useFullTextFtsSearch = true;

[ObservableProperty] private string _selectedFormat = "ALL";

[ObservableProperty] private string _selectedStatusFilter = "ALL";

[ObservableProperty] private string _selectedCategory = "Усі категорії";

[ObservableProperty] private string _selectedAuthor = "Усі автори";

[ObservableProperty] private string _selectedTag = "Усі теги";

[ObservableProperty] private string _selectedSortOrder = "Recent";

[ObservableProperty] private string _selectedThemeName = "Obsidian Dark";

[ObservableProperty] private bool _isTableViewMode;

public bool IsGridViewMode => !IsTableViewMode;

[ObservableProperty] private VirtualShelfRecord? _selectedShelf;

[ObservableProperty] private SmartCollectionRecord? _selectedSmartCollection;

[ObservableProperty] private string _newShelfNameInput = string.Empty;

// Related item creation inputs

[ObservableProperty] private string _newRelatedTitleInput = string.Empty;

[ObservableProperty] private string _newRelatedTypeInput = "Конспект";

[ObservableProperty] private string _newRelatedTargetInput = string.Empty;

[ObservableProperty] private bool _isScanning;

[ObservableProperty] private string _statusMessage = "Готово";

[ObservableProperty] private int _totalBooksCount;

[ObservableProperty] private int _filteredBooksCount;

[ObservableProperty] private bool _isShowingIgnoredBooks;

[ObservableProperty] private int _ignoredBooksCount;

public event Action<BookRecord>? OpenReaderRequested;

public event Action<BookRecord, int?, string?>? OpenReaderAtLocationRequested;

public event Action? OpenSettingsRequested;

public event Action<List<BookRecord>>? OpenMetadataEditorRequested;

public event Action? OpenDuplicatesWindowRequested;

public event Action? OpenBackupRestoreWindowRequested;

public event Action? OpenHealthCenterWindowRequested;

public event Action? OpenAboutWindowRequested;

public event Action? OpenHelpWindowRequested;

public event Action? OpenWelcomeWizardRequested;

private readonly System.Collections.Concurrent.ConcurrentQueue<BookRecord> _pendingScannerBooks = new();

private DateTime _lastScannerUiFlush = DateTime.MinValue;
private DateTime _lastScannerProgressUiUpdate = DateTime.MinValue;

public MainViewModel()

{

_database = new LibraryDatabase();

_settingsService = new UserSettingsService();

_aiService = LocalAiInferenceService.Shared;

_deepIndexWorker = new BackgroundTextIndexWorker(_database);
_deepIndexWorker.IndexingProgressChanged += OnDeepIndexWorkerProgressChanged;
_globalSearchService = new GlobalSearchService(_database, _aiService);

_scanner = new FileScannerService(_database);

_scanner.BookAddedOrUpdated += OnScannerBookAddedOrUpdated;

_scanner.ScanProgressChanged += OnScannerProgressChanged;

var s = _settingsService.Current;

_selectedThemeName = s.ThemeName;

_isTableViewMode = s.IsTableViewMode;

BookRecord.SelectionStateChanged += OnBookSelectionStateChanged;

// Default filter states: ALL formats active, ALL reading statuses active

_selectedFormat = "ALL";

_selectedStatusFilter = "ALL";

_selectedCategory = "Усі категорії";

_selectedAuthor = "Усі автори";

_selectedTag = "Усі теги";

_selectedSortOrder = string.IsNullOrWhiteSpace(s.SortOrder) ? "Recent" : s.SortOrder;

_isGroupSortMode = s.IsGroupSortMode;
_activeSortCriteria.Clear();
if (s.ActiveSortCriteria != null && s.ActiveSortCriteria.Count > 0)
{
    foreach (var c in s.ActiveSortCriteria)
    {
        if (!string.IsNullOrWhiteSpace(c.Field))
        {
            _activeSortCriteria.Add(new BookSortCriterion { Field = c.Field, IsDescending = c.IsDescending });
        }
    }
}
else if (!string.Equals(_selectedSortOrder, "Recent", StringComparison.OrdinalIgnoreCase))
{
    bool legacyDesc = _selectedSortOrder is "Pages" or "Size" or "Year";
    _activeSortCriteria.Add(new BookSortCriterion { Field = _selectedSortOrder, IsDescending = legacyDesc });
}

_gridZoomScale = s.GridZoomScale is >= 0.6 and <= 1.8 ? Math.Round(s.GridZoomScale, 2) : 1.0;
_tableZoomScale = s.TableZoomScale is >= 0.7 and <= 1.6 ? Math.Round(s.TableZoomScale, 2) : 1.0;
_managementZoomScale = _isTableViewMode ? _tableZoomScale : _gridZoomScale;

_scanner.ScanEbooksEnabled = s.ScanEbooksEnabled;

_scanner.ScanDocumentsEnabled = s.ScanDocumentsEnabled;

_scanner.EnableBackgroundFileWatcher = s.EnableBackgroundFileWatcher;

_scanner.IsManagedLibraryEnabled = s.IsManagedLibraryEnabled;

_scanner.ManagedLibraryMoveFiles = s.ManagedLibraryMoveFiles;

_scanner.ManagedLibraryPath = s.GetResolvedManagedLibraryPath();

ThemeManagerService.ApplyTheme(_selectedThemeName);

LocalizationService.ApplyLanguage(s.LanguageCode);

}

public void ReloadSettingsFromWizard()

{

_settingsService.Load();

var s = _settingsService.Current;

SelectedThemeName = s.ThemeName;

IsTableViewMode = s.IsTableViewMode;

_scanner.ScanEbooksEnabled = s.ScanEbooksEnabled;

_scanner.ScanDocumentsEnabled = s.ScanDocumentsEnabled;

_scanner.EnableBackgroundFileWatcher = s.EnableBackgroundFileWatcher;

_scanner.IsManagedLibraryEnabled = s.IsManagedLibraryEnabled;

_scanner.ManagedLibraryMoveFiles = s.ManagedLibraryMoveFiles;

_scanner.ManagedLibraryPath = s.GetResolvedManagedLibraryPath();

ThemeManagerService.ApplyTheme(SelectedThemeName);

LocalizationService.ApplyLanguage(s.LanguageCode);

}

public async Task InitializeAsync()
{
    await Task.Yield();
    await Task.Run(() => _database.InitializeAsync());

    await ReloadShelvesAndSmartCollectionsAsync();
    await ReloadHierarchyAsync();
    await ReloadLibraryFromDatabaseAsync();
    IgnoredBooksCount = await _database.GetIgnoredBooksCountAsync();
    await _scanner.RefreshWatchersAsync();

    // Відкладаємо фоновий обхід папок на 3 секунди після старту, щоб уникнути пісочного годинника при холодному старті
    _ = Task.Run(async () =>
    {
        await Task.Delay(3000);
        await Application.Current.Dispatcher.InvokeAsync(() => _ = RunFullScanAsync());
        await Task.Delay(1500);
        await RefreshDeepIndexingStateAndStartAsync();
    });
}

[RelayCommand]
private void OpenHelpWindow() => OpenHelpWindowRequested?.Invoke();

public async Task ReloadShelvesAndSmartCollectionsAsync()

{

var shelves = await _database.GetVirtualShelvesAsync();

// 1. Sidebar Virtual Shelves with "Усі книги / Всі полиці" reset option at the top

VirtualShelves.Clear();

VirtualShelves.Add(new VirtualShelfRecord

{

Id = 0,

Name = "Усі книги / Всі полиці",

Icon = "📁"

});

foreach (var sh in shelves) VirtualShelves.Add(sh);

// 2. Assignable Shelves for Inspector with removal option

AssignableShelves.Clear();

AssignableShelves.Add(new VirtualShelfRecord

{

Id = 0,

Name = "— Видалити з полички —",

Icon = "✕"

});

foreach (var sh in shelves) AssignableShelves.Add(sh);

// 3. Smart Collections with "Усі книги / Без колекцій" reset option at the top

var smarts = await _database.GetSmartCollectionsAsync();

SmartCollections.Clear();

SmartCollections.Add(new SmartCollectionRecord

{

Id = 0,

Name = "Усі книги / Без колекцій",

Icon = "⚡"

});

foreach (var sc in smarts) SmartCollections.Add(sc);

}

public async Task ReloadLibraryFromDatabaseAsync()

{

long? keepSelectedId = SelectedBook?.Id;

var books = await Task.Run(() => _database.GetAllBooksAsync());

_allBooks.Clear();

_allBooks.AddRange(books);

TotalBooksCount = _allBooks.Count;

IgnoredBooksCount = await Task.Run(() => _database.GetIgnoredBooksCountAsync());

// Rebuilding facet filter collections must not fire concurrent (racy) filter passes.

_suppressAutoFilter = true;

RebuildFacetFilters();

_suppressAutoFilter = false;

await ApplyFilterAsync();

// Keep the previously selected book active so the right inspector panel never empties.

if (keepSelectedId.HasValue)

{

var restored = _allBooks.FirstOrDefault(b => b.Id == keepSelectedId.Value);

if (restored != null)

{

SelectedBook = restored;

}

}

}

private void RebuildFacetFilters()

{

string prevCat = SelectedCategory;

string prevAuth = SelectedAuthor;

string prevTag = SelectedTag;

var cats = _allBooks

.Select(b => b.Category)

.Where(c => !string.IsNullOrWhiteSpace(c))

.Distinct(StringComparer.OrdinalIgnoreCase)

.OrderBy(c => c)

.ToList();

Categories.Clear();

Categories.Add("Усі категорії");

foreach (var c in cats) Categories.Add(c);

SelectedCategory = Categories.Contains(prevCat) ? prevCat : "Усі категорії";

var authors = _allBooks

.Select(b => b.Author)

.Where(a => !string.IsNullOrWhiteSpace(a))

.Distinct(StringComparer.OrdinalIgnoreCase)

.OrderBy(a => a)

.ToList();

Authors.Clear();

Authors.Add("Усі автори");

foreach (var a in authors) Authors.Add(a);

SelectedAuthor = Authors.Contains(prevAuth) ? prevAuth : "Усі автори";

var tags = _allBooks

.SelectMany(b => (b.Tags ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))

.Where(t => !string.IsNullOrWhiteSpace(t))

.Distinct(StringComparer.OrdinalIgnoreCase)

.OrderBy(t => t)

.ToList();

AvailableTags.Clear();

AvailableTags.Add("Усі теги");

foreach (var t in tags) AvailableTags.Add(t);

SelectedTag = AvailableTags.Contains(prevTag) ? prevTag : "Усі теги";

}

partial void OnSelectedBookChanged(BookRecord? value)

{

if (_isUpdatingFilteredBooks) return;

_ = LoadRelatedItemsForSelectedBookAsync(value);

_isUpdatingSelectedBookShelf = true;

try

{

if (value?.VirtualShelfId.HasValue == true && value.VirtualShelfId.Value > 0)

{

SelectedBookShelf = AssignableShelves.FirstOrDefault(s => s.Id == value.VirtualShelfId.Value);

}

else

{

SelectedBookShelf = null;

}

}

finally

{

_isUpdatingSelectedBookShelf = false;

}

_isUpdatingBookHierarchy = true;

try

{

if (value?.SectionId.HasValue == true && value.SectionId.Value > 0)

{

SelectedBookSection = AssignableSections.FirstOrDefault(s => s.Id == value.SectionId.Value);

RebuildAssignableCategories(SelectedBookSection);

if (value?.CategoryId.HasValue == true && value.CategoryId.Value > 0)

{

SelectedBookCategory = AssignableCategories.FirstOrDefault(c => c.Id == value.CategoryId.Value);

RebuildAssignableShelves(SelectedBookCategory);

if (value?.ShelfId.HasValue == true && value.ShelfId.Value > 0)

{

SelectedBookShelfNew = AssignableShelvesNew.FirstOrDefault(sh => sh.Id == value.ShelfId.Value);

}

else

{

SelectedBookShelfNew = null;

}

}

else

{

SelectedBookCategory = null;

AssignableShelvesNew.Clear();

SelectedBookShelfNew = null;

}

}

else

{

SelectedBookSection = null;

AssignableCategories.Clear();

SelectedBookCategory = null;

AssignableShelvesNew.Clear();

SelectedBookShelfNew = null;

}

}

finally

{

_isUpdatingBookHierarchy = false;

}

}

partial void OnSelectedBookShelfChanged(VirtualShelfRecord? value)

{

if (_isUpdatingSelectedBookShelf || SelectedBook == null) return;

_ = ApplyShelfChangeToSelectedBookAsync(value);

}

private async Task ApplyShelfChangeToSelectedBookAsync(VirtualShelfRecord? shelf)

{

if (SelectedBook == null) return;

var book = SelectedBook;

if (shelf == null || shelf.Id == 0)

{

book.VirtualShelfId = null;

book.VirtualShelfName = null;

await _database.RemoveBookFromShelfAsync(book.Id);

StatusMessage = $"Книгу «{book.Title}» видалено з полички";

}

else

{

book.VirtualShelfId = shelf.Id;

book.VirtualShelfName = shelf.Name;

await _database.AssignBookToShelfAsync(book.Id, shelf.Id);

StatusMessage = $"Книгу «{book.Title}» призначено на поличку «{shelf.Name}»";

}

// Refresh shelf counts in left sidebar

var freshShelves = await _database.GetVirtualShelvesAsync();

foreach (var fresh in freshShelves)

{

var existing = VirtualShelves.FirstOrDefault(s => s.Id == fresh.Id);

if (existing != null) existing.BookCount = fresh.BookCount;

}

SelectedBook = book;

}

private async Task LoadRelatedItemsForSelectedBookAsync(BookRecord? book)

{

SelectedBookRelatedItems.Clear();

if (book == null) return;

var items = await _database.GetRelatedItemsForBookAsync(book.Id);

foreach (var item in items) SelectedBookRelatedItems.Add(item);

}

partial void OnSearchQueryChanged(string value)
{
    OnPropertyChanged(nameof(IsGlobalSearchViewVisible));
    OnPropertyChanged(nameof(HasZeroGlobalSearchResults));
    if (SelectedSearchMode != GlobalSearchMode.Metadata)
    {
        ScheduleDebouncedGlobalSearch(value);
        return;
    }

    if (!_suppressAutoFilter)
    {
        ScheduleDebouncedMetadataFilter();
    }
}

private void ScheduleDebouncedMetadataFilter()
{
    _metadataFilterDebounceCts?.Cancel();
    _metadataFilterDebounceCts?.Dispose();
    _metadataFilterDebounceCts = new CancellationTokenSource();
    var ct = _metadataFilterDebounceCts.Token;

    _ = Task.Run(async () =>
    {
        try
        {
            await Task.Delay(110, ct);
            if (ct.IsCancellationRequested) return;
            await Application.Current.Dispatcher.InvokeAsync(async () =>
            {
                if (!ct.IsCancellationRequested)
                {
                    await ApplyFilterAsync();
                }
            });
        }
        catch (OperationCanceledException) { }
    }, ct);
}

partial void OnSelectedSearchModeChanged(GlobalSearchMode value)
{
    OnPropertyChanged(nameof(IsMetadataSearchMode));
    OnPropertyChanged(nameof(IsFullTextFtsSearchMode));
    OnPropertyChanged(nameof(IsHybridAiSearchMode));
    OnPropertyChanged(nameof(IsGlobalSearchViewVisible));
    OnPropertyChanged(nameof(HasZeroGlobalSearchResults));

    if (value != GlobalSearchMode.Metadata)
    {
        if (!IsSearchPlaceholder(SearchQuery))
        {
            ScheduleDebouncedGlobalSearch(SearchQuery, immediate: true);
        }
    }
    else if (!_suppressAutoFilter)
    {
        _ = ApplyFilterAsync();
    }
}

partial void OnAiExpandedQueryTextChanged(string value) =>
    OnPropertyChanged(nameof(HasAiExpandedQueryText));

partial void OnIsGlobalSearchBusyChanged(bool value) =>
    OnPropertyChanged(nameof(HasZeroGlobalSearchResults));

partial void OnIsRagSynthesizingChanged(bool value) =>
    OnPropertyChanged(nameof(CanSynthesizeRagAnswer));

partial void OnUseFullTextFtsSearchChanged(bool value)

{

if (!_suppressAutoFilter) _ = ApplyFilterAsync();

}

partial void OnSelectedFormatChanged(string value)
{
    _settingsService.Current.SelectedFormat = value;
    _settingsService.Save();
    NotifyFormatProperties();
    if (!_suppressAutoFilter)
    {
        if (IsGlobalSearchViewVisible)
            ScheduleDebouncedGlobalSearch(SearchQuery, immediate: true);
        _ = ApplyFilterAsync();
    }
}

partial void OnSelectedStatusFilterChanged(string value)

{

_settingsService.Current.SelectedStatusFilter = value;

_settingsService.Save();

NotifyStatusProperties();

if (!_suppressAutoFilter) _ = ApplyFilterAsync();

}

public bool IsFormatAll

{

get => string.Equals(SelectedFormat, "ALL", StringComparison.OrdinalIgnoreCase);

set

{

SelectedFormat = "ALL";

OnPropertyChanged(nameof(IsFormatAll));

}

}

public bool IsFormatPdf

{

get => string.Equals(SelectedFormat, "PDF", StringComparison.OrdinalIgnoreCase);

set

{

if (value)

SelectedFormat = "PDF";

else if (string.Equals(SelectedFormat, "PDF", StringComparison.OrdinalIgnoreCase))

SelectedFormat = "ALL";

}

}

public bool IsFormatEpub

{

get => string.Equals(SelectedFormat, "EPUB", StringComparison.OrdinalIgnoreCase);

set

{

if (value)

SelectedFormat = "EPUB";

else if (string.Equals(SelectedFormat, "EPUB", StringComparison.OrdinalIgnoreCase))

SelectedFormat = "ALL";

}

}

public bool IsFormatFb2

{

get => string.Equals(SelectedFormat, "FB2", StringComparison.OrdinalIgnoreCase);

set

{

if (value)

SelectedFormat = "FB2";

else if (string.Equals(SelectedFormat, "FB2", StringComparison.OrdinalIgnoreCase))

SelectedFormat = "ALL";

}

}

public bool IsFormatMobi

{

get => string.Equals(SelectedFormat, "MOBI", StringComparison.OrdinalIgnoreCase);

set

{

if (value)

SelectedFormat = "MOBI";

else if (string.Equals(SelectedFormat, "MOBI", StringComparison.OrdinalIgnoreCase))

SelectedFormat = "ALL";

}

}

public bool IsFormatCbz

{

get => string.Equals(SelectedFormat, "CBZ", StringComparison.OrdinalIgnoreCase);

set

{

if (value)

SelectedFormat = "CBZ";

else if (string.Equals(SelectedFormat, "CBZ", StringComparison.OrdinalIgnoreCase))

SelectedFormat = "ALL";

}

}

public bool IsFormatDocx

{

get => string.Equals(SelectedFormat, "DOCX", StringComparison.OrdinalIgnoreCase);

set

{

if (value)

SelectedFormat = "DOCX";

else if (string.Equals(SelectedFormat, "DOCX", StringComparison.OrdinalIgnoreCase))

SelectedFormat = "ALL";

}

}

public void NotifyFormatProperties()

{

OnPropertyChanged(nameof(IsFormatAll));

OnPropertyChanged(nameof(IsFormatPdf));

OnPropertyChanged(nameof(IsFormatEpub));

OnPropertyChanged(nameof(IsFormatFb2));

OnPropertyChanged(nameof(IsFormatMobi));

OnPropertyChanged(nameof(IsFormatCbz));

OnPropertyChanged(nameof(IsFormatDocx));

}

public bool IsStatusAll

{

get => string.Equals(SelectedStatusFilter, "ALL", StringComparison.OrdinalIgnoreCase);

set

{

SelectedStatusFilter = "ALL";

OnPropertyChanged(nameof(IsStatusAll));

}

}

public bool IsStatusReading

{

get => string.Equals(SelectedStatusFilter, "Reading", StringComparison.OrdinalIgnoreCase);

set

{

if (value)

SelectedStatusFilter = "Reading";

else if (string.Equals(SelectedStatusFilter, "Reading", StringComparison.OrdinalIgnoreCase))

SelectedStatusFilter = "ALL";

}

}

public bool IsStatusPlan

{

get => string.Equals(SelectedStatusFilter, "Plan", StringComparison.OrdinalIgnoreCase);

set

{

if (value)

SelectedStatusFilter = "Plan";

else if (string.Equals(SelectedStatusFilter, "Plan", StringComparison.OrdinalIgnoreCase))

SelectedStatusFilter = "ALL";

}

}

public bool IsStatusCompleted

{

get => string.Equals(SelectedStatusFilter, "Completed", StringComparison.OrdinalIgnoreCase);

set

{

if (value)

SelectedStatusFilter = "Completed";

else if (string.Equals(SelectedStatusFilter, "Completed", StringComparison.OrdinalIgnoreCase))

SelectedStatusFilter = "ALL";

}

}

public void NotifyStatusProperties()

{

OnPropertyChanged(nameof(IsStatusAll));

OnPropertyChanged(nameof(IsStatusReading));

OnPropertyChanged(nameof(IsStatusPlan));

OnPropertyChanged(nameof(IsStatusCompleted));

}

partial void OnSelectedCategoryChanged(string value)

{

_settingsService.Current.SelectedCategory = value;

_settingsService.Save();

if (!_suppressAutoFilter) _ = ApplyFilterAsync();

}

partial void OnSelectedAuthorChanged(string value)

{

_settingsService.Current.SelectedAuthor = value;

_settingsService.Save();

if (!_suppressAutoFilter) _ = ApplyFilterAsync();

}

partial void OnSelectedTagChanged(string value)

{

_settingsService.Current.SelectedTag = value;

_settingsService.Save();

if (!_suppressAutoFilter) _ = ApplyFilterAsync();

}

partial void OnIsManagementModeChanged(bool value)

{

if (value)

{

ManagementZoomScale = _settingsService.Current.ManagementZoomScale >= 0.5

? _settingsService.Current.ManagementZoomScale

: 1.0;

OnPropertyChanged(nameof(ManagementZoomPercent));

}

else

{

DeselectAllBooks();

ManagementZoomScale = 1.0;

OnPropertyChanged(nameof(ManagementZoomPercent));

}

_ = ApplyFilterAsync();

}

partial void OnSelectedForEditCountChanged(int value)

{

OnPropertyChanged(nameof(HasSelectedForEdit));

}

partial void OnAdvSearchTitleChanged(string value) => _ = ApplyFilterAsync();

partial void OnAdvSearchAuthorChanged(string value) => _ = ApplyFilterAsync();

partial void OnAdvSearchFormatChanged(string value) => _ = ApplyFilterAsync();

partial void OnAdvSearchTagChanged(string value) => _ = ApplyFilterAsync();

partial void OnAdvPageOpChanged(string value) => _ = ApplyFilterAsync();

partial void OnAdvPageValueChanged(int? value) => _ = ApplyFilterAsync();

partial void OnAdvSizeOpChanged(string value) => _ = ApplyFilterAsync();

partial void OnAdvSizeMbValueChanged(double? value) => _ = ApplyFilterAsync();

partial void OnSelectedFilterSectionChanged(LibrarySection? value)
{
    if (_suppressSidebarFilterSelectionChanges) return;
    RebuildFilterCategories();
    SelectedFilterCategory = null;
    FilterShelves.Clear();
    SelectedFilterShelf = null;
    if (IsGlobalSearchViewVisible)
        ScheduleDebouncedGlobalSearch(SearchQuery, immediate: true);
    _ = ApplyFilterAsync();
}

partial void OnSelectedFilterCategoryChanged(LibraryCategory? value)
{
    if (_suppressSidebarFilterSelectionChanges) return;
    RebuildFilterShelves();
    SelectedFilterShelf = null;
    if (IsGlobalSearchViewVisible)
        ScheduleDebouncedGlobalSearch(SearchQuery, immediate: true);
    _ = ApplyFilterAsync();
}

partial void OnSelectedFilterShelfChanged(LibraryShelf? value)
{
    if (_suppressSidebarFilterSelectionChanges) return;
    if (IsGlobalSearchViewVisible)
        ScheduleDebouncedGlobalSearch(SearchQuery, immediate: true);
    _ = ApplyFilterAsync();
}

partial void OnSelectedBookSectionChanged(LibrarySection? value)

{

if (_isUpdatingBookHierarchy) return;

if (value?.IsCreateNewAction == true)

{

_isUpdatingBookHierarchy = true;

SelectedBookSection = null;

_isUpdatingBookHierarchy = false;

var (ok, name) = CreateHierarchyItemDialogWindow.ShowForSection(Application.Current.MainWindow);

if (ok && !string.IsNullOrWhiteSpace(name))

{

_ = Task.Run(async () =>

{

await _database.AddSectionAsync(name, "");

await ReloadHierarchyAsync();

await Application.Current.Dispatcher.InvokeAsync(() =>

{

var created = AssignableSections.FirstOrDefault(s => s.Id > 0 && s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

if (created != null)

{

SelectedBookSection = created;

}

});

});

}

return;

}

var targets = GetTargetBooksForHierarchy();

if (targets.Count == 0) return;

_isUpdatingBookHierarchy = true;

try

{

RebuildAssignableCategories(value);

SelectedBookCategory = null;

AssignableShelvesNew.Clear();

SelectedBookShelfNew = null;

foreach (var b in targets)

{

b.SectionId = value?.Id > 0 ? value.Id : null;

b.SectionName = value?.Id > 0 ? value.Name : null;

b.CategoryId = null;

b.CategoryName = null;

b.ShelfId = null;

b.ShelfName = null;

}

}

finally

{

_isUpdatingBookHierarchy = false;

}

_ = _database.BatchAssignBookHierarchyAsync(targets.Select(b => b.Id), value?.Id > 0 ? value.Id : null, null, null);

}

partial void OnSelectedBookCategoryChanged(LibraryCategory? value)

{

if (_isUpdatingBookHierarchy) return;

if (value?.IsCreateNewAction == true)

{

_isUpdatingBookHierarchy = true;

SelectedBookCategory = null;

_isUpdatingBookHierarchy = false;

long? parentSecId = SelectedBookSection?.Id > 0 ? SelectedBookSection.Id : null;

var (ok, secId, name) = CreateHierarchyItemDialogWindow.ShowForCategory(Application.Current.MainWindow, SectionsHierarchy, parentSecId);

if (ok && !string.IsNullOrWhiteSpace(name))

{

_ = Task.Run(async () =>

{

await _database.AddCategoryAsync(secId, name, "");

await ReloadHierarchyAsync();

await Application.Current.Dispatcher.InvokeAsync(() =>

{

var sec = AssignableSections.FirstOrDefault(s => s.Id == secId);

if (sec != null)

{

SelectedBookSection = sec;

var created = AssignableCategories.FirstOrDefault(c => c.Id > 0 && c.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

if (created != null)

{

SelectedBookCategory = created;

}

}

});

});

}

return;

}

var targets = GetTargetBooksForHierarchy();

if (targets.Count == 0) return;

_isUpdatingBookHierarchy = true;

try

{

RebuildAssignableShelves(value);

SelectedBookShelfNew = null;

foreach (var b in targets)

{

b.CategoryId = value?.Id > 0 ? value.Id : null;

b.CategoryName = value?.Id > 0 ? value.Name : null;

b.ShelfId = null;

b.ShelfName = null;

}

}

finally

{

_isUpdatingBookHierarchy = false;

}

_ = _database.BatchAssignBookHierarchyAsync(targets.Select(b => b.Id), SelectedBookSection?.Id > 0 ? SelectedBookSection.Id : null, value?.Id > 0 ? value.Id : null, null);

}

partial void OnSelectedBookShelfNewChanged(LibraryShelf? value)

{

if (_isUpdatingBookHierarchy) return;

if (value?.IsCreateNewAction == true)

{

_isUpdatingBookHierarchy = true;

SelectedBookShelfNew = null;

_isUpdatingBookHierarchy = false;

long? parentCatId = SelectedBookCategory?.Id > 0 ? SelectedBookCategory.Id : null;

var (ok, catId, name) = CreateHierarchyItemDialogWindow.ShowForShelf(Application.Current.MainWindow, SectionsHierarchy, parentCatId);

if (ok && !string.IsNullOrWhiteSpace(name))

{

_ = Task.Run(async () =>

{

await _database.AddShelfAsync(catId, name, "");

await ReloadHierarchyAsync();

await Application.Current.Dispatcher.InvokeAsync(() =>

{

var created = AssignableShelvesNew.FirstOrDefault(sh => sh.Id > 0 && sh.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

if (created != null)

{

SelectedBookShelfNew = created;

}

});

});

}

return;

}

var targets = GetTargetBooksForHierarchy();

if (targets.Count == 0) return;

foreach (var b in targets)

{

b.ShelfId = value?.Id > 0 ? value.Id : null;

b.ShelfName = value?.Id > 0 ? value.Name : null;

}

_ = _database.BatchAssignBookHierarchyAsync(targets.Select(b => b.Id), SelectedBookSection?.Id > 0 ? SelectedBookSection.Id : null, SelectedBookCategory?.Id > 0 ? SelectedBookCategory.Id : null, value?.Id > 0 ? value.Id : null);

}

partial void OnSelectedSortOrderChanged(string value)

{

_settingsService.Current.SortOrder = value;

_settingsService.Save();

if (!_suppressAutoFilter) _ = ApplyFilterAsync();

}

partial void OnSelectedThemeNameChanged(string value)

{

if (!string.IsNullOrWhiteSpace(value))

{

ThemeManagerService.ApplyTheme(value);

_settingsService.Current.ThemeName = value;

_settingsService.Save();

}

}

partial void OnIsTableViewModeChanged(bool value)

{

OnPropertyChanged(nameof(IsGridViewMode));
OnPropertyChanged(nameof(ActiveWorkspaceZoomScale));

_settingsService.Current.IsTableViewMode = value;

_settingsService.Save();

}

partial void OnSelectedShelfChanged(VirtualShelfRecord? value)

{

if (_suppressSidebarFilterSelectionChanges) return;

_ = ApplyShelfSelectionAsync(value);

}

private async Task ApplyShelfSelectionAsync(VirtualShelfRecord? shelf)

{

int selectionVersion = ++_sidebarFilterSelectionVersion;

_suppressSidebarFilterSelectionChanges = true;

try

{

_activeSmartCollection = null;

SelectedSmartCollection = null;

}

finally

{

_suppressSidebarFilterSelectionChanges = false;

}

if (shelf == null || shelf.Id == 0)

{

_activeShelfBookIds = null;

}

else

{

var bookIds = await _database.GetBookIdsInShelfAsync(shelf.Id);

if (selectionVersion != _sidebarFilterSelectionVersion) return;

_activeShelfBookIds = bookIds;

}

if (selectionVersion != _sidebarFilterSelectionVersion) return;

await ApplyFilterAsync();

}

partial void OnSelectedSmartCollectionChanged(SmartCollectionRecord? value)

{

if (_suppressSidebarFilterSelectionChanges) return;

_ = ApplySmartCollectionSelectionAsync(value);

}

private async Task ApplySmartCollectionSelectionAsync(SmartCollectionRecord? collection)

{

++_sidebarFilterSelectionVersion;

_suppressSidebarFilterSelectionChanges = true;

try

{

_activeShelfBookIds = null;

SelectedShelf = null;

}

finally

{

_suppressSidebarFilterSelectionChanges = false;

}

_activeSmartCollection = collection is { Id: > 0 } ? collection : null;

await ApplyFilterAsync();

}

}
