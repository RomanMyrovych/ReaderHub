using BookHub.Core.Sanity;
using System.Net;

using System.IO.Compression;

using System.Text;

using System.Text.RegularExpressions;

using System.Xml;

using BookHub.Core.Models;

using BookHub.Core.Pdf;

using BookHub.Core.Services;

using VersOne.Epub;

using OfficeIMO.DjVu;

namespace BookHub.Core.Parsers;

public static partial class BookFormatParser
{


public static byte[] ConvertRasterImageToPng(OfficeIMO.Drawing.OfficeRasterImage img)

{

int w = img.Width;

int h = img.Height;

byte[] rgba = img.GetPixels();

using var bmp = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);

var data = bmp.LockBits(

new System.Drawing.Rectangle(0, 0, w, h),

System.Drawing.Imaging.ImageLockMode.WriteOnly,

System.Drawing.Imaging.PixelFormat.Format32bppArgb);

try

{

byte[] bgra = new byte[rgba.Length];

for (int i = 0; i < rgba.Length; i += 4)

{

bgra[i] = rgba[i + 2];     // B

bgra[i + 1] = rgba[i + 1]; // G

bgra[i + 2] = rgba[i];     // R

bgra[i + 3] = rgba[i + 3]; // A

}

System.Runtime.InteropServices.Marshal.Copy(bgra, 0, data.Scan0, bgra.Length);

}

finally

{

bmp.UnlockBits(data);

}

using var ms = new MemoryStream();

bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);

return ms.ToArray();

}

private static ParsedBookMetadata ParseDjvu(string filePath, string fallbackTitle)

{

var meta = new ParsedBookMetadata

{

Title = fallbackTitle,

Author = "Невідомий автор",

Category = InferCategoryFromPath(filePath),

PageCount = 1,

DetectedEncoding = "DJVU Text Layer"

};

try

{

var doc = DjVuDocument.Load(filePath);

int pageCount = Math.Max(1, doc.Pages.Count);

meta.PageCount = pageCount;

// Render Page 0 as Cover Image

if (doc.Pages.Count > 0)

{

try

{

var p0 = doc.Pages[0];

var rendered = p0.Render(new DjVuRenderOptions { Dpi = 96 });

if (rendered?.Image != null)

{

meta.CoverImageBytes = ConvertRasterImageToPng(rendered.Image);

}

}

catch (Exception ex) { BookHub.Core.Reliability.AppLogger.Debug(ex, "BookFormatParser fallback."); }

}

// Extract metadata from first few pages text layer

var sb = new StringBuilder();

for (int i = 0; i < Math.Min(6, doc.Pages.Count); i++)

{

try

{

var txt = doc.Pages[i].GetText();

if (!string.IsNullOrWhiteSpace(txt.Text))

sb.AppendLine(txt.Text);

}

catch (Exception ex) { BookHub.Core.Reliability.AppLogger.Debug(ex, "BookFormatParser fallback."); }

}

string head = sb.ToString();

if (!string.IsNullOrWhiteSpace(head))

{

var lines = head.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)

.Where(l => l.Length > 2 && l.Length < 100)

.Take(25)

.ToList();

foreach (var line in lines)

{

if (line.Contains("Автор", StringComparison.OrdinalIgnoreCase) ||

line.Contains("Укладач", StringComparison.OrdinalIgnoreCase) ||

line.Contains("Редактор", StringComparison.OrdinalIgnoreCase))

{

meta.Author = line;

break;

}

}

meta.Description = head.Length > 400 ? head[..400].Trim() + "..." : head.Trim();

}

}

catch (Exception logEx)

{
    BookHub.Core.Reliability.AppLogger.Debug(logEx, "BookFormatParser.cs catch fallback.");

meta.PageCount = EstimatePagesByFileSize(filePath, 4096);

}

return meta;

}

public static (List<string> Pages, List<TocItem> Toc) LoadDjvuPaginatedContent(string filePath)

{

var pages = new List<string>();

var toc = new List<TocItem>();

try

{

var doc = DjVuDocument.Load(filePath);

int total = doc.Pages.Count;

for (int i = 0; i < total; i++)

{

var p = doc.Pages[i];

string pageText = string.Empty;

try

{

var txt = p.GetText();

if (!string.IsNullOrWhiteSpace(txt.Text))

pageText = txt.Text.Trim();

}

catch (Exception ex) { BookHub.Core.Reliability.AppLogger.Debug(ex, "BookFormatParser fallback."); }

if (string.IsNullOrWhiteSpace(pageText))

pageText = $"[Сторінка {i + 1}]";

pages.Add(pageText);

if (toc.Count < 80 && pageText.Length > 10)

{

var firstLine = pageText.Split('\n')[0].Trim();

if (firstLine.Length < 60 && (firstLine.StartsWith("Розділ") || firstLine.StartsWith("Глава") || firstLine.StartsWith("Частина") || firstLine.StartsWith("Зміст")))

{

toc.Add(new TocItem { Title = firstLine, PageNumber = i + 1 });

}

}

}

}

catch (Exception ex)

{

pages.Add($"Помилка читання DjVu: {ex.Message}");

}

if (pages.Count == 0)

pages.Add("Документ DjVu порожній.");

return (pages, toc);

}

public static FormattedBookDocument LoadDjvuFormattedDocument(string filePath)

{

var doc = new FormattedBookDocument

{

Title = CleanFileNameTitle(Path.GetFileNameWithoutExtension(filePath))

};

try

{

var djvuDoc = DjVuDocument.Load(filePath);

int total = djvuDoc.Pages.Count;

var toc = new List<TocItem>();

int renderedImagesCount = 0;

for (int i = 0; i < total; i++)

{

var p = djvuDoc.Pages[i];

string pageText = string.Empty;

try

{

var txt = p.GetText();

if (!string.IsNullOrWhiteSpace(txt.Text))

pageText = txt.Text.Trim();

}

catch (Exception ex) { BookHub.Core.Reliability.AppLogger.Debug(ex, "BookFormatParser fallback."); }

var blocks = new List<RichBlock>();

if (!string.IsNullOrWhiteSpace(pageText))

{

var paras = pageText.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

foreach (var para in paras)

{

string clean = para.Trim();

if (string.IsNullOrWhiteSpace(clean)) continue;

if (clean.Length < 75 && (clean.StartsWith("Розділ", StringComparison.OrdinalIgnoreCase) ||

clean.StartsWith("Глава", StringComparison.OrdinalIgnoreCase) ||

clean.StartsWith("Частина", StringComparison.OrdinalIgnoreCase) ||

clean.StartsWith("Зміст", StringComparison.OrdinalIgnoreCase) ||

clean.StartsWith("Вступ", StringComparison.OrdinalIgnoreCase) ||

clean.StartsWith("Передмова", StringComparison.OrdinalIgnoreCase) ||

clean.StartsWith("Післямова", StringComparison.OrdinalIgnoreCase) ||

clean.StartsWith("І ", StringComparison.OrdinalIgnoreCase) ||

clean.StartsWith("II ", StringComparison.OrdinalIgnoreCase) ||

clean.StartsWith("III ", StringComparison.OrdinalIgnoreCase) ||

clean.StartsWith("IV ", StringComparison.OrdinalIgnoreCase) ||

clean.StartsWith("V ", StringComparison.OrdinalIgnoreCase)))

{

blocks.Add(RichBlock.Heading(2, clean));

if (toc.Count < 80)

{

toc.Add(new TocItem { Title = clean, PageNumber = i + 1 });

}

}

else

{

blocks.Add(RichBlock.Paragraph(new RichInline(clean)));

}

}

}

else

{

// If page has no text layer, render visual raster page if within reasonable limit

if (renderedImagesCount < 40)

{

try

{

var rendered = p.Render(new DjVuRenderOptions { Dpi = 96 });

if (rendered?.Image != null)

{

byte[] pngBytes = ConvertRasterImageToPng(rendered.Image);

string imgKey = $"djvu_page_{i + 1}.png";

doc.Images[imgKey] = pngBytes;

blocks.Add(RichBlock.Image(imgKey));

renderedImagesCount++;

}

}

catch (Exception logEx)

{
    BookHub.Core.Reliability.AppLogger.Debug(logEx, "BookFormatParser.cs catch fallback.");

blocks.Add(RichBlock.Paragraph(new RichInline($"[Сторінка {i + 1}]")));

}

}

else

{

blocks.Add(RichBlock.Paragraph(new RichInline($"[Сторінка {i + 1}]")));

}

}

if (blocks.Count == 0)

{

blocks.Add(RichBlock.Paragraph(new RichInline($"[Сторінка {i + 1}]")));

}

string chapterTitle = $"Сторінка {i + 1}";

string plainText = !string.IsNullOrWhiteSpace(pageText) ? pageText : $"[Сторінка {i + 1}]";

doc.Chapters.Add(new FormattedChapter

{

Title = chapterTitle,

ChapterNumber = i + 1,

Blocks = blocks,

PlainText = plainText

});

}

doc.Toc = toc;

return doc;

}

catch (Exception)

{

return LoadPlainTextFormattedDocument(filePath);

}

}

}