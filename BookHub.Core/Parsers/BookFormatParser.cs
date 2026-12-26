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

    public static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)

    {

        ".pdf", ".epub", ".mobi", ".azw", ".azw3", ".fb2", ".djvu",

        ".cbr", ".cbz", ".doc", ".docx", ".odt", ".rtf", ".txt",

        ".html", ".htm", ".md", ".csv", ".ppt", ".pptx", ".xls", ".xlsx"

    };

/// <summary>

    /// Strict whitelist of extensions allowed to be opened in ReaderHub / AllReaderBook.

    /// </summary>

    public static readonly HashSet<string> ReaderAllowedExtensions = new(StringComparer.OrdinalIgnoreCase)

    {

        ".pdf",

        ".epub", ".fb2", ".mobi", ".azw", ".azw3",

        ".docx", ".odt", ".txt", ".md", ".rtf", ".html", ".htm",

        ".cbz", ".djvu"

    };

public static bool IsReaderExtensionSupported(string? filePath, out string extension)

    {

        extension = string.IsNullOrWhiteSpace(filePath)

            ? string.Empty

            : Path.GetExtension(filePath.Trim('"', ' ')).ToLowerInvariant();

return !string.IsNullOrWhiteSpace(extension) && ReaderAllowedExtensions.Contains(extension);

    }

public static string BuildUnsupportedFormatMessage(string? extension)

    {

        string extDisplay = string.IsNullOrWhiteSpace(extension) ? "[без розширення]" : extension.ToLowerInvariant();

        return $"Формат файлу {extDisplay} не підтримується ReaderHub. Підтримувані формати: PDF, EPUB, FB2, CBZ, DOCX, ODT, RTF, TXT, MD, HTML";

    }

public static string GetOpenFileDialogFilter() =>

        "Усі підтримувані формати (*.pdf;*.epub;*.fb2;*.cbz;*.docx;*.odt;*.rtf;*.txt;*.md;*.html;*.htm)|*.pdf;*.epub;*.fb2;*.cbz;*.docx;*.odt;*.rtf;*.txt;*.md;*.html;*.htm|" +

        "Книги (PDF, EPUB, FB2, CBZ)|*.pdf;*.epub;*.fb2;*.cbz|" +

        "Документи (DOCX, ODT, RTF, TXT, MD, HTML)|*.docx;*.odt;*.rtf;*.txt;*.md;*.html;*.htm";

public static bool ValidateFileFormatSignature(string filePath, out string errorMessage) =>

        ValidateReaderFileSignature(filePath, out errorMessage);

/// <summary>

    /// Validates the file's magic bytes (header signature) against its declared extension

    /// to prevent opening renamed executables or corrupted binary files.

    /// </summary>

    public static bool ValidateReaderFileSignature(string filePath, out string errorMessage)

    {

        const string CorruptedOrUnsupportedMsg = "Пошкоджений або непідтримуваний файл";

        errorMessage = string.Empty;

try

        {

            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))

            {

                errorMessage = CorruptedOrUnsupportedMsg;

                return false;

            }

string ext = Path.GetExtension(filePath).ToLowerInvariant();

            if (!ReaderAllowedExtensions.Contains(ext))

            {

                errorMessage = BuildUnsupportedFormatMessage(ext);

                return false;

            }

var fi = new FileInfo(filePath);

            if (fi.Length == 0)

            {

                if (ext is ".txt" or ".md" or ".html" or ".htm")

                    return true;

errorMessage = CorruptedOrUnsupportedMsg;

                return false;

            }

using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

            int toRead = (int)Math.Min(fs.Length, 4096);

            byte[] header = new byte[toRead];

            int bytesRead = fs.Read(header, 0, toRead);

if (bytesRead <= 0)

            {

                errorMessage = CorruptedOrUnsupportedMsg;

                return false;

            }

// 1. Global executable binary blacklist: Windows PE ("MZ"), Linux ELF ("\x7FELF"), Mach-O

            if (bytesRead >= 2 && header[0] == 0x4D && header[1] == 0x5A) // "MZ"

            {

                errorMessage = CorruptedOrUnsupportedMsg;

                return false;

            }

            if (bytesRead >= 4 && header[0] == 0x7F && header[1] == 0x45 && header[2] == 0x4C && header[3] == 0x46) // "\x7FELF"

            {

                errorMessage = CorruptedOrUnsupportedMsg;

                return false;

            }

// 2. Format-specific Magic Bytes verification

            switch (ext)

            {

                case ".pdf":

                {

                    // PDF must contain "%PDF-" within the first 1024 bytes

                    int scanLen = Math.Min(bytesRead, 1024);

                    bool hasPdfMagic = false;

                    for (int i = 0; i <= scanLen - 5; i++)

                    {

                        if (header[i] == (byte)'%' &&

                            header[i + 1] == (byte)'P' &&

                            header[i + 2] == (byte)'D' &&

                            header[i + 3] == (byte)'F' &&

                            header[i + 4] == (byte)'-')

                        {

                            hasPdfMagic = true;

                            break;

                        }

                    }

if (!hasPdfMagic)

                    {

                        errorMessage = CorruptedOrUnsupportedMsg;

                        return false;

                    }

                    return true;

                }

case ".epub":

                case ".docx":

                case ".odt":

                case ".cbz":

                {

                    // ZIP container signature: "PK\x03\x04"

                    if (bytesRead < 4 ||

                        header[0] != 0x50 ||

                        header[1] != 0x4B ||

                        header[2] != 0x03 ||

                        header[3] != 0x04)

                    {

                        errorMessage = CorruptedOrUnsupportedMsg;

                        return false;

                    }

try

                    {

                        fs.Position = 0;

                        using var archive = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: true);

                        if (archive.Entries.Count == 0)

                        {

                            errorMessage = CorruptedOrUnsupportedMsg;

                            return false;

                        }

if (ext == ".docx" && archive.GetEntry("word/document.xml") == null)

                        {

                            errorMessage = CorruptedOrUnsupportedMsg;

                            return false;

                        }

if (ext == ".odt" && archive.GetEntry("content.xml") == null)

                        {

                            errorMessage = CorruptedOrUnsupportedMsg;

                            return false;

                        }

if (ext == ".epub" &&

                            archive.GetEntry("META-INF/container.xml") == null &&

                            !archive.Entries.Any(e => e.FullName.EndsWith(".opf", StringComparison.OrdinalIgnoreCase)))

                        {

                            errorMessage = CorruptedOrUnsupportedMsg;

                            return false;

                        }

                    }

                    catch (Exception logEx)

                    {
                        BookHub.Core.Reliability.AppLogger.Debug(logEx, "BookFormatParser.cs catch fallback.");

                        errorMessage = CorruptedOrUnsupportedMsg;

                        return false;

                    }

return true;

                }

case ".djvu":

                {

                    // DjVu magic bytes: "AT&TFORM" or "FORM"

                    bool isAtAndTForm = bytesRead >= 8 &&

                                        header[0] == (byte)'A' && header[1] == (byte)'T' &&

                                        header[2] == (byte)'&' && header[3] == (byte)'T' &&

                                        header[4] == (byte)'F' && header[5] == (byte)'O' &&

                                        header[6] == (byte)'R' && header[7] == (byte)'M';

                    bool isForm = bytesRead >= 4 &&

                                  header[0] == (byte)'F' && header[1] == (byte)'O' &&

                                  header[2] == (byte)'R' && header[3] == (byte)'M';

                    if (!isAtAndTForm && !isForm)

                    {

                        errorMessage = CorruptedOrUnsupportedMsg;

                        return false;

                    }

                    return true;

                }

case ".mobi":

                case ".azw":

                case ".azw3":

                {

                    // PalmDOC / Mobipocket PDB signature at offset 60..68 ("BOOKMOBI" or "TEXtREAd")

                    // or ZIP container for KF8/AZW3

                    bool isZipContainer = bytesRead >= 4 &&

                                          header[0] == 0x50 && header[1] == 0x4B &&

                                          header[2] == 0x03 && header[3] == 0x04;

                    bool isPalmMobi = false;

                    if (bytesRead >= 68)

                    {

                        string pdbMagic = Encoding.ASCII.GetString(header, 60, 8);

                        isPalmMobi = pdbMagic is "BOOKMOBI" or "TEXtREAd";

                    }

if (!isPalmMobi && !isZipContainer)

                    {

                        errorMessage = CorruptedOrUnsupportedMsg;

                        return false;

                    }

                    return true;

                }

case ".rtf":

                {

                    string prefix = Encoding.ASCII.GetString(header, 0, Math.Min(bytesRead, 64)).TrimStart();

                    if (!prefix.StartsWith(@"{\rtf", StringComparison.OrdinalIgnoreCase))

                    {

                        errorMessage = CorruptedOrUnsupportedMsg;

                        return false;

                    }

                    return true;

                }

case ".fb2":

                {

                    var (rawSample, _) = EncodingAndTagWriterService.ReadTextWithAutoEncoding(filePath, maxBytes: 4096);

                    string textSample = rawSample.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');

                    if (!textSample.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase) &&

                        !textSample.Contains("<FictionBook", StringComparison.OrdinalIgnoreCase))

                    {

                        errorMessage = CorruptedOrUnsupportedMsg;

                        return false;

                    }

                    return true;

                }

case ".txt":

                case ".md":

                case ".html":

                case ".htm":

                {

                    if (!LooksLikeValidTextSample(header, bytesRead))

                    {

                        errorMessage = CorruptedOrUnsupportedMsg;

                        return false;

                    }

                    return true;

                }

default:

                    errorMessage = CorruptedOrUnsupportedMsg;

                    return false;

            }

        }

        catch (Exception logEx)

        {
            BookHub.Core.Reliability.AppLogger.Debug(logEx, "BookFormatParser.cs catch fallback.");

            errorMessage = CorruptedOrUnsupportedMsg;

            return false;

        }

    }

private static bool LooksLikeValidTextSample(byte[] buffer, int length)

    {

        if (length <= 0) return true;

// Check for UTF-16 LE / BE BOM

        if (length >= 2 && ((buffer[0] == 0xFF && buffer[1] == 0xFE) || (buffer[0] == 0xFE && buffer[1] == 0xFF)))

            return true;

int nullCount = 0;

        int controlCount = 0;

        for (int i = 0; i < length; i++)

        {

            byte b = buffer[i];

            if (b == 0x00)

            {

                nullCount++;

            }

            else if (b < 0x20 && b != (byte)'\r' && b != (byte)'\n' && b != (byte)'\t' && b != (byte)'\f' && b != (byte)'\b' && b != 0x1B)

            {

                controlCount++;

            }

        }

if (nullCount > 0 || controlCount > Math.Max(4, length / 12))

            return false;

return true;

    }

static BookFormatParser()

    {

        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    }

public static BookRecord CreateStandaloneBookRecord(string filePath, long bookId = 0, int initialPage = 1)

    {

        string fullPath = Path.GetFullPath(filePath.Trim('"', ' '));

        var fi = new FileInfo(fullPath);

        string ext = fi.Extension.ToLowerInvariant();

        string fallbackTitle = CleanFileNameTitle(Path.GetFileNameWithoutExtension(fullPath));

return new BookRecord

        {

            Id = bookId,

            FilePath = fullPath,

            Title = fallbackTitle,

            Author = "Невідомий автор",

            Category = InferCategoryFromPath(fullPath),

            Extension = ext,

            FileSize = fi.Exists ? fi.Length : 0,

            FileModifiedAt = fi.Exists ? fi.LastWriteTime : DateTime.Now,

            AddedAt = DateTime.Now,

            LastOpenedAt = DateTime.Now,

            CurrentPage = Math.Max(1, initialPage),

            PageCount = 1,

            DetectedEncoding = ext == ".pdf" ? "PDF Binary" : "UTF-8"

        };

    }

public static ParsedBookMetadata ParseMetadataAndCover(string filePath)

    {

        var ext = Path.GetExtension(filePath).ToLowerInvariant();

        var rawName = Path.GetFileNameWithoutExtension(filePath);

        var fallbackTitle = CleanFileNameTitle(rawName);

ParsedBookMetadata metadata;

        try

        {

            metadata = ext switch

            {

                ".pdf" => ParsePdf(filePath, fallbackTitle),

                ".epub" => ParseEpub(filePath, fallbackTitle),

                ".fb2" => ParseFb2(filePath, fallbackTitle),

                ".docx" => ParseDocx(filePath, fallbackTitle),

                ".odt" => ParseOdt(filePath, fallbackTitle),

                ".pptx" => ParsePptx(filePath, fallbackTitle),

                ".xlsx" => ParseXlsx(filePath, fallbackTitle),

                ".cbz" => ParseCbz(filePath, fallbackTitle),

".djvu" => ParseDjvu(filePath, fallbackTitle),

                ".html" or ".htm" => ParseHtml(filePath, fallbackTitle),

                ".md" or ".txt" or ".csv" or ".rtf" => ParsePlainTextOrRtf(filePath, fallbackTitle, ext),

                _ => ParseBinaryBookHeader(filePath, fallbackTitle, ext)

            };

        }

        catch (Exception ex)
        {
            BookHub.Core.Observability.DevObservabilityEngine.Instance.InterceptException(
                ex, "BookFormatParser.ParseMetadataAndCover", filePath, "FALLBACK_TO_FILENAME_METADATA");

            metadata = new ParsedBookMetadata
            {
                Title = fallbackTitle,
                Author = "Невідомий автор",
                Category = InferCategoryFromPath(filePath),
                PageCount = EstimatePagesByFileSize(filePath)
            };
        }

        // Auto-repair CP1251/Latin-1 Mojibake across all extracted metadata fields
        metadata.Title = Cp1251MojibakeRepairService.Repair(metadata.Title, out _);
        metadata.Author = Cp1251MojibakeRepairService.Repair(metadata.Author, out _);
        if (!string.IsNullOrWhiteSpace(metadata.Description))
            metadata.Description = Cp1251MojibakeRepairService.Repair(metadata.Description, out _);
        if (!string.IsNullOrWhiteSpace(metadata.Publisher))
            metadata.Publisher = Cp1251MojibakeRepairService.Repair(metadata.Publisher, out _);
        if (!string.IsNullOrWhiteSpace(metadata.Series))
            metadata.Series = Cp1251MojibakeRepairService.Repair(metadata.Series, out _);

        // Smart Metadata Enrichment Step 1: File name heuristics & Garbage sanitization
        bool authorNeedsEnrichment = string.IsNullOrWhiteSpace(metadata.Author) ||
                                     metadata.Author == "Невідомий автор" ||
                                     MetadataSanityValidator.IsGarbageText(metadata.Author);

        bool titleNeedsEnrichment = string.IsNullOrWhiteSpace(metadata.Title) ||
                                    metadata.Title == fallbackTitle ||
                                    metadata.Title.Length < 3 ||
                                    MetadataSanityValidator.IsGarbageText(metadata.Title);

        if ((authorNeedsEnrichment || titleNeedsEnrichment) && FileNameMetadataParser.TryExtract(rawName, out var fnMeta))
        {
            if (authorNeedsEnrichment && !string.IsNullOrWhiteSpace(fnMeta.Author))
            {
                metadata.Author = fnMeta.Author;
            }

            if (titleNeedsEnrichment && !string.IsNullOrWhiteSpace(fnMeta.Title))
            {
                metadata.Title = fnMeta.Title;
            }

            if (!metadata.PublishYear.HasValue && fnMeta.Year.HasValue)
                metadata.PublishYear = fnMeta.Year;

            if (string.IsNullOrWhiteSpace(metadata.Series) && !string.IsNullOrWhiteSpace(fnMeta.Series))
                metadata.Series = fnMeta.Series;

            if (!metadata.VolumeNumber.HasValue && fnMeta.VolumeNumber.HasValue)
                metadata.VolumeNumber = fnMeta.VolumeNumber;
        }

        // Final sanity check: if Title or Author still remains garbage, reset to clean defaults
        if (MetadataSanityValidator.IsGarbageText(metadata.Title))
        {
            metadata.Title = fallbackTitle;
        }
        if (MetadataSanityValidator.IsGarbageText(metadata.Author))
        {
            metadata.Author = "Невідомий автор";
        }

        // Smart Metadata Enrichment Step 2: Procedural Cover Generator fallback

        if (metadata.CoverImageBytes == null || metadata.CoverImageBytes.Length < 64)

        {

            try

            {

                metadata.CoverImageBytes = ProceduralCoverGenerator.GenerateCoverBytes(

                    metadata.Title,

                    metadata.Author,

                    ext.TrimStart('.'));

            }

            catch (Exception logEx)

            {
                BookHub.Core.Reliability.AppLogger.Debug(logEx, "BookFormatParser.cs catch fallback.");

                // Ignore procedural cover rendering error

            }

        }

return metadata;

    }

public static string ExtractTextForFtsIndex(string filePath, bool enableOcrHeuristic = true)

    {

        var ext = Path.GetExtension(filePath).ToLowerInvariant();

        try

        {

            if (ext == ".djvu")

{

try

{

var doc = DjVuDocument.Load(filePath);

var djvuSb = new StringBuilder();

for (int i = 0; i < Math.Min(35, doc.Pages.Count); i++)

{

var txt = doc.Pages[i].GetText();

if (!string.IsNullOrWhiteSpace(txt.Text))

djvuSb.AppendLine(txt.Text);

if (djvuSb.Length > 60000) break;

}

if (djvuSb.Length > 0) return djvuSb.ToString();

}

catch (Exception ex) { BookHub.Core.Reliability.AppLogger.Debug(ex, "BookFormatParser fallback."); }

}

if (ext == ".pdf")

            {

                using var session = new PdfDocumentSession(filePath);

                string text = session.ExtractTextForFtsIndexing(maxPagesToScan: 20);

                if (string.IsNullOrWhiteSpace(text) && enableOcrHeuristic)

                {

                    text = $"[OCR-Scan Ready] {session.Title} {session.Author} {Path.GetFileNameWithoutExtension(filePath)}";

                }

                return text;

            }

var (pages, _) = LoadDocumentPaginatedContent(filePath);

            var sb = new StringBuilder();

            foreach (var p in pages.Take(15))

            {

                sb.AppendLine(p);

                if (sb.Length > 48000) break;

            }

            return sb.ToString();

        }

        catch (Exception logEx)

        {
            BookHub.Core.Reliability.AppLogger.Debug(logEx, "BookFormatParser.cs catch fallback.");

            return Path.GetFileNameWithoutExtension(filePath);

        }

    }

private static ParsedBookMetadata ParsePdf(string filePath, string fallbackTitle)

    {

        using var session = new PdfDocumentSession(filePath);

        byte[]? coverBytes = null;

        try

        {

            if (session.PageCount > 0)

            {

                coverBytes = session.RenderCoverPngBytes(300);

            }

        }

        catch (Exception logEx)

        {
            BookHub.Core.Reliability.AppLogger.Debug(logEx, "BookFormatParser.cs catch fallback.");

            // Ignore thumbnail error

        }

string title = !string.IsNullOrWhiteSpace(session.Title) && session.Title.Length > 2

            ? session.Title

            : fallbackTitle;

string author = !string.IsNullOrWhiteSpace(session.Author)

            ? session.Author

            : "Невідомий автор";

// Multi-page scanning (pages 1..4) to detect ISBN, DOI, Year, and Publisher

        var sbSample = new StringBuilder();

        string? isbn = null;

        string? doi = null;

        int? year = null;

int maxScanPages = Math.Min(4, Math.Max(1, session.PageCount));

        for (int p = 1; p <= maxScanPages; p++)

        {

            string pageText = session.ExtractPageText(p);

            if (!string.IsNullOrWhiteSpace(pageText))

            {

                if (sbSample.Length < 1500)

                {

                    sbSample.AppendLine(pageText);

                }

                var extracted = ExtractIsbnDoiYear(pageText);

                isbn ??= extracted.Isbn;

                doi ??= extracted.Doi;

                year ??= extracted.Year;

if (isbn != null && year != null)

                    break;

            }

        }

string sample = sbSample.ToString().Trim();

        string? publisher = null;
        if (!string.IsNullOrWhiteSpace(sample))
        {
            var pageMeta = BookPageMetadataExtractor.Extract(sample);
            if ((author == "Невідомий автор" || string.IsNullOrWhiteSpace(author) || MetadataSanityValidator.IsGarbageText(author)) && !string.IsNullOrWhiteSpace(pageMeta.Author))
            {
                author = pageMeta.Author;
            }
            if ((title == fallbackTitle || title.Length < 3 || MetadataSanityValidator.IsGarbageText(title)) && !string.IsNullOrWhiteSpace(pageMeta.Title))
            {
                title = pageMeta.Title;
            }
            publisher = pageMeta.Publisher;
            isbn ??= pageMeta.Isbn;
            doi ??= pageMeta.Doi;
            year ??= pageMeta.Year;
        }

        return new ParsedBookMetadata
        {
            Title = title,
            Author = author,
            Publisher = publisher,
            Category = InferCategoryFromPath(filePath),
            PageCount = Math.Max(1, session.PageCount),
            CoverImageBytes = coverBytes,
            Description = sample.Length > 500 ? sample[..500] + "..." : sample,
            Isbn = isbn,
            Doi = doi,
            PublishYear = year,
            DetectedEncoding = "PDF Binary"
        };

    }

private static ParsedBookMetadata ParseEpub(string filePath, string fallbackTitle)

    {

        using var bookRef = EpubReader.OpenBook(filePath);

        string title = !string.IsNullOrWhiteSpace(bookRef.Title) ? bookRef.Title.Trim() : fallbackTitle;

        string author = bookRef.AuthorList is { Count: > 0 }

            ? string.Join(", ", bookRef.AuthorList.Where(a => !string.IsNullOrWhiteSpace(a)))

            : (!string.IsNullOrWhiteSpace(bookRef.Author) ? bookRef.Author : "Невідомий автор");

byte[]? coverBytes = null;

        try

        {

            coverBytes = bookRef.ReadCover();

        }

        catch (Exception logEx)

        {
            BookHub.Core.Reliability.AppLogger.Debug(logEx, "BookFormatParser.cs catch fallback.");

            // Cover optional

        }

int readingOrderCount = 1;

        try

        {

            var readingOrder = bookRef.GetReadingOrder();

            readingOrderCount = Math.Max(1, readingOrder.Count);

        }

        catch (Exception logEx)

        {
            BookHub.Core.Reliability.AppLogger.Debug(logEx, "BookFormatParser.cs catch fallback.");

            readingOrderCount = EstimatePagesByFileSize(filePath);

        }

string desc = StripHtml(bookRef.Description ?? string.Empty);

        var (isbn, doi, year) = ExtractIsbnDoiYear(desc);

return new ParsedBookMetadata

        {

            Title = title,

            Author = string.IsNullOrWhiteSpace(author) ? "Невідомий автор" : author,

            Category = InferCategoryFromPath(filePath),

            PageCount = readingOrderCount,

            Description = desc,

            CoverImageBytes = coverBytes,

            Isbn = isbn,

            Doi = doi,

            PublishYear = year,

            DetectedEncoding = "UTF-8 (EPUB)"

        };

    }

}
