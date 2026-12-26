using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using BookHub.App.Services;

namespace BookHub.App.Views;

public partial class RestartCountdownDialogWindow : Window
{
    private readonly DispatcherTimer _timer;
    private int _remainingSeconds;
    private readonly bool _isEnglish;

    public bool ShouldRestart { get; private set; }

    public RestartCountdownDialogWindow(int countdownSeconds = 30)
    {
        InitializeComponent();
        _remainingSeconds = Math.Max(5, countdownSeconds);
        _isEnglish = !string.Equals(LocalizationService.CurrentLanguageCode, "uk", StringComparison.OrdinalIgnoreCase);

        CountdownProgressBar.Maximum = _remainingSeconds;
        CountdownProgressBar.Value = _remainingSeconds;

        ApplyLocalization();
        UpdateCountdownLabel();

        _timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _timer.Tick += OnTimerTick;
        Loaded += (_, _) => _timer.Start();
        Closed += (_, _) => _timer.Stop();
    }

    private void ApplyLocalization()
    {
        if (_isEnglish)
        {
            Title = "Application Restart — ReaderHub";
            TitleTextBlock.Text = "Library structure updated successfully!";
            MessageTextBlock.Text = "To fully apply the new hierarchy of sections, categories, and shelves, the application will automatically restart in:";
            CancelRestartButton.Content = "✕ Cancel Restart";
            RestartNowButton.Content = "🔄 Restart Now";
        }
        else
        {
            Title = "Перезавантаження програми — ReaderHub";
            TitleTextBlock.Text = "Структуру бібліотеки успішно оновлено!";
            MessageTextBlock.Text = "Для повного застосування нової ієрархії розділів, категорій та полиць програму буде автоматично перезавантажено через:";
            CancelRestartButton.Content = "✕ Відмінити перезавантаження";
            RestartNowButton.Content = "🔄 Перезавантажити вже";
        }
    }

    private void UpdateCountdownLabel()
    {
        CountdownBadgeTextBlock.Text = _isEnglish
            ? $"{_remainingSeconds} sec"
            : $"{_remainingSeconds} сек";
        CountdownProgressBar.Value = _remainingSeconds;
    }

    private void OnTimerTick(object? sender, EventArgs e)
    {
        _remainingSeconds--;
        if (_remainingSeconds <= 0)
        {
            _timer.Stop();
            ShouldRestart = true;
            DialogResult = true;
            Close();
            return;
        }

        UpdateCountdownLabel();
    }

    private void RestartNowButton_Click(object sender, RoutedEventArgs e)
    {
        _timer.Stop();
        ShouldRestart = true;
        DialogResult = true;
        Close();
    }

    private void CancelRestartButton_Click(object sender, RoutedEventArgs e)
    {
        _timer.Stop();
        ShouldRestart = false;
        DialogResult = false;
        Close();
    }

    public static void PromptAndRestartIfConfirmed(Window? owner, int countdownSeconds = 30)
    {
        var dlg = new RestartCountdownDialogWindow(countdownSeconds);
        if (owner != null && owner.IsLoaded)
        {
            dlg.Owner = owner;
        }

        if (dlg.ShowDialog() == true && dlg.ShouldRestart)
        {
            RestartApplication();
        }
    }

    public static void RestartApplication()
    {
        try
        {
            string? exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            {
                exePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ReaderHub.exe");
            }

            if (File.Exists(exePath))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = exePath,
                    WorkingDirectory = Path.GetDirectoryName(exePath) ?? AppDomain.CurrentDomain.BaseDirectory,
                    UseShellExecute = true
                });
            }
        }
        catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Debug(logEx, "RestartCountdownDialogWindow fallback."); }

        Application.Current?.Shutdown();
    }
}
