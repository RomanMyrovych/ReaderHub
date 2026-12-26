using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using BookSafeRescue.Converters;
using Microsoft.VisualBasic.FileIO;

namespace BookSafeRescue
{
    public class Program
    {
        private static readonly char[] SpinnerChars = new[] { '|', '/', '-', '\\' };
        private static int _spinnerIdx = 0;
        private static double _lastProgress = 0.0;
        private static string _lastStatus = "Ініціалізація...";
        private static readonly object _consoleLock = new();

        public static async Task<int> Main(string[] args)
        {
            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
            Console.OutputEncoding = System.Text.Encoding.UTF8;

            string? inputPath = null;
            string? outputPath = null;
            string? targetDir = null;
            bool deleteOriginal = false;
            string targetFormat = "auto";
            string pagePreset = "eink6";
            bool useAiRepair = false;
            bool autoCrop = false;
            bool enhanceContrast = false;
            bool convertMode = false;
            bool verifyConverter = false;
            bool reportJson = false;
            bool testAi = false;
            bool verifyPdf = false;

            // Парсинг аргументів CLI
            for (int i = 0; i < args.Length; i++)
            {
                var arg = args[i];
                if (arg.Equals("--test-ai", StringComparison.OrdinalIgnoreCase))
                {
                    testAi = true;
                }
                else if (arg.Equals("--verify-pdf", StringComparison.OrdinalIgnoreCase))
                {
                    verifyPdf = true;
                }
                else if (arg.Equals("--verify-converter", StringComparison.OrdinalIgnoreCase))
                {
                    verifyConverter = true;
                }
                else if (arg.Equals("--convert", StringComparison.OrdinalIgnoreCase))
                {
                    convertMode = true;
                }
                else if (arg.Equals("--input", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    inputPath = args[++i].Trim('"', ' ');
                }
                else if (arg.Equals("--output", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    outputPath = args[++i].Trim('"', ' ');
                }
                else if (arg.Equals("--target-dir", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    targetDir = args[++i].Trim('"', ' ');
                }
                else if (arg.Equals("--delete-original", StringComparison.OrdinalIgnoreCase))
                {
                    deleteOriginal = true;
                }
                else if (arg.Equals("--format", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    targetFormat = args[++i].Trim().ToLowerInvariant();
                }
                else if (arg.Equals("--preset", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    pagePreset = args[++i].Trim().ToLowerInvariant();
                }
                else if (arg.Equals("--use-ai-repair", StringComparison.OrdinalIgnoreCase))
                {
                    useAiRepair = true;
                }
                else if (arg.Equals("--auto-crop", StringComparison.OrdinalIgnoreCase))
                {
                    autoCrop = true;
                }
                else if (arg.Equals("--enhance-contrast", StringComparison.OrdinalIgnoreCase))
                {
                    enhanceContrast = true;
                }
                else if (arg.Equals("--report-json", StringComparison.OrdinalIgnoreCase))
                {
                    reportJson = true;
                }
            }

            if (testAi)
            {
                Console.WriteLine("===============================================================");
                Console.WriteLine("       BookSafeRescue AI Engine Verification Test              ");
                Console.WriteLine("===============================================================");
                var ai = BookHub.Core.Ai.LocalAiInferenceService.Shared;
                var status = ai.GetStatus();
                Console.WriteLine($"[AI Status] Present: {status.IsModelPresent}, Loaded: {status.IsModelLoaded}");
                Console.WriteLine($"[AI Model]  Path: {status.ModelPath}");
                Console.WriteLine($"[AI Model]  Size: {status.ModelSizeBytes:N0} bytes");
                Console.WriteLine($"[AI Model]  Backend: {status.BackendInfo}");

                if (!status.IsModelPresent)
                {
                    Console.Error.WriteLine("Error: Model file was not located via discovery cascade.");
                    return 1;
                }

                Console.WriteLine("\n[Test 1] Running text generation...");
                var testGen = await ai.GenerateTextAsync("Привіт! Назви 2 головні переваги читання технічних книг офлайн.", maxTokens: 100);
                if (testGen.IsSuccess)
                {
                    Console.WriteLine($"[Test 1 OK] Відповідь моделі:\n{testGen.Value}\n");
                }
                else
                {
                    Console.Error.WriteLine($"[Test 1 FAILED]: {testGen.ErrorMessage}");
                    return 2;
                }

                Console.WriteLine("[Test 2] Testing JSON metadata extraction...");
                var sampleTitlePage = @"
                    Юлия Попова
                    Go: разработка приложений в микросервисной архитектуре с нуля
                    Санкт-Петербург «БХВ-Петербург» 2026
                    УДК 004.43 ББК 32.973.26-018.1 П58
                    П58 Go: разработка приложений в микросервисной архитектуре с нуля. - СПб.: БХВ-Петербург, 2026. - 320 с.: ил. - (С нуля)
                    ISBN 978-5-9775-2120-8
                ";
                var metaResult = await ai.ExtractBookMetadataAsync(sampleTitlePage, "media books go-razrabotka-prilozhenij-v-mikroservisnoj-arhitekture-s-nulya.pdf");
                if (metaResult.IsSuccess && metaResult.Value != null)
                {
                    var m = metaResult.Value;
                    Console.WriteLine($"[Test 2 OK] Екстраговані метадані:");
                    Console.WriteLine($"  Title:     {m.Title}");
                    Console.WriteLine($"  Author:    {m.Author}");
                    Console.WriteLine($"  Year:      {m.Year}");
                    Console.WriteLine($"  Publisher: {m.Publisher}");
                    Console.WriteLine($"  ISBN:      {m.Isbn}");
                    Console.WriteLine($"  Language:  {m.Language}");
                }
                else
                {
                    Console.Error.WriteLine($"[Test 2 FAILED]: {metaResult.ErrorMessage}");
                    return 3;
                }

                Console.WriteLine("\n[All AI Tests Passed Successfully!]");
                return 0;
            }

            if (verifyPdf)
            {
                System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("uk-UA");
                string testPdfPath = Path.Combine(Path.GetTempPath(), $"bookhub_verify_pdf_{Guid.NewGuid():N}.pdf");
                try
                {
                    using var bmp = new System.Drawing.Bitmap(400, 600);
                    using (var g = System.Drawing.Graphics.FromImage(bmp))
                    {
                        g.Clear(System.Drawing.Color.White);
                        using var brush = new System.Drawing.SolidBrush(System.Drawing.Color.Navy);
                        g.FillRectangle(brush, 50, 50, 300, 500);
                    }
                    using var ms = new MemoryStream();
                    bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Jpeg);

                    var pages = new[] { new MinimalPdfBuilder.PdfPageImage(ms.ToArray(), 400, 600) };
                    MinimalPdfBuilder.CreatePdfFromImages(pages, testPdfPath);

                    using var session = new BookHub.Core.Pdf.PdfDocumentSession(testPdfPath);
                    var rendered = session.RenderPageBgra(1, zoom: 0.5, maxWidthPx: 200);
                    bool nonWhite = false;
                    for (int i = 0; i + 2 < rendered.Pixels.Length; i += 16)
                    {
                        if (rendered.Pixels[i] < 240 || rendered.Pixels[i + 1] < 240 || rendered.Pixels[i + 2] < 240)
                        {
                            nonWhite = true;
                            break;
                        }
                    }

                    BookHub.Core.Observability.DevObservabilityEngine.Instance.RecordIntegrityAudit(
                        "SelfAudit_BUG002_MinimalPdfBuilder", testPdfPath, nonWhite,
                        $"Rendered {rendered.Width}x{rendered.Height} under uk-UA culture, NonWhite={nonWhite}",
                        nonWhite ? "PASSED" : "FAILED");
                    BookHub.Core.Observability.DevObservabilityEngine.Instance.Dispose();

                    if (!nonWhite)
                    {
                        Console.Error.WriteLine("[VERIFY_PDF_ERROR] Rendered page was blank!");
                        return 1;
                    }

                    Console.WriteLine($"[VERIFY_PDF_OK] Pages={session.PageCount}; Rendered={rendered.Width}x{rendered.Height}; NonBlank={nonWhite}");
                    return 0;
                }
                finally
                {
                    CleanTemp(testPdfPath);
                }
            }

            if (verifyConverter)
            {
                string tmpDir = Path.Combine(Path.GetTempPath(), $"bh_conv_verify_{Guid.NewGuid():N}");
                Directory.CreateDirectory(tmpDir);
                try
                {
                    string sampleMd = Path.Combine(tmpDir, "sample.md");
                    string sampleFb2 = Path.Combine(tmpDir, "sample.fb2");
                    string sampleEpub = Path.Combine(tmpDir, "sample.epub");
                    string sampleEinkPdf = Path.Combine(tmpDir, "sample_eink6.pdf");

                    await File.WriteAllTextAsync(sampleMd, """
                        # Програмування на Go та Мікросервіси
                        **Автор:** Юлія Попова

                        ## Глава 1. Основи конкурентності
                        Go надає легковагові горутини та типізовані канали для побудови надійних систем.

                        ```
                        func main() {
                            ch := make(chan int, 1)
                            ch <- 42
                        }
                        ```

                        ## Глава 2. Архітектура сервісів
                        > Простота — це передумова надійності.
                        """);

                    var resFb2 = await UniversalBookConverter.ConvertAsync(new BookHub.Core.Plugins.BookConversionOptions
                    {
                        InputPath = sampleMd,
                        OutputPath = sampleFb2,
                        TargetFormat = "fb2",
                        UseAiStructureRepair = false
                    });

                    var resEpub = await UniversalBookConverter.ConvertAsync(new BookHub.Core.Plugins.BookConversionOptions
                    {
                        InputPath = sampleFb2,
                        OutputPath = sampleEpub,
                        TargetFormat = "epub",
                        UseAiStructureRepair = false
                    });

                    var resPdf = await UniversalBookConverter.ConvertAsync(new BookHub.Core.Plugins.BookConversionOptions
                    {
                        InputPath = sampleEpub,
                        OutputPath = sampleEinkPdf,
                        TargetFormat = "eink-pdf",
                        PagePreset = "eink6",
                        UseAiStructureRepair = false
                    });

                    bool ok = resFb2.Success && File.Exists(sampleFb2) &&
                              resEpub.Success && File.Exists(sampleEpub) &&
                              resPdf.Success && File.Exists(sampleEinkPdf);

                    Console.WriteLine($"[VERIFY_CONVERTER_OK] FB2={new FileInfo(sampleFb2).Length}B; EPUB={new FileInfo(sampleEpub).Length}B; EINK_PDF={new FileInfo(sampleEinkPdf).Length}B");
                    return ok ? 0 : 1;
                }
                finally
                {
                    try { Directory.Delete(tmpDir, true); } catch { }
                }
            }

            if (convertMode)
            {
                if (string.IsNullOrWhiteSpace(inputPath) || !File.Exists(inputPath))
                {
                    Console.Error.WriteLine("Помилка: вхідний файл для конвертації не знайдено.");
                    return 2;
                }

                string formatNorm = string.IsNullOrWhiteSpace(targetFormat) || targetFormat == "auto" ? "epub" : targetFormat;
                if (string.IsNullOrWhiteSpace(outputPath))
                {
                    string extOut = BookHub.Core.Conversion.BookConversionService.GetExtensionForTargetFormat(formatNorm);
                    string dirOut = targetDir ?? Path.GetDirectoryName(inputPath) ?? Directory.GetCurrentDirectory();
                    outputPath = Path.Combine(dirOut, $"{Path.GetFileNameWithoutExtension(inputPath)}_converted{extOut}");
                }

                using var convCts = new CancellationTokenSource(TimeSpan.FromSeconds(170));
                var convProgress = new Action<double, string>((val, status) =>
                {
                    _lastProgress = Math.Clamp(val, 0.0, 1.0);
                    _lastStatus = status;
                    RenderProgress();
                    EmitProgressBeacon(_lastProgress, _lastStatus);
                });

                try
                {
                    var result = await UniversalBookConverter.ConvertAsync(new BookHub.Core.Plugins.BookConversionOptions
                    {
                        InputPath = inputPath,
                        OutputPath = outputPath,
                        TargetFormat = formatNorm,
                        PagePreset = pagePreset,
                        UseAiStructureRepair = useAiRepair,
                        AutoCropMargins = autoCrop,
                        EnhanceScanContrast = enhanceContrast,
                        DeleteOriginalToRecycleBin = deleteOriginal
                    }, convProgress, convCts.Token);

                    if (deleteOriginal && File.Exists(inputPath) && !string.Equals(Path.GetFullPath(inputPath), Path.GetFullPath(outputPath), StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            FileSystem.DeleteFile(inputPath, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                        }
                        catch { }
                    }

                    if (reportJson)
                    {
                        Console.WriteLine("\n::CONVERT_JSON::" + JsonSerializer.Serialize(result));
                    }

                    EmitSuccessBeacon(result.OutputPath, deleteOriginal);
                    return 0;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"[CONVERT_ERROR] {ex.Message}");
                    EmitBeacon("FAILED", "ERR_CONVERT_FAILED", ex.Message);
                    return 3;
                }
            }

            if (string.IsNullOrWhiteSpace(inputPath))
            {
                Console.Error.WriteLine("Помилка: не вказано шлях до вхідного файлу (--input).");
                Console.WriteLine("Використання: BookSafeRescue.exe --input <шлях> [--target-dir <папка>] [--delete-original] [--format auto|md|pdf] [--report-json]");
                EmitBeacon("FAILED", "ERR_INVALID_ARGS", "Параметр --input є обов'язковим.");
                return 1;
            }

            if (!File.Exists(inputPath))
            {
                Console.Error.WriteLine($"Помилка: вхідний файл не існує: '{inputPath}'");
                EmitBeacon("FAILED", "ERR_FILE_NOT_FOUND", $"Файл не знайдено: {inputPath}");
                return 2;
            }

            var inputFile = new FileInfo(inputPath);
            var inExt = inputFile.Extension.ToLowerInvariant();
            targetDir ??= inputFile.DirectoryName ?? Directory.GetCurrentDirectory();

            string baseName = Path.GetFileNameWithoutExtension(inputPath);
            string outExt = targetFormat switch
            {
                "pdf" => ".pdf",
                "md" => ".md",
                _ => inExt switch
                {
                    ".djvu" => ".pdf",
                    _ => ".md"
                }
            };

            string finalOutputPath = Path.Combine(targetDir, $"{baseName}_rescued{outExt}");
            // Якщо цільовий шлях збігається або користувач видаляє оригінал:
            if (deleteOriginal && !string.Equals(inExt, outExt, StringComparison.OrdinalIgnoreCase))
            {
                finalOutputPath = Path.Combine(targetDir, $"{baseName}{outExt}");
            }

            string tempOutputPath = Path.Combine(targetDir, $"{baseName}.rescue_tmp_{Guid.NewGuid():N}{outExt}");

            Console.WriteLine("===============================================================");
            Console.WriteLine("   BookSafeRescue CLI — Автономний порятунок пошкоджених книг   ");
            Console.WriteLine("===============================================================");
            Console.WriteLine($"Вхідний файл:  {inputPath}");
            Console.WriteLine($"Цільовий файл: {finalOutputPath}");
            Console.WriteLine($"Формат:        {inExt} -> {outExt}");
            Console.WriteLine($"Видалення:     {(deleteOriginal ? "Так (у Кошик Windows)" : "Ні")}");
            Console.WriteLine("---------------------------------------------------------------");

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60)); // Захисний ліміт 60 секунд
            var progressAction = new Action<double, string>((val, status) =>
            {
                _lastProgress = Math.Clamp(val, 0.0, 1.0);
                _lastStatus = status;
                RenderProgress();
                EmitProgressBeacon(_lastProgress, _lastStatus);
            });

            try
            {
                switch (inExt)
                {
                    case ".fb2":
                        await Fb2RescueConverter.ConvertAsync(inputPath, tempOutputPath, progressAction, cts.Token);
                        break;

                    case ".epub":
                        await EpubRescueConverter.ConvertAsync(inputPath, tempOutputPath, progressAction, cts.Token);
                        break;

                    case ".djvu":
                        await DjvuRescueConverter.ConvertAsync(inputPath, tempOutputPath, progressAction, cts.Token);
                        break;

                    case ".mobi":
                    case ".azw":
                    case ".azw3":
                        await MobiRescueConverter.ConvertAsync(inputPath, tempOutputPath, progressAction, cts.Token);
                        break;

                    default:
                        // Спроба відновити як загальний текст/MD
                        await Fb2RescueConverter.ConvertAsync(inputPath, tempOutputPath, progressAction, cts.Token);
                        break;
                }

                // Перевірка результату у тимчасовому файлі
                var tempFi = new FileInfo(tempOutputPath);
                if (!tempFi.Exists || tempFi.Length == 0)
                {
                    throw new InvalidOperationException("Результуючий файл порожній або не був створений.");
                }

                // Верифікація цілісності PDF перед заміною або видаленням оригіналу
                if (string.Equals(outExt, ".pdf", StringComparison.OrdinalIgnoreCase))
                {
                    using var verifySession = new BookHub.Core.Pdf.PdfDocumentSession(tempOutputPath);
                    if (verifySession.PageCount <= 0)
                    {
                        throw new InvalidOperationException("Згенерований PDF має 0 сторінок (помилка структури PDF).");
                    }

                    var pageRender = verifySession.RenderPageBgra(1, zoom: 0.5, maxWidthPx: 400);
                    bool hasNonWhitePixels = false;
                    byte[] px = pageRender.Pixels;
                    for (int i = 0; i + 2 < px.Length; i += 16)
                    {
                        if (px[i] < 250 || px[i + 1] < 250 || px[i + 2] < 250)
                        {
                            hasNonWhitePixels = true;
                            break;
                        }
                    }

                    BookHub.Core.Observability.DevObservabilityEngine.Instance.RecordIntegrityAudit(
                        "RescuedPdfVerification",
                        inputPath,
                        hasNonWhitePixels,
                        $"Pages={verifySession.PageCount}, Size={tempFi.Length}, FirstPageNonBlank={hasNonWhitePixels}",
                        hasNonWhitePixels ? "VERIFIED_OK" : "REJECTED_BLANK_PDF");

                    if (!hasNonWhitePixels)
                    {
                        throw new InvalidOperationException("Верифікація PDF не пройдена: перша сторінка повністю порожня (біла) після рендерингу PDFium.");
                    }
                }

                // Атомарне перейменування у фінальний файл
                if (File.Exists(finalOutputPath))
                {
                    File.Delete(finalOutputPath);
                }
                File.Move(tempOutputPath, finalOutputPath);

                bool originalDeleted = false;
                if (deleteOriginal)
                {
                    try
                    {
                        // Безпечне видалення через Windows Recycle Bin
                        FileSystem.DeleteFile(
                            inputPath,
                            UIOption.OnlyErrorDialogs,
                            RecycleOption.SendToRecycleBin);
                        originalDeleted = true;
                    }
                    catch (Exception delEx)
                    {
                        Console.WriteLine($"\n[Попередження] Не вдалося перемістити оригінал до кошика: {delEx.Message}");
                    }
                }

                Console.WriteLine("\n---------------------------------------------------------------");
                Console.WriteLine($"[УСПІХ] Книгу успішно врятовано! Розмір: {new FileInfo(finalOutputPath).Length:N0} байт.");
                Console.WriteLine($"Збережено: {finalOutputPath}");

                if (reportJson)
                {
                    var report = new
                    {
                        Success = true,
                        OriginalPath = inputPath,
                        NewPath = finalOutputPath,
                        OriginalDeleted = originalDeleted,
                        Format = outExt
                    };
                    Console.WriteLine(JsonSerializer.Serialize(report));
                }

                EmitSuccessBeacon(finalOutputPath, originalDeleted);
                return 0;
            }
            catch (OperationCanceledException)
            {
                CleanTemp(tempOutputPath);
                Console.WriteLine("\n[ТАЙМАУТ] Перевищено ліміт часу на обробку файлу (60 сек).");
                EmitBeacon("FAILED", "ERR_TIMEOUT", "Перевищено ліміт часу на обробку файлу.");
                return 4;
            }
            catch (Exception ex)
            {
                CleanTemp(tempOutputPath);
                Console.WriteLine($"\n[ПОМИЛКА] Збій конвертації: {ex.Message}\n{ex.StackTrace}");
                EmitBeacon("FAILED", "ERR_RESCUE_FAILED", ex.Message);
                return 3;
            }
        }

        private static void CleanTemp(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch { }
        }

        private static void RenderProgress()
        {
            lock (_consoleLock)
            {
                if (Console.IsOutputRedirected)
                    return;

                try
                {
                    int totalBlocks = 25;
                    int filledBlocks = (int)Math.Round(_lastProgress * totalBlocks);
                    string bar = new string('█', filledBlocks) + new string('░', totalBlocks - filledBlocks);
                    char spinner = SpinnerChars[(_spinnerIdx++) % SpinnerChars.Length];
                    int pct = (int)Math.Round(_lastProgress * 100);

                    string line = $"\r[{spinner}] [{bar}] {pct,3}%  {_lastStatus}";
                    int width = 80;
                    try { width = Console.WindowWidth; } catch { }

                    if (width > 1 && line.Length > width - 1)
                    {
                        line = line.Substring(0, width - 4) + "...";
                    }
                    Console.Write(line);
                }
                catch { }
            }
        }

        private static void EmitProgressBeacon(double progress, string status)
        {
            // Машиночитабельний маяк у потік консолі для батьківського процесу
            Console.WriteLine($"\n::PROGRESS::{progress:F2}|{status.Replace('\n', ' ')}");
        }

        private static void EmitSuccessBeacon(string newPath, bool deleted)
        {
            Console.WriteLine($"::RESULT::SUCCESS|NEW_PATH=\"{newPath}\"|ORIGINAL_DELETED={(deleted ? "TRUE" : "FALSE")}");
        }

        private static void EmitBeacon(string status, string code, string message)
        {
            Console.WriteLine($"::RESULT::{status}|CODE={code}|MESSAGE={message.Replace('\n', ' ')}");
        }
    }
}
