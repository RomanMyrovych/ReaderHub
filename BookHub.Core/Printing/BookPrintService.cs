using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BookHub.Core.Printing;

/// <summary>
/// Універсальний сервіс друку книг та документів для ReaderHub і AllReaderBook.
/// Виправляє помилку порожнього аркуша (відсутність Measure/Arrange та null CurrentPageImage у режимі ContinuousVertical),
/// підтримує вибір діапазону сторінок (Поточна / Діапазон / Усі) та завжди друкує PDF у чистому світлому режимі без темного фільтра.
/// </summary>
public static class BookPrintService
{
    public static void ShowPrintDialogAndPrint(
        string bookTitle,
        int currentPage,
        int totalPages,
        bool isPdfOrRasterMode,
        Func<int, BitmapSource?> renderPrintBitmapForPage,
        Func<int, string> getPlainTextForPage)
    {
        int safeTotal = Math.Max(1, totalPages);
        int safeCurrent = Math.Clamp(currentPage, 1, safeTotal);

        var pd = new PrintDialog
        {
            UserPageRangeEnabled = true,
            CurrentPageEnabled = true,
            MinPage = 1,
            MaxPage = (uint)safeTotal,
            PageRangeSelection = PageRangeSelection.CurrentPage,
            PageRange = new PageRange(safeCurrent, safeCurrent)
        };

        if (pd.ShowDialog() != true)
            return;

        List<int> pagesToPrint = ResolvePagesToPrint(pd, safeCurrent, safeTotal);
        if (pagesToPrint.Count == 0)
        {
            pagesToPrint.Add(safeCurrent);
        }

        Size printableSize = new(
            Math.Max(300, pd.PrintableAreaWidth),
            Math.Max(400, pd.PrintableAreaHeight));

        string cleanTitle = string.IsNullOrWhiteSpace(bookTitle) ? "BookHub Document" : bookTitle.Trim();
        var paginator = new BookDocumentPrintPaginator(
            cleanTitle,
            pagesToPrint,
            safeTotal,
            printableSize,
            isPdfOrRasterMode,
            renderPrintBitmapForPage,
            getPlainTextForPage);

        pd.PrintDocument(paginator, $"BookHub Print — {cleanTitle}");
    }

    private static List<int> ResolvePagesToPrint(PrintDialog pd, int currentPage, int totalPages)
    {
        var pages = new List<int>();
        switch (pd.PageRangeSelection)
        {
            case PageRangeSelection.CurrentPage:
                pages.Add(currentPage);
                break;

            case PageRangeSelection.UserPages:
            {
                int from = Math.Clamp(pd.PageRange.PageFrom, 1, totalPages);
                int to = Math.Clamp(pd.PageRange.PageTo, 1, totalPages);
                if (from > to) (from, to) = (to, from);
                for (int p = from; p <= to; p++)
                {
                    pages.Add(p);
                }
                break;
            }

            default:
            {
                // Захисний ліміт на 300 сторінок за один прохід спулера
                int maxAll = Math.Min(totalPages, 300);
                for (int p = 1; p <= maxAll; p++)
                {
                    pages.Add(p);
                }
                break;
            }
        }

        return pages;
    }

    private sealed class BookDocumentPrintPaginator : DocumentPaginator
    {
        private readonly string _bookTitle;
        private readonly IReadOnlyList<int> _pagesToPrint;
        private readonly int _totalDocumentPages;
        private Size _pageSize;
        private readonly bool _isPdfOrRasterMode;
        private readonly Func<int, BitmapSource?> _renderBitmapForPage;
        private readonly Func<int, string> _getTextForPage;

        public BookDocumentPrintPaginator(
            string bookTitle,
            IReadOnlyList<int> pagesToPrint,
            int totalDocumentPages,
            Size pageSize,
            bool isPdfOrRasterMode,
            Func<int, BitmapSource?> renderBitmapForPage,
            Func<int, string> getTextForPage)
        {
            _bookTitle = bookTitle;
            _pagesToPrint = pagesToPrint;
            _totalDocumentPages = totalDocumentPages;
            _pageSize = pageSize;
            _isPdfOrRasterMode = isPdfOrRasterMode;
            _renderBitmapForPage = renderBitmapForPage;
            _getTextForPage = getTextForPage;
        }

        public override bool IsPageCountValid => true;
        public override int PageCount => _pagesToPrint.Count;

        public override Size PageSize
        {
            get => _pageSize;
            set => _pageSize = value;
        }

        public override IDocumentPaginatorSource? Source => null;

        public override DocumentPage GetPage(int pageNumber)
        {
            int actualDocPage = _pagesToPrint[Math.Clamp(pageNumber, 0, _pagesToPrint.Count - 1)];
            double width = Math.Max(300, _pageSize.Width);
            double height = Math.Max(400, _pageSize.Height);
            Rect fullRect = new(0, 0, width, height);

            if (_isPdfOrRasterMode)
            {
                var bmp = _renderBitmapForPage(actualDocPage);
                if (bmp != null && bmp.PixelWidth > 0 && bmp.PixelHeight > 0)
                {
                    var dv = new DrawingVisual();
                    using (DrawingContext dc = dv.RenderOpen())
                    {
                        dc.DrawRectangle(Brushes.White, null, fullRect);

                        double margin = 20.0;
                        double availW = Math.Max(100, width - margin * 2);
                        double availH = Math.Max(100, height - margin * 2);

                        double scale = Math.Min(availW / bmp.PixelWidth, availH / bmp.PixelHeight);
                        double drawW = bmp.PixelWidth * scale;
                        double drawH = bmp.PixelHeight * scale;
                        double drawX = margin + (availW - drawW) / 2.0;
                        double drawY = margin + (availH - drawH) / 2.0;

                        dc.DrawImage(bmp, new Rect(drawX, drawY, drawW, drawH));
                    }

                    return new DocumentPage(dv, _pageSize, fullRect, fullRect);
                }
            }

            // Друкарське оформлення текстової сторінки з обов'язковими Measure + Arrange
            string textContent = _getTextForPage(actualDocPage);
            if (string.IsNullOrWhiteSpace(textContent))
            {
                textContent = $"[Сторінка {actualDocPage}]";
            }

            var rootBorder = new Border
            {
                Width = width,
                Height = height,
                Background = Brushes.White,
                Padding = new Thickness(48, 42, 48, 42)
            };

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var headerText = new TextBlock
            {
                Text = $"{_bookTitle} — Стор. {actualDocPage} з {_totalDocumentPages}",
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 9.5,
                Foreground = new SolidColorBrush(Color.FromRgb(0x64, 0x74, 0x8B)),
                Margin = new Thickness(0, 0, 0, 14)
            };
            Grid.SetRow(headerText, 0);
            grid.Children.Add(headerText);

            var bodyText = new TextBlock
            {
                Text = textContent,
                FontFamily = new FontFamily("Georgia, Segoe UI"),
                FontSize = 11.5,
                LineHeight = 17.5,
                Foreground = Brushes.Black,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetRow(bodyText, 1);
            grid.Children.Add(bodyText);

            rootBorder.Child = grid;

            // КРИТИЧНО для WPF PrintDialog: викликаємо Measure + Arrange + UpdateLayout, інакше ActualWidth/Height = 0!
            rootBorder.Measure(_pageSize);
            rootBorder.Arrange(fullRect);
            rootBorder.UpdateLayout();

            return new DocumentPage(rootBorder, _pageSize, fullRect, fullRect);
        }
    }
}
