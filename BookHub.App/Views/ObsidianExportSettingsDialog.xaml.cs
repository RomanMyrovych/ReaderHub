using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using BookHub.Core.Services;
using Microsoft.Win32;

namespace BookHub.App.Views;

public partial class ObsidianExportSettingsDialog : Window
{
    private readonly UserSettingsService _settingsService;
    private bool _isInitializing = true;

    public ObsidianExportSettingsDialog(UserSettingsService settingsService)
    {
        InitializeComponent();
        _settingsService = settingsService;

        var s = _settingsService.Current;
        if (string.IsNullOrWhiteSpace(s.ObsidianVaultPath))
        {
            string defaultVault = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Obsidian Vault");
            VaultPathTextBox.Text = defaultVault;
        }
        else
        {
            VaultPathTextBox.Text = s.ObsidianVaultPath;
        }
        ObsidianAppPathTextBox.Text = string.IsNullOrWhiteSpace(s.ObsidianAppPath)
            ? ObsidianExporterService.DetectObsidianExecutablePath()
            : s.ObsidianAppPath;

        if (string.Equals(s.ObsidianExportMode, "NewNote", StringComparison.OrdinalIgnoreCase))
            NewNoteModeRadio.IsChecked = true;
        else
            AppendModeRadio.IsChecked = true;

        TemplateTextBox.Text = string.IsNullOrWhiteSpace(s.ObsidianNoteTemplate)
            ? ObsidianExporterService.DefaultTemplate
            : s.ObsidianNoteTemplate;

        _isInitializing = false;
        UpdatePreview();
    }

    private void BrowseVault_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "Виберіть папку сховища Obsidian (Vault)",
            InitialDirectory = Directory.Exists(VaultPathTextBox.Text) ? VaultPathTextBox.Text : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        };

        if (dlg.ShowDialog() == true)
        {
            VaultPathTextBox.Text = dlg.FolderName;
        }
    }

    private void BrowseAppPath_Click(object sender, RoutedEventArgs e)
    {
        string detected = ObsidianExporterService.DetectObsidianExecutablePath(ObsidianAppPathTextBox.Text);
        string initialDir = !string.IsNullOrWhiteSpace(detected)
            ? Path.GetDirectoryName(detected) ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        var dlg = new OpenFileDialog
        {
            Title = "Виберіть виконуваний файл Obsidian",
            Filter = "Obsidian (Obsidian.exe)|Obsidian.exe|Всі файли (*.*)|*.*",
            InitialDirectory = Directory.Exists(initialDir)
                ? initialDir
                : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
        };

        if (dlg.ShowDialog() == true)
        {
            ObsidianAppPathTextBox.Text = dlg.FileName;
        }
    }

    private void InsertPlaceholder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string placeholder)
        {
            int caret = TemplateTextBox.CaretIndex;
            string current = TemplateTextBox.Text ?? string.Empty;
            TemplateTextBox.Text = current.Insert(caret, placeholder);
            TemplateTextBox.CaretIndex = caret + placeholder.Length;
            TemplateTextBox.Focus();
        }
    }

    private void SettingsChanged(object? sender, EventArgs? e)
    {
        if (!_isInitializing)
        {
            UpdatePreview();
        }
    }

    private void UpdatePreview()
    {
        if (PreviewTextBox == null) return;

        string tpl = TemplateTextBox.Text;
        PreviewTextBox.Text = ObsidianExporterService.FormatTemplate(
            tpl,
            quote: "Вторая нормальная форма (2НФ): каждый неключевой столбец неприводимо зависит от первичного ключа.",
            title: "Go: разработка приложений в микросервисной архитектуре с нуля",
            author: "Юлия Попова",
            page: 51,
            totalPages: 322,
            fileName: "go-razrabotka-prilozhenij.pdf",
            filePath: @"D:\Books\go-razrabotka-prilozhenij.pdf",
            isbn: "978-5-9775-2120-8",
            doi: null,
            publisher: "БХВ-Петербург",
            year: 2026,
            fileHash: "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855");
    }

    private void ResetDefault_Click(object sender, RoutedEventArgs e)
    {
        TemplateTextBox.Text = ObsidianExporterService.DefaultTemplate;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var s = _settingsService.Current;
        s.ObsidianVaultPath = VaultPathTextBox.Text.Trim();
        s.ObsidianAppPath = ObsidianAppPathTextBox.Text.Trim();
        s.ObsidianExportMode = NewNoteModeRadio.IsChecked == true ? "NewNote" : "Append";
        s.ObsidianNoteTemplate = TemplateTextBox.Text;

        _settingsService.Save();
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
