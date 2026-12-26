namespace BookHub.Core.Reliability;

/// <summary>
/// Абстракція діалогів для бізнес-логіки та ViewModel.
/// Дозволяє показувати помилки користувачу в UI та уникати MessageBox.Show у тестах і --verify.
/// </summary>
public interface IDialogService
{
    void ShowInfo(string message, string title = "Інформація");
    void ShowWarning(string message, string title = "Попередження");
    void ShowError(string message, string title = "Помилка");
    bool Confirm(string message, string title = "Підтвердження");
}

/// <summary>
/// Реалізація IDialogService для headless-режимів (юніт-тести, --verify):
/// логує повідомлення замість блокування інтерфейсу через MessageBox.
/// </summary>
public sealed class LoggingDialogService : IDialogService
{
    public static readonly LoggingDialogService Instance = new();

    public void ShowInfo(string message, string title = "Інформація")
        => AppLogger.Info($"[{title}] {message}");

    public void ShowWarning(string message, string title = "Попередження")
        => AppLogger.Warn($"[{title}] {message}");

    public void ShowError(string message, string title = "Помилка")
        => AppLogger.Error($"[{title}] {message}");

    public bool Confirm(string message, string title = "Підтвердження")
    {
        AppLogger.Info($"[Confirm=false] [{title}] {message}");
        return false;
    }
}
