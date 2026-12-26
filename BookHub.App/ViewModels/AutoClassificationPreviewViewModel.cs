using System.Collections.ObjectModel;
using System.Windows;
using BookHub.Core.Ai;
using BookHub.Core.Data;
using BookHub.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BookHub.App.ViewModels;

public partial class AutoClassificationPreviewViewModel : ObservableObject
{
    private readonly LibraryDatabase _database;
    private readonly List<BookRecord> _sourceBooks;
    private List<TaxonomyLearningRule> _existingRules = [];

    public List<BookClassificationProposal> AllProposals { get; private set; } = [];
    public List<TaxonomyLearningRule> SessionLearnedRules { get; } = [];

    public ObservableCollection<StagingTreeNode> TreeRoots { get; } = [];
    public ObservableCollection<BookClassificationProposal> DisplayedBooks { get; } = [];
    public ObservableCollection<string> AvailableRoutes { get; } = [];

    [ObservableProperty]
    private StagingTreeNode? _selectedNode;

    [ObservableProperty]
    private string _activeFilterTab = "AllTree"; // "AllTree" | "High" | "NeedsReview" | "Unassigned"

    [ObservableProperty]
    private string _bookSearchQuery = string.Empty;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private bool _isAiRefining;

    private CancellationTokenSource? _aiRefinementCts;

    [ObservableProperty]
    private string _statusMessage = "Готово до аналізу структури бібліотеки.";

    [ObservableProperty]
    private double _progressPercent;

    [ObservableProperty]
    private AutoClassificationApplyMode _selectedApplyMode = AutoClassificationApplyMode.StructureAndHighConfidence;

    [ObservableProperty]
    private bool _preferUserExistingStructure = true;

    [ObservableProperty]
    private bool _keepAlreadyAssignedBooksInPlace = true;

    private List<LibrarySection> _existingHierarchy = [];
    private bool _suppressStrategyReanalysis;

    public bool IsPreferAiStandardStructure
    {
        get => !PreferUserExistingStructure;
        set
        {
            if (value && PreferUserExistingStructure)
            {
                PreferUserExistingStructure = false;
            }
        }
    }

    public int ConflictBooksCount => AllProposals.Count(p => p.HasUserVsAiConflict);
    public bool HasAnyUserVsAiConflicts => ConflictBooksCount > 0;

    public string SelectedConflictUserRoute =>
        DisplayedBooks.FirstOrDefault(b => b.HasUserVsAiConflict)?.ExistingUserRoute
        ?? AllProposals.FirstOrDefault(b => b.HasUserVsAiConflict)?.ExistingUserRoute
        ?? "—";

    public string SelectedConflictAiRoute =>
        DisplayedBooks.FirstOrDefault(b => b.HasUserVsAiConflict)?.AiSuggestedRoute
        ?? AllProposals.FirstOrDefault(b => b.HasUserVsAiConflict)?.AiSuggestedRoute
        ?? "—";

    public bool HasSelectedConflict =>
        DisplayedBooks.Any(b => b.HasUserVsAiConflict) || AllProposals.Any(b => b.HasUserVsAiConflict);

    // Поля для операцій правої панелі (Перейменування / Об'єднання / Розділення / Створення / Переміщення книг)
    [ObservableProperty]
    private string _renameInput = string.Empty;

    [ObservableProperty]
    private string _mergeTargetNameInput = string.Empty;

    [ObservableProperty]
    private string _splitShelvesInput = string.Empty;

    [ObservableProperty]
    private string _newManualSectionInput = string.Empty;

    [ObservableProperty]
    private string _newManualCategoryInput = string.Empty;

    [ObservableProperty]
    private string _newManualShelfInput = string.Empty;

    [ObservableProperty]
    private string _selectedTargetRouteForBooks = string.Empty;

    // Лічильники для вкладок
    public int TotalBooksCount => AllProposals.Count;
    public int HighConfidenceCount => AllProposals.Count(p => p.Tier == ConfidenceTier.High);
    public int NeedsReviewCount => AllProposals.Count(p => p.Tier == ConfidenceTier.NeedsReview);
    public int UnassignedCount => AllProposals.Count(p => p.Tier == ConfidenceTier.Unassigned);
    public int SelectedBooksInCenterCount => DisplayedBooks.Count(p => p.IsSelected);

    public string SelectedNodeHeader => SelectedNode != null
        ? $"{SelectedNode.FullRoutePath} ({SelectedNode.BooksCount} книг)"
        : "Усі пропозиції класифікації";

    public bool IsTabAllTree
    {
        get => string.Equals(ActiveFilterTab, "AllTree", StringComparison.OrdinalIgnoreCase);
        set { if (value) ActiveFilterTab = "AllTree"; }
    }

    public bool IsTabHigh
    {
        get => string.Equals(ActiveFilterTab, "High", StringComparison.OrdinalIgnoreCase);
        set { if (value) ActiveFilterTab = "High"; }
    }

    public bool IsTabNeedsReview
    {
        get => string.Equals(ActiveFilterTab, "NeedsReview", StringComparison.OrdinalIgnoreCase);
        set { if (value) ActiveFilterTab = "NeedsReview"; }
    }

    public bool IsTabUnassigned
    {
        get => string.Equals(ActiveFilterTab, "Unassigned", StringComparison.OrdinalIgnoreCase);
        set { if (value) ActiveFilterTab = "Unassigned"; }
    }

    public bool IsApplyModeStructureOnly
    {
        get => SelectedApplyMode == AutoClassificationApplyMode.StructureOnly;
        set { if (value) SelectedApplyMode = AutoClassificationApplyMode.StructureOnly; }
    }

    public bool IsApplyModeHighConfidence
    {
        get => SelectedApplyMode == AutoClassificationApplyMode.StructureAndHighConfidence;
        set { if (value) SelectedApplyMode = AutoClassificationApplyMode.StructureAndHighConfidence; }
    }

    public bool IsApplyModeAllBooks
    {
        get => SelectedApplyMode == AutoClassificationApplyMode.StructureAndAllBooks;
        set { if (value) SelectedApplyMode = AutoClassificationApplyMode.StructureAndAllBooks; }
    }

    public bool WasApplied { get; private set; }
    public event Action? RequestClose;

    public AutoClassificationPreviewViewModel(LibraryDatabase database, IEnumerable<BookRecord> booksToClassify)
    {
        _database = database;
        _sourceBooks = booksToClassify.ToList();
    }

    partial void OnSelectedNodeChanged(StagingTreeNode? value)
    {
        if (value != null)
        {
            RenameInput = value.Name;
            MergeTargetNameInput = value.Name;

            if (value.Level == StagingNodeLevel.Section)
            {
                NewManualSectionInput = value.Name;
                NewManualCategoryInput = string.Empty;
                NewManualShelfInput = string.Empty;
            }
            else if (value.Level == StagingNodeLevel.Category)
            {
                NewManualSectionInput = value.SectionName;
                NewManualCategoryInput = value.Name;
                NewManualShelfInput = string.Empty;
            }
            else if (value.Level == StagingNodeLevel.Shelf)
            {
                NewManualSectionInput = value.SectionName;
                NewManualCategoryInput = value.CategoryName ?? string.Empty;
                NewManualShelfInput = value.Name;
            }
        }

        OnPropertyChanged(nameof(SelectedNodeHeader));
        RefreshDisplayedBooks();
    }

    partial void OnActiveFilterTabChanged(string value)
    {
        OnPropertyChanged(nameof(IsTabAllTree));
        OnPropertyChanged(nameof(IsTabHigh));
        OnPropertyChanged(nameof(IsTabNeedsReview));
        OnPropertyChanged(nameof(IsTabUnassigned));
        RefreshDisplayedBooks();
    }

    partial void OnBookSearchQueryChanged(string value)
    {
        RefreshDisplayedBooks();
    }

    partial void OnSelectedApplyModeChanged(AutoClassificationApplyMode value)
    {
        OnPropertyChanged(nameof(IsApplyModeStructureOnly));
        OnPropertyChanged(nameof(IsApplyModeHighConfidence));
        OnPropertyChanged(nameof(IsApplyModeAllBooks));
    }

    partial void OnPreferUserExistingStructureChanged(bool value)
    {
        OnPropertyChanged(nameof(IsPreferAiStandardStructure));
        if (!_suppressStrategyReanalysis && AllProposals.Count > 0)
        {
            _ = RunAnalysisAsync(useLocalAi: false);
        }
    }

    partial void OnKeepAlreadyAssignedBooksInPlaceChanged(bool value)
    {
        if (!_suppressStrategyReanalysis && AllProposals.Count > 0)
        {
            _ = RunAnalysisAsync(useLocalAi: false);
        }
    }

    [RelayCommand]
    private void UseUserBranchForConflict()
    {
        var targets = DisplayedBooks.Where(b => b.HasUserVsAiConflict).ToList();
        if (targets.Count == 0)
            targets = AllProposals.Where(b => b.HasUserVsAiConflict).ToList();
        if (targets.Count == 0) return;

        int updated = 0;
        foreach (var p in targets)
        {
            if (!string.IsNullOrWhiteSpace(p.ExistingUserSection))
            {
                string? oldAiShelf = p.AiSuggestedShelf ?? p.AiSuggestedCategory;
                p.Section = p.ExistingUserSection;
                p.Category = p.ExistingUserCategory;
                p.Shelf = p.ExistingUserShelf;
                p.IsManuallyConfirmed = true;
                p.Reason = $"Обрано Вашу існуючу гілку: {p.ExistingUserRoute}";
                updated++;

                if (!string.IsNullOrWhiteSpace(oldAiShelf))
                {
                    RecordAliasRule(oldAiShelf.ToLowerInvariant(), p.ExistingUserSection, p.ExistingUserCategory, p.ExistingUserShelf);
                }
            }
        }

        RebuildStagingTreeAndRoutes();
        StatusMessage = $"Застосовано Вашу існуючу структуру для {updated} книг (рішення запам'ятовано у Персональній таксономії).";
    }

    [RelayCommand]
    private void UseAiBranchForConflict()
    {
        var targets = DisplayedBooks.Where(b => b.HasUserVsAiConflict).ToList();
        if (targets.Count == 0)
            targets = AllProposals.Where(b => b.HasUserVsAiConflict).ToList();
        if (targets.Count == 0) return;

        int updated = 0;
        foreach (var p in targets)
        {
            if (!string.IsNullOrWhiteSpace(p.AiSuggestedSection))
            {
                string? oldUserShelf = p.ExistingUserShelf ?? p.ExistingUserCategory;
                p.Section = p.AiSuggestedSection;
                p.Category = p.AiSuggestedCategory;
                p.Shelf = p.AiSuggestedShelf;
                p.IsManuallyConfirmed = true;
                p.Reason = $"Обрано лаконічну гілку ШІ: {p.AiSuggestedRoute}";
                updated++;

                if (!string.IsNullOrWhiteSpace(oldUserShelf))
                {
                    RecordAliasRule(oldUserShelf.ToLowerInvariant(), p.AiSuggestedSection, p.AiSuggestedCategory, p.AiSuggestedShelf);
                }
            }
        }

        RebuildStagingTreeAndRoutes();
        StatusMessage = $"Застосовано стандарт ШІ для {updated} книг (рішення запам'ятовано у Персональній таксономії).";
    }

    public async Task RunAnalysisAsync(bool useLocalAi = false, CancellationToken ct = default)
    {
        if (IsBusy) return;
        IsBusy = true;
        ProgressPercent = 20;
        StatusMessage = "Миттєвий аналіз профілів, папок та правил персональної таксономії...";

        try
        {
            _existingRules = await _database.GetTaxonomyLearningRulesAsync();
            _existingHierarchy = await _database.GetSectionsHierarchyAsync();

            bool preferUser = PreferUserExistingStructure;
            bool keepAssigned = KeepAlreadyAssignedBooksInPlace;

            var proposals = await Task.Run(() =>
                BookAutoClassifierService.Shared.ClassifyBooksFast(
                    _sourceBooks,
                    _existingRules,
                    _existingHierarchy,
                    preferUserExistingStructure: preferUser,
                    keepAlreadyAssignedBooksInPlace: keepAssigned,
                    ct: ct), ct);

            LoadProposalsIntoStaging(proposals);
            ProgressPercent = 100;
            string conflictNote = ConflictBooksCount > 0 ? $" • ⚖ Альтернатив зі структурою: {ConflictBooksCount}" : "";
            StatusMessage = $"Готово: {TotalBooksCount} книг (✅ Висока впевненість: {HighConfidenceCount} • ⚠ Перевірка: {NeedsReviewCount} • 📥 Нерозподілені: {UnassignedCount}{conflictNote}).";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Аналіз скасовано користувачем.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Помилка класифікації: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }

        if (useLocalAi && (UnassignedCount > 0 || NeedsReviewCount > 0))
        {
            await RunAiRefinementAsync();
        }
    }

    [RelayCommand]
    private async Task RunAiRefinementAsync()
    {
        if (IsAiRefining || IsBusy) return;

        int candidatesCount = AllProposals.Count(p => p.Confidence < 0.75);
        if (candidatesCount == 0)
        {
            StatusMessage = "Усі книги вже класифіковані з високою впевненістю (≥ 0.75). Додатковий прохід ШІ не потрібен.";
            return;
        }

        if (!LocalAiInferenceService.Shared.GetStatus().IsModelPresent)
        {
            StatusMessage = "Локальна модель Qwen2.5-Coder-1.5B не знайдена в папці model/.";
            return;
        }

        IsAiRefining = true;
        _aiRefinementCts?.Cancel();
        _aiRefinementCts = new CancellationTokenSource();
        var token = _aiRefinementCts.Token;

        try
        {
            _existingRules = await _database.GetTaxonomyLearningRulesAsync();
            var existingHierarchy = await _database.GetSectionsHierarchyAsync();

            var progress = new Progress<(int Current, int Total, string StatusText)>(rep =>
            {
                ProgressPercent = rep.Total > 0 ? Math.Round(rep.Current * 100.0 / rep.Total, 1) : 50;
                StatusMessage = rep.StatusText;
            });

            int refined = await Task.Run(() =>
                BookAutoClassifierService.Shared.RefineAmbiguousProposalsWithAiAsync(
                    _sourceBooks,
                    AllProposals,
                    _existingRules,
                    existingHierarchy,
                    onProposalUpdated: _ =>
                    {
                        Application.Current?.Dispatcher?.BeginInvoke(() =>
                        {
                            RebuildStagingTreeAndRoutes();
                        });
                    },
                    progress: progress,
                    ct: token), token);

            RebuildStagingTreeAndRoutes();
            ProgressPercent = 100;
            StatusMessage = $"ШІ-докласифікацію завершено (уточнено: {refined}). Усього: ✅ {HighConfidenceCount} • ⚠ {NeedsReviewCount} • 📥 {UnassignedCount}.";
        }
        catch (OperationCanceledException)
        {
            ProgressPercent = 100;
            StatusMessage = $"ШІ-докласифікацію зупинено. Поточний стан: ✅ {HighConfidenceCount} • ⚠ {NeedsReviewCount} • 📥 {UnassignedCount}.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Помилка ШІ-докласифікації: {ex.Message}";
        }
        finally
        {
            IsAiRefining = false;
        }
    }

    [RelayCommand]
    private void StopAiRefinement()
    {
        try
        {
            _aiRefinementCts?.Cancel();
        }
        catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Debug(logEx, "AutoClassificationPreviewViewModel fallback."); }
    }

    public void LoadProposalsIntoStaging(IEnumerable<BookClassificationProposal> proposals)
    {
        AllProposals = proposals.ToList();
        foreach (var p in AllProposals)
        {
            p.PropertyChanged -= OnProposalPropertyChanged;
            p.PropertyChanged += OnProposalPropertyChanged;
        }

        RebuildStagingTreeAndRoutes();
    }

    private void OnProposalPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BookClassificationProposal.IsSelected))
        {
            OnPropertyChanged(nameof(SelectedBooksInCenterCount));
        }
    }

    public void RebuildStagingTreeAndRoutes(string? preferSelectName = null)
    {
        string? prevNodeName = preferSelectName ?? SelectedNode?.Name;
        StagingNodeLevel? prevLevel = SelectedNode?.Level;

        var builtRoots = BookAutoClassifierService.Shared.BuildStagingTree(AllProposals);
        TreeRoots.Clear();
        foreach (var r in builtRoots)
        {
            TreeRoots.Add(r);
        }

        AvailableRoutes.Clear();
        foreach (var sec in TreeRoots.Where(r => r.Level == StagingNodeLevel.Section))
        {
            AvailableRoutes.Add(sec.Name);
            foreach (var cat in sec.Children)
            {
                AvailableRoutes.Add($"{sec.Name} / {cat.Name}");
                foreach (var sh in cat.Children)
                {
                    AvailableRoutes.Add($"{sec.Name} / {cat.Name} / {sh.Name}");
                }
            }
        }
        if (AvailableRoutes.Count > 0 && string.IsNullOrWhiteSpace(SelectedTargetRouteForBooks))
        {
            SelectedTargetRouteForBooks = AvailableRoutes[0];
        }

        StagingTreeNode? restored = FindNodeRecursive(TreeRoots, prevNodeName, prevLevel) ?? TreeRoots.FirstOrDefault();
        if (restored != null)
        {
            restored.IsSelected = true;
            SelectedNode = restored;
        }
        else
        {
            RefreshDisplayedBooks();
        }

        NotifyCountersChanged();
    }

    private static StagingTreeNode? FindNodeRecursive(IEnumerable<StagingTreeNode> nodes, string? name, StagingNodeLevel? level)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        foreach (var n in nodes)
        {
            if (string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase) &&
                (!level.HasValue || n.Level == level.Value))
            {
                return n;
            }
            var childMatch = FindNodeRecursive(n.Children, name, level);
            if (childMatch != null) return childMatch;
        }
        return null;
    }

    public void RefreshDisplayedBooks()
    {
        IEnumerable<BookClassificationProposal> query = AllProposals;

        if (ActiveFilterTab == "High")
        {
            query = query.Where(p => p.Tier == ConfidenceTier.High);
        }
        else if (ActiveFilterTab == "NeedsReview")
        {
            query = query.Where(p => p.Tier == ConfidenceTier.NeedsReview);
        }
        else if (ActiveFilterTab == "Unassigned")
        {
            query = query.Where(p => p.Tier == ConfidenceTier.Unassigned);
        }
        else if (SelectedNode != null)
        {
            // У вкладці "AllTree" фільтруємо за обраним вузлом дерева
            if (SelectedNode.Level == StagingNodeLevel.RootUnassigned)
            {
                query = query.Where(p => p.Tier == ConfidenceTier.Unassigned);
            }
            else if (SelectedNode.Level == StagingNodeLevel.Section)
            {
                query = query.Where(p => p.Tier != ConfidenceTier.Unassigned &&
                                         string.Equals(p.Section, SelectedNode.Name, StringComparison.OrdinalIgnoreCase));
            }
            else if (SelectedNode.Level == StagingNodeLevel.Category)
            {
                query = query.Where(p => p.Tier != ConfidenceTier.Unassigned &&
                                         string.Equals(p.Section, SelectedNode.SectionName, StringComparison.OrdinalIgnoreCase) &&
                                         string.Equals(p.Category, SelectedNode.Name, StringComparison.OrdinalIgnoreCase));
            }
            else if (SelectedNode.Level == StagingNodeLevel.Shelf)
            {
                query = query.Where(p => p.Tier != ConfidenceTier.Unassigned &&
                                         string.Equals(p.Section, SelectedNode.SectionName, StringComparison.OrdinalIgnoreCase) &&
                                         string.Equals(p.Category, SelectedNode.CategoryName, StringComparison.OrdinalIgnoreCase) &&
                                         string.Equals(p.Shelf, SelectedNode.Name, StringComparison.OrdinalIgnoreCase));
            }
        }

        if (!string.IsNullOrWhiteSpace(BookSearchQuery))
        {
            string q = BookSearchQuery.Trim();
            query = query.Where(p =>
                p.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                p.Author.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                p.RouteDisplay.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                p.Reason.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        DisplayedBooks.Clear();
        foreach (var item in query.OrderByDescending(p => p.IsNeedsReview).ThenByDescending(p => p.Confidence).ThenBy(p => p.Title))
        {
            DisplayedBooks.Add(item);
        }

        OnPropertyChanged(nameof(SelectedBooksInCenterCount));
        OnPropertyChanged(nameof(SelectedConflictUserRoute));
        OnPropertyChanged(nameof(SelectedConflictAiRoute));
        OnPropertyChanged(nameof(HasSelectedConflict));
    }

    private void NotifyCountersChanged()
    {
        OnPropertyChanged(nameof(TotalBooksCount));
        OnPropertyChanged(nameof(HighConfidenceCount));
        OnPropertyChanged(nameof(NeedsReviewCount));
        OnPropertyChanged(nameof(UnassignedCount));
        OnPropertyChanged(nameof(SelectedBooksInCenterCount));
        OnPropertyChanged(nameof(SelectedNodeHeader));
        OnPropertyChanged(nameof(ConflictBooksCount));
        OnPropertyChanged(nameof(HasAnyUserVsAiConflicts));
        OnPropertyChanged(nameof(SelectedConflictUserRoute));
        OnPropertyChanged(nameof(SelectedConflictAiRoute));
        OnPropertyChanged(nameof(HasSelectedConflict));
    }

    // -------------------------------------------------------------------------
    // Команди виділення книг у центральній панелі
    // -------------------------------------------------------------------------

    [RelayCommand]
    private void SelectAllDisplayedBooks()
    {
        foreach (var b in DisplayedBooks) b.IsSelected = true;
        OnPropertyChanged(nameof(SelectedBooksInCenterCount));
    }

    [RelayCommand]
    private void UnselectAllDisplayedBooks()
    {
        foreach (var b in DisplayedBooks) b.IsSelected = false;
        OnPropertyChanged(nameof(SelectedBooksInCenterCount));
    }

    [RelayCommand]
    private void ConfirmSingleProposal(BookClassificationProposal? proposal)
    {
        if (proposal == null) return;
        proposal.IsManuallyConfirmed = true;
        RecordKeywordLearningFromBook(proposal);
        RebuildStagingTreeAndRoutes();
        StatusMessage = $"Підтверджено класифікацію книги «{proposal.Title}» ➔ {proposal.RouteDisplay}.";
    }

    // -------------------------------------------------------------------------
    // ОПЕРАЦІЇ НАД ДЕРЕВОМ (Права панель)
    // -------------------------------------------------------------------------

    /// <summary>
    /// 1. Перейменування обраного вузла (напр. "Програмування" -> "Розробка ПЗ").
    /// </summary>
    [RelayCommand]
    public void RenameSelectedNode()
    {
        if (SelectedNode == null || SelectedNode.Level == StagingNodeLevel.RootUnassigned)
        {
            StatusMessage = "Оберіть розділ, категорію або полицю в дереві для перейменування.";
            return;
        }

        string newName = (RenameInput ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(newName) || string.Equals(newName, SelectedNode.Name, StringComparison.Ordinal))
            return;

        string oldName = SelectedNode.Name;
        var level = SelectedNode.Level;
        string secName = SelectedNode.SectionName;
        string? catName = SelectedNode.CategoryName;

        int updated = 0;
        foreach (var p in AllProposals.Where(x => x.Tier != ConfidenceTier.Unassigned))
        {
            if (level == StagingNodeLevel.Section && string.Equals(p.Section, oldName, StringComparison.OrdinalIgnoreCase))
            {
                p.Section = newName;
                updated++;
            }
            else if (level == StagingNodeLevel.Category &&
                     string.Equals(p.Section, secName, StringComparison.OrdinalIgnoreCase) &&
                     string.Equals(p.Category, oldName, StringComparison.OrdinalIgnoreCase))
            {
                p.Category = newName;
                updated++;
            }
            else if (level == StagingNodeLevel.Shelf &&
                     string.Equals(p.Section, secName, StringComparison.OrdinalIgnoreCase) &&
                     string.Equals(p.Category, catName, StringComparison.OrdinalIgnoreCase) &&
                     string.Equals(p.Shelf, oldName, StringComparison.OrdinalIgnoreCase))
            {
                p.Shelf = newName;
                updated++;
            }
        }

        // Запам'ятовуємо перейменування в персональній таксономії
        RecordAliasRule(
            oldName,
            level == StagingNodeLevel.Section ? newName : secName,
            level == StagingNodeLevel.Category ? newName : catName,
            level == StagingNodeLevel.Shelf ? newName : null);

        RebuildStagingTreeAndRoutes(preferSelectName: newName);
        StatusMessage = $"Перейменовано «{oldName}» ➔ «{newName}» ({updated} книг оновлено, правило збережено).";
    }

    /// <summary>
    /// 2. Об'єднання вузлів (напр. "Windows", "Microsoft Windows", "Windows OS" -> "Windows").
    /// Може приймати перелік назв через кому у MergeTargetNameInput або об'єднувати схожі гілки.
    /// </summary>
    [RelayCommand]
    public void MergeNodesIntoTarget()
    {
        if (SelectedNode == null || SelectedNode.Level == StagingNodeLevel.RootUnassigned)
        {
            StatusMessage = "Оберіть вузол, у який потрібно об'єднати дублюючі гілки.";
            return;
        }

        string targetName = (MergeTargetNameInput ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(targetName))
            targetName = SelectedNode.Name;

        // Якщо користувач ввів кілька синонімів через кому або крапку з комою: "Windows, Microsoft Windows, Windows OS"
        // тоді перша назва стає цільовою, а решта об'єднуються в неї.
        var parts = targetName.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string canonicalTarget = parts.Length > 0 ? parts[0] : SelectedNode.Name;
        var sourceNamesToMerge = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { SelectedNode.Name };
        foreach (var part in parts.Skip(1))
        {
            sourceNamesToMerge.Add(part);
        }

        // Також автоматично підхоплюємо однорівневі вузли, які містять canonicalTarget як підрядок (наприклад "Windows" -> "Microsoft Windows", "Windows OS")
        if (parts.Length <= 1)
        {
            if (SelectedNode.Level == StagingNodeLevel.Category && SelectedNode.Parent != null)
            {
                foreach (var sibling in SelectedNode.Parent.Children)
                {
                    if (sibling.Name.Contains(canonicalTarget, StringComparison.OrdinalIgnoreCase) ||
                        canonicalTarget.Contains(sibling.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        sourceNamesToMerge.Add(sibling.Name);
                    }
                }
            }
            else if (SelectedNode.Level == StagingNodeLevel.Shelf && SelectedNode.Parent != null)
            {
                foreach (var sibling in SelectedNode.Parent.Children)
                {
                    if (sibling.Name.Contains(canonicalTarget, StringComparison.OrdinalIgnoreCase) ||
                        canonicalTarget.Contains(sibling.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        sourceNamesToMerge.Add(sibling.Name);
                    }
                }
            }
            else if (SelectedNode.Level == StagingNodeLevel.Section)
            {
                foreach (var sibling in TreeRoots.Where(r => r.Level == StagingNodeLevel.Section))
                {
                    if (sibling.Name.Contains(canonicalTarget, StringComparison.OrdinalIgnoreCase) ||
                        canonicalTarget.Contains(sibling.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        sourceNamesToMerge.Add(sibling.Name);
                    }
                }
            }
        }

        MergeExplicitNodeNames(SelectedNode.Level, SelectedNode.SectionName, SelectedNode.CategoryName, sourceNamesToMerge, canonicalTarget);
    }

    public int MergeExplicitNodeNames(
        StagingNodeLevel level,
        string sectionName,
        string? categoryName,
        IEnumerable<string> sourceNames,
        string targetName)
    {
        var sourceSet = new HashSet<string>(sourceNames.Where(s => !string.IsNullOrWhiteSpace(s)), StringComparer.OrdinalIgnoreCase);
        int mergedBooks = 0;

        foreach (var p in AllProposals.Where(x => x.Tier != ConfidenceTier.Unassigned))
        {
            if (level == StagingNodeLevel.Section && p.Section != null && sourceSet.Contains(p.Section))
            {
                p.Section = targetName;
                mergedBooks++;
            }
            else if (level == StagingNodeLevel.Category &&
                     string.Equals(p.Section, sectionName, StringComparison.OrdinalIgnoreCase) &&
                     p.Category != null && sourceSet.Contains(p.Category))
            {
                p.Category = targetName;
                mergedBooks++;
            }
            else if (level == StagingNodeLevel.Shelf &&
                     string.Equals(p.Section, sectionName, StringComparison.OrdinalIgnoreCase) &&
                     string.Equals(p.Category, categoryName, StringComparison.OrdinalIgnoreCase) &&
                     p.Shelf != null && sourceSet.Contains(p.Shelf))
            {
                p.Shelf = targetName;
                mergedBooks++;
            }
        }

        foreach (var src in sourceSet)
        {
            if (!string.Equals(src, targetName, StringComparison.OrdinalIgnoreCase))
            {
                RecordAliasRule(
                    src,
                    level == StagingNodeLevel.Section ? targetName : sectionName,
                    level == StagingNodeLevel.Category ? targetName : categoryName,
                    level == StagingNodeLevel.Shelf ? targetName : null);
            }
        }

        RebuildStagingTreeAndRoutes(preferSelectName: targetName);
        StatusMessage = $"Об'єднано [{string.Join(", ", sourceSet)}] ➔ «{targetName}» ({mergedBooks} книг).";
        return mergedBooks;
    }

    /// <summary>
    /// 3. Розділення категорії на окремі полиці (напр. "Математика" -> "Лінійна алгебра, Матаналіз, Статистика").
    /// </summary>
    [RelayCommand]
    public void SplitSelectedCategoryIntoShelves()
    {
        if (SelectedNode == null || (SelectedNode.Level != StagingNodeLevel.Category && SelectedNode.Level != StagingNodeLevel.Section))
        {
            StatusMessage = "Оберіть категорію (наприклад, «Математика») для розділення на полиці.";
            return;
        }

        var shelfNames = (SplitShelvesInput ?? string.Empty)
            .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        string secName = SelectedNode.SectionName;
        string catName = SelectedNode.Level == StagingNodeLevel.Category ? SelectedNode.Name : "Загальне";

        var targetBooks = AllProposals.Where(p =>
            p.Tier != ConfidenceTier.Unassigned &&
            string.Equals(p.Section, secName, StringComparison.OrdinalIgnoreCase) &&
            (SelectedNode.Level == StagingNodeLevel.Section || string.Equals(p.Category, catName, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        if (shelfNames.Count == 0)
        {
            // Якщо користувач не ввів полиці вручну — пропонуємо автоматичний поділ за найчастішими словами у назвах книг
            var autoTokens = targetBooks
                .Select(b => BookAutoClassifierService.Shared.ExtractPrimaryKeywordToken(b.Title))
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .GroupBy(t => t!, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g => g.Count())
                .Take(4)
                .Select(g => char.ToUpperInvariant(g.Key[0]) + g.Key.Substring(1))
                .ToList();

            shelfNames.AddRange(autoTokens);
        }

        if (shelfNames.Count == 0)
        {
            StatusMessage = "Введіть назви полиць через кому (напр.: Лінійна алгебра, Матаналіз, Статистика).";
            return;
        }

        int distributed = 0;
        foreach (var p in targetBooks)
        {
            string? matchedShelf = shelfNames.FirstOrDefault(sh =>
                p.Title.Contains(sh, StringComparison.OrdinalIgnoreCase) ||
                p.Reason.Contains(sh, StringComparison.OrdinalIgnoreCase));

            if (matchedShelf != null)
            {
                p.Category = catName;
                p.Shelf = matchedShelf;
                distributed++;
            }
            else if (string.IsNullOrWhiteSpace(p.Shelf))
            {
                p.Category = catName;
                p.Shelf = shelfNames[0];
            }
        }

        RebuildStagingTreeAndRoutes(preferSelectName: catName);
        StatusMessage = $"Категорію «{catName}» розділено на полиці: {string.Join(", ", shelfNames)} ({distributed} книг розподілено за збігом).";
    }

    /// <summary>
    /// 4. Ручне створення нового розділу/категорії/полиці у проєкті дерева.
    /// </summary>
    [RelayCommand]
    public void CreateManualBranch()
    {
        string sec = (NewManualSectionInput ?? string.Empty).Trim();
        string? cat = string.IsNullOrWhiteSpace(NewManualCategoryInput) ? null : NewManualCategoryInput.Trim();
        string? sh = string.IsNullOrWhiteSpace(NewManualShelfInput) ? null : NewManualShelfInput.Trim();

        if (string.IsNullOrWhiteSpace(sec))
        {
            StatusMessage = "Вкажіть назву розділу для створення нової гілки.";
            return;
        }

        string route = cat == null ? sec : (sh == null ? $"{sec} / {cat}" : $"{sec} / {cat} / {sh}");
        if (!AvailableRoutes.Contains(route, StringComparer.OrdinalIgnoreCase))
        {
            AvailableRoutes.Insert(0, route);
        }
        SelectedTargetRouteForBooks = route;

        // Додаємо вузол у TreeRoots, якщо його ще немає
        var secNode = TreeRoots.FirstOrDefault(r => r.Level == StagingNodeLevel.Section && string.Equals(r.Name, sec, StringComparison.OrdinalIgnoreCase));
        if (secNode == null)
        {
            secNode = new StagingTreeNode { Level = StagingNodeLevel.Section, Name = sec };
            int insertIdx = Math.Max(0, TreeRoots.Count - 1);
            TreeRoots.Insert(insertIdx, secNode);
        }

        if (!string.IsNullOrWhiteSpace(cat))
        {
            var catNode = secNode.Children.FirstOrDefault(c => string.Equals(c.Name, cat, StringComparison.OrdinalIgnoreCase));
            if (catNode == null)
            {
                catNode = new StagingTreeNode { Level = StagingNodeLevel.Category, Name = cat, Parent = secNode };
                secNode.Children.Add(catNode);
            }

            if (!string.IsNullOrWhiteSpace(sh))
            {
                var shNode = catNode.Children.FirstOrDefault(s => string.Equals(s.Name, sh, StringComparison.OrdinalIgnoreCase));
                if (shNode == null)
                {
                    shNode = new StagingTreeNode { Level = StagingNodeLevel.Shelf, Name = sh, Parent = catNode };
                    catNode.Children.Add(shNode);
                }
                SelectedNode = shNode;
            }
            else
            {
                SelectedNode = catNode;
            }
        }
        else
        {
            SelectedNode = secNode;
        }

        StatusMessage = $"Створено гілку «{route}». Тепер до неї можна переміщувати книги.";
    }

    /// <summary>
    /// 5. Видалення обраного вузла з проєкту структури (книги безпечно переходять у "Нерозподілені").
    /// </summary>
    [RelayCommand]
    public void DeleteSelectedNodeToUnassigned()
    {
        if (SelectedNode == null || SelectedNode.Level == StagingNodeLevel.RootUnassigned)
            return;

        string nodeName = SelectedNode.Name;
        var level = SelectedNode.Level;
        string secName = SelectedNode.SectionName;
        string? catName = SelectedNode.CategoryName;

        int movedCount = 0;
        foreach (var p in AllProposals.Where(x => x.Tier != ConfidenceTier.Unassigned))
        {
            bool match =
                (level == StagingNodeLevel.Section && string.Equals(p.Section, nodeName, StringComparison.OrdinalIgnoreCase)) ||
                (level == StagingNodeLevel.Category && string.Equals(p.Section, secName, StringComparison.OrdinalIgnoreCase) && string.Equals(p.Category, nodeName, StringComparison.OrdinalIgnoreCase)) ||
                (level == StagingNodeLevel.Shelf && string.Equals(p.Section, secName, StringComparison.OrdinalIgnoreCase) && string.Equals(p.Category, catName, StringComparison.OrdinalIgnoreCase) && string.Equals(p.Shelf, nodeName, StringComparison.OrdinalIgnoreCase));

            if (match)
            {
                p.Section = null;
                p.Category = null;
                p.Shelf = null;
                p.Confidence = 0.20;
                p.Reason = $"Вузол «{nodeName}» видалено користувачем";
                movedCount++;
            }
        }

        RebuildStagingTreeAndRoutes(preferSelectName: "Нерозподілені");
        StatusMessage = $"Гілку «{nodeName}» прибрано з проєкту структури. {movedCount} книг переведено у «Нерозподілені».";
    }

    /// <summary>
    /// 6. Кнопка «Змінити» / Перемістити виділені книги центральної панелі до обраної гілки (із навчанням Персональної таксономії!).
    /// </summary>
    [RelayCommand]
    public void MoveSelectedBooksToTargetRoute()
    {
        var selectedBooks = DisplayedBooks.Where(b => b.IsSelected).ToList();
        if (selectedBooks.Count == 0 && DisplayedBooks.Count == 1)
        {
            selectedBooks.Add(DisplayedBooks[0]);
        }

        if (selectedBooks.Count == 0)
        {
            StatusMessage = "Позначте чекбоксами книги у центральному списку, для яких потрібно змінити гілку.";
            return;
        }

        string rawRoute = (SelectedTargetRouteForBooks ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(rawRoute))
        {
            // Якщо не вибрано зі списку — беремо з полів NewManualSectionInput / Category / Shelf
            rawRoute = string.Join(" / ", new[] { NewManualSectionInput, NewManualCategoryInput, NewManualShelfInput }
                .Where(s => !string.IsNullOrWhiteSpace(s)));
        }

        if (string.IsNullOrWhiteSpace(rawRoute))
        {
            StatusMessage = "Оберіть або введіть цільову гілку (Розділ / Категорія / Полиця).";
            return;
        }

        var parts = rawRoute.Split(['/', '➔', '>'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string targetSec = parts[0];
        string? targetCat = parts.Length > 1 ? parts[1] : null;
        string? targetSh = parts.Length > 2 ? parts[2] : null;

        MoveBooksAndLearn(selectedBooks, targetSec, targetCat, targetSh);
    }

    public void MoveBooksAndLearn(
        IReadOnlyList<BookClassificationProposal> booksToMove,
        string targetSection,
        string? targetCategory,
        string? targetShelf)
    {
        foreach (var b in booksToMove)
        {
            b.Section = targetSection;
            b.Category = targetCategory;
            b.Shelf = targetShelf;
            b.IsManuallyConfirmed = true;
            b.Confidence = 0.99;
            b.SourceMethod = "ManualEdit";
            b.Reason = "Призначено користувачем (Персональна таксономія)";
            b.IsSelected = false;

            RecordKeywordLearningFromBook(b);
        }

        RebuildStagingTreeAndRoutes(preferSelectName: targetShelf ?? targetCategory ?? targetSection);
        StatusMessage = $"Переміщено книг: {booksToMove.Count} ➔ 📁 {targetSection}" +
                        (targetCategory != null ? $" / 📂 {targetCategory}" : "") +
                        (targetShelf != null ? $" / 📖 {targetShelf}" : "") +
                        ". Рішення запам'ятовано у Персональній таксономії!";
    }

    [RelayCommand]
    public void MoveSelectedBooksToUnassigned()
    {
        var selectedBooks = DisplayedBooks.Where(b => b.IsSelected).ToList();
        if (selectedBooks.Count == 0)
        {
            StatusMessage = "Позначте чекбоксами книги для переведення у «Нерозподілені».";
            return;
        }

        foreach (var b in selectedBooks)
        {
            b.Section = null;
            b.Category = null;
            b.Shelf = null;
            b.Confidence = 0.20;
            b.IsManuallyConfirmed = true;
            b.Reason = "Переведено у Нерозподілені користувачем";
            b.IsSelected = false;
        }

        RebuildStagingTreeAndRoutes();
        StatusMessage = $"{selectedBooks.Count} книг переведено у стан «Нерозподілені».";
    }

    private void RecordAliasRule(string oldName, string targetSec, string? targetCat, string? targetShelf)
    {
        string pattern = oldName.Trim().ToLowerInvariant();
        var existing = SessionLearnedRules.FirstOrDefault(r =>
            string.Equals(r.RuleType, "NodeAlias", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(r.Pattern, pattern, StringComparison.OrdinalIgnoreCase));

        if (existing != null)
        {
            existing.TargetSection = targetSec;
            existing.TargetCategory = targetCat;
            existing.TargetShelf = targetShelf;
            existing.HitCount++;
        }
        else
        {
            SessionLearnedRules.Add(new TaxonomyLearningRule
            {
                RuleType = "NodeAlias",
                Pattern = pattern,
                TargetSection = targetSec,
                TargetCategory = targetCat,
                TargetShelf = targetShelf,
                HitCount = 2,
                ConfidenceBoost = 0.30
            });
        }
    }

    private void RecordKeywordLearningFromBook(BookClassificationProposal proposal)
    {
        if (string.IsNullOrWhiteSpace(proposal.Section))
            return;

        string? token = BookAutoClassifierService.Shared.ExtractPrimaryKeywordToken(proposal.Title);
        if (string.IsNullOrWhiteSpace(token))
            return;

        var existing = SessionLearnedRules.FirstOrDefault(r =>
            string.Equals(r.RuleType, "KeywordRoute", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(r.Pattern, token, StringComparison.OrdinalIgnoreCase));

        if (existing != null)
        {
            existing.TargetSection = proposal.Section!;
            existing.TargetCategory = proposal.Category;
            existing.TargetShelf = proposal.Shelf;
            existing.HitCount++;
        }
        else
        {
            SessionLearnedRules.Add(new TaxonomyLearningRule
            {
                RuleType = "KeywordRoute",
                Pattern = token,
                TargetSection = proposal.Section!,
                TargetCategory = proposal.Category,
                TargetShelf = proposal.Shelf,
                HitCount = 1,
                ConfidenceBoost = 0.25
            });
        }
    }

    // -------------------------------------------------------------------------
    // ФІНАЛЬНЕ ЗАСТОСУВАННЯ (3 режими)
    // -------------------------------------------------------------------------

    [RelayCommand]
    public async Task ApplyClassificationAsync()
    {
        if (IsBusy) return;
        IsBusy = true;

        try
        {
            var (createdNodes, assignedBooks, savedRules) = await _database.CommitAutoClassificationAsync(
                TreeRoots,
                AllProposals,
                SelectedApplyMode,
                SessionLearnedRules);

            WasApplied = true;
            StatusMessage = $"Успішно застосовано! Створено вузлів: {createdNodes}, розкладено книг: {assignedBooks}, правил таксономії: {savedRules}.";
            RequestClose?.Invoke();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"Помилка під час збереження структури каталогу:\n{ex.Message}",
                "Автокласифікація ReaderHub",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            IsBusy = false;
        }
    }
}
