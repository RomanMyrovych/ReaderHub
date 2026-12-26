namespace BookHub.Core.Models;

public class RootFolderRecord
{
    public long Id { get; set; }
    public string Path { get; set; } = string.Empty;
    public bool IsEnabled { get; set; } = true;
    public DateTime AddedAt { get; set; } = DateTime.Now;
    public DateTime? LastScannedAt { get; set; }
}

public class VirtualShelfRecord
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Icon { get; set; } = "📁";
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public int BookCount { get; set; }
}

public class SmartCollectionRecord
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? KeywordRule { get; set; }
    public string? FormatRule { get; set; }
    public int? StatusRule { get; set; }
    public int? AddedThisYearOnly { get; set; }
    public string Icon { get; set; } = "⚡";
}

public class RelatedItemRecord
{
    public long Id { get; set; }
    public long BookId { get; set; }
    public long? RelatedBookId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string RelationType { get; set; } = "Конспект";
    public string TargetPathOrNote { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

public class DuplicateBookItem : System.ComponentModel.INotifyPropertyChanged
{
    private bool _isSelected;
    private bool _isPrimary;

    public BookRecord Book { get; set; } = new();
    public DuplicateGroup? ParentGroup { get; set; }

    public bool IsPrimary
    {
        get => _isPrimary;
        set
        {
            if (_isPrimary != value)
            {
                _isPrimary = value;
                if (_isPrimary)
                {
                    _isSelected = false;
                }
                OnPropertyChanged(nameof(IsPrimary));
                OnPropertyChanged(nameof(IsDuplicate));
                OnPropertyChanged(nameof(IsSelected));
                OnPropertyChanged(nameof(RoleBadgeText));
            }
        }
    }

    public bool IsDuplicate => !_isPrimary;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            bool effective = _isPrimary ? false : value;
            if (_isSelected != effective)
            {
                _isSelected = effective;
                OnPropertyChanged(nameof(IsSelected));
                ParentGroup?.NotifyChildSelectionChanged();
            }
        }
    }

    public string RoleBadgeText => _isPrimary ? "★ ОСНОВНИЙ (залишити)" : "Дублікат";
    public string FileExistsBadge => System.IO.File.Exists(Book.FilePath) ? $"{Book.FormattedSize}" : "⚠️ Файл відсутній";

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(propertyName));
}

public class DuplicateGroup : System.ComponentModel.INotifyPropertyChanged
{
    private bool _isSelected = true;
    private bool _suppressCascade;
    private List<BookRecord> _books = [];

    public string GroupKey { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;

    public List<BookRecord> Books
    {
        get => _books;
        set
        {
            _books = value ?? [];
            RebuildItems();
        }
    }

    public System.Collections.ObjectModel.ObservableCollection<DuplicateBookItem> Items { get; } = new();

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected != value)
            {
                _isSelected = value;
                OnPropertyChanged(nameof(IsSelected));
                if (!_suppressCascade)
                {
                    foreach (var item in Items)
                    {
                        if (!item.IsPrimary)
                        {
                            item.IsSelected = value;
                        }
                    }
                }
                SelectionStateChanged?.Invoke();
            }
        }
    }

    public event Action? SelectionStateChanged;

    public void RebuildItems()
    {
        _suppressCascade = true;
        try
        {
            Items.Clear();
            for (int i = 0; i < _books.Count; i++)
            {
                bool isPrimary = (i == 0);
                var item = new DuplicateBookItem
                {
                    Book = _books[i],
                    IsPrimary = isPrimary,
                    IsSelected = !isPrimary && _isSelected,
                    ParentGroup = this
                };
                Items.Add(item);
            }
        }
        finally
        {
            _suppressCascade = false;
        }
    }

    public void SetPrimaryItem(DuplicateBookItem newPrimary)
    {
        if (newPrimary == null || !Items.Contains(newPrimary)) return;
        _suppressCascade = true;
        foreach (var item in Items)
        {
            bool isNowPrimary = ReferenceEquals(item, newPrimary);
            item.IsPrimary = isNowPrimary;
            if (!isNowPrimary && _isSelected)
            {
                item.IsSelected = true;
            }
        }
        _suppressCascade = false;
        SelectionStateChanged?.Invoke();
    }

    public void NotifyChildSelectionChanged()
    {
        if (_suppressCascade) return;
        _suppressCascade = true;
        bool anyDupSelected = Items.Any(i => !i.IsPrimary && i.IsSelected);
        if (_isSelected != anyDupSelected)
        {
            _isSelected = anyDupSelected;
            OnPropertyChanged(nameof(IsSelected));
        }
        _suppressCascade = false;
        SelectionStateChanged?.Invoke();
    }

    public BookRecord? GetPrimaryBook() => Items.FirstOrDefault(i => i.IsPrimary)?.Book ?? Books.FirstOrDefault();

    public List<BookRecord> GetSelectedDuplicateBooks() =>
        Items.Where(i => !i.IsPrimary && i.IsSelected).Select(i => i.Book).ToList();

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(propertyName));
}

public sealed class BookSortCriterion
{
    public string Field { get; set; } = "Title";
    public bool IsDescending { get; set; }
}

public class UserSettings
{
    public bool IsFirstRun { get; set; } = true;
    public bool IsFirstLaunch { get; set; } = true;

    // Main Window geometry
    public double MainWindowWidth { get; set; } = 1480;
    public double MainWindowHeight { get; set; } = 900;
    public double MainWindowLeft { get; set; } = double.NaN;
    public double MainWindowTop { get; set; } = double.NaN;
    public string MainWindowState { get; set; } = "Maximized";

    // Reader Window geometry
    public double ReaderWindowWidth { get; set; } = 1360;
    public double ReaderWindowHeight { get; set; } = 880;
    public double ReaderWindowLeft { get; set; } = double.NaN;
    public double ReaderWindowTop { get; set; } = double.NaN;
    public string ReaderWindowState { get; set; } = "Maximized";

    // GridSplitter widths
    public double LeftSidebarWidth { get; set; } = 280;
    public double RightInspectorWidth { get; set; } = 330;
    public double ReaderTocWidth { get; set; } = 285;
    public double ReaderNotesWidth { get; set; } = 320;

    // Theme, Localization, Zoom & View state
    public string LanguageCode { get; set; } = "uk";
    public string ReaderZoomMode { get; set; } = "FitWidth";
    public string LastReaderViewMode { get; set; } = "ContinuousVertical";
    public string ThemeName { get; set; } = "Obsidian Dark";
    public bool IsTableViewMode { get; set; } = false;
    public double ManagementZoomScale { get; set; } = 1.0;
    public double GridZoomScale { get; set; } = 1.0;
    public double TableZoomScale { get; set; } = 1.0;
    public List<string> HiddenTableColumns { get; set; } = [];
    public string SelectedFormat { get; set; } = "ALL";
    public string SelectedStatusFilter { get; set; } = "ALL";
    public string SelectedCategory { get; set; } = "Усі категорії";
    public string SelectedAuthor { get; set; } = "Усі автори";
    public string SelectedTag { get; set; } = "Усі теги";
    public string SortOrder { get; set; } = "Recent";
    public List<BookSortCriterion> ActiveSortCriteria { get; set; } = [];
    public bool IsGroupSortMode { get; set; } = false;
    public bool EnableOcrFallbackForScans { get; set; } = true;

    // First-Run Wizard & Scanner preferences
    public bool ScanEbooksEnabled { get; set; } = true;
    public bool ScanDocumentsEnabled { get; set; } = true;
    public bool EnableBackgroundFileWatcher { get; set; } = true;
    public bool IsPortableStorageMode { get; set; } = true;

    // Obsidian integration settings
    public string ObsidianVaultPath { get; set; } = string.Empty;
    public string ObsidianAppPath { get; set; } = @"E:\Users\Dell\AppData\Local\Programs\Obsidian\Obsidian.exe";
    public string ObsidianNoteTemplate { get; set; } = BookHub.Core.Services.ObsidianExporterService.DefaultTemplate;
    public string ObsidianExportMode { get; set; } = "Append";

    // Reader enhancements (ported from AllReaderBook)
    public bool IsSmartPdfColorFilterEnabled { get; set; } = true;
    public bool IsAutoCropMarginsEnabled { get; set; } = false;
    public string TextFontFamily { get; set; } = "Georgia";
    public double TextFontSize { get; set; } = 16.0;
    public double TextLineHeightMultiplier { get; set; } = 1.5;
    public double TextParagraphSpacing { get; set; } = 10.0;
    public string TextAlignment { get; set; } = "Justify";
    public List<string> RecentReaderFiles { get; set; } = [];

    // Managed Library (\libofbooks) settings
    public bool IsManagedLibraryEnabled { get; set; } = false;
    public bool ManagedLibraryMoveFiles { get; set; } = false;
    public string ManagedLibraryCustomPath { get; set; } = string.Empty;

    public string GetResolvedManagedLibraryPath(string? defaultBaseDirectory = null)
    {
        string baseDir = string.IsNullOrWhiteSpace(defaultBaseDirectory)
            ? AppDomain.CurrentDomain.BaseDirectory
            : defaultBaseDirectory;

        if (!string.IsNullOrWhiteSpace(ManagedLibraryCustomPath))
        {
            string trimmed = ManagedLibraryCustomPath.Trim().TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);
            string leafName = System.IO.Path.GetFileName(trimmed);
            if (string.Equals(leafName, "libofbooks", StringComparison.OrdinalIgnoreCase))
                return trimmed;
            return System.IO.Path.Combine(trimmed, "libofbooks");
        }

        return System.IO.Path.Combine(
            baseDir.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar),
            "libofbooks");
    }
}
