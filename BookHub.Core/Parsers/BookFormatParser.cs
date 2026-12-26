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

public static ParsedBookMetadata ParseFb2(string filePath, string fallbackTitle)

    {

        var (_, detectedEncName) = EncodingAndTagWriterService.ReadTextWithAutoEncoding(filePath, maxBytes: 16384);

var meta = new ParsedBookMetadata

        {

            Title = fallbackTitle,

            Author = "Невідомий автор",

            Category = InferCategoryFromPath(filePath),

            DetectedEncoding = detectedEncName

        };

string? coverId = null;

        bool inTitleInfo = false;

        bool inPublishInfo = false;

        bool inAuthor = false;

        string firstName = string.Empty;

        string middleName = string.Empty;

        string lastName = string.Empty;

        var authors = new List<string>();

        var genres = new List<string>();

        string? description = null;

using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536);

        var settings = new XmlReaderSettings

        {

            IgnoreComments = true,

            IgnoreWhitespace = true,

            DtdProcessing = DtdProcessing.Ignore,

            CheckCharacters = false

        };

using var reader = XmlReader.Create(fs, settings);

        while (reader.Read())

        {

            if (reader.NodeType == XmlNodeType.Element)

            {

                string localName = reader.LocalName;

if (localName == "title-info") inTitleInfo = true;

                else if (localName == "publish-info") inPublishInfo = true;

                else if (inTitleInfo && localName == "book-title")

                {

                    string bt = reader.ReadElementContentAsString().Trim();

                    if (!string.IsNullOrWhiteSpace(bt)) meta.Title = bt;

                }

                else if (inTitleInfo && localName == "genre")

                {

                    string g = reader.ReadElementContentAsString().Trim();

                    if (!string.IsNullOrWhiteSpace(g)) genres.Add(g);

                }

                else if (inTitleInfo && localName == "lang")

                {

                    string lang = reader.ReadElementContentAsString().Trim();

                    if (!string.IsNullOrWhiteSpace(lang)) meta.Language = lang;

                }

                else if (inTitleInfo && localName == "sequence")

                {

                    meta.Series = reader.GetAttribute("name");

                    if (int.TryParse(reader.GetAttribute("number"), out int vol))

                        meta.VolumeNumber = vol;

                }

                else if (inPublishInfo && localName == "publisher")

                {

                    meta.Publisher = reader.ReadElementContentAsString().Trim();

                }

                else if (inPublishInfo && localName == "year")

                {

                    if (int.TryParse(reader.ReadElementContentAsString().Trim(), out int yr))

                        meta.PublishYear = yr;

                }

                else if (inPublishInfo && localName == "isbn")

                {

                    meta.Isbn = reader.ReadElementContentAsString().Trim();

                }

                else if (inTitleInfo && localName == "author")

                {

                    inAuthor = true;

                    firstName = middleName = lastName = string.Empty;

                }

                else if (inTitleInfo && inAuthor && localName == "first-name")

                {

                    firstName = reader.ReadElementContentAsString().Trim();

                }

                else if (inTitleInfo && inAuthor && localName == "middle-name")

                {

                    middleName = reader.ReadElementContentAsString().Trim();

                }

                else if (inTitleInfo && inAuthor && localName == "last-name")

                {

                    lastName = reader.ReadElementContentAsString().Trim();

                }

                else if (inTitleInfo && localName == "annotation")

                {

                    using var sub = reader.ReadSubtree();

                    var sb = new StringBuilder();

                    while (sub.Read())

                    {

                        if (sub.NodeType is XmlNodeType.Text or XmlNodeType.CDATA)

                            sb.Append(sub.Value).Append(' ');

                    }

                    description = sb.ToString().Trim();

                }

                else if (inTitleInfo && localName == "image")

                {

                    for (int i = 0; i < reader.AttributeCount; i++)

                    {

                        reader.MoveToAttribute(i);

                        if (reader.LocalName == "href" && !string.IsNullOrWhiteSpace(reader.Value))

                        {

                            coverId = reader.Value.TrimStart('#');

                        }

                    }

                    reader.MoveToElement();

                }

                else if (localName == "binary")

                {

                    string? binId = reader.GetAttribute("id");

                    string? contentType = reader.GetAttribute("content-type") ?? "";

                    bool isTargetCover = (coverId != null && string.Equals(binId, coverId, StringComparison.OrdinalIgnoreCase))

                                         || (coverId == null && meta.CoverImageBytes == null && contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase));

if (isTargetCover && meta.CoverImageBytes == null)

                    {

                        string base64 = reader.ReadElementContentAsString();

                        try

                        {

                            meta.CoverImageBytes = Convert.FromBase64String(base64.Trim());

                            if (coverId != null)

                                break;

                        }

                        catch (Exception logEx)

                        {
                            BookHub.Core.Reliability.AppLogger.Debug(logEx, "BookFormatParser.cs catch fallback.");

                            // Invalid base64

                        }

                    }

                    else if (coverId == null)

                    {

                        break;

                    }

                }

            }

            else if (reader.NodeType == XmlNodeType.EndElement)

            {

                if (reader.LocalName == "author" && inAuthor)

                {

                    inAuthor = false;

                    var full = string.Join(" ", new[] { firstName, middleName, lastName }.Where(s => !string.IsNullOrWhiteSpace(s)));

                    if (!string.IsNullOrWhiteSpace(full))

                        authors.Add(full);

                }

                else if (reader.LocalName == "title-info") inTitleInfo = false;

                else if (reader.LocalName == "publish-info") inPublishInfo = false;

            }

        }

if (authors.Count > 0)

            meta.Author = string.Join(", ", authors.Distinct());

        if (genres.Count > 0)

            meta.Tags = string.Join(", ", genres.Distinct().Take(5));

        meta.Description = description;

        meta.PageCount = EstimatePagesByFileSize(filePath, bytesPerPage: 2800);

return meta;

    }

public static (List<string> Pages, List<TocItem> Toc) LoadFb2PaginatedContent(string filePath, int charsPerPage = 3500)

    {

        var pages = new List<string>();

        var toc = new List<TocItem>();

        var currentBuilder = new StringBuilder();

using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536);

        var settings = new XmlReaderSettings

        {

            IgnoreComments = true,

            IgnoreWhitespace = true,

            DtdProcessing = DtdProcessing.Ignore,

            CheckCharacters = false

        };

using var reader = XmlReader.Create(fs, settings);

        bool inBody = false;

        bool inTitle = false;

        var titleBuilder = new StringBuilder();

while (reader.Read())

        {

            if (reader.NodeType == XmlNodeType.Element)

            {

                string name = reader.LocalName;

                if (name == "body") inBody = true;

                else if (name == "binary") break;

                else if (inBody && name == "title")

                {

                    inTitle = true;

                    titleBuilder.Clear();

                    currentBuilder.AppendLine();

                }

                else if (inBody && name is "p" or "v" or "subtitle" or "text-author")

                {

                    if (!inTitle) currentBuilder.Append("    ");

                }

                else if (inBody && name == "empty-line")

                {

                    currentBuilder.AppendLine();

                }

            }

            else if (reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA && inBody)

            {

                if (inTitle) titleBuilder.Append(reader.Value).Append(' ');

                else currentBuilder.Append(reader.Value);

            }

            else if (reader.NodeType == XmlNodeType.EndElement && inBody)

            {

                string name = reader.LocalName;

                if (name == "title" && inTitle)

                {

                    inTitle = false;

                    string sectionTitle = Regex.Replace(titleBuilder.ToString(), @"\s+", " ").Trim();

                    if (!string.IsNullOrWhiteSpace(sectionTitle))

                    {

                        if (currentBuilder.Length > 400)

                        {

                            pages.Add(currentBuilder.ToString().Trim());

                            currentBuilder.Clear();

                        }

int targetPage = pages.Count + 1;

                        toc.Add(new TocItem { Title = sectionTitle, PageNumber = targetPage });

                        currentBuilder.AppendLine($"=== {sectionTitle.ToUpperInvariant()} ===").AppendLine();

                    }

                }

                else if (name is "p" or "v" or "subtitle" or "text-author")

                {

                    if (!inTitle)

                    {

                        currentBuilder.AppendLine().AppendLine();

                        if (currentBuilder.Length >= charsPerPage)

                        {

                            pages.Add(currentBuilder.ToString().Trim());

                            currentBuilder.Clear();

                        }

                    }

                }

                else if (name == "body") inBody = false;

            }

        }

if (currentBuilder.Length > 0)

            pages.Add(currentBuilder.ToString().Trim());

if (pages.Count == 0)

            pages.Add("Текст документа порожній або не містить розділів <body>.");

return (pages, toc);

    }

public static (List<string> Pages, List<TocItem> Toc) LoadEpubPaginatedContent(string filePath)

    {

        var pages = new List<string>();

        var toc = new List<TocItem>();

using var bookRef = EpubReader.OpenBook(filePath);

        var readingOrder = bookRef.GetReadingOrder();

        var fileMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

foreach (var item in readingOrder)

        {

            string html = item.ReadContentAsText();

            string cleanText = StripHtmlPreserveParagraphs(html);

            if (string.IsNullOrWhiteSpace(cleanText)) continue;

int startPage = pages.Count + 1;

            fileMap[item.FilePath] = startPage;

            fileMap[Path.GetFileName(item.FilePath)] = startPage;

foreach (var chunk in SplitTextIntoPages(cleanText, 3800))

            {

                pages.Add(chunk);

            }

        }

try

        {

            var navItems = bookRef.GetNavigation();

            if (navItems != null)

            {

                foreach (var nav in navItems)

                {

                    toc.Add(ConvertEpubNav(nav, fileMap));

                }

            }

        }

        catch (Exception logEx)

        {
            BookHub.Core.Reliability.AppLogger.Debug(logEx, "BookFormatParser.cs catch fallback.");

            // Navigation optional

        }

if (pages.Count == 0)

            pages.Add("Не вдалося витягти текстові розділи з EPUB.");

return (pages, toc);

    }

private static TocItem ConvertEpubNav(EpubNavigationItemRef nav, Dictionary<string, int> fileMap)

    {

        int pageNum = 1;

        string? filePath = nav.Link?.ContentFilePath;

        if (!string.IsNullOrWhiteSpace(filePath))

        {

            if (!fileMap.TryGetValue(filePath, out pageNum))

            {

                fileMap.TryGetValue(Path.GetFileName(filePath), out pageNum);

            }

        }

        if (pageNum <= 0) pageNum = 1;

var item = new TocItem

        {

            Title = string.IsNullOrWhiteSpace(nav.Title) ? "Розділ" : nav.Title.Trim(),

            PageNumber = pageNum

        };

if (nav.NestedItems != null)

        {

            foreach (var child in nav.NestedItems)

            {

                item.Children.Add(ConvertEpubNav(child, fileMap));

            }

        }

return item;

    }

public static (List<string> Pages, List<TocItem> Toc) LoadDocumentPaginatedContent(string filePath)

    {

        var ext = Path.GetExtension(filePath).ToLowerInvariant();

        if (ext == ".fb2") return LoadFb2PaginatedContent(filePath);

        if (ext == ".epub") return LoadEpubPaginatedContent(filePath);

string fullText;

        var toc = new List<TocItem>();

if (ext == ".docx")

        {

            fullText = ExtractDocxText(filePath, toc);

        }

        else if (ext == ".odt")

        {

            fullText = ExtractOdtText(filePath);

        }

        else if (ext == ".pptx")

        {

            fullText = ExtractPptxText(filePath, toc);

        }

        else if (ext == ".xlsx")

        {

            fullText = ExtractXlsxText(filePath, toc);

        }

        else if (ext is ".html" or ".htm")

        {

            var (raw, _) = EncodingAndTagWriterService.ReadTextWithAutoEncoding(filePath);

            fullText = StripHtmlPreserveParagraphs(raw);

        }

        else if (ext == ".rtf")

        {

            var (raw, _) = EncodingAndTagWriterService.ReadTextWithAutoEncoding(filePath);

            fullText = StripRtfToPlainText(raw);

        }

        else if (ext is ".txt" or ".md" or ".csv")

        {

            var (raw, _) = EncodingAndTagWriterService.ReadTextWithAutoEncoding(filePath);

            fullText = raw;

            if (ext == ".md")

            {

                ExtractMarkdownHeadings(fullText, toc);

            }

        }

        else if (ext is ".mobi" or ".azw" or ".azw3" or ".cbz")

{

fullText = ExtractBinaryFormatSummary(filePath, ext);

}

else if (ext is ".djvu")

{

return LoadDjvuPaginatedContent(filePath);

}

        else

        {

            throw new InvalidDataException(BuildUnsupportedFormatMessage(ext));

        }

var pages = SplitTextIntoPages(fullText, 3800);

        if (pages.Count == 0)

            pages.Add("Документ порожній.");

return (pages, toc);

    }

private static void ExtractMarkdownHeadings(string md, List<TocItem> toc)

    {

        using var sr = new StringReader(md);

        string? line;

        int charPos = 0;

        while ((line = sr.ReadLine()) != null)

        {

            if (line.StartsWith('#'))

            {

                string title = line.TrimStart('#', ' ').Trim();

                if (!string.IsNullOrWhiteSpace(title))

                {

                    toc.Add(new TocItem { Title = title, PageNumber = Math.Max(1, (charPos / 3800) + 1) });

                }

            }

            charPos += line.Length + 2;

        }

    }

private static ParsedBookMetadata ParseDocx(string filePath, string fallbackTitle)

    {

        var meta = new ParsedBookMetadata

        {

            Title = fallbackTitle,

            Author = "Невідомий автор",

            Category = InferCategoryFromPath(filePath),

            PageCount = EstimatePagesByFileSize(filePath, 4096),

            DetectedEncoding = "OpenXML (UTF-8)"

        };

using var archive = ZipFile.OpenRead(filePath);

        ReadOpenXmlCoreAndAppProps(archive, meta);

if (string.IsNullOrWhiteSpace(meta.Description))

        {

            meta.Description = ExtractDocxText(filePath, null, maxChars: 600);

        }

return meta;

    }

private static ParsedBookMetadata ParseOdt(string filePath, string fallbackTitle)

    {

        string text = ExtractOdtText(filePath, maxChars: 1200);

        return new ParsedBookMetadata

        {

            Title = fallbackTitle,

            Author = "OpenDocument (ODT)",

            Category = InferCategoryFromPath(filePath),

            PageCount = EstimatePagesByFileSize(filePath, 3500),

            Description = text.Length > 500 ? text[..500] + "..." : text,

            DetectedEncoding = "ODF XML (UTF-8)"

        };

    }

private static ParsedBookMetadata ParsePptx(string filePath, string fallbackTitle)

    {

        var toc = new List<TocItem>();

        string text = ExtractPptxText(filePath, toc);

        return new ParsedBookMetadata

        {

            Title = fallbackTitle,

            Author = "Презентація PowerPoint",

            Category = InferCategoryFromPath(filePath),

            PageCount = Math.Max(1, toc.Count),

            Description = text.Length > 500 ? text[..500] + "..." : text,

            DetectedEncoding = "OpenXML Slides"

        };

    }

private static ParsedBookMetadata ParseXlsx(string filePath, string fallbackTitle)

    {

        var toc = new List<TocItem>();

        string text = ExtractXlsxText(filePath, toc);

        return new ParsedBookMetadata

        {

            Title = fallbackTitle,

            Author = "Таблиця Excel",

            Category = InferCategoryFromPath(filePath),

            PageCount = Math.Max(1, toc.Count),

            Description = text.Length > 500 ? text[..500] + "..." : text,

            DetectedEncoding = "OpenXML Workbook"

        };

    }

private static ParsedBookMetadata ParseCbz(string filePath, string fallbackTitle)

    {

        using var archive = ZipFile.OpenRead(filePath);

        var imageEntries = archive.Entries

            .Where(e => e.Name.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||

                        e.Name.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) ||

                        e.Name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||

                        e.Name.EndsWith(".webp", StringComparison.OrdinalIgnoreCase))

            .OrderBy(e => e.FullName)

            .ToList();

byte[]? coverBytes = null;

        if (imageEntries.Count > 0)

        {

            using var s = imageEntries[0].Open();

            using var ms = new MemoryStream();

            s.CopyTo(ms);

            coverBytes = ms.ToArray();

        }

return new ParsedBookMetadata

        {

            Title = fallbackTitle,

            Author = "Комікс / Манґа (CBZ)",

            Category = InferCategoryFromPath(filePath),

            PageCount = Math.Max(1, imageEntries.Count),

            CoverImageBytes = coverBytes,

            Description = $"Архів зображень CBZ ({imageEntries.Count} ілюстрацій).",

            DetectedEncoding = "CBZ Archive"

        };

    }

private static ParsedBookMetadata ParsePlainTextOrRtf(string filePath, string fallbackTitle, string ext)

    {

        var (rawText, encName) = EncodingAndTagWriterService.ReadTextWithAutoEncoding(filePath, maxBytes: 32768);

        string clean = ext == ".rtf" ? StripRtfToPlainText(rawText) : rawText;

string title = fallbackTitle;

        using var sr = new StringReader(clean);

        string? firstLine = sr.ReadLine()?.Trim();

        if (!string.IsNullOrWhiteSpace(firstLine))

        {

            if (firstLine.StartsWith("# "))

                title = firstLine[2..].Trim();

            else if (firstLine.Length is > 3 and < 95)

                title = firstLine;

        }

var (isbn, doi, year) = ExtractIsbnDoiYear(clean);

return new ParsedBookMetadata

        {

            Title = title,

            Author = ext == ".md" ? "Markdown Документ" : "Текстовий документ",

            Category = InferCategoryFromPath(filePath),

            PageCount = EstimatePagesByFileSize(filePath, 3200),

            Description = clean.Length > 450 ? clean[..450].Trim() + "..." : clean.Trim(),

            DetectedEncoding = encName,

            Isbn = isbn,

            Doi = doi,

            PublishYear = year

        };

    }

private static ParsedBookMetadata ParseBinaryBookHeader(string filePath, string fallbackTitle, string ext)

    {

        string formatName = ext.TrimStart('.').ToUpperInvariant();

        return new ParsedBookMetadata

        {

            Title = fallbackTitle,

            Author = $"Формат {formatName}",

            Category = InferCategoryFromPath(filePath),

            PageCount = EstimatePagesByFileSize(filePath, 4096),

            Description = $"Локальний документ формату {formatName} ({Path.GetFileName(filePath)}).",

            DetectedEncoding = $"{formatName} Binary"

        };

    }

private static void ReadOpenXmlCoreAndAppProps(ZipArchive archive, ParsedBookMetadata meta)

    {

        var coreEntry = archive.GetEntry("docProps/core.xml");

        if (coreEntry != null)

        {

            using var s = coreEntry.Open();

            using var xr = XmlReader.Create(s, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore });

            while (xr.Read())

            {

                if (xr.NodeType == XmlNodeType.Element)

                {

                    if (xr.LocalName == "title")

                    {

                        var t = xr.ReadElementContentAsString().Trim();

                        if (!string.IsNullOrWhiteSpace(t)) meta.Title = t;

                    }

                    else if (xr.LocalName == "creator")

                    {

                        var a = xr.ReadElementContentAsString().Trim();

                        if (!string.IsNullOrWhiteSpace(a)) meta.Author = a;

                    }

                    else if (xr.LocalName == "description")

                    {

                        var d = xr.ReadElementContentAsString().Trim();

                        if (!string.IsNullOrWhiteSpace(d)) meta.Description = d;

                    }

                }

            }

        }

var appEntry = archive.GetEntry("docProps/app.xml");

        if (appEntry != null)

        {

            using var s = appEntry.Open();

            using var xr = XmlReader.Create(s, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore });

            while (xr.Read())

            {

                if (xr.NodeType == XmlNodeType.Element && xr.LocalName == "Pages")

                {

                    if (int.TryParse(xr.ReadElementContentAsString(), out int pages) && pages > 0)

                        meta.PageCount = pages;

                }

            }

        }

    }

private static string ExtractDocxText(string filePath, List<TocItem>? toc, int maxChars = int.MaxValue)

    {

        using var archive = ZipFile.OpenRead(filePath);

        var docEntry = archive.GetEntry("word/document.xml");

        if (docEntry == null) return string.Empty;

var sb = new StringBuilder();

        using var s = docEntry.Open();

        using var xr = XmlReader.Create(s, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore });

var paraBuilder = new StringBuilder();

        bool isHeading = false;

while (xr.Read())

        {

            if (xr.NodeType == XmlNodeType.Element)

            {

                if (xr.LocalName == "p")

                {

                    paraBuilder.Clear();

                    isHeading = false;

                }

                else if (xr.LocalName == "pStyle")

                {

                    var val = xr.GetAttribute("w:val") ?? xr.GetAttribute("val") ?? "";

                    if (val.Contains("Heading", StringComparison.OrdinalIgnoreCase) || val.StartsWith('1') || val.StartsWith('2'))

                        isHeading = true;

                }

                else if (xr.LocalName == "t")

                {

                    paraBuilder.Append(xr.ReadElementContentAsString());

                }

            }

            else if (xr.NodeType == XmlNodeType.EndElement && xr.LocalName == "p")

            {

                string line = paraBuilder.ToString().Trim();

                if (!string.IsNullOrWhiteSpace(line))

                {

                    if (isHeading && toc != null && line.Length < 120)

                    {

                        int approxPage = Math.Max(1, (sb.Length / 3800) + 1);

                        toc.Add(new TocItem { Title = line, PageNumber = approxPage });

                    }

                    sb.AppendLine(line).AppendLine();

                    if (sb.Length >= maxChars) break;

                }

            }

        }

return sb.ToString().Trim();

    }

private static string ExtractOdtText(string filePath, int maxChars = int.MaxValue)

    {

        using var archive = ZipFile.OpenRead(filePath);

        var contentEntry = archive.GetEntry("content.xml");

        if (contentEntry == null) return string.Empty;

var sb = new StringBuilder();

        using var s = contentEntry.Open();

        using var xr = XmlReader.Create(s, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore });

        while (xr.Read())

        {

            if (xr.NodeType == XmlNodeType.Text)

            {

                sb.Append(xr.Value).Append(' ');

                if (sb.Length >= maxChars) break;

            }

            else if (xr.NodeType == XmlNodeType.EndElement && xr.LocalName == "p")

            {

                sb.AppendLine().AppendLine();

            }

        }

        return sb.ToString().Trim();

    }

private static string ExtractPptxText(string filePath, List<TocItem> toc)

    {

        using var archive = ZipFile.OpenRead(filePath);

        var slideEntries = archive.Entries

            .Where(e => e.FullName.StartsWith("ppt/slides/slide", StringComparison.OrdinalIgnoreCase) && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))

            .OrderBy(e => e.FullName)

            .ToList();

var sb = new StringBuilder();

        int slideNum = 0;

        foreach (var entry in slideEntries)

        {

            slideNum++;

            toc.Add(new TocItem { Title = $"Слайд {slideNum}", PageNumber = slideNum });

            sb.AppendLine($"=== СЛАЙД {slideNum} ===");

            using var s = entry.Open();

            using var xr = XmlReader.Create(s, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore });

            while (xr.Read())

            {

                if (xr.NodeType == XmlNodeType.Element && xr.LocalName == "t")

                {

                    sb.AppendLine(xr.ReadElementContentAsString());

                }

            }

            sb.AppendLine();

        }

        return sb.ToString().Trim();

    }

private static string ExtractXlsxText(string filePath, List<TocItem> toc)

    {

        using var archive = ZipFile.OpenRead(filePath);

        var sharedStrings = new List<string>();

        var ssEntry = archive.GetEntry("xl/sharedStrings.xml");

        if (ssEntry != null)

        {

            using var s = ssEntry.Open();

            using var xr = XmlReader.Create(s, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore });

            while (xr.Read())

            {

                if (xr.NodeType == XmlNodeType.Element && xr.LocalName == "t")

                    sharedStrings.Add(xr.ReadElementContentAsString());

            }

        }

toc.Add(new TocItem { Title = "Аркуш даних 1", PageNumber = 1 });

        return sharedStrings.Count > 0

            ? string.Join(" | ", sharedStrings)

            : "Табличні дані Excel (XLSX).";

    }

private static string ExtractBinaryFormatSummary(string filePath, string ext)

    {

        var fi = new FileInfo(filePath);

        var sb = new StringBuilder();

        sb.AppendLine($"=== {Path.GetFileName(filePath)} ===");

        sb.AppendLine($"Формат: {ext.ToUpperInvariant()} • Розмір: {fi.Length:N0} байтів");

        sb.AppendLine();

// Extract printable UTF-8 / ASCII text strings for MOBI/AZW/DJVU/DOC/PPT/XLS preview

        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

        int toRead = (int)Math.Min(fs.Length, 131072);

        byte[] buf = new byte[toRead];

        int read = fs.Read(buf, 0, toRead);

var (enc, _) = EncodingAndTagWriterService.DetectEncodingFromBytes(buf, read);

        string raw = enc.GetString(buf, 0, read);

        var matches = Regex.Matches(raw, @"[\p{L}\p{N}\s\.,;:\-\(\)\!\?""'\/]{16,}");

        foreach (Match m in matches.Take(60))

        {

            string line = Regex.Replace(m.Value, @"\s+", " ").Trim();

            if (line.Length >= 16)

                sb.AppendLine(line);

        }

return sb.ToString();

    }

private static string StripRtfToPlainText(string rtf)

    {

        if (string.IsNullOrWhiteSpace(rtf)) return string.Empty;

        string s = Regex.Replace(rtf, @"\\par\b", "\n");

        s = Regex.Replace(s, @"\\[a-zA-Z]+\d*\s?", string.Empty);

        s = s.Replace("{", string.Empty).Replace("}", string.Empty);

        return s.Trim();

    }

private static ParsedBookMetadata ParseHtml(string filePath, string fallbackTitle)

    {

        var (headChunk, encName) = EncodingAndTagWriterService.ReadTextWithAutoEncoding(filePath, maxBytes: 32768);

string title = fallbackTitle;

        var titleMatch = HtmlTitleRegex().Match(headChunk);

        if (titleMatch.Success && !string.IsNullOrWhiteSpace(titleMatch.Groups[1].Value))

        {

            title = System.Net.WebUtility.HtmlDecode(titleMatch.Groups[1].Value.Trim());

        }

string author = "Невідомий автор";

        var authorMatch = HtmlAuthorRegex().Match(headChunk);

        if (authorMatch.Success && !string.IsNullOrWhiteSpace(authorMatch.Groups[1].Value))

        {

            author = System.Net.WebUtility.HtmlDecode(authorMatch.Groups[1].Value.Trim());

        }

string preview = StripHtml(headChunk);

        if (preview.Length > 400) preview = preview[..400] + "...";

return new ParsedBookMetadata

        {

            Title = title,

            Author = author,

            Category = InferCategoryFromPath(filePath),

            PageCount = EstimatePagesByFileSize(filePath, 3500),

            Description = preview,

            DetectedEncoding = encName

        };

    }

public static (string? Isbn, string? Doi, int? Year) ExtractIsbnDoiYear(string text)

    {

        if (string.IsNullOrWhiteSpace(text)) return (null, null, null);

string? isbn = null;

        var isbnMatch = Regex.Match(text, @"ISBN(?:-1[03])?:?\s*([0-9Xx\- ]{10,17})", RegexOptions.IgnoreCase);

        if (isbnMatch.Success)

        {

            string raw = isbnMatch.Groups[1].Value.Trim();

            string digitsOnly = Regex.Replace(raw, @"[^0-9Xx]", "");

            if (digitsOnly.Length is 10 or 13)

            {

                isbn = raw;

            }

        }

string? doi = null;

        var doiMatch = Regex.Match(text, @"\b(10\.\d{4,9}/[-._;()/:A-Za-z0-9]+)\b");

        if (doiMatch.Success)

            doi = doiMatch.Groups[1].Value.Trim();

int? year = null;

        // Priority 1: Copyright symbol ©, (c), copyright followed by 4-digit year

        var copyrightMatch = Regex.Match(text, @"(?i)(?:©|copyright|\(c\))\s*(?:[A-Za-zА-Яа-яієїґ\s,\.]+)?\b(19[5-9]\d|20[0-2]\d)\b");

        if (copyrightMatch.Success && int.TryParse(copyrightMatch.Groups[1].Value, out int cYr))

        {

            year = cYr;

        }

        else

        {

            // Priority 2: City / Publisher pattern: e.g. "Київ, 2021", "Москва: 2018", "New York, 2020"

            var pubMatch = Regex.Match(text, @"(?i)\b(?:Київ|Харків|Львів|Одеса|Москва|СПб|New\s+York|London|Berlin|Tokyo)[\s:,]+(19[5-9]\d|20[0-2]\d)\b");

            if (pubMatch.Success && int.TryParse(pubMatch.Groups[1].Value, out int pYr))

            {

                year = pYr;

            }

            else

            {

                // Priority 3: Fallback 4-digit year in valid range

                var yearMatch = Regex.Match(text, @"\b(19[6-9]\d|20[0-2]\d)\b");

                if (yearMatch.Success && int.TryParse(yearMatch.Groups[1].Value, out int y))

                    year = y;

            }

        }

return (isbn, doi, year);

    }

private static List<string> SplitTextIntoPages(string text, int charsPerPage)

    {

        var pages = new List<string>();

        if (string.IsNullOrWhiteSpace(text)) return pages;

var paragraphs = text.Split(["\r\n\r\n", "\n\n"], StringSplitOptions.RemoveEmptyEntries);

        var current = new StringBuilder();

foreach (var p in paragraphs)

        {

            if (current.Length + p.Length > charsPerPage && current.Length > 0)

            {

                pages.Add(current.ToString().Trim());

                current.Clear();

            }

            current.AppendLine(p.Trim()).AppendLine();

        }

if (current.Length > 0)

            pages.Add(current.ToString().Trim());

return pages;

    }

private static string StripHtmlPreserveParagraphs(string html)

    {

        if (string.IsNullOrWhiteSpace(html)) return string.Empty;

        string s = ScriptStyleRegex().Replace(html, string.Empty);

        s = BlockTagRegex().Replace(s, "\n\n");

        s = AnyTagRegex().Replace(s, string.Empty);

        s = System.Net.WebUtility.HtmlDecode(s);

        return MultiNewlineRegex().Replace(s, "\n\n").Trim();

    }

private static string StripHtml(string html)

    {

        if (string.IsNullOrWhiteSpace(html)) return string.Empty;

        string s = ScriptStyleRegex().Replace(html, " ");

        s = AnyTagRegex().Replace(s, " ");

        s = System.Net.WebUtility.HtmlDecode(s);

        return Regex.Replace(s, @"\s+", " ").Trim();

    }

private static string CleanFileNameTitle(string rawName)

    {

        return rawName.Replace('_', ' ').Trim();

    }

private static string InferCategoryFromPath(string filePath)

    {

        try

        {

            var parent = Directory.GetParent(filePath);

            if (parent != null && !string.IsNullOrWhiteSpace(parent.Name) && parent.Parent != null)

            {

                return parent.Name;

            }

        }

        catch (Exception logEx)

        {
            BookHub.Core.Reliability.AppLogger.Debug(logEx, "BookFormatParser.cs catch fallback.");

            // Ignore

        }

        return "Загальне";

    }

private static int EstimatePagesByFileSize(string filePath, int bytesPerPage = 3200)

    {

        try

        {

            long len = new FileInfo(filePath).Length;

            return Math.Max(1, (int)(len / bytesPerPage));

        }

        catch (Exception logEx)

        {
            BookHub.Core.Reliability.AppLogger.Debug(logEx, "BookFormatParser.cs catch fallback.");

            return 1;

        }

    }

[GeneratedRegex(@"<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]

    private static partial Regex HtmlTitleRegex();

[GeneratedRegex(@"<meta[^>]+name=[""']author[""'][^>]+content=[""']([^""']+)[""']", RegexOptions.IgnoreCase)]

    private static partial Regex HtmlAuthorRegex();

[GeneratedRegex(@"<(script|style)[^>]*>.*?</\1>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]

    private static partial Regex ScriptStyleRegex();

[GeneratedRegex(@"<(/p|/div|/h[1-6]|br\s*/?|/li|/tr)[^>]*>", RegexOptions.IgnoreCase)]

    private static partial Regex BlockTagRegex();

[GeneratedRegex(@"<[^>]+>")]

    private static partial Regex AnyTagRegex();

[GeneratedRegex(@"(\r?\n\s*){3,}")]

    private static partial Regex MultiNewlineRegex();

// =========================================================================

    // FORMATTED FLOWDOCUMENT AST PARSERS (EPUB, FB2, MD, TXT)

    // =========================================================================

public static FormattedBookDocument LoadFormattedDocument(string filePath)

    {

        var ext = Path.GetExtension(filePath).ToLowerInvariant();

        if (ext == ".epub") return LoadEpubFormattedDocument(filePath);

        if (ext == ".fb2") return LoadFb2FormattedDocument(filePath);

        if (ext == ".md") return LoadMarkdownFormattedDocument(filePath);

if (ext == ".djvu") return LoadDjvuFormattedDocument(filePath);

        return LoadPlainTextFormattedDocument(filePath);

    }

public static FormattedBookDocument LoadEpubFormattedDocument(string filePath)

    {

        var doc = new FormattedBookDocument { Title = Path.GetFileNameWithoutExtension(filePath) };

        using var bookRef = EpubReader.OpenBook(filePath);

        if (!string.IsNullOrWhiteSpace(bookRef.Title))

            doc.Title = bookRef.Title.Trim();

if (bookRef.Content?.Images?.Local != null)

        {

            foreach (var img in bookRef.Content.Images.Local)

            {

                try

                {

                    byte[] bytes = img.ReadContentAsBytes();

                    doc.Images[img.Key] = bytes;

                    doc.Images[img.FilePath] = bytes;

                    string fn = Path.GetFileName(img.FilePath);

                    doc.Images[fn] = bytes;

                }

                catch (Exception ex) { BookHub.Core.Reliability.AppLogger.Debug(ex, "BookFormatParser fallback."); }

            }

        }

var readingOrder = bookRef.GetReadingOrder();

        var fileMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

foreach (var item in readingOrder)

        {

            string html = item.ReadContentAsText();

            if (string.IsNullOrWhiteSpace(html)) continue;

var blocks = ParseHtmlToRichBlocks(html, doc.Images);

            if (blocks.Count == 0) continue;

int chapterNum = doc.Chapters.Count + 1;

            fileMap[item.FilePath] = chapterNum;

            fileMap[Path.GetFileName(item.FilePath)] = chapterNum;

string? chapterTitle = blocks.FirstOrDefault(b => b.BlockType == RichBlockType.Heading)?.Inlines.FirstOrDefault()?.Text;

            if (string.IsNullOrWhiteSpace(chapterTitle))

                chapterTitle = $"Розділ {chapterNum}";

var sbPlain = new StringBuilder();

            foreach (var b in blocks)

            {

                if (b.Inlines.Count > 0)

                {

                    sbPlain.AppendLine(string.Join("", b.Inlines.Select(i => i.Text)));

                    sbPlain.AppendLine();

                }

            }

doc.Chapters.Add(new FormattedChapter

            {

                Title = chapterTitle.Trim(),

                ChapterNumber = chapterNum,

                Blocks = blocks,

                PlainText = sbPlain.ToString().Trim()

            });

        }

try

        {

            var navItems = bookRef.GetNavigation();

            if (navItems != null)

            {

                foreach (var nav in navItems)

                {

                    doc.Toc.Add(ConvertEpubNav(nav, fileMap));

                }

            }

        }

        catch (Exception ex) { BookHub.Core.Reliability.AppLogger.Debug(ex, "BookFormatParser fallback."); }

if (doc.Chapters.Count == 0)

        {

            doc.Chapters.Add(new FormattedChapter

            {

                Title = "Документ",

                ChapterNumber = 1,

                Blocks = [RichBlock.Paragraph(new RichInline("Не вдалося витягти текстові розділи з EPUB."))],

                PlainText = "Не вдалося витягти текстові розділи з EPUB."

            });

        }

return doc;

    }

private static List<RichBlock> ParseHtmlToRichBlocks(string html, Dictionary<string, byte[]> images)

    {

        var blocks = new List<RichBlock>();

        if (string.IsNullOrWhiteSpace(html)) return blocks;

html = Regex.Replace(html, @"(?s)<head.*?>.*?</head>", "", RegexOptions.IgnoreCase);

        html = Regex.Replace(html, @"(?s)<script.*?>.*?</script>", "", RegexOptions.IgnoreCase);

        html = Regex.Replace(html, @"(?s)<style.*?>.*?</style>", "", RegexOptions.IgnoreCase);

var bodyMatch = Regex.Match(html, @"(?si)<body[^>]*>(.*?)</body>");

        string body = bodyMatch.Success ? bodyMatch.Groups[1].Value : html;

var blockMatches = Regex.Matches(body, @"(?si)<(h[1-6]|p|blockquote|pre|hr|img|ul|ol|div)([^>]*)>(.*?)</>|(?si)<(hr|img)([^>]*)/>");

if (blockMatches.Count == 0)

        {

            var paras = Regex.Split(body, @"(?:<br\s*/?>\s*){2,}|</?p[^>]*>", RegexOptions.IgnoreCase);

            foreach (var raw in paras)

            {

                var inlines = ParseInlineHtml(raw);

                if (inlines.Count > 0)

                    blocks.Add(new RichBlock { BlockType = RichBlockType.Paragraph, Inlines = inlines });

            }

            return blocks;

        }

foreach (Match m in blockMatches)

        {

            string tag = (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[4].Value).ToLowerInvariant();

            string attrs = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[5].Value;

            string inner = m.Groups[3].Success ? m.Groups[3].Value : "";

if (tag.StartsWith('h') && tag.Length == 2 && char.IsDigit(tag[1]))

            {

                int level = tag[1] - '0';

                string hText = WebUtility.HtmlDecode(Regex.Replace(inner, @"<[^>]+>", " ")).Trim();

                hText = Regex.Replace(hText, @"\s+", " ");

                if (!string.IsNullOrWhiteSpace(hText))

                    blocks.Add(RichBlock.Heading(level, hText));

            }

            else if (tag == "blockquote")

            {

                var inlines = ParseInlineHtml(inner);

                if (inlines.Count > 0)

                    blocks.Add(new RichBlock { BlockType = RichBlockType.Quote, Inlines = inlines });

            }

            else if (tag == "pre")

            {

                string codeText = WebUtility.HtmlDecode(Regex.Replace(inner, @"<[^>]+>", "")).Trim();

                if (!string.IsNullOrWhiteSpace(codeText))

                    blocks.Add(RichBlock.Code(codeText));

            }

            else if (tag == "hr")

            {

                blocks.Add(RichBlock.Divider());

            }

            else if (tag == "img")

            {

                var srcMatch = Regex.Match(attrs, @"src=['""]([^'""]+)['""]", RegexOptions.IgnoreCase);

                if (srcMatch.Success)

                {

                    string src = WebUtility.UrlDecode(srcMatch.Groups[1].Value).Replace('\\', '/');

                    string imgKey = ResolveImageKey(src, images);

                    var altMatch = Regex.Match(attrs, @"alt=['""]([^'""]+)['""]", RegexOptions.IgnoreCase);

                    string? alt = altMatch.Success ? altMatch.Groups[1].Value : null;

                    blocks.Add(RichBlock.Image(imgKey, alt: alt));

                }

            }

            else if (tag is "ul" or "ol")

            {

                bool isOrdered = tag == "ol";

                var listBlock = new RichBlock { BlockType = RichBlockType.List, IsOrderedList = isOrdered };

                var liMatches = Regex.Matches(inner, @"(?si)<li[^>]*>(.*?)</li>");

                foreach (Match li in liMatches)

                {

                    var liInlines = ParseInlineHtml(li.Groups[1].Value);

                    if (liInlines.Count > 0)

                        listBlock.ListItems.Add(liInlines);

                }

                if (listBlock.ListItems.Count > 0)

                    blocks.Add(listBlock);

            }

            else

            {

                var imgInside = Regex.Matches(inner, @"(?si)<img([^>]+)/?>");

                if (imgInside.Count > 0)

                {

                    foreach (Match im in imgInside)

                    {

                        var srcMatch = Regex.Match(im.Groups[1].Value, @"src=['""]([^'""]+)['""]", RegexOptions.IgnoreCase);

                        if (srcMatch.Success)

                        {

                            string src = WebUtility.UrlDecode(srcMatch.Groups[1].Value).Replace('\\', '/');

                            string imgKey = ResolveImageKey(src, images);

                            blocks.Add(RichBlock.Image(imgKey));

                        }

                    }

                    string textOnly = Regex.Replace(inner, @"(?si)<img[^>]+/?>", "");

                    var inlines = ParseInlineHtml(textOnly);

                    if (inlines.Count > 0)

                        blocks.Add(new RichBlock { BlockType = RichBlockType.Paragraph, Inlines = inlines });

                }

                else

                {

                    var inlines = ParseInlineHtml(inner);

                    if (inlines.Count > 0)

                        blocks.Add(new RichBlock { BlockType = RichBlockType.Paragraph, Inlines = inlines });

                }

            }

        }

return blocks;

    }

private static List<RichInline> ParseInlineHtml(string html)

    {

        var result = new List<RichInline>();

        if (string.IsNullOrWhiteSpace(html)) return result;

var tokens = Regex.Matches(html, @"(<[^>]+>|[^<]+)");

        bool isBold = false;

        bool isItalic = false;

        bool isUnderline = false;

        bool isCode = false;

        string? linkUrl = null;

foreach (Match token in tokens)

        {

            string val = token.Value;

            if (val.StartsWith('<') && val.EndsWith('>'))

            {

                string tagContent = val.Trim('<', '>').Trim().ToLowerInvariant();

                bool isClose = tagContent.StartsWith('/');

                string tagName = (isClose ? tagContent[1..] : tagContent).Split(' ')[0];

switch (tagName)

                {

                    case "b":

                    case "strong":

                        isBold = !isClose;

                        break;

                    case "i":

                    case "em":

                        isItalic = !isClose;

                        break;

                    case "u":

                        isUnderline = !isClose;

                        break;

                    case "code":

                    case "tt":

                        isCode = !isClose;

                        break;

                    case "a":

                        if (isClose) linkUrl = null;

                        else

                        {

                            var hrefMatch = Regex.Match(val, @"href=['""]([^'""]+)['""]", RegexOptions.IgnoreCase);

                            linkUrl = hrefMatch.Success ? hrefMatch.Groups[1].Value : null;

                        }

                        break;

                    case "br":

                        result.Add(new RichInline("\n"));

                        break;

                }

            }

            else

            {

                string decoded = WebUtility.HtmlDecode(val);

                decoded = Regex.Replace(decoded, @"[ \t\r\n]+", " ");

                if (!string.IsNullOrWhiteSpace(decoded) || decoded == " ")

                {

                    result.Add(new RichInline(decoded, isBold, isItalic, isUnderline, isCode, linkUrl));

                }

            }

        }

return result;

    }

private static string ResolveImageKey(string src, Dictionary<string, byte[]> images)

    {

        if (images.ContainsKey(src)) return src;

        string clean = src.TrimStart('.', '/');

        if (images.ContainsKey(clean)) return clean;

        string fileName = Path.GetFileName(src);

        if (images.ContainsKey(fileName)) return fileName;

var match = images.Keys.FirstOrDefault(k => k.EndsWith(clean, StringComparison.OrdinalIgnoreCase) ||

                                                    clean.EndsWith(k, StringComparison.OrdinalIgnoreCase) ||

                                                    Path.GetFileName(k).Equals(fileName, StringComparison.OrdinalIgnoreCase));

        return match ?? src;

    }

public static FormattedBookDocument LoadFb2FormattedDocument(string filePath)

    {

        var doc = new FormattedBookDocument { Title = Path.GetFileNameWithoutExtension(filePath) };

using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536);

        var settings = new XmlReaderSettings

        {

            IgnoreComments = true,

            IgnoreWhitespace = true,

            DtdProcessing = DtdProcessing.Ignore,

            CheckCharacters = false

        };

using var reader = XmlReader.Create(fs, settings);

bool inBody = false;

        bool inTitle = false;

        var titleBuilder = new StringBuilder();

        var currentChapterBlocks = new List<RichBlock>();

        string currentChapterTitle = "Початок книги";

while (reader.Read())

        {

            if (reader.NodeType == XmlNodeType.Element)

            {

                string name = reader.LocalName;

                if (name == "binary")

                {

                    string id = reader.GetAttribute("id") ?? "";

                    string base64 = reader.ReadElementContentAsString();

                    try

                    {

                        byte[] bytes = Convert.FromBase64String(base64);

                        doc.Images[id] = bytes;

                        doc.Images["#" + id] = bytes;

                    }

                    catch (Exception ex) { BookHub.Core.Reliability.AppLogger.Debug(ex, "BookFormatParser fallback."); }

                }

                else if (name == "body")

                {

                    inBody = true;

                }

                else if (inBody && name == "title")

                {

                    inTitle = true;

                    titleBuilder.Clear();

                }

                else if (inBody && name == "image")

                {

                    string? href = reader.GetAttribute("href", "http://www.w3.org/1999/xlink") ?? reader.GetAttribute("l:href") ?? reader.GetAttribute("href");

                    if (!string.IsNullOrWhiteSpace(href))

                    {

                        currentChapterBlocks.Add(RichBlock.Image(href.TrimStart('#')));

                    }

                }

                else if (inBody && name is "p" or "v" or "subtitle" or "text-author")

                {

                    if (!inTitle)

                    {

                        string pText = reader.ReadElementContentAsString();

                        if (!string.IsNullOrWhiteSpace(pText))

                        {

                            bool isItalic = name == "text-author";

                            bool isSubtitle = name == "subtitle";

                            if (isSubtitle)

                            {

                                currentChapterBlocks.Add(RichBlock.Heading(2, pText.Trim()));

                            }

                            else

                            {

                                currentChapterBlocks.Add(new RichBlock

                                {

                                    BlockType = RichBlockType.Paragraph,

                                    Inlines = [new RichInline(pText.Trim(), isItalic: isItalic)]

                                });

                            }

                        }

                    }

                }

                else if (inBody && name == "empty-line")

                {

                    currentChapterBlocks.Add(RichBlock.Paragraph(new RichInline(" ")));

                }

            }

            else if (reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA && inTitle)

            {

                titleBuilder.Append(reader.Value).Append(' ');

            }

            else if (reader.NodeType == XmlNodeType.EndElement && inBody)

            {

                string name = reader.LocalName;

                if (name == "title" && inTitle)

                {

                    inTitle = false;

                    string sectionTitle = Regex.Replace(titleBuilder.ToString(), @"\s+", " ").Trim();

                    if (!string.IsNullOrWhiteSpace(sectionTitle))

                    {

                        if (currentChapterBlocks.Count > 0)

                        {

                            var sbPlain = new StringBuilder();

                            foreach (var b in currentChapterBlocks)

                            {

                                if (b.Inlines.Count > 0)

                                    sbPlain.AppendLine(string.Join("", b.Inlines.Select(i => i.Text)));

                            }

                            int chNum = doc.Chapters.Count + 1;

                            doc.Chapters.Add(new FormattedChapter

                            {

                                Title = currentChapterTitle,

                                ChapterNumber = chNum,

                                Blocks = new List<RichBlock>(currentChapterBlocks),

                                PlainText = sbPlain.ToString().Trim()

                            });

                            doc.Toc.Add(new TocItem { Title = currentChapterTitle, PageNumber = chNum });

                            currentChapterBlocks.Clear();

                        }

                        currentChapterTitle = sectionTitle;

                        currentChapterBlocks.Add(RichBlock.Heading(1, sectionTitle));

                    }

                }

                else if (name == "body")

                {

                    inBody = false;

                }

            }

        }

if (currentChapterBlocks.Count > 0)

        {

            var sbPlain = new StringBuilder();

            foreach (var b in currentChapterBlocks)

            {

                if (b.Inlines.Count > 0)

                    sbPlain.AppendLine(string.Join("", b.Inlines.Select(i => i.Text)));

            }

            int chNum = doc.Chapters.Count + 1;

            doc.Chapters.Add(new FormattedChapter

            {

                Title = currentChapterTitle,

                ChapterNumber = chNum,

                Blocks = currentChapterBlocks,

                PlainText = sbPlain.ToString().Trim()

            });

            doc.Toc.Add(new TocItem { Title = currentChapterTitle, PageNumber = chNum });

        }

if (doc.Chapters.Count == 0)

        {

            doc.Chapters.Add(new FormattedChapter

            {

                Title = "Документ",

                ChapterNumber = 1,

                Blocks = [RichBlock.Paragraph(new RichInline("Текст документа порожній."))],

                PlainText = "Текст документа порожній."

            });

        }

return doc;

    }

public static FormattedBookDocument LoadMarkdownFormattedDocument(string filePath)

    {

        var doc = new FormattedBookDocument { Title = Path.GetFileNameWithoutExtension(filePath) };

        var (rawText, _) = EncodingAndTagWriterService.ReadTextWithAutoEncoding(filePath);

var lines = rawText.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);

        var currentBlocks = new List<RichBlock>();

        string currentChapterTitle = "Вступ";

        int chapterNum = 1;

        bool inCodeBlock = false;

        var codeBuilder = new StringBuilder();

        string? codeLang = null;

foreach (var line in lines)

        {

            string trimmed = line.Trim();

if (trimmed.StartsWith("```"))

            {

                if (inCodeBlock)

                {

                    currentBlocks.Add(RichBlock.Code(codeBuilder.ToString().TrimEnd(), codeLang));

                    codeBuilder.Clear();

                    inCodeBlock = false;

                }

                else

                {

                    inCodeBlock = true;

                    codeLang = trimmed[3..].Trim();

                }

                continue;

            }

if (inCodeBlock)

            {

                codeBuilder.AppendLine(line);

                continue;

            }

if (string.IsNullOrWhiteSpace(trimmed))

            {

                continue;

            }

if (trimmed.StartsWith('#'))

            {

                int level = trimmed.TakeWhile(c => c == '#').Count();

                string hText = trimmed.TrimStart('#').Trim();

if (level == 1 && currentBlocks.Count > 0)

                {

                    // New chapter

                    var sb = new StringBuilder();

                    foreach (var b in currentBlocks)

                        sb.AppendLine(string.Join("", b.Inlines.Select(i => i.Text)));

doc.Chapters.Add(new FormattedChapter

                    {

                        Title = currentChapterTitle,

                        ChapterNumber = chapterNum,

                        Blocks = new List<RichBlock>(currentBlocks),

                        PlainText = sb.ToString().Trim()

                    });

                    doc.Toc.Add(new TocItem { Title = currentChapterTitle, PageNumber = chapterNum });

chapterNum++;

                    currentBlocks.Clear();

                    currentChapterTitle = hText;

                }

                else if (level == 1)

                {

                    currentChapterTitle = hText;

                }

currentBlocks.Add(RichBlock.Heading(level, hText));

                if (level == 2)

                {

                    doc.Toc.Add(new TocItem { Title = hText, PageNumber = chapterNum });

                }

                continue;

            }

if (trimmed.StartsWith('>'))

            {

                string quoteText = trimmed.TrimStart('>').Trim();

                var inlines = ParseMarkdownInlines(quoteText);

                currentBlocks.Add(new RichBlock { BlockType = RichBlockType.Quote, Inlines = inlines });

                continue;

            }

if (trimmed is "---" or "***" or "___")

            {

                currentBlocks.Add(RichBlock.Divider());

                continue;

            }

if (trimmed.StartsWith("- ") || trimmed.StartsWith("* ") || Regex.IsMatch(trimmed, @"^\d+\.\s+"))

            {

                string itemText = Regex.Replace(trimmed, @"^(?:[-*]|\d+\.)\s+", "");

                var inlines = ParseMarkdownInlines(itemText);

                var listBlock = new RichBlock { BlockType = RichBlockType.List, IsOrderedList = char.IsDigit(trimmed[0]) };

                listBlock.ListItems.Add(inlines);

                currentBlocks.Add(listBlock);

                continue;

            }

// Normal paragraph

            var pInlines = ParseMarkdownInlines(trimmed);

            if (pInlines.Count > 0)

                currentBlocks.Add(new RichBlock { BlockType = RichBlockType.Paragraph, Inlines = pInlines });

        }

if (currentBlocks.Count > 0)

        {

            var sb = new StringBuilder();

            foreach (var b in currentBlocks)

                sb.AppendLine(string.Join("", b.Inlines.Select(i => i.Text)));

doc.Chapters.Add(new FormattedChapter

            {

                Title = currentChapterTitle,

                ChapterNumber = chapterNum,

                Blocks = currentBlocks,

                PlainText = sb.ToString().Trim()

            });

            doc.Toc.Add(new TocItem { Title = currentChapterTitle, PageNumber = chapterNum });

        }

if (doc.Chapters.Count == 0)

        {

            doc.Chapters.Add(new FormattedChapter

            {

                Title = "Документ",

                ChapterNumber = 1,

                Blocks = [RichBlock.Paragraph(new RichInline("Документ порожній."))],

                PlainText = "Документ порожній."

            });

        }

return doc;

    }

private static List<RichInline> ParseMarkdownInlines(string text)

    {

        var list = new List<RichInline>();

        if (string.IsNullOrWhiteSpace(text)) return list;

// Parse bold **text**, italic *text*, code `text`, and links [text](url)

        var matches = Regex.Matches(text, @"(\*\*[^*]+\*\*|\*[^*]+\*|`[^`]+`|\[[^\]]+\]\([^\)]+\)|[^*`\[]+)");

        foreach (Match m in matches)

        {

            string val = m.Value;

            if (val.StartsWith("**") && val.EndsWith("**") && val.Length > 4)

            {

                list.Add(new RichInline(val[2..^2], isBold: true));

            }

            else if (val.StartsWith('*') && val.EndsWith('*') && val.Length > 2)

            {

                list.Add(new RichInline(val[1..^1], isItalic: true));

            }

            else if (val.StartsWith('`') && val.EndsWith('`') && val.Length > 2)

            {

                list.Add(new RichInline(val[1..^1], isCode: true));

            }

            else if (val.StartsWith('[') && val.Contains("](") && val.EndsWith(')'))

            {

                int closeB = val.IndexOf("](");

                string linkText = val[1..closeB];

                string url = val[(closeB + 2)..^1];

                list.Add(new RichInline(linkText, linkUrl: url));

            }

            else

            {

                list.Add(new RichInline(val));

            }

        }

return list;

    }

public static FormattedBookDocument LoadPlainTextFormattedDocument(string filePath)

    {

        var (pages, toc) = LoadDocumentPaginatedContent(filePath);

        var doc = new FormattedBookDocument

        {

            Title = Path.GetFileNameWithoutExtension(filePath),

            Toc = toc

        };

for (int i = 0; i < pages.Count; i++)

        {

            string pageText = pages[i];

            var blocks = new List<RichBlock>();

            var paras = pageText.Split(new[] { "\r\n\r\n", "\n\n" }, StringSplitOptions.RemoveEmptyEntries);

foreach (var p in paras)

            {

                string clean = p.Trim();

                if (!string.IsNullOrWhiteSpace(clean))

                {

                    blocks.Add(RichBlock.Paragraph(new RichInline(clean)));

                }

            }

if (blocks.Count == 0)

                blocks.Add(RichBlock.Paragraph(new RichInline(pageText)));

doc.Chapters.Add(new FormattedChapter

            {

                Title = $"Сторінка {i + 1}",

                ChapterNumber = i + 1,

                Blocks = blocks,

                PlainText = pageText

            });

        }

return doc;

    }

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