using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using BookHub.Core.Data;
using BookHub.Core.Models;
using BookHub.Core.Plugins;
using BookHub.Core.Services;

namespace BookHub.App.Views;

public partial class OnlineVerificationDialogWindow : Window
{
    private readonly BookRecord _book;
    private readonly LibraryDatabase _database;
    private CancellationTokenSource? _cts;

    public bool ChangesApplied { get; private set; }
    public string VerifiedBadgeText { get; private set; } = string.Empty;

    public OnlineVerificationDialogWindow(BookRecord book, LibraryDatabase database)
    {
        InitializeComponent();
        _book = book;
        _database = database;

        PopulateCurrentFields();
        Loaded += async (_, _) => await RunOnlineVerificationAsync();
    }

    private void PopulateCurrentFields()
    {
        CurrentTitleBox.Text = _book.Title;
        CurrentAuthorBox.Text = _book.Author;
        CurrentYearBox.Text = _book.PublishYear?.ToString() ?? string.Empty;
        CurrentPublisherBox.Text = _book.Publisher ?? string.Empty;
        CurrentIsbnBox.Text = _book.Isbn ?? string.Empty;
        CurrentLanguageBox.Text = _book.Language ?? string.Empty;
        CurrentDescriptionBox.Text = _book.Description ?? string.Empty;
    }

    private async Task RunOnlineVerificationAsync()
    {
        _cts?.Cancel();
        _cts = new CancellationTokenSource();

        RetrySearchButton.IsEnabled = false;
        ConfirmApplyButton.IsEnabled = false;
        VerificationBannerTitleText.Text = "🔍 Пошук у відкритих реєстрах (OpenLibrary / Google Books / CrossRef)...";
        VerificationBannerReasonText.Text = "Зчитування перших сторінок книги та арбітраж видань через Qwen2.5-Coder-1.5B...";

        try
        {
            var res = await OnlineMetadataVerifierService.Shared.VerifyBookOnlineAsync(
                _book,
                status => Dispatcher.BeginInvoke(() => VerificationBannerReasonText.Text = status),
                _cts.Token);

            if (!res.IsSuccess || res.Value == null || res.Value.Candidates.Count == 0)
            {
                VerificationBannerTitleText.Text = "⚠ Збігів у відкритих реєстрах не знайдено";
                VerificationBannerReasonText.Text = res.ErrorMessage ?? "Спробуйте перевірити назву книги або підключення до мережі.";
                return;
            }

            var report = res.Value;
            CandidatesCombo.ItemsSource = report.Candidates;
            CandidatesCombo.SelectedIndex = Math.Clamp(report.RecommendedIndex, 0, report.Candidates.Count - 1);

            var best = report.RecommendedCandidate!;
            int pct = (int)Math.Round(best.Confidence * 100);
            VerificationBannerTitleText.Text = $"🌐 Знайдено збіг у мережі ({best.SourceName}, {pct}% впевненості)";
            VerificationBannerReasonText.Text = !string.IsNullOrWhiteSpace(report.DisambiguationSummary)
                ? report.DisambiguationSummary
                : best.MatchReason;

            ConfirmApplyButton.IsEnabled = true;
        }
        catch (Exception ex)
        {
            VerificationBannerTitleText.Text = "❌ Помилка мережевої верифікації";
            VerificationBannerReasonText.Text = ex.Message;
        }
        finally
        {
            RetrySearchButton.IsEnabled = true;
        }
    }

    private void CandidatesCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CandidatesCombo.SelectedItem is not OnlineMetadataCandidate cand)
            return;

        OnlineTitleBox.Text = cand.Title;
        OnlineAuthorBox.Text = cand.Author;
        OnlineYearBox.Text = cand.PublishYear?.ToString() ?? string.Empty;
        OnlinePublisherBox.Text = cand.Publisher ?? string.Empty;
        OnlineIsbnBox.Text = cand.Isbn ?? string.Empty;
        OnlineLanguageBox.Text = cand.Language ?? cand.CategoryOrSubject ?? string.Empty;
        OnlineDescriptionBox.Text = cand.Description ?? string.Empty;

        // Автоматично відмічаємо чекбокси лише для тих полів, де в мережі є непорожні дані
        ApplyTitleCheck.IsChecked = !string.IsNullOrWhiteSpace(cand.Title);
        ApplyAuthorCheck.IsChecked = !string.IsNullOrWhiteSpace(cand.Author) && !cand.Author.Contains("Невідомий", StringComparison.OrdinalIgnoreCase);
        ApplyYearCheck.IsChecked = cand.PublishYear.HasValue;
        ApplyPublisherCheck.IsChecked = !string.IsNullOrWhiteSpace(cand.Publisher);
        ApplyIsbnCheck.IsChecked = !string.IsNullOrWhiteSpace(cand.Isbn);
        ApplyLanguageCheck.IsChecked = !string.IsNullOrWhiteSpace(cand.Language);
        ApplyDescriptionCheck.IsChecked = !string.IsNullOrWhiteSpace(cand.Description);

        int pct = (int)Math.Round(cand.Confidence * 100);
        VerificationBannerTitleText.Text = $"🌐 Обрано видання: {cand.SourceName} ({pct}% впевненості)";
        VerificationBannerReasonText.Text = cand.MatchReason;
    }

    private void SelectAllFields_Click(object sender, RoutedEventArgs e) => SetAllChecks(true);
    private void UnselectAllFields_Click(object sender, RoutedEventArgs e) => SetAllChecks(false);

    private void SetAllChecks(bool state)
    {
        ApplyTitleCheck.IsChecked = state;
        ApplyAuthorCheck.IsChecked = state;
        ApplyYearCheck.IsChecked = state;
        ApplyPublisherCheck.IsChecked = state;
        ApplyIsbnCheck.IsChecked = state;
        ApplyLanguageCheck.IsChecked = state;
        ApplyDescriptionCheck.IsChecked = state;
    }

    private async void RetrySearchButton_Click(object sender, RoutedEventArgs e)
    {
        await RunOnlineVerificationAsync();
    }

    private async void ConfirmApplyButton_Click(object sender, RoutedEventArgs e)
    {
        if (ApplyTitleCheck.IsChecked == true && !string.IsNullOrWhiteSpace(OnlineTitleBox.Text))
            _book.Title = OnlineTitleBox.Text.Trim();

        if (ApplyAuthorCheck.IsChecked == true && !string.IsNullOrWhiteSpace(OnlineAuthorBox.Text))
            _book.Author = OnlineAuthorBox.Text.Trim();

        if (ApplyYearCheck.IsChecked == true && int.TryParse(OnlineYearBox.Text.Trim(), out int yr))
            _book.PublishYear = yr;

        if (ApplyPublisherCheck.IsChecked == true && !string.IsNullOrWhiteSpace(OnlinePublisherBox.Text))
            _book.Publisher = OnlinePublisherBox.Text.Trim();

        if (ApplyIsbnCheck.IsChecked == true && !string.IsNullOrWhiteSpace(OnlineIsbnBox.Text))
            _book.Isbn = OnlineIsbnBox.Text.Trim();

        if (ApplyLanguageCheck.IsChecked == true && !string.IsNullOrWhiteSpace(OnlineLanguageBox.Text))
            _book.Language = OnlineLanguageBox.Text.Trim();

        if (ApplyDescriptionCheck.IsChecked == true && !string.IsNullOrWhiteSpace(OnlineDescriptionBox.Text))
            _book.Description = OnlineDescriptionBox.Text.Trim();

        _book.IsMetadataEnriched = 1;

        await _database.UpdateBookFullMetadataAsync(_book);

        if (CandidatesCombo.SelectedItem is OnlineMetadataCandidate cand)
        {
            VerifiedBadgeText = $"🌐 Верифіковано ({cand.SourceName}, {Math.Round(cand.Confidence * 100)}%)";
        }
        else
        {
            VerifiedBadgeText = "🌐 Верифіковано в мережі";
        }

        ChangesApplied = true;
        DialogResult = true;
        Close();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
        DialogResult = false;
        Close();
    }
}
