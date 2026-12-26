using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using BookHub.Core.Data;
using BookHub.Core.Models;

namespace BookHub.App.Views;

public partial class LibraryHealthCenterWindow : Window
{
    private readonly LibraryDatabase _database;
    private LibraryHealthReport? _currentReport;
    private bool _isBusy;

    public LibraryHealthCenterWindow(LibraryDatabase database)
    {
        InitializeComponent();
        _database = database;
        Loaded += async (_, _) => await LoadReportAsync(runDeepIntegrityCheck: false);
    }

    private void SetBusyState(bool busy, string? statusText = null)
    {
        _isBusy = busy;
        RefreshButton.IsEnabled = !busy;
        DeepCheckButton.IsEnabled = !busy;
        ActionButtonsPanel.IsEnabled = !busy;

        if (!string.IsNullOrWhiteSpace(statusText))
        {
            DbStatusText.Text = statusText;
            DbStatusText.Foreground = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush");
        }
    }

    private async Task LoadReportAsync(bool runDeepIntegrityCheck = false)
    {
        if (_isBusy) return;

        SetBusyState(
            true,
            runDeepIntegrityCheck
                ? "База: Глибока перевірка B-Tree (у фоні)..."
                : "База: Швидка діагностика...");

        try
        {
            _currentReport = await Task.Run(() => _database.GetDetailedHealthReportAsync(runDeepIntegrityCheck));

            DbStatusText.Text = _currentReport.IsDatabaseHealthy
                ? $"База: Справна ({_currentReport.IntegrityMessage})"
                : $"База: Помилка ({_currentReport.IntegrityMessage})";
            DbStatusText.Foreground = _currentReport.IsDatabaseHealthy
                ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x10, 0xB9, 0x81))
                : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xEF, 0x44, 0x44));

            FtsStatsText.Text = $"Книг: {_currentReport.TotalBooksCount} • FTS5 стор.: {_currentReport.BookPagesFtsCount:N0}";

            double dbSizeMb = _currentReport.DatabaseFileSizeBytes / (1024.0 * 1024.0);
            long totalOrphans = _currentReport.OrphanedBooksFtsCount + _currentReport.OrphanedBookPagesFtsCount;
            DbSizeText.Text = totalOrphans > 0
                ? $"БД: {dbSizeMb:F1} МБ (⚠ зайвих FTS5: {totalOrphans:N0})"
                : $"БД: {dbSizeMb:F1} МБ (індекс чистий)";

            MissingCountText.Text = $"{_currentReport.MissingFilesCount} файлів";
            CorruptedCountText.Text = $"{_currentReport.CorruptedCount} книг";

            double cacheMb = _currentReport.OrphanedCacheBytes / (1024.0 * 1024.0);
            OrphanCacheText.Text = $"{_currentReport.OrphanedCacheCount} файлів ({cacheMb:F1} МБ)";

            TabMissingFiles.Content = $"❌ Втрачені файли ({_currentReport.MissingFilesCount})";
            TabCorrupted.Content = $"⚠️ Пошкоджені ({_currentReport.CorruptedCount})";
            TabNoAuthor.Content = $"📝 Без автора ({_currentReport.NoAuthorCount})";

            UpdateGridItemsSource();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Помилка запуску діагностики: {ex.Message}", "Помилка діагностики", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetBusyState(false);
        }
    }

    private void UpdateGridItemsSource()
    {
        if (_currentReport == null) return;

        if (TabMissingFiles.IsChecked == true)
        {
            IssuesDataGrid.ItemsSource = _currentReport.MissingFiles;
        }
        else if (TabCorrupted.IsChecked == true)
        {
            IssuesDataGrid.ItemsSource = _currentReport.CorruptedBooks;
        }
        else if (TabNoAuthor.IsChecked == true)
        {
            IssuesDataGrid.ItemsSource = _currentReport.NoAuthorBooks;
        }
    }

    private async void RefreshDiagnostic_Click(object sender, RoutedEventArgs e)
    {
        await LoadReportAsync(runDeepIntegrityCheck: false);
    }

    private async void DeepCheck_Click(object sender, RoutedEventArgs e)
    {
        await LoadReportAsync(runDeepIntegrityCheck: true);
    }

    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        UpdateGridItemsSource();
    }

    private async void CompactDatabase_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;

        var res = MessageBox.Show(
            "Очистити всі осиротілі FTS5-записи (від видалених книг) та виконати стиснення бази даних (VACUUM)?\n" +
            "Операція виконується у фоновому потоці без втрати жодних активних книг чи нотаток.",
            "Очищення та стиснення БД",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (res != MessageBoxResult.Yes) return;

        SetBusyState(true, "База: Очищення FTS5 та VACUUM...");
        try
        {
            var (removedBooksFts, removedPagesFts, beforeBytes, afterBytes) =
                await Task.Run(() => _database.PurgeOrphanedFtsAndCompactDatabaseAsync());

            double beforeMb = beforeBytes / (1024.0 * 1024.0);
            double afterMb = afterBytes / (1024.0 * 1024.0);
            double savedMb = Math.Max(0, beforeMb - afterMb);

            MessageBox.Show(
                $"Оптимізацію бази даних завершено!\n\n" +
                $"• Видалено осиротілих записів BooksFts: {removedBooksFts:N0}\n" +
                $"• Видалено осиротілих сторінок BookPagesFts: {removedPagesFts:N0}\n" +
                $"• Розмір БД: {beforeMb:F1} МБ ➔ {afterMb:F1} МБ (звільнено {savedMb:F1} МБ)",
                "БД стиснуто",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Помилка під час стиснення БД: {ex.Message}", "Помилка", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetBusyState(false);
        }

        await LoadReportAsync(runDeepIntegrityCheck: false);
    }

    private async void RebuildFts_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;

        var res = MessageBox.Show("Переіндексувати таблицю повнотекстового пошуку FTS5?\nЦе синхронізує індекси без втрати користувацьких даних.",
            "Переіндексація FTS5", MessageBoxButton.YesNo, MessageBoxImage.Question);

        if (res != MessageBoxResult.Yes) return;

        SetBusyState(true, "База: Переіндексація FTS5...");
        bool success = false;
        try
        {
            success = await Task.Run(() => _database.RebuildFts5IndexAsync());
        }
        finally
        {
            SetBusyState(false);
        }

        if (success)
        {
            MessageBox.Show("Індекс FTS5 успішно перебудовано!", "Успіх", MessageBoxButton.OK, MessageBoxImage.Information);
            await LoadReportAsync(runDeepIntegrityCheck: false);
        }
        else
        {
            MessageBox.Show("Не вдалося перебудувати FTS5 індекс.", "Помилка", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void RemoveMissing_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;

        if (_currentReport == null || _currentReport.MissingFilesCount == 0)
        {
            MessageBox.Show("Втрачених файлів у базі не знайдено.", "Інформація", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var res = MessageBox.Show($"Ви дійсно бажаєте видалити з бази {_currentReport.MissingFilesCount} записів, файлів яких більше немає на диску?\nЦе очистить каталог і FTS5 індекс від фантомних записів.",
            "Видалення втрачених записів", MessageBoxButton.YesNo, MessageBoxImage.Warning);

        if (res != MessageBoxResult.Yes) return;

        SetBusyState(true, "База: Видалення втрачених записів...");
        int removed = 0;
        try
        {
            var ids = _currentReport.MissingFiles.Select(f => f.BookId).ToList();
            removed = await Task.Run(() => _database.RemoveMissingBookRecordsAsync(ids));
        }
        finally
        {
            SetBusyState(false);
        }

        MessageBox.Show($"Видалено {removed} фантомних записів з каталогу.", "Готово", MessageBoxButton.OK, MessageBoxImage.Information);
        await LoadReportAsync(runDeepIntegrityCheck: false);
    }

    private async void RelocatePrefix_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;

        var promptOld = new PromptDialogWindow("Переприв'язка шляхів: Старий шлях", "Введіть старий префікс каталогу (наприклад, D:\\Books):");
        promptOld.Owner = this;
        if (promptOld.ShowDialog() != true || string.IsNullOrWhiteSpace(promptOld.ResponseText)) return;

        var promptNew = new PromptDialogWindow("Переприв'язка шляхів: Новий шлях", "Введіть новий префікс каталогу (наприклад, E:\\Books):");
        promptNew.Owner = this;
        if (promptNew.ShowDialog() != true || string.IsNullOrWhiteSpace(promptNew.ResponseText)) return;

        SetBusyState(true, "База: Переприв'язка шляхів...");
        int updated = 0;
        try
        {
            string oldP = promptOld.ResponseText.Trim();
            string newP = promptNew.ResponseText.Trim();
            updated = await Task.Run(() => _database.RelocateDirectoryPrefixAsync(oldP, newP));
        }
        finally
        {
            SetBusyState(false);
        }

        MessageBox.Show($"Оновлено шляхів для {updated} книг.", "Результат переприв'язки", MessageBoxButton.OK, MessageBoxImage.Information);
        await LoadReportAsync(runDeepIntegrityCheck: false);
    }

    private async void CleanCache_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;

        SetBusyState(true, "База: Очищення кешу...");
        (int count, long bytes) result = (0, 0);
        try
        {
            result = await Task.Run(() => _database.CleanOrphanedCacheFilesAsync());
        }
        finally
        {
            SetBusyState(false);
        }

        double freedMb = result.bytes / (1024.0 * 1024.0);
        MessageBox.Show($"Очищено {result.count} осиротілих файлів кешу.\nЗвільнено {freedMb:F2} МБ дискового простору.", "Очищення кешу", MessageBoxButton.OK, MessageBoxImage.Information);
        await LoadReportAsync(runDeepIntegrityCheck: false);
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
