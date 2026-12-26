using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace BookSafeRescue.Converters;

/// <summary>
/// Ultra-lightweight, zero-dependency pure C# builder for standard PDF 1.4 documents.
/// Encapsulates JPEG/PNG page bitmaps directly into valid PDF containers using strict InvariantCulture formatting.
/// </summary>
public static class MinimalPdfBuilder
{
    public sealed class PdfPageImage
    {
        public byte[] JpegBytes { get; }
        public int PixelWidth { get; }
        public int PixelHeight { get; }

        public PdfPageImage(byte[] jpegBytes, int pixelWidth, int pixelHeight)
        {
            JpegBytes = jpegBytes;
            PixelWidth = pixelWidth;
            PixelHeight = pixelHeight;
        }
    }

    public static void CreatePdfFromImages(IReadOnlyList<PdfPageImage> pages, string outputPath, Action<int, int>? progressCallback = null)
    {
        if (pages.Count == 0)
            throw new InvalidOperationException("Немає сторінок для створення PDF.");

        using var fs = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None);
        using var writer = new StreamWriter(fs, Encoding.ASCII, 4096, leaveOpen: true);

        var offsets = new List<long> { 0 }; // Object 0 is dummy

        // Write Header
        writer.Write("%PDF-1.4\n%\xE2\xE3\xCF\xD3\n");
        writer.Flush();

        int pageCount = pages.Count;
        int catalogObjNum = 1;
        int pagesObjNum = 2;

        // 1. Catalog Object (1 0 obj)
        offsets.Add(fs.Position);
        writer.Write(FormattableString.Invariant($"{catalogObjNum} 0 obj\n<< /Type /Catalog /Pages {pagesObjNum} 0 R >>\nendobj\n"));
        writer.Flush();

        // 2. Pages Object (2 0 obj)
        offsets.Add(fs.Position);
        var kids = new StringBuilder();
        for (int i = 0; i < pageCount; i++)
        {
            int pageObjNum = 3 + i * 3;
            kids.Append(FormattableString.Invariant($"{pageObjNum} 0 R "));
        }
        writer.Write(FormattableString.Invariant($"{pagesObjNum} 0 obj\n<< /Type /Pages /Kids [ {kids}] /Count {pageCount} >>\nendobj\n"));
        writer.Flush();

        // Write each page
        for (int i = 0; i < pageCount; i++)
        {
            var page = pages[i];
            int pageObjNum = 3 + i * 3;
            int contentObjNum = 4 + i * 3;
            int imageObjNum = 5 + i * 3;

            // Page dimensions in PDF points (72 DPI)
            double ptWidth = page.PixelWidth * 72.0 / 150.0;
            double ptHeight = page.PixelHeight * 72.0 / 150.0;
            if (ptWidth <= 0) ptWidth = 595.0;  // Fallback A4
            if (ptHeight <= 0) ptHeight = 842.0;

            string wStr = ptWidth.ToString("F2", CultureInfo.InvariantCulture);
            string hStr = ptHeight.ToString("F2", CultureInfo.InvariantCulture);

            // Page Object (strictly InvariantCulture '.' decimal separator)
            offsets.Add(fs.Position);
            writer.Write(
                $"{pageObjNum} 0 obj\n" +
                $"<< /Type /Page\n" +
                $"   /Parent {pagesObjNum} 0 R\n" +
                $"   /MediaBox [ 0 0 {wStr} {hStr} ]\n" +
                $"   /Contents {contentObjNum} 0 R\n" +
                $"   /Resources << /XObject << /Im1 {imageObjNum} 0 R >> >>\n" +
                $">>\nendobj\n");
            writer.Flush();

            // Content Stream Object (strictly InvariantCulture '.' decimal separator)
            string contentStream = $"q\n{wStr} 0 0 {hStr} 0 0 cm\n/Im1 Do\nQ\n";
            byte[] contentBytes = Encoding.ASCII.GetBytes(contentStream);

            offsets.Add(fs.Position);
            writer.Write(FormattableString.Invariant($"{contentObjNum} 0 obj\n<< /Length {contentBytes.Length} >>\nstream\n"));
            writer.Flush();
            fs.Write(contentBytes, 0, contentBytes.Length);
            writer.Write("\nendstream\nendobj\n");
            writer.Flush();

            // Image XObject
            offsets.Add(fs.Position);
            writer.Write(
                $"{imageObjNum} 0 obj\n" +
                $"<< /Type /XObject\n" +
                $"   /Subtype /Image\n" +
                $"   /Width {page.PixelWidth}\n" +
                $"   /Height {page.PixelHeight}\n" +
                $"   /ColorSpace /DeviceRGB\n" +
                $"   /BitsPerComponent 8\n" +
                $"   /Filter /DCTDecode\n" +
                $"   /Length {page.JpegBytes.Length}\n" +
                $">>\nstream\n");
            writer.Flush();
            fs.Write(page.JpegBytes, 0, page.JpegBytes.Length);
            writer.Write("\nendstream\nendobj\n");
            writer.Flush();

            progressCallback?.Invoke(i + 1, pageCount);
        }

        // Cross-Reference Table
        long xrefOffset = fs.Position;
        int totalObjects = offsets.Count;
        writer.Write(FormattableString.Invariant($"xref\n0 {totalObjects}\n"));
        writer.Write("0000000000 65535 f \n");
        for (int i = 1; i < totalObjects; i++)
        {
            writer.Write(FormattableString.Invariant($"{offsets[i]:D10} 00000 n \n"));
        }

        // Trailer
        writer.Write(FormattableString.Invariant($"trailer\n<< /Size {totalObjects} /Root {catalogObjNum} 0 R >>\nstartxref\n{xrefOffset}\n%%EOF\n"));
        writer.Flush();
    }
}
