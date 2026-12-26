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
