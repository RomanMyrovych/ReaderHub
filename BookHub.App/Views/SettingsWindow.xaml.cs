using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BookHub.App.ViewModels;
using BookHub.Core.Data;
using BookHub.Core.Observability;
using BookHub.Core.Services;
using Microsoft.Win32;

namespace BookHub.App.Views;

public partial class SettingsWindow : Window
{
    private readonly SettingsViewModel _viewModel;
    private readonly Action? _onOpenConverter;
    private readonly Action? _onOpenDuplicates;
    private readonly Action? _onOpenDiagnostics;
    private BackupSpaceEstimate? _spaceEstimate;
    private BackupInspectionResult? _currentInspection;
    private bool _isBackupUiInitializing = true;
    private bool _backupTabInitialized;

    public SettingsWindow(
        SettingsViewModel viewModel,
        int initialTabIndex = 0,
        Action? onOpenConverter = null,
        Action? onOpenDuplicates = null,
        Action? onOpenDiagnostics = null)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _onOpenConverter = onOpenConverter;
        _onOpenDuplicates = onOpenDuplicates;
        _onOpenDiagnostics = onOpenDiagnostics;
        DataContext = viewModel;

        string rootDir = LibraryDatabase.DataDirectory;
        string backupsDir = Path.Combine(rootDir, "Backups");
        Directory.CreateDirectory(backupsDir);

        TargetBackupZipTextBox.Text = Path.Combine(backupsDir, $"ReaderHub_Backup_{DateTime.Now:yyyyMMdd_HHmmss}.zip");
        BooksUnpackDirectoryTextBox.Text = Path.Combine(rootDir, "RestoredLibrary");
        _isBackupUiInitializing = false;

        SelectTab(initialTabIndex);

        Loaded += async (_, _) =>
        {
            await viewModel.LoadFoldersAsync();
            if (initialTabIndex == 1)
            {
                await EnsureBackupTabInitializedAsync();
            }
        };
    }

    public void SelectTab(int tabIndex)
    {
        Tab0LibraryPanel.Visibility = tabIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
        Tab1BackupPanel.Visibility = tabIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        Tab2AiPanel.Visibility = tabIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
        Tab3PluginsPanel.Visibility = tabIndex == 3 ? Visibility.Visible : Visibility.Collapsed;
        Tab4InterfacePanel.Visibility = tabIndex == 4 ? Visibility.Visible : Visibility.Collapsed;
        Tab5ToolsPanel.Visibility = tabIndex == 5 ? Visibility.Visible : Visibility.Collapsed;

        HighlightNavButton(NavTab0Button, tabIndex == 0);
        HighlightNavButton(NavTab1Button, tabIndex == 1);
        HighlightNavButton(NavTab2Button, tabIndex == 2);
        HighlightNavButton(NavTab3Button, tabIndex == 3);
        HighlightNavButton(NavTab4Button, tabIndex == 4);
        HighlightNavButton(NavTab5Button, tabIndex == 5);

        if (tabIndex == 1)
        {
            _ = EnsureBackupTabInitializedAsync();
        }
    }

    private void HighlightNavButton(Button button, bool isActive)
    {
        var accentBrush = TryFindResource("AccentBrush") as Brush ?? new SolidColorBrush(Color.FromRgb(124, 58, 237));
        var subtleBorder = TryFindResource("BorderSubtleBrush") as Brush ?? Brushes.Transparent;
        var cardBg = TryFindResource("BgCardBrush") as Brush ?? Brushes.Transparent;
        var primaryBg = TryFindResource("BgPrimaryBrush") as Brush ?? Brushes.Transparent;

        button.BorderBrush = isActive ? accentBrush : subtleBorder;
        button.BorderThickness = isActive ? new Thickness(2) : new Thickness(1);
        button.Background = isActive ? primaryBg : cardBg;
    }

    private void NavTab0Button_Click(object sender, RoutedEventArgs e) => SelectTab(0);
    private void NavTab1Button_Click(object sender, RoutedEventArgs e) => SelectTab(1);
    private void NavTab2Button_Click(object sender, RoutedEventArgs e) => SelectTab(2);
    private void NavTab3Button_Click(object sender, RoutedEventArgs e) => SelectTab(3);
    private void NavTab4Button_Click(object sender, RoutedEventArgs e) => SelectTab(4);
    private void NavTab5Button_Click(object sender, RoutedEventArgs e) => SelectTab(5);

    private void OpenConverterToolButton_Click(object sender, RoutedEventArgs e) => _onOpenConverter?.Invoke();
    private void OpenDuplicatesToolButton_Click(object sender, RoutedEventArgs e) => _onOpenDuplicates?.Invoke();
    private void OpenDiagnosticsToolButton_Click(object sender, RoutedEventArgs e) => _onOpenDiagnostics?.Invoke();

    // ================= ЛОГІКА ВКЛАДКИ РЕЗЕРВНОГО КОПІЮВАННЯ ТА ВІДНОВЛЕННЯ =================

    private async Task EnsureBackupTabInitializedAsync()
    {
        if (_backupTabInitialized) return;
        _backupTabInitialized = true;
        await RefreshSpaceEstimateAsync();
        PopulateRecentBackupsList();
    }

    private async Task RefreshSpaceEstimateAsync()
    {
        try
        {
            _spaceEstimate = await CatalogBackupService.CalculateSpaceEstimateAsync(_viewModel.Database);

            TxtCreateSettingsInfo.Text = $"Теми, геометрія вікон, параметри читалки ({FormatBytes(_spaceEstimate.SettingsBytes)})";
            TxtCreateDatabaseInfo.Text = $"Книг у БД: {_spaceEstimate.TotalBooksInDb} • Повна SQLite база ({FormatBytes(_spaceEstimate.DatabaseBytes)})";
            TxtCreateHierarchyInfo.Text = $"Розділів: {_spaceEstimate.TotalSections}, Категорій: {_spaceEstimate.TotalCategories}, Полиць: {_spaceEstimate.TotalShelves} ({FormatBytes(_spaceEstimate.HierarchyBytes)})";
            TxtCreateAnnotationsInfo.Text = $"Закладок та нотаток: {_spaceEstimate.TotalAnnotations} ({FormatBytes(_spaceEstimate.AnnotationsBytes)})";
            TxtCreateCoversInfo.Text = $"Обкладинок у кеші: {_spaceEstimate.CoverCacheCount} шт. ({FormatBytes(_spaceEstimate.CoverCacheBytes)})";
            TxtCreateBookFilesInfo.Text = $"Доступних файлів книг на диску: {_spaceEstimate.BookFilesCount} шт. ({FormatBytes(_spaceEstimate.BookFilesBytes)}) — портативна структура без прив'язки до диска";
            TxtCreateDiagnosticsInfo.Text = $"База телеметрії та ШІ-діагностики ({FormatBytes(_spaceEstimate.DiagnosticsDbBytes)})";

            UpdateCreateEstimatedSizeText();
        }
        catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Debug(logEx, "SettingsWindow fallback."); }
    }

    private void PopulateRecentBackupsList()
    {
        try
        {
            string backupsDir = Path.Combine(LibraryDatabase.DataDirectory, "Backups");
            if (!Directory.Exists(backupsDir)) return;

            var zipFiles = Directory.GetFiles(backupsDir, "*.zip")
                .Select(f => new FileInfo(f))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Select(f => f.FullName)
                .ToList();

            RestoreArchiveComboBox.ItemsSource = zipFiles;
        }
        catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Debug(logEx, "SettingsWindow fallback."); }
    }

    private void UpdateCreateEstimatedSizeText()
    {
        if (_isBackupUiInitializing || _spaceEstimate == null) return;

        long totalBytes = 0;
        int selectedModules = 0;

        if (ChkCreateSettings.IsChecked == true) { totalBytes += _spaceEstimate.SettingsBytes; selectedModules++; }
        if (ChkCreateDatabase.IsChecked == true) { totalBytes += _spaceEstimate.DatabaseBytes; selectedModules++; }
        if (ChkCreateHierarchy.IsChecked == true) { totalBytes += _spaceEstimate.HierarchyBytes; selectedModules++; }
        if (ChkCreateAnnotations.IsChecked == true) { totalBytes += _spaceEstimate.AnnotationsBytes; selectedModules++; }
        if (ChkCreateCovers.IsChecked == true) { totalBytes += _spaceEstimate.CoverCacheBytes; selectedModules++; }
        if (ChkCreateBookFiles.IsChecked == true) { totalBytes += _spaceEstimate.BookFilesBytes; selectedModules++; }
        if (ChkCreateDiagnostics.IsChecked == true) { totalBytes += _spaceEstimate.DiagnosticsDbBytes; selectedModules++; }

        CreateEstimatedSizeText.Text = selectedModules == 0
            ? "⚠️ Оберіть хоча б один компонент для створення бекапу"
            : $"Обрано компонентів: {selectedModules} з 7  •  Орієнтовний обсяг даних: ~{FormatBytes(totalBytes)}";

        ExecuteCreateBackupButton.IsEnabled = selectedModules > 0;
    }

    private void CreateOption_Changed(object sender, RoutedEventArgs e) => UpdateCreateEstimatedSizeText();

    private void CreateSelectAll_Click(object sender, RoutedEventArgs e) => SetAllCreateCheckboxes(true);

    private void CreateDeselectAll_Click(object sender, RoutedEventArgs e) => SetAllCreateCheckboxes(false);

    private void CreateDefaultSet_Click(object sender, RoutedEventArgs e)
    {
        _isBackupUiInitializing = true;
        ChkCreateSettings.IsChecked = true;
        ChkCreateDatabase.IsChecked = true;
        ChkCreateHierarchy.IsChecked = true;
        ChkCreateAnnotations.IsChecked = true;
        ChkCreateCovers.IsChecked = true;
        ChkCreateBookFiles.IsChecked = false;
        ChkCreateDiagnostics.IsChecked = false;
        _isBackupUiInitializing = false;
        UpdateCreateEstimatedSizeText();
    }

    private void SetAllCreateCheckboxes(bool state)
    {
        _isBackupUiInitializing = true;
        ChkCreateSettings.IsChecked = state;
        ChkCreateDatabase.IsChecked = state;
        ChkCreateHierarchy.IsChecked = state;
        ChkCreateAnnotations.IsChecked = state;
        ChkCreateCovers.IsChecked = state;
        ChkCreateBookFiles.IsChecked = state;
        ChkCreateDiagnostics.IsChecked = state;
        _isBackupUiInitializing = false;
        UpdateCreateEstimatedSizeText();
    }

    private void BrowseCreateTargetZip_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "Оберіть місце збереження резервної копії ReaderHub",
            Filter = "ZIP архів резервної копії (*.zip)|*.zip",
            FileName = Path.GetFileName(TargetBackupZipTextBox.Text),
            InitialDirectory = Path.GetDirectoryName(TargetBackupZipTextBox.Text) ?? LibraryDatabase.DataDirectory
        };

        if (dlg.ShowDialog(this) == true)
        {
            TargetBackupZipTextBox.Text = dlg.FileName;
        }
    }

    private void OpenBackupsFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string dir = Path.GetDirectoryName(TargetBackupZipTextBox.Text)
                         ?? Path.Combine(LibraryDatabase.DataDirectory, "Backups");
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo
            {
                FileName = dir,
                UseShellExecute = true
            });
        }
        catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Debug(logEx, "SettingsWindow fallback."); }
    }

    private async void ExecuteCreateBackupButton_Click(object sender, RoutedEventArgs e)
    {
        var options = new BackupCreationOptions
        {
            IncludeSettings = ChkCreateSettings.IsChecked == true,
            IncludeDatabase = ChkCreateDatabase.IsChecked == true,
            IncludeHierarchy = ChkCreateHierarchy.IsChecked == true,
            IncludeAnnotations = ChkCreateAnnotations.IsChecked == true,
            IncludeCoverCache = ChkCreateCovers.IsChecked == true,
            IncludeBookFiles = ChkCreateBookFiles.IsChecked == true,
            IncludeDiagnosticsDb = ChkCreateDiagnostics.IsChecked == true,
            TargetZipPath = TargetBackupZipTextBox.Text.Trim()
        };

        try
        {
            ExecuteCreateBackupButton.IsEnabled = false;
            ExecuteRestoreButton.IsEnabled = false;
            BackupProgressBar.Value = 0;

            var progress = new Progress<(double Percent, string Status)>(p =>
            {
                BackupProgressBar.Value = p.Percent;
                BottomStatusText.Text = p.Status;
            });

            string createdZip = await CatalogBackupService.CreateConfigurableBackupZipAsync(_viewModel.Database, options, progress);
            DevObservabilityEngine.Instance.RecordTesterAction("CreateConfigurableBackup", createdZip);

            PopulateRecentBackupsList();
            RestoreArchiveComboBox.Text = createdZip;
            await InspectAndApplyRestoreArchiveAsync(createdZip);

            string backupsDir = Path.GetDirectoryName(createdZip) ?? Path.Combine(LibraryDatabase.DataDirectory, "Backups");
            TargetBackupZipTextBox.Text = Path.Combine(backupsDir, $"ReaderHub_Backup_{DateTime.Now:yyyyMMdd_HHmmss}.zip");

            MessageBox.Show(
                $"Резервну копію успішно створено та перевірено!\n\nФайл: {createdZip}\nРозмір: {FormatBytes(new FileInfo(createdZip).Length)}\n\n" +
                "Архів автоматично підвантажено у праву панель «Відновлення» — ви можете одразу бачити його паспорт і доступні модулі.",
                "Резервну копію створено",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            DevObservabilityEngine.Instance.InterceptException(ex, nameof(ExecuteCreateBackupButton_Click));
            BottomStatusText.Text = $"⚠️ Помилка створення бекапу: {ex.Message}";
            MessageBox.Show($"Помилка створення бекапу:\n{ex.Message}", "Помилка", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            UpdateCreateEstimatedSizeText();
            UpdateRestoreButtonState();
        }
    }

    private async void BrowseRestoreZip_Click(object sender, RoutedEventArgs e)
    {
        string backupsDir = Path.Combine(LibraryDatabase.DataDirectory, "Backups");
        var dlg = new OpenFileDialog
        {
            Title = "Оберіть ZIP-архів резервної копії ReaderHub для відновлення",
            Filter = "ZIP архів резервної копії (*.zip)|*.zip|Усі файли (*.*)|*.*",
            InitialDirectory = Directory.Exists(backupsDir) ? backupsDir : LibraryDatabase.DataDirectory
        };

        if (dlg.ShowDialog(this) == true)
        {
            RestoreArchiveComboBox.Text = dlg.FileName;
            await InspectAndApplyRestoreArchiveAsync(dlg.FileName);
        }
    }

    private async void RestoreArchiveComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RestoreArchiveComboBox.SelectedItem is string selectedPath && File.Exists(selectedPath))
        {
            await InspectAndApplyRestoreArchiveAsync(selectedPath);
        }
    }

    private async Task InspectAndApplyRestoreArchiveAsync(string zipPath)
    {
        _isBackupUiInitializing = true;
        ResetAllRestoreCheckboxesToDisabled();

        BottomStatusText.Text = $"🔍 Перевірка структури та вмісту архіву {Path.GetFileName(zipPath)}...";
        _currentInspection = await CatalogBackupService.InspectBackupArchiveAsync(zipPath);

        if (!_currentInspection.IsValid)
        {
            ArchivePassportText.Text = $"❌ {_currentInspection.ErrorMessage}";
            BottomStatusText.Text = _currentInspection.ErrorMessage ?? "Некоректний архів.";
            _isBackupUiInitializing = false;
            UpdateRestoreButtonState();
            return;
        }

        var m = _currentInspection.Manifest;
        ArchivePassportText.Text =
            $"✅ Архів перевірено: {Path.GetFileName(zipPath)} ({FormatBytes(_currentInspection.ZipFileSizeBytes)})\n" +
            $"Створено: {m.CreatedAtUtc.ToLocalTime():dd.MM.yyyy HH:mm:ss} • Формат: v{m.FormatVersion} • Активовано лише присутні в архіві опції:";

        ConfigureRestoreCheckbox(
            ChkRestoreSettings,
            TxtRestoreSettingsStatus,
            m.HasSettings,
            "✅ Наявне в архіві (settings.json / параметри інтерфейсу та рідера)",
            "— Відсутнє у цьому архіві");

        ConfigureRestoreCheckbox(
            ChkRestoreDatabase,
            TxtRestoreDatabaseStatus,
            m.HasDatabase,
            $"✅ Наявне в архіві (bookhub.db • книг у базі: {m.BooksCount})",
            "— Відсутнє у цьому архіві");

        ConfigureRestoreCheckbox(
            ChkRestoreHierarchy,
            TxtRestoreHierarchyStatus,
            m.HasHierarchy,
            $"✅ Наявне в архіві (Розділів: {m.SectionsCount}, Категорій: {m.CategoriesCount}, Полиць: {m.ShelvesCount})",
            "— Відсутнє у цьому архіві");

        ConfigureRestoreCheckbox(
            ChkRestoreAnnotations,
            TxtRestoreAnnotationsStatus,
            m.HasAnnotations,
            $"✅ Наявне в архіві (Нотаток: {m.AnnotationsCount}, Markdown-конспектів: {m.ObsidianNotesCount})",
            "— Відсутнє у цьому архіві");

        ConfigureRestoreCheckbox(
            ChkRestoreCovers,
            TxtRestoreCoversStatus,
            m.HasCoverCache,
            $"✅ Наявне в архіві (Мініатюр обкладинок: {m.CoverCacheFilesCount} шт.)",
            "— Відсутнє у цьому архіві");

        ConfigureRestoreCheckbox(
            ChkRestoreBookFiles,
            TxtRestoreBookFilesStatus,
            m.HasBookFiles,
            $"✅ Наявне в архіві (Файлів книг: {m.PhysicalBookFilesCount} шт. • {FormatBytes(m.TotalPhysicalBooksBytes)})",
            "— Відсутнє у цьому архіві (бекап без фізичних файлів книг)");

        ConfigureRestoreCheckbox(
            ChkRestoreDiagnostics,
            TxtRestoreDiagnosticsStatus,
            m.HasDiagnosticsDb,
            "✅ Наявне в архіві (diagnostics/diagnostics.db)",
            "— Відсутнє у цьому архіві");

        _isBackupUiInitializing = false;
        UpdateRestoreButtonState();
        BottomStatusText.Text = $"Архів «{Path.GetFileName(zipPath)}» успішно прочитано. Оберіть потрібні доступні пункти для відновлення.";
    }

    private static void ConfigureRestoreCheckbox(
        CheckBox checkBox,
        TextBlock statusText,
        bool isAvailableInArchive,
        string availableMessage,
        string missingMessage)
    {
        checkBox.IsEnabled = isAvailableInArchive;
        checkBox.IsChecked = isAvailableInArchive;
        statusText.Text = isAvailableInArchive ? availableMessage : missingMessage;
        checkBox.Opacity = isAvailableInArchive ? 1.0 : 0.48;
    }

    private void ResetAllRestoreCheckboxesToDisabled()
    {
        ConfigureRestoreCheckbox(ChkRestoreSettings, TxtRestoreSettingsStatus, false, "", "Очікування вибору та перевірки архіву...");
        ConfigureRestoreCheckbox(ChkRestoreDatabase, TxtRestoreDatabaseStatus, false, "", "Очікування вибору та перевірки архіву...");
        ConfigureRestoreCheckbox(ChkRestoreHierarchy, TxtRestoreHierarchyStatus, false, "", "Очікування вибору та перевірки архіву...");
        ConfigureRestoreCheckbox(ChkRestoreAnnotations, TxtRestoreAnnotationsStatus, false, "", "Очікування вибору та перевірки архіву...");
        ConfigureRestoreCheckbox(ChkRestoreCovers, TxtRestoreCoversStatus, false, "", "Очікування вибору та перевірки архіву...");
        ConfigureRestoreCheckbox(ChkRestoreBookFiles, TxtRestoreBookFilesStatus, false, "", "Очікування вибору та перевірки архіву...");
        ConfigureRestoreCheckbox(ChkRestoreDiagnostics, TxtRestoreDiagnosticsStatus, false, "", "Очікування вибору та перевірки архіву...");
        UnpackBooksDirectoryPanel.IsEnabled = false;
        ExecuteRestoreButton.IsEnabled = false;
    }

    private void RestoreOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_isBackupUiInitializing) return;
        UpdateRestoreButtonState();
    }

    private void UpdateRestoreButtonState()
    {
        if (_currentInspection == null || !_currentInspection.IsValid)
        {
            UnpackBooksDirectoryPanel.IsEnabled = false;
            ExecuteRestoreButton.IsEnabled = false;
            return;
        }

        bool unpackBooksChecked = ChkRestoreBookFiles.IsEnabled && ChkRestoreBookFiles.IsChecked == true;
        UnpackBooksDirectoryPanel.IsEnabled = unpackBooksChecked;

        bool anyChecked =
            (ChkRestoreSettings.IsEnabled && ChkRestoreSettings.IsChecked == true) ||
            (ChkRestoreDatabase.IsEnabled && ChkRestoreDatabase.IsChecked == true) ||
            (ChkRestoreHierarchy.IsEnabled && ChkRestoreHierarchy.IsChecked == true) ||
            (ChkRestoreAnnotations.IsEnabled && ChkRestoreAnnotations.IsChecked == true) ||
            (ChkRestoreCovers.IsEnabled && ChkRestoreCovers.IsChecked == true) ||
            unpackBooksChecked ||
            (ChkRestoreDiagnostics.IsEnabled && ChkRestoreDiagnostics.IsChecked == true);

        ExecuteRestoreButton.IsEnabled = anyChecked;
    }

    private void BrowseBooksUnpackDir_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "Оберіть папку на цьому ПК, куди розпакувати книги з бекапу",
            InitialDirectory = Directory.Exists(BooksUnpackDirectoryTextBox.Text)
                ? BooksUnpackDirectoryTextBox.Text
                : LibraryDatabase.DataDirectory
        };

        if (dlg.ShowDialog(this) == true)
        {
            BooksUnpackDirectoryTextBox.Text = dlg.FolderName;
        }
    }

    private async void ExecuteRestoreButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentInspection == null || !_currentInspection.IsValid)
            return;

        var options = new BackupRestoreOptions
        {
            RestoreSettings = ChkRestoreSettings.IsEnabled && ChkRestoreSettings.IsChecked == true,
            RestoreDatabase = ChkRestoreDatabase.IsEnabled && ChkRestoreDatabase.IsChecked == true,
            RestoreHierarchy = ChkRestoreHierarchy.IsEnabled && ChkRestoreHierarchy.IsChecked == true,
            RestoreAnnotations = ChkRestoreAnnotations.IsEnabled && ChkRestoreAnnotations.IsChecked == true,
            RestoreCoverCache = ChkRestoreCovers.IsEnabled && ChkRestoreCovers.IsChecked == true,
            RestoreBookFiles = ChkRestoreBookFiles.IsEnabled && ChkRestoreBookFiles.IsChecked == true,
            RestoreDiagnosticsDb = ChkRestoreDiagnostics.IsEnabled && ChkRestoreDiagnostics.IsChecked == true,
            BooksUnpackDirectory = BooksUnpackDirectoryTextBox.Text.Trim()
        };

        if (options.RestoreBookFiles && string.IsNullOrWhiteSpace(options.BooksUnpackDirectory))
        {
            MessageBox.Show(
                "Будь ласка, вкажіть цільову папку для розпакування фізичних файлів книг на цьому ПК.",
                "Відновлення книг",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        var confirm = MessageBox.Show(
            $"Ви впевнені, що бажаєте відновити вибрані дані з архіву:\n«{Path.GetFileName(_currentInspection.ZipFilePath)}»?\n\n" +
            "Перед відновленням програма автоматично збереже страховий знімок поточних даних у папці Backups.",
            "Підтвердження відновлення з бекапу",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            ExecuteCreateBackupButton.IsEnabled = false;
            ExecuteRestoreButton.IsEnabled = false;
            BackupProgressBar.Value = 0;

            var progress = new Progress<(double Percent, string Status)>(p =>
            {
                BackupProgressBar.Value = p.Percent;
                BottomStatusText.Text = p.Status;
            });

            string summary = await CatalogBackupService.RestoreFromBackupArchiveAsync(
                _viewModel.Database,
                _currentInspection.ZipFilePath,
                options,
                progress);

            DevObservabilityEngine.Instance.RecordTesterAction("RestoreFromBackup", $"{_currentInspection.ZipFilePath} -> {summary}");
            await _viewModel.LoadFoldersAsync();
            await _viewModel.NotifyLibraryRestoredAsync();
            await RefreshSpaceEstimateAsync();

            MessageBox.Show(
                $"Відновлення з резервної копії успішно виконано!\n\nВідновлено: {summary}",
                "Відновлення завершено",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            DevObservabilityEngine.Instance.InterceptException(ex, nameof(ExecuteRestoreButton_Click));
            BottomStatusText.Text = $"⚠️ Помилка відновлення: {ex.Message}";
            MessageBox.Show($"Помилка під час відновлення з бекапу:\n{ex.Message}", "Помилка", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            UpdateCreateEstimatedSizeText();
            UpdateRestoreButtonState();
        }
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} Б";
        double kb = bytes / 1024.0;
        if (kb < 1024) return $"{kb:F1} КБ";
        double mb = kb / 1024.0;
        if (mb < 1024) return $"{mb:F1} МБ";
        double gb = mb / 1024.0;
        return $"{gb:F2} ГБ";
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
