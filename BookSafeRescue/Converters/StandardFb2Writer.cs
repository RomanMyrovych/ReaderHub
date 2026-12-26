using System;
using System.IO;
using System.Text;
using System.Xml.Linq;
using BookHub.Core.Conversion;

namespace BookSafeRescue.Converters;

/// <summary>
/// Генератор стандартного FictionBook 2.0 XML (.fb2) із BookDocumentAst.
/// Обов'язково перевіряє результуючий XML через XDocument.Parse() перед збереженням.
/// </summary>
public static class StandardFb2Writer
{
    public static void WriteFb2(BookDocumentAst ast, string outputPath, Action<double, string>? onProgress = null)
    {
        onProgress?.Invoke(0.60, "Формування структури FictionBook 2.0 XML...");

        string escTitle = StandardEpubWriter.EscapeXml(ast.Title);
        string escLang = StandardEpubWriter.EscapeXml(string.IsNullOrWhiteSpace(ast.Language) ? "uk" : ast.Language);

        // Розділяємо ім'я та прізвище автора
        string firstName = "Невідомий";
        string lastName = "Автор";
        if (!string.IsNullOrWhiteSpace(ast.Author))
        {
            var parts = ast.Author.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 1)
            {
                firstName = string.Empty;
                lastName = parts[0];
            }
            else if (parts.Length >= 2)
            {
                firstName = parts[0];
                lastName = string.Join(" ", parts[1..]);
            }
        }

        bool hasCover = ast.CoverImageBytes != null && ast.CoverImageBytes.Length > 64;

        var sb = new StringBuilder(65536);
        sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        sb.AppendLine("<FictionBook xmlns=\"http://www.gribuser.ru/xml/fictionbook/2.0\" xmlns:l=\"http://www.w3.org/1999/xlink\">");
        sb.AppendLine("  <description>");
        sb.AppendLine("    <title-info>");
        sb.AppendLine("      <genre>comp_www</genre>");
        sb.AppendLine("      <author>");
        sb.AppendLine($"        <first-name>{StandardEpubWriter.EscapeXml(firstName)}</first-name>");
        sb.AppendLine($"        <last-name>{StandardEpubWriter.EscapeXml(lastName)}</last-name>");
        sb.AppendLine("      </author>");
        sb.AppendLine($"      <book-title>{escTitle}</book-title>");

        if (!string.IsNullOrWhiteSpace(ast.Description))
        {
            sb.AppendLine("      <annotation>");
            sb.AppendLine($"        <p>{StandardEpubWriter.EscapeXml(ast.Description!)}</p>");
            sb.AppendLine("      </annotation>");
        }

        if (ast.PublishYear.HasValue)
        {
            sb.AppendLine($"      <date value=\"{ast.PublishYear.Value}-01-01\">{ast.PublishYear.Value}</date>");
        }

        if (hasCover)
        {
            sb.AppendLine("      <coverpage><image l:href=\"#cover.jpg\"/></coverpage>");
        }

        sb.AppendLine($"      <lang>{escLang}</lang>");
        sb.AppendLine("    </title-info>");

        if (!string.IsNullOrWhiteSpace(ast.Publisher) || !string.IsNullOrWhiteSpace(ast.Isbn) || ast.PublishYear.HasValue)
        {
            sb.AppendLine("    <publish-info>");
            if (!string.IsNullOrWhiteSpace(ast.Publisher))
                sb.AppendLine($"      <publisher>{StandardEpubWriter.EscapeXml(ast.Publisher!)}</publisher>");
            if (ast.PublishYear.HasValue)
                sb.AppendLine($"      <year>{ast.PublishYear.Value}</year>");
            if (!string.IsNullOrWhiteSpace(ast.Isbn))
                sb.AppendLine($"      <isbn>{StandardEpubWriter.EscapeXml(ast.Isbn!)}</isbn>");
            sb.AppendLine("    </publish-info>");
        }

        sb.AppendLine("    <document-info>");
        sb.AppendLine("      <program-used>ReaderHub BookSafeRescue Converter 2.0</program-used>");
        sb.AppendLine($"      <id>{Guid.NewGuid():D}</id>");
        sb.AppendLine("      <version>1.0</version>");
        sb.AppendLine("    </document-info>");
        sb.AppendLine("  </description>");

        sb.AppendLine("  <body>");
        sb.AppendLine($"    <title><p>{escTitle}</p></title>");

        if (ast.Sections.Count == 0)
        {
            sb.AppendLine("    <section>");
            sb.AppendLine($"      <p>{escTitle}</p>");
            sb.AppendLine("    </section>");
        }
        else
        {
            foreach (var sec in ast.Sections)
            {
                sb.AppendLine("    <section>");
                if (!string.IsNullOrWhiteSpace(sec.Title))
                {
                    sb.AppendLine($"      <title><p>{StandardEpubWriter.EscapeXml(sec.Title)}</p></title>");
                }

                bool hasAnyBlock = false;
                foreach (var block in sec.Blocks)
                {
                    string txt = StandardEpubWriter.EscapeXml(block.Text);
                    if (string.IsNullOrWhiteSpace(txt) && block.Kind != BookBlockKind.Divider)
                        continue;

                    hasAnyBlock = true;
                    switch (block.Kind)
                    {
                        case BookBlockKind.SubHeading:
                            sb.AppendLine($"      <subtitle>{txt}</subtitle>");
                            break;

                        case BookBlockKind.QuoteOrEpigraph:
                            sb.AppendLine($"      <cite><p>{txt}</p></cite>");
                            break;

                        case BookBlockKind.CodeBlock:
                            foreach (var line in txt.Split('\n'))
                            {
                                sb.AppendLine($"      <p><code>{line.TrimEnd('\r')}</code></p>");
                            }
                            break;

                        case BookBlockKind.PoemStanza:
                            sb.AppendLine("      <poem><stanza>");
                            foreach (var line in txt.Split('\n'))
                            {
                                sb.AppendLine($"        <v>{line.TrimEnd('\r')}</v>");
                            }
                            sb.AppendLine("      </stanza></poem>");
                            break;

                        case BookBlockKind.Divider:
                            sb.AppendLine("      <empty-line/>");
                            break;

                        default:
                            sb.AppendLine($"      <p>{txt}</p>");
                            break;
                    }
                }

                if (!hasAnyBlock)
                {
                    sb.AppendLine("      <empty-line/>");
                }

                sb.AppendLine("    </section>");
            }
        }

        sb.AppendLine("  </body>");

        if (hasCover)
        {
            string b64 = Convert.ToBase64String(ast.CoverImageBytes!, Base64FormattingOptions.InsertLineBreaks);
            sb.AppendLine($"  <binary id=\"cover.jpg\" content-type=\"{StandardEpubWriter.EscapeXml(ast.CoverMimeType)}\">");
            sb.AppendLine(b64);
            sb.AppendLine("  </binary>");
        }

        sb.AppendLine("</FictionBook>");

        onProgress?.Invoke(0.88, "XML-валідація згенерованого FB2...");
        string xmlString = sb.ToString();

        // Обов'язкова валідація XML DOM
        _ = XDocument.Parse(xmlString);

        File.WriteAllText(outputPath, xmlString, new UTF8Encoding(false));
        onProgress?.Invoke(1.0, "FB2 успішно згенеровано та перевірено!");
    }
}
