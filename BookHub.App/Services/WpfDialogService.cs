using System.Windows;
using BookHub.Core.Reliability;

namespace BookHub.App.Services;

/// <summary>
/// WPF-реалізація IDialogService. Автоматично логує попередження та помилки в AppLogger.
/// </summary>
public sealed class WpfDialogService : IDialogService
{
    public static readonly WpfDialogService Instance = new();

    public void ShowInfo(string message, string title = "Інформація")
    {
        AppLogger.Info($"[{title}] {message}");
        MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Information);
    }

    public void ShowWarning(string message, string title = "Попередження")
    {
        AppLogger.Warn($"[{title}] {message}");
        MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    public void ShowError(string message, string title = "Помилка")
    {
        AppLogger.Error($"[{title}] {message}");
        MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Error);
    }

    public bool Confirm(string message, string title = "Підтвердження")
    {
        return MessageBox.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
    }
}
