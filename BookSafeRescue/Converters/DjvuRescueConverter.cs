using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using BookHub.Core.Observability;
using OfficeIMO.DjVu;

namespace BookSafeRescue.Converters;

public static class DjvuRescueConverter
{
    public static async Task ConvertAsync(
        string inputPath,
        string outputPath,
        Action<double, string>? onProgress,
        CancellationToken ct = default)
    {
        onProgress?.Invoke(0.05, "Завантаження DjVu документа...");

        await Task.Run(() =>
        {
            using var opScope = DevObservabilityEngine.Instance.BeginTrackedOperation("DjvuRescueConvert", inputPath, warnAfterMs: 45000);

            var djvuDoc = DjVuDocument.Load(inputPath);
            int totalPages = djvuDoc.Pages.Count;

            if (totalPages == 0)
            {
                throw new InvalidOperationException("DjVu документ не містить жодної сторінки.");
            }

            var pagesList = new List<MinimalPdfBuilder.PdfPageImage>(totalPages);
            var jpgEncoder = GetEncoder(ImageFormat.Jpeg);
            var encoderParams = new EncoderParameters(1);
            encoderParams.Param[0] = new EncoderParameter(Encoder.Quality, 85L);

            int successPageCount = 0;

            for (int i = 0; i < totalPages; i++)
            {
                ct.ThrowIfCancellationRequested();

                var pct = 0.05 + (0.90 * (i + 1) / totalPages);
                onProgress?.Invoke(pct, $"Рендеринг сторінки {i + 1}/{totalPages}...");

                try
                {
                    var page = djvuDoc.Pages[i];
                    var rendered = page.Render(new DjVuRenderOptions { Dpi = 150 });

                    if (rendered?.Image != null)
                    {
                        var img = rendered.Image;
                        int w = img.Width;
                        int h = img.Height;
                        byte[] rgba = img.GetPixels();

                        // Convert RGBA (R, G, B, A) from OfficeIMO.DjVu to GDI+ Format32bppArgb little-endian (B, G, R, A)
                        for (int px = 0; px + 3 < rgba.Length; px += 4)
                        {
                            byte r = rgba[px];
                            rgba[px] = rgba[px + 2];     // B
                            rgba[px + 2] = r;            // R
                        }

                        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                        var bmpData = bmp.LockBits(
                            new Rectangle(0, 0, w, h),
                            ImageLockMode.WriteOnly,
                            PixelFormat.Format32bppArgb);

                        try
                        {
                            int copyLen = Math.Min(rgba.Length, Math.Abs(bmpData.Stride) * h);
                            Marshal.Copy(rgba, 0, bmpData.Scan0, copyLen);
                        }
                        finally
                        {
                            bmp.UnlockBits(bmpData);
                        }

                        // Для JPEG потрібен RGB без альфа-каналу, малюємо на білому фоні
                        using var rgbBmp = new Bitmap(w, h, PixelFormat.Format24bppRgb);
                        using (var g = Graphics.FromImage(rgbBmp))
                        {
                            g.Clear(Color.White);
                            g.DrawImageUnscaled(bmp, 0, 0);
                        }

                        using var ms = new MemoryStream();
                        if (jpgEncoder != null)
                        {
                            rgbBmp.Save(ms, jpgEncoder, encoderParams);
                        }
                        else
                        {
                            rgbBmp.Save(ms, ImageFormat.Jpeg);
                        }

                        byte[] jpegBytes = ms.ToArray();
                        pagesList.Add(new MinimalPdfBuilder.PdfPageImage(jpegBytes, w, h));
                        successPageCount++;
                    }
                }
                catch (Exception ex)
                {
                    DevObservabilityEngine.Instance.InterceptException(ex, $"{nameof(DjvuRescueConverter)}.Page_{i + 1}", inputPath);

                    using var blankBmp = new Bitmap(800, 1100, PixelFormat.Format24bppRgb);
                    using (var g = Graphics.FromImage(blankBmp))
                    {
                        g.Clear(Color.White);
                        using var brush = new SolidBrush(Color.Red);
                        using var font = new Font(FontFamily.GenericSansSerif, 14);
                        g.DrawString($"Помилка декодування сторінки {i + 1}:\n{ex.Message}", font, brush, new PointF(50, 50));
                    }

                    using var ms = new MemoryStream();
                    blankBmp.Save(ms, ImageFormat.Jpeg);
                    pagesList.Add(new MinimalPdfBuilder.PdfPageImage(ms.ToArray(), 800, 1100));
                }
            }

            if (successPageCount == 0)
            {
                throw new InvalidOperationException("Жодна сторінка DjVu не була успішно декодована у зображення.");
            }

            onProgress?.Invoke(0.97, "Збирання та запис стандартизованого PDF 1.4...");
            MinimalPdfBuilder.CreatePdfFromImages(pagesList, outputPath, (cur, tot) =>
            {
                double p = 0.97 + (0.03 * cur / Math.Max(1, tot));
                onProgress?.Invoke(p, $"Запис PDF об'єктів {cur}/{tot}...");
            });
        }, ct);

        onProgress?.Invoke(1.0, "DjVu успішно врятовано у формат PDF!");
    }

    private static ImageCodecInfo? GetEncoder(ImageFormat format)
    {
        var codecs = ImageCodecInfo.GetImageDecoders();
        foreach (var codec in codecs)
        {
            if (codec.FormatID == format.Guid)
            {
                return codec;
            }
        }
        return null;
    }
}
