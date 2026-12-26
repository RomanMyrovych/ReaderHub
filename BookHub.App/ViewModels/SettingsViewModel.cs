using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using BookHub.App.Services;
using BookHub.App.Views;
using BookHub.Core.Data;
using BookHub.Core.Models;
using BookHub.Core.Plugins;
using BookHub.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;

namespace BookHub.App.ViewModels;

public partial class SettingsViewModel : ObservableObject
{
    private readonly LibraryDatabase _database;
    private readonly FileScannerService _scanner;
    private readonly UserSettingsService _settingsService;
    private readonly Func<Task> _onFoldersChangedCallback;

    public LibraryDatabase Database => _database;
    public ObservableCollection<RootFolderRecord> RootFolders { get; } = [];
    public ObservableCollection<RegisteredPluginDescriptor> InstalledPlugins { get; } = [];
    public IReadOnlyList<LanguageOption> SupportedLanguages => LocalizationService.SupportedLanguages;

    [ObservableProperty]
    private LanguageOption _selectedLanguageOption;

    [ObservableProperty]
    private string _newFolderPathInput = string.Empty;

    [ObservableProperty]
    private string _databasePathInfo = string.Empty;

    [ObservableProperty]
    private string _cachePathInfo = string.Empty;

    [ObservableProperty]
    private string _diagnosticsPathInfo = string.Empty;

    [ObservableProperty]
    private string _deepIndexStatusText = "Аналіз посторінкового індексу BookPagesFts...";

    [ObservableProperty]
    private bool _isManagedLibraryEnabled;

    [ObservableProperty]
    private bool _managedLibraryMoveFiles;

    public bool IsManagedLibraryCopyMode
    {
        get => !ManagedLibraryMoveFiles;
        set
        {
            if (ManagedLibraryMoveFiles == value)
            {
                ManagedLibraryMoveFiles = !value;
                OnPropertyChanged(nameof(IsManagedLibraryCopyMode));
            }
        }
    }

    [ObservableProperty]
    private string _managedLibraryCustomPath = string.Empty;

    [ObservableProperty]
    private bool _classifyOnlyUnassigned;

    [ObservableProperty]
    private string _libraryFormatBreakdownText = "Аналіз бібліотеки...";

    public string ResolvedManagedLibraryPath =>
        _settingsService.Current.GetResolvedManagedLibraryPath();

    public SettingsViewModel(
        LibraryDatabase database,
        FileScannerService scanner,
        UserSettingsService settingsService,
        Func<Task> onFoldersChangedCallback)
    {
        _database = database;
        _scanner = scanner;
        _settingsService = settingsService;
        _onFoldersChangedCallback = onFoldersChangedCallback;
        DatabasePathInfo = _database.DatabasePath;
        CachePathInfo = _database.CacheDirectory;
        DiagnosticsPathInfo = Path.Combine(LibraryDatabase.DataDirectory, "logs", "diagnostics");

        var s = _settingsService.Current;
        string currentCode = s.LanguageCode ?? "uk";
        _selectedLanguageOption = SupportedLanguages.FirstOrDefault(l => l.Code.Equals(currentCode, StringComparison.OrdinalIgnoreCase))
                                  ?? SupportedLanguages[0];

        _isManagedLibraryEnabled = s.IsManagedLibraryEnabled;
        _managedLibraryMoveFiles = s.ManagedLibraryMoveFiles;
        _managedLibraryCustomPath = s.ManagedLibraryCustomPath ?? string.Empty;

        ReloadPluginsList();
    }

    public void ReloadPluginsList()
    {
        InstalledPlugins.Clear();
        foreach (var p in PluginManagerService.Shared.GetAllPlugins())
        {
            InstalledPlugins.Add(p);
        }
    }

    [RelayCommand]
    private async Task TogglePluginStateAsync(RegisteredPluginDescriptor? plugin)
    {
        if (plugin == null) return;
        await PluginManagerService.Shared.TogglePluginAsync(plugin.Manifest.Id);
    }

    [RelayCommand]
    private void RescanExternalPlugins()
    {
        PluginManagerService.Shared.DiscoverExternalPlugins();
        ReloadPluginsList();
    }

    [RelayCommand]
    private void OpenPluginsFolder()
    {
        try
        {
            string dir = PluginManagerService.Shared.PluginsRootDirectory;
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo
            {
                FileName = dir,
                UseShellExecute = true
            });
        }
        catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Warn(logEx, "SettingsViewModel operation failed."); }
    }

    partial void OnIsManagedLibraryEnabledChanged(bool value)
    {
        _settingsService.Current.IsManagedLibraryEnabled = value;
        _settingsService.Save();
        SyncScannerManagedLibrarySettings();
        OnPropertyChanged(nameof(ResolvedManagedLibraryPath));

        if (value)
        {
            _ = ApplyManagedLibraryConsolidationAsync();
        }
    }

    partial void OnManagedLibraryMoveFilesChanged(bool value)
    {
        _settingsService.Current.ManagedLibraryMoveFiles = value;
        _settingsService.Save();
        OnPropertyChanged(nameof(IsManagedLibraryCopyMode));
        SyncScannerManagedLibrarySettings();

        if (IsManagedLibraryEnabled)
        {
            _ = ApplyManagedLibraryConsolidationAsync();
        }
    }

    partial void OnManagedLibraryCustomPathChanged(string value)
    {
        _settingsService.Current.ManagedLibraryCustomPath = value?.Trim() ?? string.Empty;
        _settingsService.Save();
        OnPropertyChanged(nameof(ResolvedManagedLibraryPath));
        SyncScannerManagedLibrarySettings();
    }

    private void SyncScannerManagedLibrarySettings()
    {
        var s = _settingsService.Current;
        string targetLibPath = s.GetResolvedManagedLibraryPath();
        _scanner.IsManagedLibraryEnabled = s.IsManagedLibraryEnabled;
        _scanner.ManagedLibraryMoveFiles = s.ManagedLibraryMoveFiles;
        _scanner.ManagedLibraryPath = targetLibPath;

        if (s.IsManagedLibraryEnabled)
        {
            try
            {
                Directory.CreateDirectory(targetLibPath);
            }
            catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Warn(logEx, "SettingsViewModel operation failed."); }
        }
    }

    [RelayCommand]
    private async Task BrowseManagedLibraryPathAsync()
    {
        var dlg = new OpenFolderDialog
        {
            Title = "Оберіть диск або папку для створення бібліотеки \\libofbooks",
            Multiselect = false
        };

        if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
        {
            ManagedLibraryCustomPath = dlg.FolderName;
            try
            {
                Directory.CreateDirectory(ResolvedManagedLibraryPath);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Не вдалося створити папку бібліотеки:\n{ex.Message}", "ReaderHub", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (IsManagedLibraryEnabled)
            {
                await ApplyManagedLibraryConsolidationAsync();
            }
        }
    }

    [RelayCommand]
    private async Task ResetManagedLibraryPathAsync()
    {
        ManagedLibraryCustomPath = string.Empty;
        if (IsManagedLibraryEnabled)
        {
            try
            {
                Directory.CreateDirectory(ResolvedManagedLibraryPath);
            }
            catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Warn(logEx, "SettingsViewModel operation failed."); }
            await ApplyManagedLibraryConsolidationAsync();
        }
    }

    private async Task ApplyManagedLibraryConsolidationAsync()
    {
        try
        {
            string libPath = ResolvedManagedLibraryPath;
            Directory.CreateDirectory(libPath);
            await _database.AddRootFolderAsync(libPath);
            await LoadFoldersAsync();
            await _scanner.RefreshWatchersAsync();
            await _onFoldersChangedCallback();
        }
        catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Warn(logEx, "SettingsViewModel operation failed."); }
    }

    partial void OnSelectedLanguageOptionChanged(LanguageOption value)
    {
        if (value == null) return;
        LocalizationService.ApplyLanguage(value.Code);
        _settingsService.Current.LanguageCode = value.Code;
        _settingsService.Save();
    }

    public async Task LoadFoldersAsync()
    {
        var folders = await _database.GetRootFoldersAsync();
        RootFolders.Clear();
        foreach (var f in folders)
        {
            RootFolders.Add(f);
        }

        await RefreshClassificationBreakdownAsync();
    }

    public Task NotifyLibraryRestoredAsync() => _onFoldersChangedCallback();

    [RelayCommand]
    private void OpenDatabaseFolder()
    {
        try
        {
            string dir = Path.GetDirectoryName(DatabasePathInfo) ?? LibraryDatabase.DataDirectory;
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
        }
        catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Warn(logEx, "SettingsViewModel operation failed."); }
    }

    [RelayCommand]
    private void OpenCacheFolder()
    {
        try
        {
            Directory.CreateDirectory(CachePathInfo);
            Process.Start(new ProcessStartInfo { FileName = CachePathInfo, UseShellExecute = true });
        }
        catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Warn(logEx, "SettingsViewModel operation failed."); }
    }

    [RelayCommand]
    private void OpenDiagnosticsFolder()
    {
        try
        {
            Directory.CreateDirectory(DiagnosticsPathInfo);
            Process.Start(new ProcessStartInfo { FileName = DiagnosticsPathInfo, UseShellExecute = true });
        }
        catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Warn(logEx, "SettingsViewModel operation failed."); }
    }

    public async Task RefreshClassificationBreakdownAsync()
    {
        try
        {
            var bd = await _database.GetLibraryFormatBreakdownAsync();
            LibraryFormatBreakdownText =
                $"Знайдено: PDF: {bd.PdfCount} • EPUB: {bd.EpubCount} • FB2: {bd.Fb2Count} • DJVU/CBZ: {bd.DjvuCbzCount} • Інші: {bd.DocsCount + bd.MobiCount}  |  " +
                $"Всього: {bd.TotalBooks} (📥 Нерозподілені: {bd.UnassignedBooks} • 🧠 Вивчених правил: {bd.LearnedRulesCount})";

            long indexedPages = await _database.GetBookPagesFtsCountAsync();
            var unindexed = await _database.GetUnindexedDeepFtsBooksAsync(200);
            var ocrPending = await _database.GetBooksNeedingIdleOcrIndexAsync(50);
            DeepIndexStatusText =
                $"Проіндексовано сторінок/розділів у BookPagesFts: {indexedPages}  •  У черзі індексації: {unindexed.Count} книг  •  Очікують Idle OCR: {ocrPending.Count}";
        }
        catch (Exception logEx)
        {
            BookHub.Core.Reliability.AppLogger.Debug(logEx, "SettingsViewModel.cs catch fallback.");
            LibraryFormatBreakdownText = "Готово до автокласифікації книг.";
            DeepIndexStatusText = "Посторінковий індекс BookPagesFts готовий до роботи.";
        }
    }

    [RelayCommand]
    private async Task LaunchAutoClassificationAsync()
    {
        var allBooks = await _database.GetAllBooksAsync();
        if (allBooks.Count == 0)
        {
            MessageBox.Show(
                "У каталозі ще немає книг. Спочатку додайте папку та запустіть сканування.",
                "Автокласифікація ReaderHub",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var previewVm = new AutoClassificationPreviewViewModel(_database, allBooks)
        {
            KeepAlreadyAssignedBooksInPlace = ClassifyOnlyUnassigned,
            PreferUserExistingStructure = true
        };
        var previewWin = new AutoClassificationPreviewWindow(previewVm)
        {
            Owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
        };
        if (previewWin.ShowDialog() == true)
        {
            await RefreshClassificationBreakdownAsync();
            await _onFoldersChangedCallback();
        }
        else
        {
            await RefreshClassificationBreakdownAsync();
        }
    }

    [RelayCommand]
    private async Task ResetTaxonomyRulesAsync()
    {
        var res = MessageBox.Show(
            "Очистити збережені правила Персональної таксономії (вивчені перейменування та прив'язки ключових слів)?",
            "Персональна таксономія ReaderHub",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (res == MessageBoxResult.Yes)
        {
            await _database.ClearTaxonomyLearningRulesAsync();
            await RefreshClassificationBreakdownAsync();
        }
    }

    [RelayCommand]
    private async Task BrowseAndAddFolderAsync()
    {
        var dlg = new OpenFolderDialog
        {
            Title = "Оберіть кореневу папку з книгами та документами",
            Multiselect = true
        };

        if (dlg.ShowDialog() == true)
        {
            foreach (var folder in dlg.FolderNames)
            {
                if (Directory.Exists(folder))
                {
                    await _database.AddRootFolderAsync(folder);
                }
            }

            await LoadFoldersAsync();
            await _scanner.RefreshWatchersAsync();
            await _onFoldersChangedCallback();
        }
    }

    [RelayCommand]
    private async Task AddManualFolderAsync()
    {
        if (string.IsNullOrWhiteSpace(NewFolderPathInput)) return;
        string path = NewFolderPathInput.Trim();

        if (!Directory.Exists(path))
        {
            MessageBox.Show($"Папка не існує:\n{path}", "Увага", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        await _database.AddRootFolderAsync(path);
        NewFolderPathInput = string.Empty;
        await LoadFoldersAsync();
        await _scanner.RefreshWatchersAsync();
        await _onFoldersChangedCallback();
    }

    [RelayCommand]
    private async Task RemoveFolderAsync(RootFolderRecord? folder)
    {
        if (folder == null) return;
        await _database.RemoveRootFolderAsync(folder.Id, folder.Path);
        await LoadFoldersAsync();
        await _scanner.RefreshWatchersAsync();
        await _onFoldersChangedCallback();
    }
}
