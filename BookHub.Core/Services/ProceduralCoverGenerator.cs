using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace BookHub.Core.Services;

/// <summary>
/// Deterministic procedural cover generator for books without embedded artwork.
/// Produces elegant, high-contrast book covers in 400x600 resolution based on book title & author.
/// </summary>
public static class ProceduralCoverGenerator
{
    private record ThemePalette(Color TopColor, Color BottomColor, Color AccentColor, Color TextColor, Color SubtextColor);

    private static readonly ThemePalette[] Palettes =
    [
        // 1. Obsidian Night / Tech Purple
        new(Color.FromArgb(24, 24, 38), Color.FromArgb(12, 12, 20), Color.FromArgb(168, 85, 247), Color.White, Color.FromArgb(216, 180, 254)),
        // 2. Deep Sapphire / Corporate Blue
        new(Color.FromArgb(15, 32, 67), Color.FromArgb(8, 18, 38), Color.FromArgb(56, 189, 248), Color.White, Color.FromArgb(186, 230, 253)),
        // 3. Emerald Classic / Academic
        new(Color.FromArgb(16, 52, 38), Color.FromArgb(8, 28, 20), Color.FromArgb(52, 211, 153), Color.White, Color.FromArgb(167, 243, 208)),
        // 4. Crimson Velvet / Literature
        new(Color.FromArgb(66, 18, 28), Color.FromArgb(36, 8, 14), Color.FromArgb(251, 113, 133), Color.White, Color.FromArgb(254, 205, 211)),
        // 5. Amber Warm / History & Science
        new(Color.FromArgb(58, 36, 16), Color.FromArgb(32, 18, 8), Color.FromArgb(251, 191, 36), Color.White, Color.FromArgb(254, 240, 138)),
        // 6. Deep Indigo / Philosophy
        new(Color.FromArgb(30, 27, 75), Color.FromArgb(15, 12, 41), Color.FromArgb(129, 140, 248), Color.White, Color.FromArgb(199, 210, 254)),
        // 7. Dark Teal / Fiction
        new(Color.FromArgb(19, 54, 58), Color.FromArgb(9, 28, 30), Color.FromArgb(45, 212, 191), Color.White, Color.FromArgb(153, 246, 228)),
        // 8. Slate Modern / Universal
        new(Color.FromArgb(30, 41, 59), Color.FromArgb(15, 23, 42), Color.FromArgb(148, 163, 184), Color.White, Color.FromArgb(226, 232, 240))
    ];

    public static byte[] GenerateCoverBytes(string title, string? author, string formatBadge)
    {
        const int width = 400;
        const int height = 600;

        string safeTitle = string.IsNullOrWhiteSpace(title) ? "Без назви" : title.Trim();
        string safeAuthor = string.IsNullOrWhiteSpace(author) ? "Невідомий автор" : author.Trim();
        string badge = string.IsNullOrWhiteSpace(formatBadge) ? "BOOK" : formatBadge.Trim().ToUpperInvariant();

        // Deterministic palette pick
        int hash = Math.Abs(safeTitle.GetHashCode());
        var palette = Palettes[hash % Palettes.Length];

        using var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);

        g.SmoothingMode = SmoothingMode.HighQuality;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;

        // 1. Draw rich gradient background
        using (var brush = new LinearGradientBrush(new Rectangle(0, 0, width, height), palette.TopColor, palette.BottomColor, 65f))
        {
            g.FillRectangle(brush, 0, 0, width, height);
        }

        // 2. Draw subtle decorative geometric texture
        using (var texturePen = new Pen(Color.FromArgb(18, palette.AccentColor), 1f))
        {
            for (int i = -height; i < width * 2; i += 28)
            {
                g.DrawLine(texturePen, i, 0, i + height, height);
            }
        }

        // 3. Draw outer and inner borders
        using (var borderPen = new Pen(Color.FromArgb(90, palette.AccentColor), 1.5f))
        {
            g.DrawRectangle(borderPen, 20, 20, width - 40, height - 40);
        }
        using (var innerBorderPen = new Pen(Color.FromArgb(40, Color.White), 1f))
        {
            g.DrawRectangle(innerBorderPen, 26, 26, width - 52, height - 52);
        }

        // 4. Format badge in top corner
        using (var badgeBg = new SolidBrush(Color.FromArgb(180, palette.AccentColor)))
        using (var badgeTextBrush = new SolidBrush(Color.FromArgb(20, 20, 25)))
        using (var badgeFont = new Font("Segoe UI", 9f, FontStyle.Bold))
        {
            var badgeSize = g.MeasureString(badge, badgeFont);
            var badgeRect = new RectangleF(width - 45 - badgeSize.Width, 34, badgeSize.Width + 14, 22);
            g.FillRectangle(badgeBg, badgeRect);
            g.DrawString(badge, badgeFont, badgeTextBrush, badgeRect.X + 7, badgeRect.Y + 3);
        }

        // 5. Central monogram (initial letter) in circle
        char initialLetter = safeTitle.Length > 0 ? char.ToUpper(safeTitle[0]) : 'B';
        float circleDiameter = 88f;
        float circleX = (width - circleDiameter) / 2f;
        float circleY = 100f;

        using (var circleBg = new SolidBrush(Color.FromArgb(35, palette.AccentColor)))
        using (var circlePen = new Pen(Color.FromArgb(140, palette.AccentColor), 1.8f))
        {
            g.FillEllipse(circleBg, circleX, circleY, circleDiameter, circleDiameter);
            g.DrawEllipse(circlePen, circleX, circleY, circleDiameter, circleDiameter);
        }

        using (var monoFont = new Font("Georgia", 36f, FontStyle.Bold))
        using (var monoBrush = new SolidBrush(palette.AccentColor))
        {
            var sfMono = new StringFormat
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center
            };
            g.DrawString(initialLetter.ToString(), monoFont, monoBrush, new RectangleF(circleX, circleY, circleDiameter, circleDiameter), sfMono);
        }

        // 6. Book Title (centered, auto-wrapped)
        float titleFontSize = safeTitle.Length switch
        {
            < 30 => 22f,
            < 65 => 18f,
            < 110 => 15f,
            _ => 13f
        };

        using (var titleFont = new Font("Georgia", titleFontSize, FontStyle.Bold))
        using (var titleBrush = new SolidBrush(palette.TextColor))
        {
            var sfTitle = new StringFormat
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
                Trimming = StringTrimming.EllipsisWord
            };
            var titleRect = new RectangleF(36, 210, width - 72, 230);
            g.DrawString(safeTitle, titleFont, titleBrush, titleRect, sfTitle);
        }

        // 7. Decorative divider line above author
        using (var divPen = new Pen(Color.FromArgb(120, palette.AccentColor), 1.5f))
        {
            g.DrawLine(divPen, width / 2f - 40, 465, width / 2f + 40, 465);
        }

        // 8. Author block at bottom
        using (var authorFont = new Font("Segoe UI", 12f, FontStyle.Bold))
        using (var authorBrush = new SolidBrush(palette.SubtextColor))
        {
            var sfAuthor = new StringFormat
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Near,
                Trimming = StringTrimming.EllipsisWord
            };
            var authorRect = new RectangleF(36, 485, width - 72, 70);
            g.DrawString(safeAuthor, authorFont, authorBrush, authorRect, sfAuthor);
        }

        // Encode to JPEG 90%
        using var ms = new MemoryStream();
        var jpgEncoder = GetEncoder(ImageFormat.Jpeg);
        var encoderParams = new EncoderParameters(1);
        encoderParams.Param[0] = new EncoderParameter(Encoder.Quality, 90L);

        if (jpgEncoder != null)
        {
            bmp.Save(ms, jpgEncoder, encoderParams);
        }
        else
        {
            bmp.Save(ms, ImageFormat.Jpeg);
        }

        return ms.ToArray();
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
