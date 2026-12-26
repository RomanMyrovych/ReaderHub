using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace BookHub.App.Views;

/// <summary>
/// Допоміжний клас (Attached Property) для форматування сніпетів пошуку з маркерами 【...】
/// у нативні елементи Run із золотисто-бурштиновим виділенням знайдених слів.
/// </summary>
public static class HighlightedSnippetTextBlock
{
    private static readonly SolidColorBrush HighlightBgBrush = CreateFrozenBrush(0xFF, 0xFA, 0xCC, 0x15); // #FACC15
    private static readonly SolidColorBrush HighlightFgBrush = CreateFrozenBrush(0xFF, 0x11, 0x18, 0x27); // #111827

    private static SolidColorBrush CreateFrozenBrush(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    public static readonly DependencyProperty FormattedSnippetProperty =
        DependencyProperty.RegisterAttached(
            "FormattedSnippet",
            typeof(string),
            typeof(HighlightedSnippetTextBlock),
            new PropertyMetadata(string.Empty, OnFormattedSnippetChanged));

    public static string GetFormattedSnippet(DependencyObject obj) =>
        (string)obj.GetValue(FormattedSnippetProperty);

    public static void SetFormattedSnippet(DependencyObject obj, string value) =>
        obj.SetValue(FormattedSnippetProperty, value);

    private static void OnFormattedSnippetChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock tb)
            return;

        tb.Inlines.Clear();
        string raw = e.NewValue as string ?? string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
            return;

        int pos = 0;
        while (pos < raw.Length)
        {
            int openIdx = raw.IndexOf('【', pos);
            if (openIdx < 0)
            {
                string tail = raw[pos..];
                if (tail.Length > 0)
                    tb.Inlines.Add(new Run(tail));
                break;
            }

            if (openIdx > pos)
            {
                tb.Inlines.Add(new Run(raw[pos..openIdx]));
            }

            int closeIdx = raw.IndexOf('】', openIdx + 1);
            if (closeIdx < 0)
            {
                tb.Inlines.Add(new Run(raw[(openIdx + 1)..]));
                break;
            }

            string matchedWord = raw[(openIdx + 1)..closeIdx];
            if (matchedWord.Length > 0)
            {
                var highlightRun = new Run(" " + matchedWord + " ")
                {
                    Background = HighlightBgBrush,
                    Foreground = HighlightFgBrush,
                    FontWeight = FontWeights.Bold
                };
                tb.Inlines.Add(highlightRun);
            }

            pos = closeIdx + 1;
        }
    }
}

public partial class GlobalSearchResultsView : UserControl
{
    public GlobalSearchResultsView()
    {
        InitializeComponent();
    }
}
