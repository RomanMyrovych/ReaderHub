using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BookHub.Core.Models;

namespace BookHub.App.Services;

public sealed class TypographySettings
{
    public string FontFamily { get; set; } = "Georgia";
    public double FontSize { get; set; } = 16.0;
    public double LineHeightMultiplier { get; set; } = 1.5;
    public double ParagraphSpacing { get; set; } = 10.0;
    public TextAlignment Alignment { get; set; } = TextAlignment.Justify;
    public Brush? ForegroundBrush { get; set; }
    public string? HighlightSearchQuery { get; set; }
}

public static class FlowDocumentBuilder
{
    public static FlowDocument BuildDocument(FormattedChapter chapter, IReadOnlyDictionary<string, byte[]> images, TypographySettings settings)
    {
        var doc = new FlowDocument
        {
            PagePadding = new Thickness(0),
            ColumnWidth = double.PositiveInfinity,
            FontFamily = new FontFamily(settings.FontFamily),
            FontSize = settings.FontSize,
            TextAlignment = settings.Alignment,
            Background = Brushes.Transparent
        };

        if (settings.ForegroundBrush != null)
        {
            doc.Foreground = settings.ForegroundBrush;
        }

        double lineHeight = settings.FontSize * settings.LineHeightMultiplier;

        foreach (var block in chapter.Blocks)
        {
            switch (block.BlockType)
            {
                case RichBlockType.Heading:
                {
                    double hSize = settings.FontSize * (block.HeadingLevel switch
                    {
                        1 => 1.65,
                        2 => 1.45,
                        3 => 1.3,
                        4 => 1.2,
                        _ => 1.1
                    });

                    var p = new Paragraph
                    {
                        FontSize = hSize,
                        FontWeight = FontWeights.Bold,
                        Margin = new Thickness(0, block.HeadingLevel == 1 ? 24 : 16, 0, 8),
                        TextAlignment = block.HeadingLevel == 1 ? TextAlignment.Center : TextAlignment.Left,
                        LineHeight = hSize * 1.3
                    };

                    AppendInlines(p, block.Inlines, settings);
                    doc.Blocks.Add(p);
                    break;
                }

                case RichBlockType.Paragraph:
                {
                    var p = new Paragraph
                    {
                        FontSize = settings.FontSize,
                        LineHeight = lineHeight,
                        Margin = new Thickness(0, 0, 0, settings.ParagraphSpacing),
                        TextAlignment = settings.Alignment
                    };

                    AppendInlines(p, block.Inlines, settings);
                    doc.Blocks.Add(p);
                    break;
                }

                case RichBlockType.Quote:
                {
                    var p = new Paragraph
                    {
                        FontSize = settings.FontSize * 0.95,
                        FontStyle = FontStyles.Italic,
                        LineHeight = lineHeight,
                        BorderThickness = new Thickness(3.5, 0, 0, 0),
                        BorderBrush = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8)),
                        Padding = new Thickness(14, 4, 8, 4),
                        Margin = new Thickness(16, 8, 16, settings.ParagraphSpacing)
                    };

                    AppendInlines(p, block.Inlines, settings);
                    doc.Blocks.Add(p);
                    break;
                }

                case RichBlockType.Code:
                {
                    var p = new Paragraph
                    {
                        FontFamily = new FontFamily("Consolas, Cascadia Code, Courier New, monospace"),
                        FontSize = settings.FontSize * 0.88,
                        Background = new SolidColorBrush(Color.FromArgb(0x35, 0x00, 0x00, 0x00)),
                        Padding = new Thickness(12, 8, 12, 8),
                        Margin = new Thickness(4, 6, 4, settings.ParagraphSpacing)
                    };

                    AppendInlines(p, block.Inlines, settings);
                    doc.Blocks.Add(p);
                    break;
                }

                case RichBlockType.Image:
                {
                    if (!string.IsNullOrWhiteSpace(block.ImageKey) && images.TryGetValue(block.ImageKey, out var imgBytes) && imgBytes.Length > 0)
                    {
                        try
                        {
                            var bmp = new BitmapImage();
                            using var ms = new MemoryStream(imgBytes);
                            bmp.BeginInit();
                            bmp.CacheOption = BitmapCacheOption.OnLoad;
                            bmp.StreamSource = ms;
                            bmp.EndInit();
                            bmp.Freeze();

                            var imgCtrl = new Image
                            {
                                Source = bmp,
                                Stretch = Stretch.Uniform,
                                MaxWidth = 680,
                                MaxHeight = 520,
                                HorizontalAlignment = HorizontalAlignment.Center
                            };

                            var border = new Border
                            {
                                CornerRadius = new CornerRadius(6),
                                ClipToBounds = true,
                                Child = imgCtrl,
                                HorizontalAlignment = HorizontalAlignment.Center,
                                Margin = new Thickness(0, 12, 0, 6)
                            };

                            var container = new BlockUIContainer(border);
                            doc.Blocks.Add(container);

                            if (!string.IsNullOrWhiteSpace(block.Caption))
                            {
                                var cap = new Paragraph(new Run(block.Caption))
                                {
                                    FontSize = settings.FontSize * 0.85,
                                    FontStyle = FontStyles.Italic,
                                    TextAlignment = TextAlignment.Center,
                                    Margin = new Thickness(0, 0, 0, settings.ParagraphSpacing)
                                };
                                doc.Blocks.Add(cap);
                            }
                        }
                        catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Debug(logEx, "FlowDocumentBuilder fallback."); }
                    }
                    break;
                }

                case RichBlockType.List:
                {
                    var list = new System.Windows.Documents.List
                    {
                        MarkerStyle = block.IsOrderedList ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc,
                        Margin = new Thickness(16, 4, 16, settings.ParagraphSpacing)
                    };

                    foreach (var itemInlines in block.ListItems)
                    {
                        var itemPara = new Paragraph { FontSize = settings.FontSize, LineHeight = lineHeight, Margin = new Thickness(0, 2, 0, 2) };
                        AppendInlines(itemPara, itemInlines, settings);
                        list.ListItems.Add(new ListItem(itemPara));
                    }

                    doc.Blocks.Add(list);
                    break;
                }

                case RichBlockType.Divider:
                {
                    var sep = new Separator
                    {
                        Margin = new Thickness(30, 16, 30, 16),
                        Opacity = 0.35,
                        Background = new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8))
                    };
                    doc.Blocks.Add(new BlockUIContainer(sep));
                    break;
                }
            }
        }

        return doc;
    }

    private static void AppendInlines(Paragraph p, List<RichInline> inlines, TypographySettings settings)
    {
        string[] highlightTokens = ExtractHighlightTokens(settings.HighlightSearchQuery);

        foreach (var inline in inlines)
        {
            if (string.IsNullOrEmpty(inline.Text)) continue;

            if (highlightTokens.Length > 0 && !inline.IsCode && string.IsNullOrWhiteSpace(inline.LinkUrl))
            {
                AppendHighlightedRuns(p, inline, highlightTokens);
                continue;
            }

            Inline wpfInline;
            if (inline.IsCode)
            {
                wpfInline = new Run(inline.Text)
                {
                    FontFamily = new FontFamily("Consolas, Cascadia Code, monospace"),
                    FontSize = settings.FontSize * 0.9,
                    Background = new SolidColorBrush(Color.FromArgb(0x28, 0x88, 0x88, 0x88))
                };
            }
            else
            {
                var run = new Run(inline.Text);
                if (inline.IsBold) run.FontWeight = FontWeights.Bold;
                if (inline.IsItalic) run.FontStyle = FontStyles.Italic;
                if (inline.IsUnderline) run.TextDecorations = TextDecorations.Underline;
                wpfInline = run;
            }

            if (!string.IsNullOrWhiteSpace(inline.LinkUrl))
            {
                var link = new Hyperlink(wpfInline)
                {
                    NavigateUri = Uri.TryCreate(inline.LinkUrl, UriKind.Absolute, out var uri) ? uri : null,
                    ToolTip = inline.LinkUrl
                };
                p.Inlines.Add(link);
            }
            else
            {
                p.Inlines.Add(wpfInline);
            }
        }
    }

    private static string[] ExtractHighlightTokens(string? rawQuery)
    {
        if (string.IsNullOrWhiteSpace(rawQuery))
            return [];

        return rawQuery
            .Split([' ', '\t', ',', ';', '"', '«', '»', '【', '】'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(t => t.Length >= 2)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(t => t.Length)
            .Take(8)
            .ToArray();
    }

    private static void AppendHighlightedRuns(Paragraph p, RichInline inline, string[] tokens)
    {
        string text = inline.Text;
        int pos = 0;

        Brush highlightBg = new SolidColorBrush(Color.FromArgb(0xD8, 0xFA, 0xCC, 0x15));
        highlightBg.Freeze();
        Brush highlightFg = new SolidColorBrush(Color.FromRgb(0x11, 0x18, 0x27));
        highlightFg.Freeze();

        while (pos < text.Length)
        {
            int bestIdx = -1;
            int bestLen = 0;

            foreach (string token in tokens)
            {
                int idx = text.IndexOf(token, pos, StringComparison.OrdinalIgnoreCase);
                if (idx >= 0 && (bestIdx < 0 || idx < bestIdx || (idx == bestIdx && token.Length > bestLen)))
                {
                    bestIdx = idx;
                    bestLen = token.Length;
                }
            }

            if (bestIdx < 0)
            {
                p.Inlines.Add(CreateStyledRun(text[pos..], inline));
                break;
            }

            if (bestIdx > pos)
            {
                p.Inlines.Add(CreateStyledRun(text[pos..bestIdx], inline));
            }

            int endIdx = bestIdx + bestLen;
            while (endIdx < text.Length && char.IsLetterOrDigit(text[endIdx]))
            {
                endIdx++;
            }

            var matchRun = CreateStyledRun(text[bestIdx..endIdx], inline);
            matchRun.Background = highlightBg;
            matchRun.Foreground = highlightFg;
            matchRun.FontWeight = FontWeights.Bold;
            p.Inlines.Add(matchRun);

            pos = endIdx;
        }
    }

    private static Run CreateStyledRun(string text, RichInline styleSource)
    {
        var run = new Run(text);
        if (styleSource.IsBold) run.FontWeight = FontWeights.Bold;
        if (styleSource.IsItalic) run.FontStyle = FontStyles.Italic;
        if (styleSource.IsUnderline) run.TextDecorations = TextDecorations.Underline;
        return run;
    }
}
