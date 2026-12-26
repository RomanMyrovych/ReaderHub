using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using BookHub.Core.Data;
using BookHub.Core.Models;
using BookHub.Core.Observability;

namespace BookHub.App.Views;

public partial class DuplicatesWindow : Window
{
    private readonly LibraryDatabase _database;
    private readonly Func<Task> _onMergedCallback;
    private List<DuplicateGroup> _groups = new();

    public DuplicatesWindow(LibraryDatabase database, Func<Task> onMergedCallback)
    {
        InitializeComponent();
        _database = database;
        _onMergedCallback = onMergedCallback;
        Loaded += async (_, _) => await RefreshGroupsAsync();
    }

    private async Task RefreshGroupsAsync()
    {
        using var scope = DevObservabilityEngine.Instance.BeginTrackedOperation("DuplicatesWindow.RefreshGroups");
        try
        {
            foreach (var oldGroup in _groups)
            {
                oldGroup.SelectionStateChanged -= UpdateSelectionSummary;
            }

            _groups = await _database.FindDuplicatesAsync();
            foreach (var group in _groups)
            {
                group.SelectionStateChanged += UpdateSelectionSummary;
            }

            GroupsListBox.ItemsSource = _groups;
            StatusText.Text = _groups.Count == 0
                ? "✅ Дублікатів у бібліотеці не виявлено."
                : $"Виявлено груп потенційних дублікатів: {_groups.Count}";

            UpdateSelectionSummary();
        }
        catch (Exception ex)
        {
            DevObservabilityEngine.Instance.InterceptException(ex, nameof(RefreshGroupsAsync));
            StatusText.Text = $"⚠️ Помилка пошуку дублікатів: {ex.Message}";
        }
    }

    private void UpdateSelectionSummary()
    {
        int totalGroups = _groups.Count;
        int selectedGroups = 0;
        int selectedDuplicateItems = 0;
        long reclaimableBytes = 0;

        foreach (var g in _groups)
        {
            var dups = g.GetSelectedDuplicateBooks();
            if (dups.Count > 0)
            {
                selectedGroups++;
                selectedDuplicateItems += dups.Count;
                reclaimableBytes += dups.Sum(b => b.FileSize);
            }
        }

        double reclaimMb = reclaimableBytes / (1024.0 * 1024.0);
        SelectionSummaryText.Text = totalGroups == 0
            ? "Дублікатів немає"
            : $"Виділено груп: {selectedGroups} з {totalGroups}  •  Дублікатів до обробки: {selectedDuplicateItems} ({reclaimMb:F1} МБ)";

        bool hasSelection = selectedDuplicateItems > 0;
        MergeSelectedButton.IsEnabled = hasSelection;
        DeleteDuplicatesButton.IsEnabled = hasSelection;
    }

    private void SelectAllButton_Click(object sender, RoutedEventArgs e)
    {
        foreach (var g in _groups)
        {
            g.IsSelected = true;
        }
        UpdateSelectionSummary();
    }

    private void DeselectAllButton_Click(object sender, RoutedEventArgs e)
    {
        foreach (var g in _groups)
        {
            g.IsSelected = false;
        }
        UpdateSelectionSummary();
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        await RefreshGroupsAsync();
    }

    private void MakePrimaryButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is DuplicateBookItem item && item.ParentGroup != null)
        {
            item.ParentGroup.SetPrimaryItem(item);
            UpdateSelectionSummary();
        }
    }

    private async void MergeGroupButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is DuplicateGroup group)
        {
            var primary = group.GetPrimaryBook();
            var selectedDups = group.GetSelectedDuplicateBooks();
            if (selectedDups.Count == 0)
            {
                selectedDups = group.Items.Where(i => !i.IsPrimary).Select(i => i.Book).ToList();
            }

            if (primary != null && selectedDups.Count > 0)
            {
                using var scope = DevObservabilityEngine.Instance.BeginTrackedOperation("DuplicatesWindow.MergeSingleGroup", primary.FilePath);
                await _database.MergeDuplicateBooksAsync(primary.Id, selectedDups.Select(b => b.Id));
                DevObservabilityEngine.Instance.RecordTesterAction("MergeSingleDuplicateGroup", $"{primary.Title} ({selectedDups.Count} dups)");
                await RefreshGroupsAsync();
                await _onMergedCallback();
            }
        }
    }

    private async void DeleteGroupDuplicatesButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is DuplicateGroup group)
        {
            var primary = group.GetPrimaryBook();
            var selectedDups = group.GetSelectedDuplicateBooks();
            if (selectedDups.Count == 0)
            {
                selectedDups = group.Items.Where(i => !i.IsPrimary).Select(i => i.Book).ToList();
            }

            if (primary != null && selectedDups.Count > 0)
            {
                await ExecuteDeleteDuplicatesForGroupsAsync(new[] { (primary, selectedDups) });
            }
        }
    }

    private async void MergeSelectedButton_Click(object sender, RoutedEventArgs e)
    {
        var batches = new List<(BookRecord Primary, List<BookRecord> Duplicates)>();
        foreach (var g in _groups)
        {
            var primary = g.GetPrimaryBook();
            var dups = g.GetSelectedDuplicateBooks();
            if (primary != null && dups.Count > 0)
            {
                batches.Add((primary, dups));
            }
        }

        if (batches.Count == 0)
        {
            MessageBox.Show("Не вибрано жодного дубліката для злиття. Відмітьте потрібні позиції чекбоксами.",
                "Злиття дублікатів", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        int totalDups = batches.Sum(b => b.Duplicates.Count);
        var confirm = MessageBox.Show(
            $"Вибрано груп: {batches.Count} (записів-дублікатів для злиття: {totalDups}).\n\n" +
            "Під час злиття теги, нотатки, закладки, полиці та максимальний прогрес читання будуть перенесені в основний запис кожної групи, а дублюючі записи в каталозі буде прибрано.\n\nПродовжити?",
            "Підтвердження пакетного злиття",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;

        using var scope = DevObservabilityEngine.Instance.BeginTrackedOperation("DuplicatesWindow.MergeSelectedBatch");
        try
        {
            MergeSelectedButton.IsEnabled = false;
            DeleteDuplicatesButton.IsEnabled = false;

            foreach (var (primary, dups) in batches)
            {
                await _database.MergeDuplicateBooksAsync(primary.Id, dups.Select(d => d.Id));
            }

            DevObservabilityEngine.Instance.RecordTesterAction("MergeBatchDuplicates", $"Groups={batches.Count}, Dups={totalDups}");
            await RefreshGroupsAsync();
            await _onMergedCallback();
            StatusText.Text = $"✅ Успішно злито дублікатів: {totalDups} (груп: {batches.Count}).";
        }
        catch (Exception ex)
        {
            DevObservabilityEngine.Instance.InterceptException(ex, nameof(MergeSelectedButton_Click));
            MessageBox.Show($"Помилка під час пакетного злиття: {ex.Message}", "Помилка", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void DeleteDuplicatesButton_Click(object sender, RoutedEventArgs e)
    {
        var batches = new List<(BookRecord Primary, List<BookRecord> Duplicates)>();
        foreach (var g in _groups)
        {
            var primary = g.GetPrimaryBook();
            var dups = g.GetSelectedDuplicateBooks();
            if (primary != null && dups.Count > 0)
            {
                batches.Add((primary, dups));
            }
        }

        if (batches.Count == 0)
        {
            MessageBox.Show("Не вибрано жодного дубліката для видалення. Відмітьте потрібні позиції чекбоксами.",
                "Видалення дублікатів", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        await ExecuteDeleteDuplicatesForGroupsAsync(batches);
    }

    private async Task ExecuteDeleteDuplicatesForGroupsAsync(IReadOnlyList<(BookRecord Primary, List<BookRecord> Duplicates)> batches)
    {
        int totalDups = batches.Sum(b => b.Duplicates.Count);
        double totalMb = batches.SelectMany(b => b.Duplicates).Sum(d => d.FileSize) / (1024.0 * 1024.0);

        var choice = MessageBox.Show(
            $"Вибрано дублікатів для видалення: {totalDups} ({totalMb:F1} МБ).\n" +
            "Основний запис (★ ОСНОВНИЙ) у кожній групі гарантовано залишається недоторканим.\n\n" +
            "• Натисніть [ТАК / Yes], щоб видалити дублікати з бази даних І перемістити їхні зайві файли-копії у Кошик Windows.\n" +
            "• Натисніть [НІ / No], щоб видалити дублікати ТІЛЬКИ з бази каталогу (не чіпаючи файли на диску).\n" +
            "• Натисніть [СКАСУВАТИ / Cancel], щоб відмінити дію.",
            "Режим видалення дублікатів",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Warning);

        if (choice == MessageBoxResult.Cancel) return;
        bool moveFilesToRecycleBin = (choice == MessageBoxResult.Yes);

        using var scope = DevObservabilityEngine.Instance.BeginTrackedOperation("DuplicatesWindow.DeleteSelectedDuplicates");
        try
        {
            MergeSelectedButton.IsEnabled = false;
            DeleteDuplicatesButton.IsEnabled = false;

            int totalDeletedDb = 0;
            int totalDeletedFiles = 0;

            foreach (var (primary, dups) in batches)
            {
                var (dbCount, fileCount) = await _database.DeleteDuplicateBooksAsync(
                    primary.Id,
                    dups.Select(d => d.Id),
                    moveFilesToRecycleBin);
                totalDeletedDb += dbCount;
                totalDeletedFiles += fileCount;
            }

            DevObservabilityEngine.Instance.RecordIntegrityAudit(
                "DuplicateDeletionAudit",
                $"Groups={batches.Count}",
                true,
                $"DeletedDb={totalDeletedDb}, RecycledFiles={totalDeletedFiles}, RecycleMode={moveFilesToRecycleBin}");

            await RefreshGroupsAsync();
            await _onMergedCallback();
            StatusText.Text = moveFilesToRecycleBin
                ? $"✅ Видалено з БД: {totalDeletedDb} зап., переміщено у Кошик Windows: {totalDeletedFiles} файлів."
                : $"✅ Видалено з каталогу БД: {totalDeletedDb} дублюючих записів (файли на диску збережено).";
        }
        catch (Exception ex)
        {
            DevObservabilityEngine.Instance.InterceptException(ex, nameof(ExecuteDeleteDuplicatesForGroupsAsync));
            MessageBox.Show($"Помилка видалення дублікатів: {ex.Message}", "Помилка", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
