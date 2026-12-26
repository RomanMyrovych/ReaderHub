using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using BookHub.Core.Models;

namespace BookHub.App.Views
{
    public class HierarchyParentOption
    {
        public long Id { get; set; }
        public string DisplayText { get; set; } = string.Empty;
        public object? Tag { get; set; }
    }

    public partial class CreateHierarchyItemDialogWindow : Window
    {
        public string ResultName { get; private set; } = string.Empty;
        public long ResultParentId { get; private set; }

        public CreateHierarchyItemDialogWindow()
        {
            InitializeComponent();
        }

        public static (bool Success, string Name) ShowForSection(Window? owner)
        {
            var dlg = new CreateHierarchyItemDialogWindow();
            dlg.Owner = owner ?? Application.Current.MainWindow;
            dlg.IconTextBlock.Text = "📁 ";
            dlg.TitleTextBlock.Text = "Створення розділу бібліотеки";
            dlg.SubtitleTextBlock.Text = "Введіть назву нового розділу верхнього рівня:";
            dlg.ParentSelectionPanel.Visibility = Visibility.Collapsed;
            dlg.ItemNameLabelTextBlock.Text = "Назва розділу:";

            dlg.NameTextBox.Focus();

            if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.ResultName))
            {
                return (true, dlg.ResultName);
            }
            return (false, string.Empty);
        }

        public static (bool Success, long SectionId, string Name) ShowForCategory(
            Window? owner,
            IEnumerable<LibrarySection> sections,
            long? defaultSectionId = null)
        {
            var validSections = sections.Where(s => s.Id > 0).ToList();
            if (validSections.Count == 0)
            {
                MessageBox.Show(
                    "У бібліотеці ще немає жодного розділу. Спочатку створіть розділ.",
                    "Потрібен розділ",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return (false, 0, string.Empty);
            }

            var dlg = new CreateHierarchyItemDialogWindow();
            dlg.Owner = owner ?? Application.Current.MainWindow;
            dlg.IconTextBlock.Text = "📂 ";
            dlg.TitleTextBlock.Text = "Створення категорії";
            dlg.SubtitleTextBlock.Text = "Оберіть розділ та введіть назву нової категорії:";
            dlg.ParentLabelTextBlock.Text = "Додати в розділ:";
            dlg.ItemNameLabelTextBlock.Text = "Назва категорії:";

            var options = validSections.Select(s => new HierarchyParentOption
            {
                Id = s.Id,
                DisplayText = $"{s.Icon} {s.Name}",
                Tag = s
            }).ToList();

            dlg.ParentComboBox.ItemsSource = options;
            var selectedOpt = options.FirstOrDefault(o => o.Id == defaultSectionId) ?? options.First();
            dlg.ParentComboBox.SelectedItem = selectedOpt;

            dlg.NameTextBox.Focus();

            if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.ResultName))
            {
                return (true, dlg.ResultParentId, dlg.ResultName);
            }
            return (false, 0, string.Empty);
        }

        public static (bool Success, long CategoryId, string Name) ShowForShelf(
            Window? owner,
            IEnumerable<LibrarySection> sections,
            long? defaultCategoryId = null)
        {
            var validSections = sections.Where(s => s.Id > 0).ToList();
            var options = new List<HierarchyParentOption>();

            foreach (var sec in validSections)
            {
                foreach (var cat in sec.Categories.Where(c => c.Id > 0))
                {
                    options.Add(new HierarchyParentOption
                    {
                        Id = cat.Id,
                        DisplayText = $"{sec.Name} ➔ {cat.Icon} {cat.Name}",
                        Tag = cat
                    });
                }
            }

            if (options.Count == 0)
            {
                MessageBox.Show(
                    "У бібліотеці ще немає жодної категорії. Спочатку створіть розділ і категорію.",
                    "Потрібна категорія",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return (false, 0, string.Empty);
            }

            var dlg = new CreateHierarchyItemDialogWindow();
            dlg.Owner = owner ?? Application.Current.MainWindow;
            dlg.IconTextBlock.Text = "📖 ";
            dlg.TitleTextBlock.Text = "Створення полиці";
            dlg.SubtitleTextBlock.Text = "Оберіть категорію та введіть назву нової полиці:";
            dlg.ParentLabelTextBlock.Text = "Додати в категорію:";
            dlg.ItemNameLabelTextBlock.Text = "Назва полиці:";

            dlg.ParentComboBox.ItemsSource = options;
            var selectedOpt = options.FirstOrDefault(o => o.Id == defaultCategoryId) ?? options.First();
            dlg.ParentComboBox.SelectedItem = selectedOpt;

            dlg.NameTextBox.Focus();

            if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.ResultName))
            {
                return (true, dlg.ResultParentId, dlg.ResultName);
            }
            return (false, 0, string.Empty);
        }

        private void BtnSave_Click(object sender, RoutedEventArgs e)
        {
            var name = NameTextBox.Text?.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                MessageBox.Show("Введіть назву.", "Перевірка", MessageBoxButton.OK, MessageBoxImage.Warning);
                NameTextBox.Focus();
                return;
            }

            if (ParentSelectionPanel.Visibility == Visibility.Visible)
            {
                if (ParentComboBox.SelectedItem is not HierarchyParentOption parentOpt || parentOpt.Id <= 0)
                {
                    MessageBox.Show("Оберіть батьківський елемент із списку.", "Перевірка", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                ResultParentId = parentOpt.Id;
            }

            ResultName = name;
            DialogResult = true;
            Close();
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private void NameTextBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                BtnSave_Click(sender, e);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                BtnCancel_Click(sender, e);
                e.Handled = true;
            }
        }
    }
}
