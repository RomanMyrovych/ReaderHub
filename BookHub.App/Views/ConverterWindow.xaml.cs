using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using BookHub.Core.Conversion;
using BookHub.Core.Plugins;
using Microsoft.Win32;

namespace BookHub.App.Views;

public partial class ConverterWindow : Window
{
    private readonly List<string> _inputFiles = [];
    private CancellationTokenSource? _cts;
    private bool _isRunning;

    public List<BookConversionResult> CompletedResults { get; } = [];
    public bool AddConvertedToLibrary => AddToLibraryCheck.IsChecked == true;

    public ConverterWindow(IEnumerable<string>? initialFilePaths = null)
    {
        InitializeComponent();

        if (initialFilePaths != null)
        {
            foreach (var p in initialFilePaths.Where(f => !string.IsNullOrWhiteSpace(f) && File.Exists(f)))
            {
                if (!_inputFiles.Contains(p, StringComparer.OrdinalIgnoreCase))
                    _inputFiles.Add(p);
            }
        }

        if (_inputFiles.Count > 0)
        {
            OutputFolderBox.Text = Path.GetDirectoryName(_inputFiles[0]) ?? string.Empty;
        }

        UpdateSelectedBooksSummary();
        UpdatePresetVisibility();
    }

    private void UpdateSelectedBooksSummary()
    {
        if (_inputFiles.Count == 0)
        {
            SelectedBooksSummaryText.Text = "Не обрано жодного файлу. Натисніть «Додати файл з диска...»";
            SelectedBooksListPreviewText.Text = "Підтримуються: FB2, EPUB, MOBI, AZW3, PDF, DJVU, MD, TXT, DOCX";
        }
        else if (_inputFiles.Count == 1)
        {
            SelectedBooksSummaryText.Text = $"Обрано книгу: {Path.GetFileName(_inputFiles[0])}";
            SelectedBooksListPreviewText.Text = _inputFiles[0];
        }
        else
        {
            SelectedBooksSummaryText.Text = $"Пакетна конвертація: обрано {_inputFiles.Count} книг(и)";
            SelectedBooksListPreviewText.Text = string.Join(", ", _inputFiles.Take(4).Select(Path.GetFileName));
        }
    }

    private void TargetFormatCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdatePresetVisibility();
    }

    private void UpdatePresetVisibility()
    {
        if (PresetPanel == null || TargetFormatCombo?.SelectedItem is not ComboBoxItem item)
            return;

        string tag = item.Tag?.ToString() ?? "epub";
        PresetPanel.IsEnabled = tag == "eink-pdf";
        PresetPanel.Opacity = tag == "eink-pdf" ? 1.0 : 0.55;
    }

    private void AddExternalFileButton_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Оберіть книги для конвертації",
            Multiselect = true,
            Filter = "Усі підтримувані книги (*.fb2;*.epub;*.mobi;*.azw;*.azw3;*.pdf;*.djvu;*.md;*.txt;*.docx)|*.fb2;*.epub;*.mobi;*.azw;*.azw3;*.pdf;*.djvu;*.md;*.txt;*.docx|Усі файли (*.*)|*.*"
        };

        if (dlg.ShowDialog() == true)
        {
            foreach (var f in dlg.FileNames)
            {
                if (File.Exists(f) && !_inputFiles.Contains(f, StringComparer.OrdinalIgnoreCase))
                {
                    _inputFiles.Add(f);
                }
            }

            if (string.IsNullOrWhiteSpace(OutputFolderBox.Text) && _inputFiles.Count > 0)
            {
                OutputFolderBox.Text = Path.GetDirectoryName(_inputFiles[0]) ?? string.Empty;
            }

            UpdateSelectedBooksSummary();
        }
    }

    private void BrowseOutputFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "Оберіть папку для збереження сконвертованих книг",
            Multiselect = false
        };

        if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
        {
            OutputFolderBox.Text = dlg.FolderName;
        }
    }

    private async void StartConversionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isRunning) return;

        if (_inputFiles.Count == 0)
        {
            MessageBox.Show("Будь ласка, оберіть принаймні один файл книги для конвертації.", "Конвертер ReaderHub", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        string targetFormat = (TargetFormatCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "epub";
        string pagePreset = (PagePresetCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "eink6";
        bool useAi = UseAiRepairCheck.IsChecked == true;
        bool autoCrop = AutoCropCheck.IsChecked == true;
        bool enhanceContrast = EnhanceContrastCheck.IsChecked == true;
        string customOutDir = OutputFolderBox.Text.Trim();

        _isRunning = true;
        _cts = new CancellationTokenSource();
        StartConversionButton.IsEnabled = false;
        CancelOrCloseButton.Content = "✕ Скасувати процес";
        CompletedResults.Clear();

        int successCount = 0;
        var errors = new List<string>();

        try
        {
            for (int i = 0; i < _inputFiles.Count; i++)
            {
                _cts.Token.ThrowIfCancellationRequested();
                string inFile = _inputFiles[i];
                string baseName = Path.GetFileNameWithoutExtension(inFile);
                string outDir = !string.IsNullOrWhiteSpace(customOutDir)
                    ? customOutDir
                    : (Path.GetDirectoryName(inFile) ?? AppContext.BaseDirectory);

                Directory.CreateDirectory(outDir);

                string outExt = BookConversionService.GetExtensionForTargetFormat(targetFormat);
                string suffix = targetFormat switch
                {
                    "clean-pdf" => "_clean",
                    "eink-pdf" => $"_{pagePreset}",
                    _ => ""
                };

                string outPath = Path.Combine(outDir, $"{baseName}{suffix}{outExt}");
                if (string.Equals(Path.GetFullPath(inFile), Path.GetFullPath(outPath), StringComparison.OrdinalIgnoreCase))
                {
                    outPath = Path.Combine(outDir, $"{baseName}_converted{outExt}");
                }

                var options = new BookConversionOptions
                {
                    InputPath = inFile,
                    OutputPath = outPath,
                    TargetFormat = targetFormat,
                    PagePreset = pagePreset,
                    UseAiStructureRepair = useAi,
                    AutoCropMargins = autoCrop,
                    EnhanceScanContrast = enhanceContrast,
                    AddConvertedToLibrary = AddToLibraryCheck.IsChecked == true
                };

                int fileIndex = i + 1;
                int totalFiles = _inputFiles.Count;

                var res = await BookConversionService.Shared.ConvertBookOutOfProcessAsync(
                    options,
                    (pct, msg) =>
                    {
                        Dispatcher.BeginInvoke(() =>
                        {
                            double overallPct = ((fileIndex - 1 + pct) / totalFiles) * 100.0;
                            ConversionProgressBar.Value = Math.Clamp(overallPct, 2, 100);
                            StatusText.Text = totalFiles > 1
                                ? $"[{fileIndex}/{totalFiles}] {Path.GetFileName(inFile)}: {msg}"
                                : msg;
                        });
                    },
                    _cts.Token);

                if (res.IsSuccess && res.Value != null)
                {
                    successCount++;
                    CompletedResults.Add(res.Value);
                }
                else
                {
                    errors.Add($"{Path.GetFileName(inFile)}: {res.ErrorMessage}");
                }
            }

            ConversionProgressBar.Value = 100;
            if (successCount > 0 && errors.Count == 0)
            {
                StatusText.Text = CompletedResults.Count == 1
                    ? $"✅ {CompletedResults[0].SummaryMessage}\nЗбережено: {CompletedResults[0].OutputPath}"
                    : $"✅ Успішно сконвертовано всі книги ({successCount} з {_inputFiles.Count})!";

                MessageBox.Show(
                    StatusText.Text,
                    "Конвертацію завершено",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);

                DialogResult = true;
                Close();
            }
            else if (successCount > 0)
            {
                StatusText.Text = $"⚠ Сконвертовано {successCount} з {_inputFiles.Count}. Помилки:\n" + string.Join("\n", errors.Take(3));
            }
            else
            {
                StatusText.Text = $"❌ Не вдалося сконвертувати: {string.Join("; ", errors)}";
            }
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "⏹ Конвертацію скасовано користувачем.";
            ConversionProgressBar.Value = 0;
        }
        finally
        {
            _isRunning = false;
            StartConversionButton.IsEnabled = true;
            CancelOrCloseButton.Content = "Закрити";
            _cts?.Dispose();
            _cts = null;
        }
    }

    private void CancelOrCloseButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isRunning && _cts != null)
        {
            _cts.Cancel();
            return;
        }

        DialogResult = CompletedResults.Count > 0;
        Close();
    }
}
