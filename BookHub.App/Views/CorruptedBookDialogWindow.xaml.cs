using System;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using BookHub.Core.Models;
using BookHub.Core.Sanity;

namespace BookHub.App.Views
{
    public enum CorruptedDialogAction
    {
        Cancel,
        MarkAsCorrupted,
        Rescued
    }

    public partial class CorruptedBookDialogWindow : Window
    {
        private readonly BookRecord _book;
        private readonly ValidationResult _validation;

        public CorruptedDialogAction ResultAction { get; private set; } = CorruptedDialogAction.Cancel;
        public string? RescuedFilePath { get; private set; }
        public bool OriginalDeleted { get; private set; }

        public CorruptedBookDialogWindow(BookRecord book, ValidationResult validation)
        {
            InitializeComponent();
            _book = book;
            _validation = validation;

            BookTitleText.Text = $"Книга: {_book.Title}";
            FilePathText.Text = $"Шлях: {_book.FilePath}";
            ErrorReasonText.Text = $"{_validation.ErrorCode}: {_validation.ErrorMessage}";
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            ResultAction = CorruptedDialogAction.Cancel;
            DialogResult = false;
            Close();
        }

        private void BtnMarkCorrupted_Click(object sender, RoutedEventArgs e)
        {
            ResultAction = CorruptedDialogAction.MarkAsCorrupted;
            DialogResult = true;
            Close();
        }

        private async void BtnRescue_Click(object sender, RoutedEventArgs e)
        {
            bool deleteOriginal = ReplaceOriginalCheckBox.IsChecked == true;

            InitialControlsPanel.Visibility = Visibility.Collapsed;
            ProgressPanel.Visibility = Visibility.Visible;
            RescueProgressBar.Value = 5;
            RescueDetailsText.Text = "Запуск процесу порятунку...";

            try
            {
                var rescueExePath = FindRescueCliPath();
                if (!File.Exists(rescueExePath))
                {
                    MessageBox.Show(
                        $"Утиліту 'BookSafeRescue.exe' не знайдено за шляхом:\n{rescueExePath}\n\nБудь ласка, переконайтеся у наявності виконуваного файлу утиліти.",
                        "Помилка компонента",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);

                    InitialControlsPanel.Visibility = Visibility.Visible;
                    ProgressPanel.Visibility = Visibility.Collapsed;
                    return;
                }

                var psi = new ProcessStartInfo
                {
                    FileName = rescueExePath,
                    Arguments = $"--input \"{_book.FilePath}\" {(deleteOriginal ? "--delete-original" : "")}",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                using var proc = new Process { StartInfo = psi };

                string? rescuedPath = null;
                bool wasOriginalDeleted = false;
                string? failureMessage = null;

                proc.OutputDataReceived += (s, args) =>
                {
                    if (string.IsNullOrWhiteSpace(args.Data)) return;

                    var line = args.Data.Trim();

                    // Маяк прогресу: ::PROGRESS::0.45|Видобування розділу...
                    if (line.StartsWith("::PROGRESS::"))
                    {
                        var parts = line.Substring("::PROGRESS::".Length).Split('|', 2);
                        if (double.TryParse(parts[0], System.Globalization.CultureInfo.InvariantCulture, out double p))
                        {
                            Dispatcher.Invoke(() =>
                            {
                                RescueProgressBar.Value = Math.Clamp(p * 100.0, 0, 100);
                                if (parts.Length > 1)
                                {
                                    RescueDetailsText.Text = parts[1];
                                }
                            });
                        }
                    }
                    // Маяк успіху: ::RESULT::SUCCESS|NEW_PATH="..."|ORIGINAL_DELETED=TRUE
                    else if (line.StartsWith("::RESULT::SUCCESS"))
                    {
                        var matchPath = Regex.Match(line, @"NEW_PATH=""([^""]+)""");
                        if (matchPath.Success)
                        {
                            rescuedPath = matchPath.Groups[1].Value;
                        }
                        wasOriginalDeleted = line.Contains("ORIGINAL_DELETED=TRUE");
                    }
                    // Маяк невдачі: ::RESULT::FAILED|CODE=...|MESSAGE=...
                    else if (line.StartsWith("::RESULT::FAILED"))
                    {
                        var matchMsg = Regex.Match(line, @"MESSAGE=(.*)");
                        failureMessage = matchMsg.Success ? matchMsg.Groups[1].Value : line;
                    }
                };

                proc.Start();
                proc.BeginOutputReadLine();

                await proc.WaitForExitAsync();

                if (proc.ExitCode == 0 && !string.IsNullOrWhiteSpace(rescuedPath) && File.Exists(rescuedPath))
                {
                    RescuedFilePath = rescuedPath;
                    OriginalDeleted = wasOriginalDeleted;
                    ResultAction = CorruptedDialogAction.Rescued;

                    RescueProgressBar.Value = 100;
                    RescueDetailsText.Text = "Порятунок успішно завершено!";
                    await Task.Delay(400);

                    DialogResult = true;
                    Close();
                }
                else
                {
                    string err = failureMessage ?? $"Процес завершився з кодом {proc.ExitCode}.";
                    MessageBox.Show(
                        $"Не вдалося автоматично відновити файл:\n{err}",
                        "Помилка відновлення",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);

                    InitialControlsPanel.Visibility = Visibility.Visible;
                    ProgressPanel.Visibility = Visibility.Collapsed;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    $"Критична помилка при запуску рятувальника:\n{ex.Message}",
                    "Збій процесу",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);

                InitialControlsPanel.Visibility = Visibility.Visible;
                ProgressPanel.Visibility = Visibility.Collapsed;
            }
        }

        private static string FindRescueCliPath()
        {
            var baseDir = AppDomain.CurrentDomain.BaseDirectory;

            // 1. Поруч із головним exe (портативна збірка)
            var direct = Path.Combine(baseDir, "BookSafeRescue.exe");
            if (File.Exists(direct)) return direct;

            // 2. У папці tools/cli
            var tools = Path.Combine(baseDir, "tools", "BookSafeRescue.exe");
            if (File.Exists(tools)) return tools;

            // 3. У Debug/Release дереві вихідного коду розробника
            var devRelease = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "BookSafeRescue", "bin", "Release", "net9.0-windows10.0.19041.0", "BookSafeRescue.exe"));
            if (File.Exists(devRelease)) return devRelease;

            var devDebug = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "BookSafeRescue", "bin", "Debug", "net9.0-windows10.0.19041.0", "BookSafeRescue.exe"));
            if (File.Exists(devDebug)) return devDebug;

            return direct;
        }
    }
}
