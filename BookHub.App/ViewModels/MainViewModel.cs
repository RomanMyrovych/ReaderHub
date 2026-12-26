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

private CancellationTokenSource? _enrichmentCts;

private bool _isEnrichmentRunning;

[RelayCommand]

private void CancelSmartEnrichment()

{

DevObservabilityEngine.Instance.RecordTesterAction("CancelSmartEnrichment");

if (_enrichmentCts != null && !_enrichmentCts.IsCancellationRequested)

{

_enrichmentCts.Cancel();

StatusMessage = "🛑 Збагачення метаданих зупинено користувачем.";

}

}

[RelayCommand]

private async Task SmartEnrichMetadataAsync(BookRecord? targetBook = null)

{

if (_isEnrichmentRunning)

{

CancelSmartEnrichment();

return;

}

List<BookRecord> targets;

if (targetBook != null)

{

targets = [targetBook];

}

else

{

targets = GetTargetBooksForHierarchy();

}

if (targets.Count == 0)

{

// If no explicit selection, target ONLY books that haven't been enriched yet or have invalid/garbage metadata

targets = _allBooks.Where(b => 

(b.IsMetadataEnriched == 0 ||

MetadataSanityValidator.IsGarbageText(b.Author) ||

MetadataSanityValidator.IsGarbageText(b.Title)) &&

(b.Author == "Невідомий автор" || 

string.IsNullOrWhiteSpace(b.Author) ||

b.Title == Path.GetFileNameWithoutExtension(b.FilePath) ||

MetadataSanityValidator.IsGarbageText(b.Author) ||

MetadataSanityValidator.IsGarbageText(b.Title))).ToList();

}

if (targets.Count == 0)

{

StatusMessage = "✨ Всі книги мають заповнені метадані та обкладинки";

return;

}

StatusMessage = $"✨ Збагачення метаданих для {targets.Count} книг(и)... (натисніть знову для зупинки)";

int enrichedCount = 0;

int currentIdx = 0;

_isEnrichmentRunning = true;

_enrichmentCts = new CancellationTokenSource();

var token = _enrichmentCts.Token;

DevObservabilityEngine.Instance.PreemptBackgroundAiForUserTask(true);

try

{

await Task.Run(async () =>

{

foreach (var book in targets)

{

if (token.IsCancellationRequested) break;

currentIdx++;

System.Windows.Application.Current?.Dispatcher.Invoke(() =>

{

StatusMessage = $"⏳ [{currentIdx}/{targets.Count}] Аналіз «{Path.GetFileName(book.FilePath)}»...";

});

bool modified = false;

string oldTitle = book.Title;

string oldAuthor = book.Author;

int? oldYear = book.PublishYear;

string rawName = Path.GetFileNameWithoutExtension(book.FilePath);

// 1. File name heuristics parser

if (book.Author == "Невідомий автор" || book.Title == rawName || book.Title.Length < 3 || book.Title.StartsWith("Microsoft Word", StringComparison.OrdinalIgnoreCase))

{

if (FileNameMetadataParser.TryExtract(rawName, out var fnMeta))

{

if (!string.IsNullOrWhiteSpace(fnMeta.Author) && fnMeta.Author != book.Author)

{

book.Author = fnMeta.Author;

modified = true;

}

if (!string.IsNullOrWhiteSpace(fnMeta.Title) && fnMeta.Title != book.Title)

{

book.Title = fnMeta.Title;

modified = true;

}

if (!book.PublishYear.HasValue && fnMeta.Year.HasValue)

{

book.PublishYear = fnMeta.Year;

modified = true;

}

if (string.IsNullOrWhiteSpace(book.Series) && !string.IsNullOrWhiteSpace(fnMeta.Series))

{

book.Series = fnMeta.Series;

modified = true;

}

if (!book.VolumeNumber.HasValue && fnMeta.VolumeNumber.HasValue)

{

book.VolumeNumber = fnMeta.VolumeNumber;

modified = true;

}

}

}

// 2. Multi-page scanning (pages 1..4) for PDF, EPUB, FB2, DJVU (Author, Title, Publisher, Year, ISBN, DOI)

bool needsMetadataScan = book.Author == "Невідомий автор" ||

string.IsNullOrWhiteSpace(book.Author) ||

book.Title == rawName ||

book.Title.Length < 3 ||

book.Title.StartsWith("Microsoft Word", StringComparison.OrdinalIgnoreCase) ||

string.IsNullOrWhiteSpace(book.Publisher) ||

string.IsNullOrWhiteSpace(book.Isbn) ||

!book.PublishYear.HasValue;

if (needsMetadataScan && File.Exists(book.FilePath))

{

try

{

var sbPages = new StringBuilder();

if (book.Extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase))

{

using var session = new PdfDocumentSession(book.FilePath);

int maxScan = Math.Min(2, Math.Max(1, session.PageCount));

for (int p = 1; p <= maxScan; p++)

{

string pText = session.ExtractPageText(p);

if (!string.IsNullOrWhiteSpace(pText))

{

sbPages.AppendLine(pText);

sbPages.AppendLine();

}

}

}

else if (book.Extension.Equals(".epub", StringComparison.OrdinalIgnoreCase) ||

book.Extension.Equals(".fb2", StringComparison.OrdinalIgnoreCase) ||

book.Extension.Equals(".djvu", StringComparison.OrdinalIgnoreCase))

{

if (!string.IsNullOrWhiteSpace(book.Description))

{

sbPages.AppendLine(book.Description);

}

}

string sampleText = sbPages.ToString();

if (!string.IsNullOrWhiteSpace(sampleText))

{

var pageMeta = BookPageMetadataExtractor.Extract(sampleText);

if ((book.Author == "Невідомий автор" || string.IsNullOrWhiteSpace(book.Author)) &&

!string.IsNullOrWhiteSpace(pageMeta.Author))

{

book.Author = pageMeta.Author;

modified = true;

}

if ((book.Title == rawName || book.Title.Length < 3 || book.Title.StartsWith("Microsoft Word", StringComparison.OrdinalIgnoreCase)) &&

!string.IsNullOrWhiteSpace(pageMeta.Title))

{

book.Title = pageMeta.Title;

modified = true;

}

if (string.IsNullOrWhiteSpace(book.Publisher) && !string.IsNullOrWhiteSpace(pageMeta.Publisher))

{

book.Publisher = pageMeta.Publisher;

modified = true;

}

if (!book.PublishYear.HasValue && pageMeta.Year.HasValue)

{

book.PublishYear = pageMeta.Year;

modified = true;

}

if (string.IsNullOrWhiteSpace(book.Isbn) && !string.IsNullOrWhiteSpace(pageMeta.Isbn))

{

book.Isbn = pageMeta.Isbn;

modified = true;

}

if (string.IsNullOrWhiteSpace(book.Doi) && !string.IsNullOrWhiteSpace(pageMeta.Doi))

{

book.Doi = pageMeta.Doi;

modified = true;

}

// AI-Powered Semantic Metadata Extraction fallback (Qwen2.5 SLM)

if ((book.Author == "Невідомий автор" || string.IsNullOrWhiteSpace(book.Author) || book.Title == rawName) &&

_aiService.GetStatus().IsModelPresent)

{

System.Windows.Application.Current?.Dispatcher.Invoke(() =>

{

StatusMessage = $"⏳ [{currentIdx}/{targets.Count}] ШІ Qwen2.5-Coder-1.5B: {Path.GetFileName(book.FilePath)}...";

});

try

{

long aiStart = System.Diagnostics.Stopwatch.GetTimestamp();

var aiRes = await _aiService.ExtractBookMetadataAsync(sampleText, Path.GetFileName(book.FilePath), token);

double elapsedAiMs = System.Diagnostics.Stopwatch.GetElapsedTime(aiStart).TotalMilliseconds;

var mResult = aiRes.Value;

DevObservabilityEngine.Instance.RecordAiInference(

filePath: book.FilePath,

elapsedMs: elapsedAiMs,

isSuccess: aiRes.IsSuccess,

error: aiRes.ErrorMessage,

author: mResult?.Author,

title: mResult?.Title,

year: mResult?.Year,

publisher: mResult?.Publisher,

isbn: mResult?.Isbn,

outputPreview: mResult != null ? $"{mResult.Author} - {mResult.Title} ({mResult.Year})" : null,

modelName: _aiService.GetStatus().ModelFileName,

taskType: "MetadataExtraction");

if (aiRes.IsSuccess && aiRes.Value != null)

{

var m = aiRes.Value;

if ((book.Author == "Невідомий автор" || string.IsNullOrWhiteSpace(book.Author)) && !string.IsNullOrWhiteSpace(m.Author) && BookHub.Core.Sanity.MetadataSanityValidator.IsValidAuthor(m.Author))

{

book.Author = m.Author;

modified = true;

}

if ((book.Title == rawName || book.Title.Length < 3 || book.Title.StartsWith("Microsoft Word", StringComparison.OrdinalIgnoreCase)) && !string.IsNullOrWhiteSpace(m.Title) && BookHub.Core.Sanity.MetadataSanityValidator.IsValidTitle(m.Title))

{

book.Title = m.Title;

modified = true;

}

if (string.IsNullOrWhiteSpace(book.Publisher) && !string.IsNullOrWhiteSpace(m.Publisher))

{

book.Publisher = m.Publisher;

modified = true;

}

if (!book.PublishYear.HasValue && m.Year.HasValue && BookHub.Core.Sanity.MetadataSanityValidator.IsValidYear(m.Year))

{

book.PublishYear = m.Year;

modified = true;

}

if (string.IsNullOrWhiteSpace(book.Isbn) && !string.IsNullOrWhiteSpace(m.Isbn))

{

book.Isbn = m.Isbn;

modified = true;

}

if (string.IsNullOrWhiteSpace(book.Series) && !string.IsNullOrWhiteSpace(m.Series))

{

book.Series = m.Series;

modified = true;

}

if (string.IsNullOrWhiteSpace(book.Description) && !string.IsNullOrWhiteSpace(m.Description))

{

book.Description = m.Description;

modified = true;

}

if ((string.IsNullOrWhiteSpace(book.Tags) || book.Tags == "книга") && m.Tags is { Count: > 0 })

{

book.Tags = string.Join(", ", m.Tags);

modified = true;

}

}

}

catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Debug(logEx, "MainViewModel fallback."); }

}

}

}

catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Debug(logEx, "MainViewModel fallback."); }

}

// 3. Procedural Cover generation if cover is missing or zero-length

string expectedCoverPath = Path.Combine(_database.CacheDirectory, $"{book.FileHash}.png");

if (string.IsNullOrWhiteSpace(book.CoverPath) || !File.Exists(book.CoverPath) || new FileInfo(book.CoverPath).Length < 64)

{

try

{

byte[] coverBytes = ProceduralCoverGenerator.GenerateCoverBytes(book.Title, book.Author, book.Extension.TrimStart('.'));

File.WriteAllBytes(expectedCoverPath, coverBytes);

book.CoverPath = expectedCoverPath;

modified = true;

}

catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Debug(logEx, "MainViewModel fallback."); }

}

if (modified)

                {

                    book.IsMetadataEnriched = 1;

                    await _database.UpdateBookFullMetadataAsync(book);

                    enrichedCount++;

DevObservabilityEngine.Instance.RecordMetadataCorrection(

                        book.Id, book.FilePath, oldTitle, book.Title, oldAuthor, book.Author, oldYear, book.PublishYear, "SmartEnrich");

System.Windows.Application.Current?.Dispatcher.Invoke(() =>

                    {

                        StatusMessage = $"✨ Збагачено [{currentIdx}/{targets.Count}]: {book.Title} ({book.Author})";

                    });

                }

                else

                {

                    book.IsMetadataEnriched = 1;

                    await _database.UpdateBookFullMetadataAsync(book);
                }
            }
        });

        await ReloadLibraryFromDatabaseAsync();

StatusMessage = token.IsCancellationRequested

? $"🛑 Збагачення зупинено на [{currentIdx}/{targets.Count}]. Оновлено {enrichedCount} книг."

: $"✨ Збагачення завершено! Оновлено {enrichedCount} з {targets.Count} книг.";

}

finally

{

DevObservabilityEngine.Instance.PreemptBackgroundAiForUserTask(false);

_isEnrichmentRunning = false;

_enrichmentCts?.Dispose();

_enrichmentCts = null;

}

}

[RelayCommand]

private void OpenSettings()

{

OpenSettingsRequested?.Invoke();

}

[RelayCommand]

private void OpenAboutWindow()

{

OpenAboutWindowRequested?.Invoke();

}

[RelayCommand]

private void OpenWelcomeWizard()

{

OpenWelcomeWizardRequested?.Invoke();

}

private void OnScannerBookAddedOrUpdated(BookRecord book)

{

if (book.IsIgnored || IsShowingIgnoredBooks) return;

_pendingScannerBooks.Enqueue(book);

var now = DateTime.UtcNow;

if ((now - _lastScannerUiFlush).TotalMilliseconds >= 400 || _pendingScannerBooks.Count >= 25)

{

_lastScannerUiFlush = now;

Application.Current?.Dispatcher.InvokeAsync(FlushPendingScannerBooksAsync);

}

}

private void OnScannerProgressChanged(ScanProgressInfo info)
{
    if (!info.IsCompleted)
    {
        var now = DateTime.UtcNow;
        if ((now - _lastScannerProgressUiUpdate).TotalMilliseconds < 150 && info.ProcessedCount < info.TotalDiscovered)
            return;
        _lastScannerProgressUiUpdate = now;
    }

    Application.Current?.Dispatcher.InvokeAsync(async () =>
    {
        if (!info.IsCompleted)
        {
            StatusMessage = $"Сканування та FTS5 [{info.ProcessedCount}/{info.TotalDiscovered}]: {info.CurrentFile}";
        }
        else
        {
            await FlushPendingScannerBooksAsync();
            StatusMessage = $"Сканування завершено. Усього в бібліотеці: {_allBooks.Count} книг";
        }
    }, System.Windows.Threading.DispatcherPriority.Background);
}

private async Task FlushPendingScannerBooksAsync()

{

if (_pendingScannerBooks.IsEmpty) return;

bool modified = false;

while (_pendingScannerBooks.TryDequeue(out var book))

{

var existingIdx = _allBooks.FindIndex(b => b.Id == book.Id || b.FilePath.Equals(book.FilePath, StringComparison.OrdinalIgnoreCase));

if (existingIdx >= 0)

{

_allBooks[existingIdx] = book;

}

else

{

_allBooks.Insert(0, book);

}

modified = true;

}

if (modified)

{

TotalBooksCount = _allBooks.Count;

RebuildFacetFilters();

await ApplyFilterAsync();

}

}

    public async Task ReloadHierarchyAsync()
    {
        var hierarchy = await _database.GetSectionsHierarchyAsync();

        void UpdateCollectionsOnUiThread()
        {
            SectionsHierarchy.Clear();
            foreach (var s in hierarchy) SectionsHierarchy.Add(s);

            FilterSections.Clear();
            FilterSections.Add(new LibrarySection { Id = 0, Name = "— Усі розділи —", Icon = "📚" });
            FilterSections.Add(new LibrarySection { Id = -2, Name = "📥 Нерозподілені", Icon = "📥" });
            foreach (var s in hierarchy) FilterSections.Add(s);

            AssignableSections.Clear();
            AssignableSections.Add(LibrarySection.CreateNewSentinel);
            foreach (var s in hierarchy) AssignableSections.Add(s);

            RebuildFilterCategories();
            RebuildFilterShelves();
        }

        if (Application.Current?.Dispatcher != null && !Application.Current.Dispatcher.CheckAccess())
        {
            await Application.Current.Dispatcher.InvokeAsync(UpdateCollectionsOnUiThread);
        }
        else
        {
            UpdateCollectionsOnUiThread();
        }
    }

private void RebuildFilterCategories()

{

FilterCategories.Clear();

FilterCategories.Add(new LibraryCategory { Id = 0, Name = "— Усі категорії —" });

if (SelectedFilterSection != null && SelectedFilterSection.Id > 0)

{

var sec = SectionsHierarchy.FirstOrDefault(s => s.Id == SelectedFilterSection.Id);

if (sec != null)

{

foreach (var c in sec.Categories) FilterCategories.Add(c);

}

}

}

private void RebuildFilterShelves()

{

FilterShelves.Clear();

FilterShelves.Add(new LibraryShelf { Id = 0, Name = "— Усі полиці —" });

if (SelectedFilterCategory != null && SelectedFilterCategory.Id > 0)

{

foreach (var sec in SectionsHierarchy)

{

var cat = sec.Categories.FirstOrDefault(c => c.Id == SelectedFilterCategory.Id);

if (cat != null)

{

foreach (var sh in cat.Shelves) FilterShelves.Add(sh);

break;

}

}

}

}

private void RebuildAssignableCategories(LibrarySection? section)

{

AssignableCategories.Clear();

if (section == null || section.Id <= 0) return;

AssignableCategories.Add(LibraryCategory.CreateNewSentinel);

var found = SectionsHierarchy.FirstOrDefault(s => s.Id == section.Id);

if (found != null)

{

foreach (var c in found.Categories) AssignableCategories.Add(c);

}

}

private void RebuildAssignableShelves(LibraryCategory? category)

{

AssignableShelvesNew.Clear();

if (category == null || category.Id <= 0) return;

AssignableShelvesNew.Add(LibraryShelf.CreateNewSentinel);

foreach (var sec in SectionsHierarchy)

{

var found = sec.Categories.FirstOrDefault(c => c.Id == category.Id);

if (found != null)

{

foreach (var sh in found.Shelves) AssignableShelvesNew.Add(sh);

break;

}

}

}

[RelayCommand]

private async Task ClearBookHierarchyAsync()

{

var targets = GetTargetBooksForHierarchy();

if (targets.Count == 0) return;

_isUpdatingBookHierarchy = true;

try

{

SelectedBookSection = null;

AssignableCategories.Clear();

SelectedBookCategory = null;

AssignableShelvesNew.Clear();

SelectedBookShelfNew = null;

foreach (var b in targets)

{

b.SectionId = null;

b.SectionName = null;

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

await _database.BatchAssignBookHierarchyAsync(targets.Select(b => b.Id), null, null, null);

await ReloadHierarchyAsync();

}

[RelayCommand]

private async Task ResetHierarchyFilterAsync()

{

_suppressSidebarFilterSelectionChanges = true;

try

{

SelectedFilterSection = null;

FilterCategories.Clear();

SelectedFilterCategory = null;

FilterShelves.Clear();

SelectedFilterShelf = null;

}

finally

{

_suppressSidebarFilterSelectionChanges = false;

}

await ApplyFilterAsync();

}

[RelayCommand]
private async Task FilterUnassignedBooksAsync()
{
    var unassignedItem = FilterSections.FirstOrDefault(s => s.Id == -2);
    if (unassignedItem != null)
    {
        SelectedFilterSection = unassignedItem;
    }
    else
    {
        await ApplyFilterAsync();
    }
}

[RelayCommand]

private void SelectAllFoundBooks()

{

foreach (var b in FilteredBooks)

{

b.IsSelectedForEdit = true;

}

SelectedForEditCount = _allBooks.Count(b => b.IsSelectedForEdit);

}

[RelayCommand]

private void DeselectAllBooks()

{

foreach (var b in _allBooks)

{

b.IsSelectedForEdit = false;

}

SelectedForEditCount = 0;

}

[RelayCommand]

private void ExitManagementMode()

{

IsManagementMode = false;

}

[RelayCommand]

private void IncreaseManagementZoom()

{
    AdjustWorkspaceZoom(+0.1);
}

[RelayCommand]

private void DecreaseManagementZoom()

{
    AdjustWorkspaceZoom(-0.1);
}

[RelayCommand]

private void ResetManagementZoom()

{
    ResetWorkspaceZoom();
}

public void AdjustWorkspaceZoom(double delta)
{
    if (IsTableViewMode)
    {
        TableZoomScale = Math.Clamp(Math.Round(TableZoomScale + delta, 2), 0.7, 1.6);
        ManagementZoomScale = TableZoomScale;
        _settingsService.Current.TableZoomScale = TableZoomScale;
        int pct = (int)Math.Round(TableZoomScale * 100);
        StatusMessage = string.Format(LocalizationService.GetString("Loc_ZoomTableStatus"), pct);
    }
    else
    {
        GridZoomScale = Math.Clamp(Math.Round(GridZoomScale + delta, 2), 0.6, 1.8);
        ManagementZoomScale = GridZoomScale;
        _settingsService.Current.GridZoomScale = GridZoomScale;
        int pct = (int)Math.Round(GridZoomScale * 100);
        StatusMessage = string.Format(LocalizationService.GetString("Loc_ZoomGridStatus"), pct);
    }

    _settingsService.Current.ManagementZoomScale = ManagementZoomScale;
    _settingsService.Save();
    OnPropertyChanged(nameof(ActiveWorkspaceZoomScale));
    OnPropertyChanged(nameof(ManagementZoomPercent));
}

public void ResetWorkspaceZoom()
{
    if (IsTableViewMode)
    {
        TableZoomScale = 1.0;
        _settingsService.Current.TableZoomScale = 1.0;
        StatusMessage = string.Format(LocalizationService.GetString("Loc_ZoomTableStatus"), 100);
    }
    else
    {
        GridZoomScale = 1.0;
        _settingsService.Current.GridZoomScale = 1.0;
        StatusMessage = string.Format(LocalizationService.GetString("Loc_ZoomGridStatus"), 100);
    }

    ManagementZoomScale = 1.0;
    _settingsService.Current.ManagementZoomScale = 1.0;
    _settingsService.Save();
    OnPropertyChanged(nameof(ActiveWorkspaceZoomScale));
    OnPropertyChanged(nameof(ManagementZoomPercent));
}

[RelayCommand]

private void ResetAdvFilters()

{

AdvSearchTitle = string.Empty;

AdvSearchAuthor = string.Empty;

AdvSearchFormat = "ALL";

AdvSearchTag = string.Empty;

AdvPageOp = "Всі";

AdvPageValue = null;

AdvSizeOp = "Всі";

AdvSizeMbValue = null;

_ = ApplyFilterAsync();

}

private void OnBookSelectionStateChanged(BookRecord book)

{

SelectedForEditCount = _allBooks.Count(b => b.IsSelectedForEdit);

}

[RelayCommand]

private async Task ShowIgnoredBooksAsync()

{

if (IsShowingIgnoredBooks)

{

await ExitIgnoredViewAsync();

return;

}

IsShowingIgnoredBooks = true;

_activeShelfBookIds = null;

_activeSmartCollection = null;

_suppressSidebarFilterSelectionChanges = true;

try

{

SelectedShelf = null;

SelectedSmartCollection = null;

}

finally

{

_suppressSidebarFilterSelectionChanges = false;

}

var ignored = await _database.GetIgnoredBooksAsync();

_allBooks.Clear();

_allBooks.AddRange(ignored);

TotalBooksCount = _allBooks.Count;

IgnoredBooksCount = _allBooks.Count;

_suppressAutoFilter = true;

RebuildFacetFilters();

_suppressAutoFilter = false;

await ApplyFilterAsync();

StatusMessage = $"Відображено {TotalBooksCount} ігнорованих книг.";

}

[RelayCommand]

private async Task ExitIgnoredViewAsync()

{

IsShowingIgnoredBooks = false;

await ReloadLibraryFromDatabaseAsync();

}

[RelayCommand]

private async Task RestoreSelectedBooksAsync()

{

var selected = _allBooks.Where(b => b.IsSelectedForEdit).ToList();

if (selected.Count == 0 && SelectedBook != null && SelectedBook.IsIgnored)

{

selected.Add(SelectedBook);

}

if (selected.Count == 0)

{

MessageBox.Show("Оберіть книги для відновлення до бібліотеки.", "Повернення книг", MessageBoxButton.OK, MessageBoxImage.Information);

return;

}

var ids = selected.Select(b => b.Id).ToList();

await _database.SetBooksIgnoredStatusAsync(ids, isIgnored: false);

foreach (var b in selected)

{

b.IsIgnored = false;

if (IsShowingIgnoredBooks)

{

_allBooks.Remove(b);

}

}

IgnoredBooksCount = await _database.GetIgnoredBooksCountAsync();

if (IsShowingIgnoredBooks)

{

TotalBooksCount = _allBooks.Count;

SelectedForEditCount = _allBooks.Count(b => b.IsSelectedForEdit);

await ApplyFilterAsync();

}

else

{

await ReloadLibraryFromDatabaseAsync();

}

StatusMessage = $"Повернуто {ids.Count} книг до активної бібліотеки.";

}

[RelayCommand]

private async Task RestoreBookAsync(BookRecord? book)

{

book ??= SelectedBook;

if (book == null) return;

await _database.SetBooksIgnoredStatusAsync(new[] { book.Id }, isIgnored: false);

book.IsIgnored = false;

if (IsShowingIgnoredBooks)

{

_allBooks.Remove(book);

TotalBooksCount = _allBooks.Count;

await ApplyFilterAsync();

}

IgnoredBooksCount = await _database.GetIgnoredBooksCountAsync();

StatusMessage = $"Книгу «{book.Title}» повернуто до бібліотеки.";

}

[RelayCommand]

private async Task DeleteSelectedBooksAsync()

{

var selected = _allBooks.Where(b => b.IsSelectedForEdit).ToList();

if (selected.Count == 0 && SelectedBook != null)

{

selected.Add(SelectedBook);

}

if (selected.Count == 0)

{

MessageBox.Show("Оберіть книги за допомогою чекбоксів для видалення.", "Видалення книг", MessageBoxButton.OK, MessageBoxImage.Information);

return;

}

var promptResult = DeleteBooksDialogWindow.Prompt(Application.Current.MainWindow, selected.Count);

if (promptResult == null || promptResult.Action == DeleteBooksAction.Cancel)

return;

var ids = selected.Select(b => b.Id).ToList();

if (promptResult.Action == DeleteBooksAction.SoftIgnore)

{

await _database.SetBooksIgnoredStatusAsync(ids, isIgnored: true);

foreach (var b in selected)

{

b.IsIgnored = true;

_allBooks.Remove(b);

}

IgnoredBooksCount = await _database.GetIgnoredBooksCountAsync();

TotalBooksCount = _allBooks.Count;

SelectedForEditCount = _allBooks.Count(b => b.IsSelectedForEdit);

await ApplyFilterAsync();

StatusMessage = $"Приховано {ids.Count} книг (додано до списку ігнорування). Файли збережено на диску.";

}

else if (promptResult.Action == DeleteBooksAction.PermanentDelete)

{

await _database.DeleteBooksPermanentlyAsync(ids, promptResult.DeleteDuplicatesOnDisk);

foreach (var b in selected)

{

_allBooks.Remove(b);

}

IgnoredBooksCount = await _database.GetIgnoredBooksCountAsync();

TotalBooksCount = _allBooks.Count;

SelectedForEditCount = _allBooks.Count(b => b.IsSelectedForEdit);

await ApplyFilterAsync();

StatusMessage = promptResult.DeleteDuplicatesOnDisk

? $"Видалено назавжди {ids.Count} книг та їхні дублікати з диска та бази (у Кошик Windows)."

: $"Видалено назавжди {ids.Count} книг з диска та бази (у Кошик Windows).";

}

}

[RelayCommand]

private async Task AddSectionAsync()

{

var (ok, name) = CreateHierarchyItemDialogWindow.ShowForSection(Application.Current.MainWindow);

if (ok && !string.IsNullOrWhiteSpace(name))

{

await _database.AddSectionAsync(name, "");

await ReloadHierarchyAsync();

}

}

[RelayCommand]

private async Task AddCategoryAsync(LibrarySection? section)

{

long? defaultSecId = section?.Id ?? SelectedBookSection?.Id ?? (SelectedFilterSection?.Id > 0 ? SelectedFilterSection.Id : null);

var (ok, secId, name) = CreateHierarchyItemDialogWindow.ShowForCategory(Application.Current.MainWindow, SectionsHierarchy, defaultSecId);

if (ok && !string.IsNullOrWhiteSpace(name))

{

await _database.AddCategoryAsync(secId, name, "");

await ReloadHierarchyAsync();

}

}

[RelayCommand]

private async Task AddShelfAsync(LibraryCategory? category)

{

long? defaultCatId = category?.Id ?? SelectedBookCategory?.Id ?? (SelectedFilterCategory?.Id > 0 ? SelectedFilterCategory.Id : null);

var (ok, catId, name) = CreateHierarchyItemDialogWindow.ShowForShelf(Application.Current.MainWindow, SectionsHierarchy, defaultCatId);

if (ok && !string.IsNullOrWhiteSpace(name))

{

await _database.AddShelfAsync(catId, name, "");

await ReloadHierarchyAsync();

}

}

[RelayCommand]

private async Task DeleteSectionAsync(LibrarySection? section)

{

var sec = section ?? (SelectedFilterSection?.Id > 0 ? SelectedFilterSection : null);

if (sec == null) return;

var res = MessageBox.Show(

$"Видалити розділ «{sec.Name}»?\n\nВсі вкладені категорії та полиці також буде видалено.\nКниги з цього розділу залишаться у бібліотеці як нерозподілені.",

"Видалення розділу",

MessageBoxButton.YesNo,

MessageBoxImage.Warning);

if (res == MessageBoxResult.Yes)

{

await _database.DeleteSectionAsync(sec.Id);

await ReloadHierarchyAsync();

await ReloadLibraryFromDatabaseAsync();

}

}

[RelayCommand]

private async Task DeleteCategoryAsync(LibraryCategory? category)

{

var cat = category ?? (SelectedFilterCategory?.Id > 0 ? SelectedFilterCategory : null);

if (cat == null) return;

var res = MessageBox.Show(

$"Видалити категорію «{cat.Name}»?\n\nВсі полиці цієї категорії буде видалено.\nКниги залишаться у розділі як нерозподілені по категоріях.",

"Видалення категорії",

MessageBoxButton.YesNo,

MessageBoxImage.Warning);

if (res == MessageBoxResult.Yes)

{

await _database.DeleteCategoryAsync(cat.Id);

await ReloadHierarchyAsync();

await ReloadLibraryFromDatabaseAsync();

}

}

[RelayCommand]

private async Task DeleteShelfAsync(LibraryShelf? shelf)

{

var sh = shelf ?? (SelectedFilterShelf?.Id > 0 ? SelectedFilterShelf : null);

if (sh == null) return;

var res = MessageBox.Show(

$"Видалити полицю «{sh.Name}»?\n\nКниги залишаться у категорії як нерозподілені по полицях.",

"Видалення полиці",

MessageBoxButton.YesNo,

MessageBoxImage.Warning);

if (res == MessageBoxResult.Yes)

{

await _database.DeleteShelfAsync(sh.Id);

await ReloadHierarchyAsync();

await ReloadLibraryFromDatabaseAsync();

}

}

[RelayCommand]
private async Task OpenBookConverterAsync(BookRecord? targetBook)
{
    var selectedList = _allBooks.Where(b => b.IsSelectedForEdit).ToList();
    if (selectedList.Count == 0 && targetBook != null)
        selectedList.Add(targetBook);
    if (selectedList.Count == 0 && SelectedBook != null)
        selectedList.Add(SelectedBook);

    var win = new ConverterWindow(selectedList.Select(b => b.FilePath))
    {
        Owner = Application.Current.MainWindow
    };

    if (win.ShowDialog() == true && win.CompletedResults.Count > 0)
    {
        if (win.AddConvertedToLibrary)
        {
            foreach (var res in win.CompletedResults)
            {
                if (File.Exists(res.OutputPath))
                {
                    await _scanner.ProcessSingleFileAsync(res.OutputPath);
                }
            }
            await ReloadLibraryFromDatabaseAsync();
        }

        StatusMessage = $"✅ Сконвертовано книг: {win.CompletedResults.Count} ({win.CompletedResults[^1].OutputPath})";
    }
}

[RelayCommand]
private async Task OpenOnlineMetadataVerifierAsync(BookRecord? targetBook)
{
    var book = targetBook ?? SelectedBook;
    if (book == null)
    {
        MessageBox.Show("Будь ласка, оберіть книгу в каталозі для мережевої верифікації метаданих.", "Мережева верифікація", MessageBoxButton.OK, MessageBoxImage.Information);
        return;
    }

    var win = new OnlineVerificationDialogWindow(book, _database)
    {
        Owner = Application.Current.MainWindow
    };

    if (win.ShowDialog() == true && win.ChangesApplied)
    {
        await ApplyFilterAsync();
        StatusMessage = $"{win.VerifiedBadgeText}: «{book.Title}» — {book.Author}";
    }
}

[RelayCommand]
private async Task ExportBookNotesWithPluginAsync(BookRecord? targetBook)
{
    var book = targetBook ?? SelectedBook;
    if (book == null) return;

    var exportPlugins = BookHub.Core.Plugins.PluginManagerService.Shared.GetActiveExportPlugins();
    if (exportPlugins.Count == 0)
    {
        MessageBox.Show(
            "Немає активних плагінів експорту (IExportPlugin). Увімкніть плагін у Налаштуваннях -> Плагіни.",
            "Плагіни експорту",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
        return;
    }

    var plugin = exportPlugins[0];
    var annotations = await _database.GetAnnotationsForBookAsync(book.Id);
    string exportDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ReaderHub_StudyExports");

    var rAnki = await plugin.ExportAsync(new BookHub.Core.Plugins.BookExportPayload
    {
        Book = book,
        Annotations = annotations,
        TargetDirectory = exportDir,
        ExportFormatId = "anki-tsv"
    });

    var rObsidian = await plugin.ExportAsync(new BookHub.Core.Plugins.BookExportPayload
    {
        Book = book,
        Annotations = annotations,
        TargetDirectory = exportDir,
        ExportFormatId = "obsidian-callouts"
    });

    if (rAnki.IsSuccess && rObsidian.IsSuccess)
    {
        StatusMessage = $"📤 Експортовано у Anki (.tsv) та Obsidian (.md): {exportDir}";
        MessageBox.Show(
            $"Нотатки та цитати книги «{book.Title}» успішно експортовано через плагін «{plugin.Name}»:\n\n" +
            $"1) Anki Flashcards: {rAnki.Value?.OutputFilePath}\n" +
            $"2) Obsidian Study Callouts: {rObsidian.Value?.OutputFilePath}",
            "Експорт через плагін завершено",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }
    else
    {
        StatusMessage = $"⚠ Помилка експорту: {rAnki.ErrorMessage ?? rObsidian.ErrorMessage}";
    }
}

private void OnDeepIndexWorkerProgressChanged(int current, int total, string title)
{
    Application.Current?.Dispatcher.InvokeAsync(async () =>
    {
        DeepIndexStatusText = $"⏳ Посторінкова індексація FTS5 [{current}/{total}]: «{title}»";
        var unindexed = await _database.GetUnindexedDeepFtsBooksAsync(5);
        HasUnindexedDeepBooks = unindexed.Count > 0;
    });
}

public async Task RefreshDeepIndexingStateAndStartAsync()
{
    try
    {
        var unindexed = await _database.GetUnindexedDeepFtsBooksAsync(200);
        long pageRowsCount = await _database.GetBookPagesFtsCountAsync();
        await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            HasUnindexedDeepBooks = unindexed.Count > 0;
            DeepIndexStatusText = unindexed.Count > 0
                ? $"Посторінковий індекс BookPagesFts: {pageRowsCount} стор. (у черзі: {unindexed.Count} книг)"
                : $"Посторінковий індекс BookPagesFts активний ({pageRowsCount} сторінок/розділів проіндексовано)";
        });

        _deepIndexWorker.Start();
        if (unindexed.Count > 0)
        {
            await _deepIndexWorker.ScheduleUnindexedLibraryBooksAsync();
        }
    }
    catch (Exception logEx)
    {
        BookHub.Core.Reliability.AppLogger.Debug(logEx, "MainViewModel.cs catch fallback.");
        // Non-critical background indexing status update
    }
}

[RelayCommand]
private async Task TriggerDeepIndexingNowAsync()
{
    DeepIndexStatusText = "⏳ Запуск посторінкової індексації книг у BookPagesFts...";
    _deepIndexWorker.Start();
    await _deepIndexWorker.ScheduleUnindexedLibraryBooksAsync();
}

[RelayCommand]
private void SetSearchMode(string? modeKey)
{
    if (string.IsNullOrWhiteSpace(modeKey)) return;
    SelectedSearchMode = modeKey switch
    {
        "FullTextFts" => GlobalSearchMode.FullTextFts,
        "HybridAi" => GlobalSearchMode.HybridAi,
        _ => GlobalSearchMode.Metadata
    };
}

[RelayCommand]
private void ExitGlobalSearchView()
{
    SelectedSearchMode = GlobalSearchMode.Metadata;
}

[RelayCommand]
private void ToggleBookGroupExpand(GlobalSearchBookGroup? group)
{
    if (group == null) return;
    group.IsExpanded = !group.IsExpanded;
}

[RelayCommand]
private void OpenSearchMatch(GlobalSearchSnippetMatch? match)
{
    if (match == null) return;
    var book = _allBooks.FirstOrDefault(b => b.Id == match.BookId) ?? new BookRecord
    {
        Id = match.BookId,
        Title = match.BookTitle,
        Author = match.BookAuthor,
        FilePath = match.BookFilePath,
        Extension = match.BookExtension,
        CoverPath = match.BookCoverPath,
        CurrentPage = match.LocationIndex
    };

    SelectedBook = book;
    OpenReaderAtLocationRequested?.Invoke(book, match.LocationIndex, match.HighlightTerms);
}

[RelayCommand]
private void OpenRagCitation(RagCitationItem? citation)
{
    if (citation == null) return;
    var book = _allBooks.FirstOrDefault(b => b.Id == citation.BookId) ?? new BookRecord
    {
        Id = citation.BookId,
        Title = citation.BookTitle,
        Author = citation.BookAuthor,
        FilePath = citation.BookFilePath,
        CurrentPage = citation.PageNumber
    };

    SelectedBook = book;
    OpenReaderAtLocationRequested?.Invoke(book, citation.PageNumber, citation.HighlightTerms);
}

[RelayCommand]
private void CloseRagPanel()
{
    _ragCts?.Cancel();
    IsRagPanelVisible = false;
}

[RelayCommand]
private async Task SynthesizeRagAnswerAsync()
{
    if (_lastGlobalSearchResponse == null || _lastGlobalSearchResponse.FlatMatches.Count == 0)
        return;

    _ragCts?.Cancel();
    _ragCts?.Dispose();
    _ragCts = new CancellationTokenSource();
    var ct = _ragCts.Token;

    IsRagPanelVisible = true;
    IsRagSynthesizing = true;
    RagSummaryText = "⏳ Qwen2.5-Coder-1.5B аналізує знайдені сторінки та формує зведену довідку з посиланнями...";
    RagStatusBadgeText = "Виконується локальний синтез...";
    RagVerifiedCitations.Clear();

    try
    {
        var result = await _globalSearchService.SynthesizeRagAnswerAsync(
            _lastGlobalSearchResponse.OriginalQuery,
            _lastGlobalSearchResponse.FlatMatches,
            ct);

        if (ct.IsCancellationRequested) return;

        RagSummaryText = result.SummaryText;
        RagStatusBadgeText = $"Готово за {result.ElapsedMilliseconds} мс • Перевірених цитат: {result.VerifiedCitations.Count}";
        RagVerifiedCitations.Clear();
        foreach (var cit in result.VerifiedCitations)
        {
            RagVerifiedCitations.Add(cit);
        }
    }
    catch (OperationCanceledException)
    {
        RagStatusBadgeText = "Синтез скасовано";
    }
    catch (Exception ex)
    {
        RagSummaryText = $"Помилка генерації довідки: {ex.Message}";
        RagStatusBadgeText = "Помилка";
    }
    finally
    {
        IsRagSynthesizing = false;
    }
}

private void ScheduleDebouncedGlobalSearch(string query, bool immediate = false)
{
    _globalSearchDebounceCts?.Cancel();
    _globalSearchDebounceCts?.Dispose();
    _globalSearchDebounceCts = new CancellationTokenSource();
    var ct = _globalSearchDebounceCts.Token;

    _ = Task.Run(async () =>
    {
        try
        {
            if (!immediate)
            {
                int delayMs = SelectedSearchMode == GlobalSearchMode.HybridAi ? 380 : 160;
                await Task.Delay(delayMs, ct);
            }
            if (ct.IsCancellationRequested) return;
            await ExecuteGlobalSearchInternalAsync(query, ct);
        }
        catch (OperationCanceledException) { }
    }, ct);
}

private GlobalSearchFilterOptions BuildCurrentGlobalSearchFilterOptions()
{
    long? sectionId = SelectedFilterSection != null && SelectedFilterSection.Id > 0 ? SelectedFilterSection.Id : null;
    long? categoryId = SelectedFilterCategory != null && SelectedFilterCategory.Id > 0 ? SelectedFilterCategory.Id : null;
    long? shelfId = SelectedFilterShelf != null && SelectedFilterShelf.Id > 0 ? SelectedFilterShelf.Id : null;
    string? formatExt = !string.IsNullOrWhiteSpace(SelectedFormat) && !SelectedFormat.Equals("ALL", StringComparison.OrdinalIgnoreCase)
        ? SelectedFormat
        : null;

    return new GlobalSearchFilterOptions
    {
        SectionId = sectionId,
        CategoryId = categoryId,
        ShelfId = shelfId,
        FormatExtension = formatExt
    };
}

public async Task ExecuteGlobalSearchInternalAsync(string rawQuery, CancellationToken ct = default)
{
    string trimmedQuery = rawQuery?.Trim() ?? string.Empty;
    if (IsSearchPlaceholder(rawQuery) || trimmedQuery.Length < 2)
    {
        await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            GlobalSearchBookGroups.Clear();
            GlobalSearchFlatMatches.Clear();
            AiExpandedQueryText = string.Empty;
            IsGlobalSearchBusy = false;
            GlobalSearchStatusText = trimmedQuery.Length == 1
                ? "Введіть щонайменше 2 символи для повнотекстового пошуку..."
                : "Введіть пошуковий запит...";
            OnPropertyChanged(nameof(HasZeroGlobalSearchResults));
            OnPropertyChanged(nameof(CanSynthesizeRagAnswer));
        });
        return;
    }

    LocalAiInferenceService.PreemptBackgroundAiForUserTask(4000);

    await Application.Current.Dispatcher.InvokeAsync(() =>
    {
        IsGlobalSearchBusy = true;
        IsRagPanelVisible = false;
        GlobalSearchStatusText = SelectedSearchMode == GlobalSearchMode.HybridAi
            ? "✨ Виконується гібридний ШІ-пошук (розширення запиту UA/EN/PL + FTS5 + переранжування)..."
            : "⚡ Повнотекстовий пошук у BookPagesFts...";
    });

    try
    {
        // Перевіряємо початкову наявність індексу лише один раз за сесію, щоб не сканувати BookPagesFts на кожній літері
        if (!_hasCheckedInitialDeepIndex)
        {
            _hasCheckedInitialDeepIndex = true;
            long existingPagesCount = await _database.GetBookPagesFtsCountAsync();
            if (existingPagesCount == 0 && _allBooks.Count > 0)
            {
                var initialBatch = _allBooks.Take(5).ToList();
                foreach (var b in initialBatch)
                {
                    if (ct.IsCancellationRequested) return;
                    await _deepIndexWorker.IndexSingleBookFastAsync(b.Id, ct);
                }
                _ = RefreshDeepIndexingStateAndStartAsync();
            }
        }

        var filters = BuildCurrentGlobalSearchFilterOptions();
        var booksSnapshot = _allBooks.ToList();
        GlobalSearchResponse response;

        if (SelectedSearchMode == GlobalSearchMode.HybridAi)
        {
            // Спочатку показуємо миттєвий FTS5-результат (< 50 мс), поки Qwen2.5-Coder-1.5B розширює та переранжовує
            var fastPreview = await _globalSearchService.SearchFtsAsync(rawQuery, booksSnapshot, filters, ct);
            if (!ct.IsCancellationRequested && fastPreview.TotalMatchesCount > 0)
            {
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    ApplyGlobalSearchResponseToUi(fastPreview, isPreliminaryBeforeAiRerank: true);
                });
            }

            response = await _globalSearchService.SearchHybridAiAsync(
                rawQuery,
                booksSnapshot,
                filters,
                ct);
        }
        else
        {
            response = await _globalSearchService.SearchFtsAsync(rawQuery, booksSnapshot, filters, ct);
        }

        if (ct.IsCancellationRequested) return;

        await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            ApplyGlobalSearchResponseToUi(response, isPreliminaryBeforeAiRerank: false);
        });
    }
    catch (OperationCanceledException)
    {
        // Debounced or superseded
    }
    catch (Exception ex)
    {
        await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            GlobalSearchStatusText = $"Помилка пошуку: {ex.Message}";
        });
    }
    finally
    {
        await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            IsGlobalSearchBusy = false;
            OnPropertyChanged(nameof(HasZeroGlobalSearchResults));
            OnPropertyChanged(nameof(CanSynthesizeRagAnswer));
        });
    }
}

private void ApplyGlobalSearchResponseToUi(GlobalSearchResponse response, bool isPreliminaryBeforeAiRerank)
{
    _lastGlobalSearchResponse = response;
    GlobalSearchBookGroups.Clear();
    foreach (var grp in response.BookGroups)
    {
        GlobalSearchBookGroups.Add(grp);
    }

    GlobalSearchFlatMatches.Clear();
    foreach (var m in response.FlatMatches)
    {
        GlobalSearchFlatMatches.Add(m);
    }

    AiExpandedQueryText = response.AiExpandedTermsDisplay ?? string.Empty;

    string modeLabel = SelectedSearchMode == GlobalSearchMode.HybridAi
        ? (isPreliminaryBeforeAiRerank ? "FTS5 (ШІ аналізує релевантність...)" : "Гібридний ШІ-пошук")
        : "Класичний FTS5";

    GlobalSearchStatusText =
        $"Знайдено {response.TotalMatchesCount} збігів у {response.MatchedBooksCount} книгах за {response.ElapsedMilliseconds} мс ({modeLabel})";

    StatusMessage = GlobalSearchStatusText;
    OnPropertyChanged(nameof(HasZeroGlobalSearchResults));
    OnPropertyChanged(nameof(CanSynthesizeRagAnswer));
}

public void Dispose()
{
    if (_disposed) return;
    _disposed = true;

    BookRecord.SelectionStateChanged -= OnBookSelectionStateChanged;
    _deepIndexWorker.IndexingProgressChanged -= OnDeepIndexWorkerProgressChanged;
    _globalSearchDebounceCts?.Cancel();
    _globalSearchDebounceCts?.Dispose();
    _ragCts?.Cancel();
    _ragCts?.Dispose();
    _scanCts?.Cancel();
    _scanCts?.Dispose();
    _deepIndexWorker.Dispose();
    _scanner.Dispose();
    _aiService.Dispose();
}

}

