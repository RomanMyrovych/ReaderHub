using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using BookHub.Core.Ai;
using BookHub.Core.Conversion;
using BookHub.Core.Parsers;
using BookHub.Core.Pdf;
using BookHub.Core.Plugins;
using OfficeIMO.DjVu;

namespace BookSafeRescue.Converters;

/// <summary>
/// Універсальний конвеєр конвертації книг у процесі-воркері BookSafeRescue.exe.
/// Перетворює будь-який вхідний формат (FB2, EPUB, MOBI, AZW3, PDF, DJVU, MD, TXT, DOCX) у BookDocumentAst,
/// виконує точкове очищення колонтитулів та відновлення ієрархії заголовків (за допомогою Qwen2.5-Coder-1.5B + евристик)
/// і генерує валідний вихідний файл (EPUB, FB2, Clean PDF, E-Ink PDF, Markdown, TXT).
/// </summary>
public static class UniversalBookConverter
{
    private static readonly Regex StandalonePageNumRegex = new(
        @"^\s*(?:[-—–•]?\s*\d{1,4}\s*[-—–•]?|(?:стор\.|с\.|page|p\.)\s*\d{1,4}(?:\s*(?:з|of|/)\s*\d{1,4})?)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ChapterHeadingRegex = new(
        @"^\s*(?:(?:Глава|Розділ|Частина|Chapter|Part|Section)\s+[0-9IVXLCDM]+[\.\:\-\s]*.*|[0-9]{1,2}\.[0-9]{1,2}\.?\s+[А-ЯІЇЄҐA-Z].{2,65}|#{1,3}\s+.+)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static async Task<BookConversionResult> ConvertAsync(
        BookConversionOptions options,
        Action<double, string>? onProgress = null,
        CancellationToken ct = default)
    {
        string inputPath = options.InputPath;
        string outputPath = options.OutputPath;
        string targetFormat = (options.TargetFormat ?? "epub").Trim().ToLowerInvariant();
        string inputExt = Path.GetExtension(inputPath).ToLowerInvariant();

        string tempOutputPath = outputPath + $".conv_tmp_{Guid.NewGuid():N}" + Path.GetExtension(outputPath);

        try
        {
            // Напрямок Б: Fixed-Layout оптимізація (PDF / DJVU -> Clean PDF)
            if (targetFormat == "clean-pdf" && inputExt is ".pdf" or ".djvu")
            {
                int pageCount = await Task.Run(() => EInkPdfWriter.ConvertFixedLayoutToCleanPdf(
                    inputPath,
                    tempOutputPath,
                    options.AutoCropMargins,
                    options.EnhanceScanContrast,
                    onProgress,
                    ct), ct);

                VerifyGeneratedPdfNotBlank(tempOutputPath);
                FinalizeTempFile(tempOutputPath, outputPath);

                var fi = new FileInfo(outputPath);
                return new BookConversionResult
                {
                    Success = true,
                    InputPath = inputPath,
                    OutputPath = outputPath,
                    TargetFormat = targetFormat,
                    OutputSizeBytes = fi.Length,
                    ChaptersOrPagesCount = pageCount,
                    XmlValidated = true,
                    SummaryMessage = $"Оптимізовано {pageCount} сторінок у Clean PDF ({fi.Length / 1024:N0} КБ)."
                };
            }

            // Для рефлоу-конвертації та E-Ink PDF будуємо універсальне дерево BookDocumentAst
            onProgress?.Invoke(0.08, $"Зчитування структури та метаданих книги ({inputExt.ToUpperInvariant()})...");
            var ast = await BuildDocumentAstAsync(inputPath, options.UseAiStructureRepair, onProgress, ct);

            int outputChaptersOrPages = ast.Sections.Count;

            switch (targetFormat)
            {
                case "epub":
                    StandardEpubWriter.WriteEpub(ast, tempOutputPath, onProgress);
                    break;

                case "fb2":
                    StandardFb2Writer.WriteFb2(ast, tempOutputPath, onProgress);
                    break;

                case "eink-pdf":
                case "pdf":
                    outputChaptersOrPages = await Task.Run(() => EInkPdfWriter.RenderAstToEInkPdf(
                        ast,
                        tempOutputPath,
                        options.PagePreset,
                        onProgress,
                        ct), ct);
                    VerifyGeneratedPdfNotBlank(tempOutputPath);
                    break;

                case "md":
                case "markdown":
                    WriteAstToMarkdown(ast, tempOutputPath, includeMarkdownSyntax: true);
                    break;

                case "txt":
                    WriteAstToMarkdown(ast, tempOutputPath, includeMarkdownSyntax: false);
                    break;

                default:
                    StandardEpubWriter.WriteEpub(ast, tempOutputPath, onProgress);
                    break;
            }

            FinalizeTempFile(tempOutputPath, outputPath);

            var outFi = new FileInfo(outputPath);
            onProgress?.Invoke(1.0, "Конвертацію успішно завершено!");

            return new BookConversionResult
            {
                Success = true,
                InputPath = inputPath,
                OutputPath = outputPath,
                TargetFormat = targetFormat,
                OutputSizeBytes = outFi.Length,
                ChaptersOrPagesCount = outputChaptersOrPages,
                HeadersFootersStripped = ast.StrippedHeadersFootersCount,
                HeadingsReconstructed = ast.ReconstructedHeadingsCount,
                XmlValidated = true,
                SummaryMessage = $"Успішно сконвертовано у {targetFormat.ToUpperInvariant()} (розділів/сторінок: {outputChaptersOrPages}, очищено колонтитулів: {ast.StrippedHeadersFootersCount}, відновлено заголовків: {ast.ReconstructedHeadingsCount})."
            };
        }
        catch
        {
            try
            {
                if (File.Exists(tempOutputPath))
                    File.Delete(tempOutputPath);
            }
            catch { }
            throw;
        }
    }

    public static async Task<BookDocumentAst> BuildDocumentAstAsync(
        string inputPath,
        bool useAiRepair,
        Action<double, string>? onProgress = null,
        CancellationToken ct = default)
    {
        var ast = new BookDocumentAst();
        string ext = Path.GetExtension(inputPath).ToLowerInvariant();

        // 1. Базові метадані через BookFormatParser
        try
        {
            var meta = BookFormatParser.ParseMetadataAndCover(inputPath);
            if (meta != null)
            {
                if (!string.IsNullOrWhiteSpace(meta.Title)) ast.Title = meta.Title;
                if (!string.IsNullOrWhiteSpace(meta.Author)) ast.Author = meta.Author;
                if (!string.IsNullOrWhiteSpace(meta.Language)) ast.Language = meta.Language!;
                ast.PublishYear = meta.PublishYear;
                ast.Publisher = meta.Publisher;
                ast.Isbn = meta.Isbn;
                ast.Description = meta.Description;
                ast.CoverImageBytes = meta.CoverImageBytes;
            }
        }
        catch
        {
            ast.Title = Path.GetFileNameWithoutExtension(inputPath);
        }

        // 2. Видобування тексту та структури залежно від вхідного формату
        List<string> rawLines;

        if (ext == ".pdf")
        {
            rawLines = await ExtractLinesFromPdfWithHeaderFooterCleanAsync(inputPath, ast, useAiRepair, onProgress, ct);
        }
        else if (ext == ".djvu")
        {
            rawLines = ExtractLinesFromDjvu(inputPath, ast, onProgress, ct);
        }
        else if (ext is ".mobi" or ".azw" or ".azw3")
        {
            string tmpMd = Path.Combine(Path.GetTempPath(), $"bh_mobi_{Guid.NewGuid():N}.md");
            try
            {
                await MobiRescueConverter.ConvertAsync(inputPath, tmpMd, onProgress, ct);
                rawLines = (await File.ReadAllLinesAsync(tmpMd, Encoding.UTF8, ct)).ToList();
            }
            finally
            {
                try { if (File.Exists(tmpMd)) File.Delete(tmpMd); } catch { }
            }
        }
        else if (ext == ".epub")
        {
            string tmpMd = Path.Combine(Path.GetTempPath(), $"bh_epub_{Guid.NewGuid():N}.md");
            try
            {
                await EpubRescueConverter.ConvertAsync(inputPath, tmpMd, onProgress, ct);
                rawLines = (await File.ReadAllLinesAsync(tmpMd, Encoding.UTF8, ct)).ToList();
            }
            finally
            {
                try { if (File.Exists(tmpMd)) File.Delete(tmpMd); } catch { }
            }
        }
        else if (ext == ".fb2")
        {
            string tmpMd = Path.Combine(Path.GetTempPath(), $"bh_fb2_{Guid.NewGuid():N}.md");
            try
            {
                await Fb2RescueConverter.ConvertAsync(inputPath, tmpMd, onProgress, ct);
                rawLines = (await File.ReadAllLinesAsync(tmpMd, Encoding.UTF8, ct)).ToList();
            }
            finally
            {
                try { if (File.Exists(tmpMd)) File.Delete(tmpMd); } catch { }
            }
        }
        else
        {
            // .md, .txt, .html, .docx тощо
            string text = BookFormatParser.ExtractTextForFtsIndex(inputPath, enableOcrHeuristic: false);
            if (string.IsNullOrWhiteSpace(text) && File.Exists(inputPath))
            {
                text = await File.ReadAllTextAsync(inputPath, Encoding.UTF8, ct);
            }
            rawLines = (text ?? string.Empty).Replace("\r\n", "\n").Split('\n').ToList();
        }

        // 3. Побудова ієрархії розділів та блоків (із точковим відновленням заголовків через ШІ за потреби)
        await PopulateSectionsFromLinesAsync(ast, rawLines, useAiRepair, onProgress, ct);
        return ast;
    }

    private static async Task<List<string>> ExtractLinesFromPdfWithHeaderFooterCleanAsync(
        string inputPath,
        BookDocumentAst ast,
        bool useAiRepair,
        Action<double, string>? onProgress,
        CancellationToken ct)
    {
        var pageLinesList = new List<List<string>>();
        var boundaryFrequency = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        using (var session = new PdfDocumentSession(inputPath))
        {
            int totalPages = session.PageCount;
            for (int p = 1; p <= totalPages; p++)
            {
                ct.ThrowIfCancellationRequested();
                if (p % 5 == 0 || p == totalPages)
                {
                    onProgress?.Invoke(0.10 + 0.25 * p / Math.Max(1, totalPages), $"Зчитування текстового шару PDF (стор. {p}/{totalPages})...");
                }

                string text = session.ExtractPageText(p);
                var lines = (text ?? string.Empty)
                    .Replace("\r\n", "\n")
                    .Split('\n')
                    .Select(l => l.Trim())
                    .Where(l => !string.IsNullOrWhiteSpace(l))
                    .ToList();

                pageLinesList.Add(lines);

                // Збираємо перші та останні 2 рядки сторінки для детекції колонтитулів
                foreach (var bLine in lines.Take(2).Concat(lines.TakeLast(2)))
                {
                    string norm = NormalizeBoundaryPattern(bLine);
                    if (norm.Length >= 3)
                    {
                        boundaryFrequency[norm] = boundaryFrequency.GetValueOrDefault(norm) + 1;
                    }
                }
            }
        }

        // Повторювані граничні патерни (на >= 3 сторінках) вважаємо кандидатами в колонтитули
        var repeatingNorms = boundaryFrequency
            .Where(kv => kv.Value >= 3)
            .Select(kv => kv.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Якщо увімкнено точковий ШІ і є неоднозначні граничні рядки (зустрічаються 2 рази), уточнюємо у Qwen2.5-Coder-1.5B
        if (useAiRepair && LocalAiInferenceService.Shared.GetStatus().IsModelPresent)
        {
            var ambiguousLines = boundaryFrequency
                .Where(kv => kv.Value == 2 && kv.Key.Length <= 75)
                .Select(kv => kv.Key)
                .Take(20)
                .ToList();

            if (ambiguousLines.Count > 0)
            {
                onProgress?.Invoke(0.37, "Точковий аналіз колонтитулів локальним ШІ Qwen2.5-Coder-1.5B...");
                var aiRes = await LocalAiInferenceService.Shared.DetectHeaderFooterPatternsAsync(ambiguousLines, ct);
                if (aiRes.IsSuccess && aiRes.Value?.HeaderFooterIndices != null)
                {
                    foreach (int idx in aiRes.Value.HeaderFooterIndices)
                    {
                        if (idx >= 0 && idx < ambiguousLines.Count)
                        {
                            repeatingNorms.Add(ambiguousLines[idx]);
                        }
                    }
                }
            }
        }

        var cleanedLines = new List<string>();
        int strippedCount = 0;

        foreach (var pageLines in pageLinesList)
        {
            for (int i = 0; i < pageLines.Count; i++)
            {
                string line = pageLines[i];
                bool isBoundary = i < 2 || i >= pageLines.Count - 2;

                if (isBoundary)
                {
                    if (StandalonePageNumRegex.IsMatch(line) ||
                        repeatingNorms.Contains(NormalizeBoundaryPattern(line)))
                    {
                        strippedCount++;
                        continue;
                    }
                }

                // Склеюємо розірвані переносом слова та речення на межі рядків/сторінок
                if (cleanedLines.Count > 0)
                {
                    string prev = cleanedLines[^1];
                    if (prev.EndsWith('-') && prev.Length > 2 && char.IsLetter(prev[^2]) && char.IsLower(line[0]))
                    {
                        cleanedLines[^1] = prev.Substring(0, prev.Length - 1) + line;
                        continue;
                    }
                    if (!EndsWithSentenceTerminator(prev) &&
                        !IsLikelyHeadingLine(prev) &&
                        !IsLikelyHeadingLine(line) &&
                        char.IsLower(line[0]))
                    {
                        cleanedLines[^1] = prev + " " + line;
                        continue;
                    }
                }

                cleanedLines.Add(line);
            }
        }

        ast.StrippedHeadersFootersCount = strippedCount;
        return cleanedLines;
    }

    private static List<string> ExtractLinesFromDjvu(
        string inputPath,
        BookDocumentAst ast,
        Action<double, string>? onProgress,
        CancellationToken ct)
    {
        var lines = new List<string>();
        try
        {
            var doc = DjVuDocument.Load(inputPath);
            int total = doc.Pages.Count;
            for (int i = 0; i < total; i++)
            {
                ct.ThrowIfCancellationRequested();
                onProgress?.Invoke(0.10 + 0.25 * (i + 1) / Math.Max(1, total), $"Зчитування тексту DjVu (стор. {i + 1}/{total})...");
                var pageText = doc.Pages[i].GetText()?.Text;
                if (!string.IsNullOrWhiteSpace(pageText))
                {
                    foreach (var l in pageText.Replace("\r\n", "\n").Split('\n'))
                    {
                        string trimmed = l.Trim();
                        if (string.IsNullOrWhiteSpace(trimmed)) continue;
                        if (StandalonePageNumRegex.IsMatch(trimmed))
                        {
                            ast.StrippedHeadersFootersCount++;
                            continue;
                        }
                        lines.Add(trimmed);
                    }
                }
            }
        }
        catch { }

        return lines;
    }

    private static async Task PopulateSectionsFromLinesAsync(
        BookDocumentAst ast,
        List<string> lines,
        bool useAiRepair,
        Action<double, string>? onProgress,
        CancellationToken ct)
    {
        onProgress?.Invoke(0.42, "Побудова ієрархії розділів та блоків книги...");

        // Перевіряємо, чи є явні Markdown/Chapter заголовки. Якщо їх мало — залучаємо точковий ШІ на коротких рядках-кандидатах
        var explicitHeadings = lines.Count(IsLikelyHeadingLine);
        var aiPromotedHeadings = new Dictionary<string, int>(StringComparer.Ordinal);

        if (explicitHeadings <= 1 && lines.Count > 15)
        {
            var candidates = lines
                .Where(l => l.Length is >= 4 and <= 75 && !l.EndsWith('.') && !l.EndsWith(',') && char.IsUpper(l[0]))
                .Distinct()
                .Take(22)
                .ToList();

            if (candidates.Count > 0 && useAiRepair && LocalAiInferenceService.Shared.GetStatus().IsModelPresent)
            {
                onProgress?.Invoke(0.46, "Відновлення змісту (H1/H2/H3) через локальний ШІ Qwen2.5-Coder-1.5B...");
                var aiToc = await LocalAiInferenceService.Shared.ReconstructHeadingHierarchyAsync(candidates, ct);
                if (aiToc.IsSuccess && aiToc.Value != null)
                {
                    foreach (var item in aiToc.Value)
                    {
                        if (item.Level is >= 1 and <= 3 && item.Index >= 0 && item.Index < candidates.Count)
                        {
                            aiPromotedHeadings[candidates[item.Index]] = item.Level;
                        }
                    }
                }
            }

            if (aiPromotedHeadings.Count == 0)
            {
                foreach (var c in candidates.Where(c => ChapterHeadingRegex.IsMatch(c) || c.All(ch => !char.IsLetter(ch) || char.IsUpper(ch))))
                {
                    aiPromotedHeadings[c] = 1;
                }
            }
        }

        var currentSection = new BookSectionNode
        {
            Level = 1,
            Title = ast.Title
        };

        bool inCodeFence = false;
        var codeBuffer = new StringBuilder();

        foreach (var rawLine in lines)
        {
            string line = rawLine.Trim();
            if (string.IsNullOrWhiteSpace(line))
                continue;

            if (line.StartsWith("```"))
            {
                if (inCodeFence)
                {
                    currentSection.Blocks.Add(new BookBlockNode
                    {
                        Kind = BookBlockKind.CodeBlock,
                        Text = codeBuffer.ToString().TrimEnd()
                    });
                    codeBuffer.Clear();
                    inCodeFence = false;
                }
                else
                {
                    inCodeFence = true;
                }
                continue;
            }

            if (inCodeFence)
            {
                codeBuffer.AppendLine(rawLine);
                continue;
            }

            if (line is "---" or "***" or "* * *")
            {
                currentSection.Blocks.Add(new BookBlockNode { Kind = BookBlockKind.Divider });
                continue;
            }

            // Перевірка на заголовок розділу H1 / H2 / H3
            int headingLevel = DetectHeadingLevel(line, aiPromotedHeadings, out string cleanHeadingText);
            if (headingLevel == 1)
            {
                if (currentSection.Blocks.Count > 0)
                {
                    ast.Sections.Add(currentSection);
                }
                currentSection = new BookSectionNode
                {
                    Level = 1,
                    Title = cleanHeadingText
                };
                ast.ReconstructedHeadingsCount++;
                continue;
            }
            else if (headingLevel is 2 or 3)
            {
                currentSection.Blocks.Add(new BookBlockNode
                {
                    Kind = BookBlockKind.SubHeading,
                    SubHeadingLevel = headingLevel,
                    Text = cleanHeadingText
                });
                ast.ReconstructedHeadingsCount++;
                continue;
            }

            if (line.StartsWith("> "))
            {
                currentSection.Blocks.Add(new BookBlockNode
                {
                    Kind = BookBlockKind.QuoteOrEpigraph,
                    Text = line.Substring(2).Trim()
                });
                continue;
            }

            currentSection.Blocks.Add(new BookBlockNode
            {
                Kind = BookBlockKind.Paragraph,
                Text = line
            });
        }

        if (codeBuffer.Length > 0)
        {
            currentSection.Blocks.Add(new BookBlockNode
            {
                Kind = BookBlockKind.CodeBlock,
                Text = codeBuffer.ToString().TrimEnd()
            });
        }

        if (currentSection.Blocks.Count > 0 || ast.Sections.Count == 0)
        {
            ast.Sections.Add(currentSection);
        }
    }

    private static int DetectHeadingLevel(string line, Dictionary<string, int> aiPromoted, out string cleanText)
    {
        cleanText = line;
        if (line.StartsWith("# "))
        {
            cleanText = line.Substring(2).Trim();
            return 1;
        }
        if (line.StartsWith("## "))
        {
            cleanText = line.Substring(3).Trim();
            return 2;
        }
        if (line.StartsWith("### "))
        {
            cleanText = line.Substring(4).Trim();
            return 3;
        }

        if (aiPromoted.TryGetValue(line, out int aiLvl))
        {
            return aiLvl;
        }

        if (line.Length <= 80 && ChapterHeadingRegex.IsMatch(line))
        {
            return line.StartsWith("Глава", StringComparison.OrdinalIgnoreCase) ||
                   line.StartsWith("Розділ", StringComparison.OrdinalIgnoreCase) ||
                   line.StartsWith("Частина", StringComparison.OrdinalIgnoreCase) ||
                   line.StartsWith("Chapter", StringComparison.OrdinalIgnoreCase) ||
                   line.StartsWith("Part", StringComparison.OrdinalIgnoreCase)
                ? 1
                : 2;
        }

        return 0;
    }

    private static bool IsLikelyHeadingLine(string line)
    {
        return line.StartsWith('#') || (line.Length <= 80 && ChapterHeadingRegex.IsMatch(line));
    }

    private static bool EndsWithSentenceTerminator(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return true;
        char last = line[^1];
        return last is '.' or '!' or '?' or ':' or ';' or '»' or '"' or ')';
    }

    private static string NormalizeBoundaryPattern(string line)
    {
        return Regex.Replace(line.Trim(), @"\d+", "#");
    }

    private static void WriteAstToMarkdown(BookDocumentAst ast, string outputPath, bool includeMarkdownSyntax)
    {
        var sb = new StringBuilder();
        if (includeMarkdownSyntax)
        {
            sb.AppendLine($"# {ast.Title}");
            sb.AppendLine($"**Автор:** {ast.Author}");
            sb.AppendLine();
            sb.AppendLine("---");
            sb.AppendLine();
        }
        else
        {
            sb.AppendLine(ast.Title.ToUpperInvariant());
            sb.AppendLine(ast.Author);
            sb.AppendLine(new string('=', 40));
            sb.AppendLine();
        }

        foreach (var sec in ast.Sections)
        {
            if (!string.IsNullOrWhiteSpace(sec.Title))
            {
                sb.AppendLine(includeMarkdownSyntax ? $"## {sec.Title}" : sec.Title.ToUpperInvariant());
                sb.AppendLine();
            }

            foreach (var b in sec.Blocks)
            {
                switch (b.Kind)
                {
                    case BookBlockKind.SubHeading:
                        sb.AppendLine(includeMarkdownSyntax ? $"### {b.Text}" : b.Text);
                        sb.AppendLine();
                        break;
                    case BookBlockKind.QuoteOrEpigraph:
                        sb.AppendLine(includeMarkdownSyntax ? $"> {b.Text}" : $"  «{b.Text}»");
                        sb.AppendLine();
                        break;
                    case BookBlockKind.CodeBlock:
                        if (includeMarkdownSyntax) sb.AppendLine("```");
                        sb.AppendLine(b.Text);
                        if (includeMarkdownSyntax) sb.AppendLine("```");
                        sb.AppendLine();
                        break;
                    case BookBlockKind.Divider:
                        sb.AppendLine(includeMarkdownSyntax ? "---" : "* * *");
                        sb.AppendLine();
                        break;
                    default:
                        sb.AppendLine(b.Text);
                        sb.AppendLine();
                        break;
                }
            }
        }

        File.WriteAllText(outputPath, sb.ToString(), new UTF8Encoding(false));
    }

    private static void VerifyGeneratedPdfNotBlank(string pdfPath)
    {
        using var verifySession = new PdfDocumentSession(pdfPath);
        if (verifySession.PageCount <= 0)
            throw new InvalidOperationException("Згенерований PDF має 0 сторінок.");

        var render = verifySession.RenderPageBgra(1, zoom: 0.5, maxWidthPx: 400);
        bool hasDark = false;
        byte[] px = render.Pixels;
        for (int i = 0; i + 2 < px.Length; i += 16)
        {
            if (px[i] < 250 || px[i + 1] < 250 || px[i + 2] < 250)
            {
                hasDark = true;
                break;
            }
        }

        if (!hasDark)
            throw new InvalidOperationException("Верифікація PDF не пройдена: перша сторінка порожня.");
    }

    private static void FinalizeTempFile(string tempPath, string finalPath)
    {
        var fi = new FileInfo(tempPath);
        if (!fi.Exists || fi.Length == 0)
            throw new InvalidOperationException("Вихідний файл конвертації порожній.");

        string? dir = Path.GetDirectoryName(finalPath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        if (File.Exists(finalPath))
            File.Delete(finalPath);

        File.Move(tempPath, finalPath);
    }
}
