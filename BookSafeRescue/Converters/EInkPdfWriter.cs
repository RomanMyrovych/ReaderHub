using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using BookHub.Core.Conversion;
using BookHub.Core.Pdf;
using OfficeIMO.DjVu;

namespace BookSafeRescue.Converters;

/// <summary>
/// Генератор:
/// 1) E-Ink PDF із BookDocumentAst під конкретні діагоналі читалок (6", 7.8", 10.3", A4) з чіткою типографікою.
/// 2) Clean PDF із PDF/DJVU з автоматичним обрізанням білих полів (Auto-Crop) та підвищенням контрасту сканів.
/// </summary>
public static class EInkPdfWriter
{
    public sealed record PageLayoutSpec(
        int WidthPx,
        int HeightPx,
        int MarginX,
        int MarginY,
        float BodyFontSizePt,
        float HeadingFontSizePt,
        float CodeFontSizePt);

    public static PageLayoutSpec GetPresetSpec(string? preset)
    {
        return (preset ?? "eink6").Trim().ToLowerInvariant() switch
        {
            "eink6" => new PageLayoutSpec(900, 1200, 46, 52, 21f, 27f, 17f),
            "eink78" => new PageLayoutSpec(1100, 1470, 62, 68, 20f, 26f, 16.5f),
            "eink103" => new PageLayoutSpec(1240, 1654, 78, 84, 19f, 25f, 16f),
            _ => new PageLayoutSpec(1240, 1754, 96, 104, 18f, 24f, 15f) // A4
        };
    }

    public static int RenderAstToEInkPdf(
        BookDocumentAst ast,
        string outputPath,
        string? preset,
        Action<double, string>? onProgress = null,
        CancellationToken ct = default)
    {
        var spec = GetPresetSpec(preset);
        var pages = new List<MinimalPdfBuilder.PdfPageImage>();

        using var bodyFont = CreateBestFont(["Georgia", "Cambria", "Times New Roman", "Segoe UI"], spec.BodyFontSizePt, FontStyle.Regular);
        using var italicFont = CreateBestFont(["Georgia", "Cambria", "Times New Roman", "Segoe UI"], spec.BodyFontSizePt, FontStyle.Italic);
        using var h1Font = CreateBestFont(["Segoe UI Semibold", "Georgia", "Arial"], spec.HeadingFontSizePt, FontStyle.Bold);
        using var h2Font = CreateBestFont(["Segoe UI Semibold", "Georgia", "Arial"], spec.HeadingFontSizePt * 0.85f, FontStyle.Bold);
        using var codeFont = CreateBestFont(["Consolas", "Courier New"], spec.CodeFontSizePt, FontStyle.Regular);
        using var footerFont = CreateBestFont(["Segoe UI", "Arial"], 12f, FontStyle.Regular);

        using var textBrush = new SolidBrush(Color.FromArgb(18, 18, 18));
        using var quoteBrush = new SolidBrush(Color.FromArgb(55, 65, 81));
        using var codeBgBrush = new SolidBrush(Color.FromArgb(243, 244, 246));
        using var footerBrush = new SolidBrush(Color.FromArgb(120, 120, 120));
        using var quotePen = new Pen(Color.FromArgb(140, 140, 140), 3f);

        int contentWidth = spec.WidthPx - spec.MarginX * 2;
        int maxContentY = spec.HeightPx - spec.MarginY - 36;

        Bitmap? currentBmp = null;
        Graphics? currentG = null;
        float cursorY = spec.MarginY;
        int pageNumber = 0;

        var jpgEncoder = GetJpegEncoder();
        using var encoderParams = new EncoderParameters(1);
        encoderParams.Param[0] = new EncoderParameter(Encoder.Quality, 88L);

        void StartNewPage()
        {
            FlushCurrentPage();
            pageNumber++;
            currentBmp = new Bitmap(spec.WidthPx, spec.HeightPx, PixelFormat.Format24bppRgb);
            currentG = Graphics.FromImage(currentBmp);
            currentG.Clear(Color.White);
            currentG.SmoothingMode = SmoothingMode.HighQuality;
            currentG.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            cursorY = spec.MarginY;
        }

        void FlushCurrentPage()
        {
            if (currentBmp == null || currentG == null) return;

            // Нижній номер сторінки та назва книги
            string footerText = $"{ast.Title}  •  {pageNumber}";
            if (footerText.Length > 65)
                footerText = $"{ast.Title.Substring(0, 52)}...  •  {pageNumber}";

            var footerSize = currentG.MeasureString(footerText, footerFont);
            currentG.DrawString(
                footerText,
                footerFont,
                footerBrush,
                (spec.WidthPx - footerSize.Width) / 2f,
                spec.HeightPx - spec.MarginY + 6);

            currentG.Dispose();
            currentG = null;

            using var ms = new MemoryStream();
            if (jpgEncoder != null)
                currentBmp.Save(ms, jpgEncoder, encoderParams);
            else
                currentBmp.Save(ms, ImageFormat.Jpeg);

            pages.Add(new MinimalPdfBuilder.PdfPageImage(ms.ToArray(), spec.WidthPx, spec.HeightPx));
            currentBmp.Dispose();
            currentBmp = null;
        }

        // Титульна сторінка
        StartNewPage();
        cursorY += spec.HeightPx * 0.14f;
        DrawWrappedBlock(ref currentG!, ast.Title, h1Font, textBrush, spec.MarginX, ref cursorY, contentWidth, maxContentY, StartNewPage);
        cursorY += 16f;
        if (!string.IsNullOrWhiteSpace(ast.Author))
        {
            DrawWrappedBlock(ref currentG!, ast.Author, h2Font, quoteBrush, spec.MarginX, ref cursorY, contentWidth, maxContentY, StartNewPage);
            cursorY += 24f;
        }
        if (!string.IsNullOrWhiteSpace(ast.Publisher) || ast.PublishYear.HasValue)
        {
            string pubLine = $"{ast.Publisher} {ast.PublishYear}".Trim();
            DrawWrappedBlock(ref currentG!, pubLine, italicFont, quoteBrush, spec.MarginX, ref cursorY, contentWidth, maxContentY, StartNewPage);
            cursorY += 28f;
        }
        if (!string.IsNullOrWhiteSpace(ast.Description))
        {
            DrawWrappedBlock(ref currentG!, ast.Description!, italicFont, quoteBrush, spec.MarginX, ref cursorY, contentWidth, maxContentY, StartNewPage);
        }

        int totalSections = Math.Max(1, ast.Sections.Count);
        for (int sIdx = 0; sIdx < ast.Sections.Count; sIdx++)
        {
            ct.ThrowIfCancellationRequested();
            var sec = ast.Sections[sIdx];
            onProgress?.Invoke(0.45 + 0.45 * (sIdx + 1) / totalSections, $"Верстка розділу {sIdx + 1}/{totalSections} під екран {preset?.ToUpperInvariant()}...");

            if (cursorY > spec.MarginY + 120)
            {
                StartNewPage();
            }

            if (!string.IsNullOrWhiteSpace(sec.Title))
            {
                DrawWrappedBlock(ref currentG!, sec.Title, h1Font, textBrush, spec.MarginX, ref cursorY, contentWidth, maxContentY, StartNewPage);
                cursorY += 18f;
            }

            foreach (var block in sec.Blocks)
            {
                if (string.IsNullOrWhiteSpace(block.Text))
                    continue;

                switch (block.Kind)
                {
                    case BookBlockKind.SubHeading:
                        cursorY += 12f;
                        DrawWrappedBlock(ref currentG!, block.Text, h2Font, textBrush, spec.MarginX, ref cursorY, contentWidth, maxContentY, StartNewPage);
                        cursorY += 10f;
                        break;

                    case BookBlockKind.QuoteOrEpigraph:
                    case BookBlockKind.PoemStanza:
                        cursorY += 6f;
                        float quoteStartY = cursorY;
                        DrawWrappedBlock(ref currentG!, block.Text, italicFont, quoteBrush, spec.MarginX + 24, ref cursorY, contentWidth - 28, maxContentY, StartNewPage);
                        if (cursorY > quoteStartY && currentG != null)
                        {
                            currentG.DrawLine(quotePen, spec.MarginX + 10, quoteStartY, spec.MarginX + 10, cursorY - 4);
                        }
                        cursorY += 10f;
                        break;

                    case BookBlockKind.CodeBlock:
                        cursorY += 6f;
                        DrawWrappedBlock(ref currentG!, block.Text, codeFont, textBrush, spec.MarginX + 14, ref cursorY, contentWidth - 28, maxContentY, StartNewPage, codeBgBrush);
                        cursorY += 10f;
                        break;

                    default:
                        DrawWrappedBlock(ref currentG!, "    " + block.Text, bodyFont, textBrush, spec.MarginX, ref cursorY, contentWidth, maxContentY, StartNewPage);
                        cursorY += 10f;
                        break;
                }
            }
        }

        FlushCurrentPage();

        onProgress?.Invoke(0.94, "Збірка фінального E-Ink PDF контейнера...");
        MinimalPdfBuilder.CreatePdfFromImages(pages, outputPath);
        return pages.Count;
    }

    /// <summary>
    /// Конвертує PDF або DJVU у Clean PDF для електронних книг:
    /// автоматично обрізає широкі білі поля (Auto-Crop) та підвищує контраст тексту на старих сканах.
    /// </summary>
    public static int ConvertFixedLayoutToCleanPdf(
        string inputPath,
        string outputPath,
        bool autoCrop,
        bool enhanceContrast,
        Action<double, string>? onProgress = null,
        CancellationToken ct = default)
    {
        string ext = Path.GetExtension(inputPath).ToLowerInvariant();
        var pagesList = new List<MinimalPdfBuilder.PdfPageImage>();
        var jpgEncoder = GetJpegEncoder();
        using var encoderParams = new EncoderParameters(1);
        encoderParams.Param[0] = new EncoderParameter(Encoder.Quality, 86L);

        if (ext == ".djvu")
        {
            var djvuDoc = DjVuDocument.Load(inputPath);
            int total = djvuDoc.Pages.Count;
            if (total == 0)
                throw new InvalidOperationException("DjVu документ не містить сторінок.");

            for (int i = 0; i < total; i++)
            {
                ct.ThrowIfCancellationRequested();
                onProgress?.Invoke(0.05 + 0.88 * (i + 1) / total, $"Обробка та очищення сторінки DjVu {i + 1}/{total}...");

                var rendered = djvuDoc.Pages[i].Render(new DjVuRenderOptions { Dpi = 150 });
                if (rendered?.Image == null) continue;

                int w = rendered.Image.Width;
                int h = rendered.Image.Height;
                byte[] rgba = rendered.Image.GetPixels();
                for (int px = 0; px + 3 < rgba.Length; px += 4)
                {
                    byte r = rgba[px];
                    rgba[px] = rgba[px + 2];
                    rgba[px + 2] = r;
                }

                var processed = ProcessBgraPageToJpeg(rgba, w, h, w * 4, autoCrop, enhanceContrast, jpgEncoder, encoderParams);
                pagesList.Add(processed);
            }
        }
        else
        {
            using var session = new PdfDocumentSession(inputPath);
            int total = session.PageCount;
            if (total <= 0)
                throw new InvalidOperationException("PDF документ не містить сторінок.");

            for (int p = 1; p <= total; p++)
            {
                ct.ThrowIfCancellationRequested();
                onProgress?.Invoke(0.05 + 0.88 * p / total, $"Оптимізація сторінки PDF {p}/{total} (Auto-Crop & Contrast)...");

                var buf = session.RenderPageBgra(p, zoom: 1.35);
                var processed = ProcessBgraPageToJpeg(buf.Pixels, buf.Width, buf.Height, buf.Stride, autoCrop, enhanceContrast, jpgEncoder, encoderParams);
                pagesList.Add(processed);
            }
        }

        onProgress?.Invoke(0.95, "Запис оптимізованого Clean PDF...");
        MinimalPdfBuilder.CreatePdfFromImages(pagesList, outputPath);
        return pagesList.Count;
    }

    private static MinimalPdfBuilder.PdfPageImage ProcessBgraPageToJpeg(
        byte[] bgra,
        int width,
        int height,
        int stride,
        bool autoCrop,
        bool enhanceContrast,
        ImageCodecInfo? jpgEncoder,
        EncoderParameters encoderParams)
    {
        int cropX = 0, cropY = 0, cropW = width, cropH = height;

        if (autoCrop && width > 120 && height > 120)
        {
            var rect = DetectContentBox(bgra, width, height, stride);
            cropX = rect.X;
            cropY = rect.Y;
            cropW = rect.Width;
            cropH = rect.Height;
        }

        if (enhanceContrast)
        {
            EnhanceTextContrastInPlace(bgra, width, height, stride);
        }

        using var fullBmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        var bmpData = fullBmp.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < height; y++)
            {
                IntPtr destRow = IntPtr.Add(bmpData.Scan0, y * bmpData.Stride);
                Marshal.Copy(bgra, y * stride, destRow, Math.Min(stride, bmpData.Stride));
            }
        }
        finally
        {
            fullBmp.UnlockBits(bmpData);
        }

        using var outBmp = new Bitmap(cropW, cropH, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(outBmp))
        {
            g.Clear(Color.White);
            g.DrawImage(
                fullBmp,
                new Rectangle(0, 0, cropW, cropH),
                new Rectangle(cropX, cropY, cropW, cropH),
                GraphicsUnit.Pixel);
        }

        using var ms = new MemoryStream();
        if (jpgEncoder != null)
            outBmp.Save(ms, jpgEncoder, encoderParams);
        else
            outBmp.Save(ms, ImageFormat.Jpeg);

        return new MinimalPdfBuilder.PdfPageImage(ms.ToArray(), cropW, cropH);
    }

    private static Rectangle DetectContentBox(byte[] bgra, int width, int height, int stride)
    {
        int minX = width, maxX = 0, minY = height, maxY = 0;
        int darkCount = 0;

        for (int y = 4; y < height - 4; y += 2)
        {
            int rowStart = y * stride;
            for (int x = 4; x < width - 4; x += 2)
            {
                int idx = rowStart + x * 4;
                if (idx + 2 >= bgra.Length) break;

                int lum = (bgra[idx + 2] * 77 + bgra[idx + 1] * 150 + bgra[idx] * 29) >> 8;
                if (lum < 228)
                {
                    darkCount++;
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
        }

        if (darkCount < 30 || minX >= maxX || minY >= maxY)
            return new Rectangle(0, 0, width, height);

        int padX = Math.Max(14, (int)(width * 0.02));
        int padY = Math.Max(16, (int)(height * 0.02));

        int x0 = Math.Max(0, minX - padX);
        int y0 = Math.Max(0, minY - padY);
        int x1 = Math.Min(width, maxX + padX);
        int y1 = Math.Min(height, maxY + padY);

        int w = Math.Max((int)(width * 0.55), x1 - x0);
        int h = Math.Max((int)(height * 0.55), y1 - y0);
        if (x0 + w > width) x0 = Math.Max(0, width - w);
        if (y0 + h > height) y0 = Math.Max(0, height - h);

        return new Rectangle(x0, y0, w, h);
    }

    private static void EnhanceTextContrastInPlace(byte[] bgra, int width, int height, int stride)
    {
        for (int y = 0; y < height; y++)
        {
            int row = y * stride;
            for (int x = 0; x < width; x++)
            {
                int idx = row + x * 4;
                if (idx + 2 >= bgra.Length) break;

                byte b = bgra[idx];
                byte g = bgra[idx + 1];
                byte r = bgra[idx + 2];

                int lum = (r * 77 + g * 150 + b * 29) >> 8;
                if (lum > 222)
                {
                    // Освітлюємо сіруватий фон скану до чисто білого паперу
                    bgra[idx] = 255;
                    bgra[idx + 1] = 255;
                    bgra[idx + 2] = 255;
                }
                else if (lum < 155)
                {
                    // Поглиблюємо темні літери для контрастного читання на E-Ink
                    bgra[idx] = (byte)(b * 0.72);
                    bgra[idx + 1] = (byte)(g * 0.72);
                    bgra[idx + 2] = (byte)(r * 0.72);
                }
            }
        }
    }

    private static void DrawWrappedBlock(
        ref Graphics g,
        string text,
        Font font,
        Brush brush,
        int x,
        ref float cursorY,
        int maxWidth,
        int maxContentY,
        Action startNewPage,
        Brush? bgBrush = null)
    {
        string[] lines = text.Replace("\r\n", "\n").Split('\n');
        float lineHeight = font.GetHeight(g) * 1.32f;

        foreach (var rawLine in lines)
        {
            if (string.IsNullOrWhiteSpace(rawLine))
            {
                cursorY += lineHeight * 0.5f;
                continue;
            }

            var words = rawLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var currentLine = new System.Text.StringBuilder();

            foreach (var word in words)
            {
                string candidate = currentLine.Length == 0 ? word : $"{currentLine} {word}";
                var size = g.MeasureString(candidate, font, maxWidth * 2);

                if (size.Width > maxWidth && currentLine.Length > 0)
                {
                    if (cursorY + lineHeight > maxContentY)
                    {
                        startNewPage();
                    }

                    if (bgBrush != null)
                    {
                        g.FillRectangle(bgBrush, x - 6, cursorY - 2, maxWidth + 12, lineHeight + 2);
                    }
                    g.DrawString(currentLine.ToString(), font, brush, new PointF(x, cursorY));
                    cursorY += lineHeight;
                    currentLine.Clear();
                    currentLine.Append(word);
                }
                else
                {
                    currentLine.Clear();
                    currentLine.Append(candidate);
                }
            }

            if (currentLine.Length > 0)
            {
                if (cursorY + lineHeight > maxContentY)
                {
                    startNewPage();
                }

                if (bgBrush != null)
                {
                    g.FillRectangle(bgBrush, x - 6, cursorY - 2, maxWidth + 12, lineHeight + 2);
                }
                g.DrawString(currentLine.ToString(), font, brush, new PointF(x, cursorY));
                cursorY += lineHeight;
            }
        }
    }

    private static Font CreateBestFont(string[] families, float sizePt, FontStyle style)
    {
        foreach (var name in families)
        {
            try
            {
                var f = new Font(name, sizePt, style, GraphicsUnit.Pixel);
                if (string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase))
                    return f;
                f.Dispose();
            }
            catch { }
        }
        return new Font(FontFamily.GenericSerif, sizePt, style, GraphicsUnit.Pixel);
    }

    private static ImageCodecInfo? GetJpegEncoder()
    {
        foreach (var codec in ImageCodecInfo.GetImageEncoders())
        {
            if (codec.FormatID == ImageFormat.Jpeg.Guid)
                return codec;
        }
        return null;
    }
}
