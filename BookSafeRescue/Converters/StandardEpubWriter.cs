using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using BookHub.Core.Conversion;

namespace BookSafeRescue.Converters;

/// <summary>
/// Генератор стандартного EPUB 2/3 архіву з BookDocumentAst.
/// Обов'язково валідує кожен розділ через XDocument.Parse() перед записом у ZIP-архів.
/// </summary>
public static class StandardEpubWriter
{
    public static void WriteEpub(BookDocumentAst ast, string outputPath, Action<double, string>? onProgress = null)
    {
        if (File.Exists(outputPath))
            File.Delete(outputPath);

        string bookUuid = Guid.NewGuid().ToString("D");

        using var fs = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false);

        // 1. Перший запис: mimetype (без стиснення, згідно зі специфікацією OCF)
        var mimeEntry = zip.CreateEntry("mimetype", CompressionLevel.NoCompression);
        using (var s = mimeEntry.Open())
        {
            byte[] bytes = Encoding.ASCII.GetBytes("application/epub+zip");
            s.Write(bytes, 0, bytes.Length);
        }

        // 2. META-INF/container.xml
        WriteXmlEntry(zip, "META-INF/container.xml", """
            <?xml version="1.0" encoding="UTF-8"?>
            <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
              <rootfiles>
                <rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/>
              </rootfiles>
            </container>
            """);

        // 3. OEBPS/style.css (Чиста адаптивна типографіка для E-Ink та екранних читалок)
        WriteTextEntry(zip, "OEBPS/style.css", """
            body {
              font-family: Georgia, "Bookerly", "PT Serif", serif;
              line-height: 1.55;
              margin: 3% 4%;
              text-align: justify;
            }
            h1 {
              font-size: 1.45em;
              font-weight: bold;
              margin: 1.5em 0 0.8em 0;
              text-align: left;
              page-break-before: always;
            }
            h2 {
              font-size: 1.25em;
              font-weight: bold;
              margin: 1.2em 0 0.6em 0;
              text-align: left;
            }
            h3 {
              font-size: 1.1em;
              font-weight: bold;
              margin: 1em 0 0.4em 0;
            }
            p {
              margin: 0 0 0.45em 0;
              text-indent: 1.25em;
            }
            blockquote {
              margin: 0.8em 1.5em;
              font-style: italic;
              border-left: 3px solid #888;
              padding-left: 0.8em;
            }
            pre, code {
              font-family: Consolas, "JetBrains Mono", monospace;
              font-size: 0.88em;
              background-color: #f4f4f4;
            }
            pre {
              padding: 0.7em;
              overflow-x: auto;
              white-space: pre-wrap;
              border: 1px solid #ddd;
              margin: 0.8em 0;
            }
            hr {
              border: none;
              border-top: 1px solid #aaa;
              margin: 1.2em 25%;
            }
            """);

        bool hasCover = ast.CoverImageBytes != null && ast.CoverImageBytes.Length > 64;
        if (hasCover)
        {
            var covEntry = zip.CreateEntry("OEBPS/cover.jpg", CompressionLevel.Optimal);
            using var cs = covEntry.Open();
            cs.Write(ast.CoverImageBytes!, 0, ast.CoverImageBytes!.Length);
        }

        if (ast.Sections.Count == 0)
        {
            ast.Sections.Add(new BookSectionNode
            {
                Level = 1,
                Title = ast.Title,
                Blocks = [new BookBlockNode { Kind = BookBlockKind.Paragraph, Text = ast.Description ?? ast.Title }]
            });
        }

        // 4. Запис розділів OEBPS/chapter_X.xhtml з обов'язковою перевіркою XDocument.Parse()
        int totalSections = ast.Sections.Count;
        for (int i = 0; i < totalSections; i++)
        {
            var sec = ast.Sections[i];
            onProgress?.Invoke(0.55 + 0.35 * (i + 1) / totalSections, $"Генерація та XML-валідація розділу {i + 1}/{totalSections}...");

            string xhtml = BuildSectionXhtml(sec, ast.Language);
            WriteValidatedXhtmlEntry(zip, $"OEBPS/chapter_{i + 1:D3}.xhtml", xhtml);
        }

        // 5. OEBPS/toc.ncx
        string ncxXml = BuildTocNcx(ast, bookUuid);
        WriteValidatedXhtmlEntry(zip, "OEBPS/toc.ncx", ncxXml);

        // 6. OEBPS/content.opf
        string opfXml = BuildContentOpf(ast, bookUuid, hasCover);
        WriteValidatedXhtmlEntry(zip, "OEBPS/content.opf", opfXml);
    }

    private static string BuildSectionXhtml(BookSectionNode section, string lang)
    {
        var sb = new StringBuilder();
        string safeTitle = EscapeXml(string.IsNullOrWhiteSpace(section.Title) ? "Розділ" : section.Title);
        string safeLang = EscapeXml(string.IsNullOrWhiteSpace(lang) ? "uk" : lang);

        sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        sb.AppendLine($"<html xmlns=\"http://www.w3.org/1999/xhtml\" xml:lang=\"{safeLang}\">");
        sb.AppendLine("<head>");
        sb.AppendLine($"  <title>{safeTitle}</title>");
        sb.AppendLine("  <link rel=\"stylesheet\" type=\"text/css\" href=\"style.css\"/>");
        sb.AppendLine("</head>");
        sb.AppendLine("<body>");
        sb.AppendLine($"  <h1>{safeTitle}</h1>");

        foreach (var block in section.Blocks)
        {
            string text = EscapeXml(block.Text);
            if (string.IsNullOrWhiteSpace(text) && block.Kind != BookBlockKind.Divider)
                continue;

            switch (block.Kind)
            {
                case BookBlockKind.SubHeading:
                    int lvl = Math.Clamp(block.SubHeadingLevel, 2, 3);
                    sb.AppendLine($"  <h{lvl}>{text}</h{lvl}>");
                    break;

                case BookBlockKind.QuoteOrEpigraph:
                    sb.AppendLine($"  <blockquote><p>{text}</p></blockquote>");
                    break;

                case BookBlockKind.CodeBlock:
                    sb.AppendLine($"  <pre><code>{text}</code></pre>");
                    break;

                case BookBlockKind.PoemStanza:
                    sb.AppendLine($"  <blockquote><p>{text.Replace("\n", "<br/>")}</p></blockquote>");
                    break;

                case BookBlockKind.Divider:
                    sb.AppendLine("  <hr/>");
                    break;

                default:
                    sb.AppendLine($"  <p>{text}</p>");
                    break;
            }
        }

        sb.AppendLine("</body>");
        sb.AppendLine("</html>");
        return sb.ToString();
    }

    private static string BuildTocNcx(BookDocumentAst ast, string bookUuid)
    {
        var sb = new StringBuilder();
        sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        sb.AppendLine("<ncx xmlns=\"http://www.daisy.org/z3986/2005/ncx/\" version=\"2005-1\">");
        sb.AppendLine("  <head>");
        sb.AppendLine($"    <meta name=\"dtb:uid\" content=\"urn:uuid:{bookUuid}\"/>");
        sb.AppendLine("    <meta name=\"dtb:depth\" content=\"2\"/>");
        sb.AppendLine("    <meta name=\"dtb:totalPageCount\" content=\"0\"/>");
        sb.AppendLine("    <meta name=\"dtb:maxPageNumber\" content=\"0\"/>");
        sb.AppendLine("  </head>");
        sb.AppendLine($"  <docTitle><text>{EscapeXml(ast.Title)}</text></docTitle>");
        sb.AppendLine($"  <docAuthor><text>{EscapeXml(ast.Author)}</text></docAuthor>");
        sb.AppendLine("  <navMap>");

        for (int i = 0; i < ast.Sections.Count; i++)
        {
            string title = EscapeXml(string.IsNullOrWhiteSpace(ast.Sections[i].Title) ? $"Розділ {i + 1}" : ast.Sections[i].Title);
            string file = $"chapter_{i + 1:D3}.xhtml";
            sb.AppendLine($"    <navPoint id=\"navPoint-{i + 1}\" playOrder=\"{i + 1}\">");
            sb.AppendLine($"      <navLabel><text>{title}</text></navLabel>");
            sb.AppendLine($"      <content src=\"{file}\"/>");
            sb.AppendLine("    </navPoint>");
        }

        sb.AppendLine("  </navMap>");
        sb.AppendLine("</ncx>");
        return sb.ToString();
    }

    private static string BuildContentOpf(BookDocumentAst ast, string bookUuid, bool hasCover)
    {
        var sb = new StringBuilder();
        sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        sb.AppendLine("<package xmlns=\"http://www.idpf.org/2007/opf\" unique-identifier=\"BookId\" version=\"2.0\">");
        sb.AppendLine("  <metadata xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:opf=\"http://www.idpf.org/2007/opf\">");
        sb.AppendLine($"    <dc:title>{EscapeXml(ast.Title)}</dc:title>");
        sb.AppendLine($"    <dc:creator opf:role=\"aut\">{EscapeXml(ast.Author)}</dc:creator>");
        sb.AppendLine($"    <dc:language>{EscapeXml(string.IsNullOrWhiteSpace(ast.Language) ? "uk" : ast.Language)}</dc:language>");
        sb.AppendLine($"    <dc:identifier id=\"BookId\" opf:scheme=\"UUID\">urn:uuid:{bookUuid}</dc:identifier>");
        if (!string.IsNullOrWhiteSpace(ast.Publisher))
            sb.AppendLine($"    <dc:publisher>{EscapeXml(ast.Publisher!)}</dc:publisher>");
        if (ast.PublishYear.HasValue)
            sb.AppendLine($"    <dc:date>{ast.PublishYear.Value}</dc:date>");
        if (!string.IsNullOrWhiteSpace(ast.Description))
            sb.AppendLine($"    <dc:description>{EscapeXml(ast.Description!)}</dc:description>");
        if (hasCover)
            sb.AppendLine("    <meta name=\"cover\" content=\"cover-image\"/>");
        sb.AppendLine("  </metadata>");

        sb.AppendLine("  <manifest>");
        sb.AppendLine("    <item id=\"ncx\" href=\"toc.ncx\" media-type=\"application/x-dtbncx+xml\"/>");
        sb.AppendLine("    <item id=\"css\" href=\"style.css\" media-type=\"text/css\"/>");
        if (hasCover)
            sb.AppendLine("    <item id=\"cover-image\" href=\"cover.jpg\" media-type=\"image/jpeg\"/>");

        for (int i = 0; i < ast.Sections.Count; i++)
        {
            sb.AppendLine($"    <item id=\"ch{i + 1:D3}\" href=\"chapter_{i + 1:D3}.xhtml\" media-type=\"application/xhtml+xml\"/>");
        }
        sb.AppendLine("  </manifest>");

        sb.AppendLine("  <spine toc=\"ncx\">");
        for (int i = 0; i < ast.Sections.Count; i++)
        {
            sb.AppendLine($"    <itemref idref=\"ch{i + 1:D3}\"/>");
        }
        sb.AppendLine("  </spine>");
        sb.AppendLine("</package>");
        return sb.ToString();
    }

    private static void WriteValidatedXhtmlEntry(ZipArchive zip, string entryPath, string xmlContent)
    {
        // Сувора перевірка валідності XML перед додаванням у контейнер EPUB
        _ = XDocument.Parse(xmlContent);
        WriteTextEntry(zip, entryPath, xmlContent);
    }

    private static void WriteXmlEntry(ZipArchive zip, string entryPath, string xmlContent)
    {
        _ = XDocument.Parse(xmlContent);
        WriteTextEntry(zip, entryPath, xmlContent);
    }

    private static void WriteTextEntry(ZipArchive zip, string entryPath, string content)
    {
        var entry = zip.CreateEntry(entryPath, CompressionLevel.Optimal);
        using var stream = entry.Open();
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        writer.Write(content);
    }

    public static string EscapeXml(string? input)
    {
        if (string.IsNullOrEmpty(input))
            return string.Empty;

        var sb = new StringBuilder(input.Length + 16);
        foreach (char c in input)
        {
            if (c == '\t' || c == '\n' || c == '\r' || (c >= 0x20 && c <= 0xD7FF) || (c >= 0xE000 && c <= 0xFFFD))
            {
                switch (c)
                {
                    case '&': sb.Append("&amp;"); break;
                    case '<': sb.Append("&lt;"); break;
                    case '>': sb.Append("&gt;"); break;
                    case '"': sb.Append("&quot;"); break;
                    case '\'': sb.Append("&apos;"); break;
                    default: sb.Append(c); break;
                }
            }
        }
        return sb.ToString();
    }
}
