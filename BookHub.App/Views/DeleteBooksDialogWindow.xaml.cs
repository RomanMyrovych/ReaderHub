using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace BookHub.App.Views;

public enum DeleteBooksAction
{
    Cancel,
    SoftIgnore,
    PermanentDelete
}

public class DeleteBooksResult
{
    public DeleteBooksAction Action { get; set; }
    public bool DeleteDuplicatesOnDisk { get; set; }
}

public partial class DeleteBooksDialogWindow : Window
{
    public DeleteBooksResult Result { get; private set; } = new() { Action = DeleteBooksAction.Cancel };

    public DeleteBooksDialogWindow(int booksCount)
    {
        InitializeComponent();

        if (booksCount > 1)
        {
            TitleTextBlock.Text = $"Видалення книг ({booksCount})";
            SubtitleTextBlock.Text = $"Обрано книг: {booksCount}. Оберіть спосіб вилучення:";
        }
        else
        {
            TitleTextBlock.Text = "Видалення книги з бібліотеки";
            SubtitleTextBlock.Text = "Оберіть спосіб вилучення для обраної книги:";
        }

        UpdateVisualSelection();
    }

    public static DeleteBooksResult? Prompt(Window? owner, int booksCount)
    {
        var dlg = new DeleteBooksDialogWindow(booksCount);
        if (owner != null && owner.IsVisible)
        {
            dlg.Owner = owner;
        }
        else if (Application.Current.MainWindow != null && Application.Current.MainWindow.IsVisible)
        {
            dlg.Owner = Application.Current.MainWindow;
        }

        bool? res = dlg.ShowDialog();
        return res == true ? dlg.Result : null;
    }

    private void Radio_Checked(object sender, RoutedEventArgs e)
    {
        UpdateVisualSelection();
    }

    private void BorderIgnore_MouseDown(object sender, MouseButtonEventArgs e)
    {
        RadioIgnore.IsChecked = true;
    }

    private void BorderPermanent_MouseDown(object sender, MouseButtonEventArgs e)
    {
        RadioPermanent.IsChecked = true;
    }

    private void UpdateVisualSelection()
    {
        if (RadioIgnore == null || RadioPermanent == null || ConfirmButton == null) return;

        bool isIgnore = RadioIgnore.IsChecked == true;

        if (isIgnore)
        {
            BorderIgnore.BorderBrush = (Brush)FindResource("AccentBrush");
            BorderIgnore.BorderThickness = new Thickness(1.5);
            BorderPermanent.BorderBrush = (Brush)FindResource("BorderSubtleBrush");
            BorderPermanent.BorderThickness = new Thickness(1);

            ChkDeleteDuplicates.IsEnabled = false;

            ConfirmButton.Content = "Приховати книги";
            ConfirmButton.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0284C7"));
            ConfirmButton.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#38BDF8"));
        }
        else
        {
            BorderPermanent.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#EF4444"));
            BorderPermanent.BorderThickness = new Thickness(1.5);
            BorderIgnore.BorderBrush = (Brush)FindResource("BorderSubtleBrush");
            BorderIgnore.BorderThickness = new Thickness(1);

            ChkDeleteDuplicates.IsEnabled = true;

            ConfirmButton.Content = "Видалити назавжди";
            ConfirmButton.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#DC2626"));
            ConfirmButton.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#EF4444"));
        }
    }

    private void ConfirmButton_Click(object sender, RoutedEventArgs e)
    {
        Result = new DeleteBooksResult
        {
            Action = RadioIgnore.IsChecked == true ? DeleteBooksAction.SoftIgnore : DeleteBooksAction.PermanentDelete,
            DeleteDuplicatesOnDisk = RadioPermanent.IsChecked == true && ChkDeleteDuplicates.IsChecked == true
        };

        DialogResult = true;
        Close();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        Result = new DeleteBooksResult { Action = DeleteBooksAction.Cancel };
        DialogResult = false;
        Close();
    }
}
