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

}
