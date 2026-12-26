using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using BookHub.Core.Plugins;
using BookHub.Core.Reliability;

namespace BookHub.Core.Conversion;

/// <summary>
/// Сервіс-оркестратор безпечної конвертації книг (Out-of-Process).
/// Делегує конвертацію ізольованому процесу BookSafeRescue.exe --convert (або активному IFormatConverterPlugin),
/// відстежує прогрес у реальному часі через маяки ::PROGRESS:: та гарантує звільнення 100% пам'яті після завершення.
/// </summary>
public sealed class BookConversionService
{
    public static BookConversionService Shared { get; } = new();

    public static string? LocateWorkerExecutable()
    {
        string baseDir = AppContext.BaseDirectory;
        string[] candidates =
        [
            Path.Combine(baseDir, "BookSafeRescue.exe"),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "debug", "BookSafeRescue.exe")),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "BookSafeRescue", "bin", "Debug", "net9.0-windows10.0.19041.0", "BookSafeRescue.exe"))
        ];

        return candidates.FirstOrDefault(File.Exists);
    }

    public async Task<OperationResult<BookConversionResult>> ConvertBookOutOfProcessAsync(
        BookConversionOptions options,
        Action<double, string>? onProgress = null,
        CancellationToken ct = default)
    {
        if (options == null || string.IsNullOrWhiteSpace(options.InputPath))
            return OperationResult<BookConversionResult>.Failure("Шлях до вхідного файлу порожній.");

        if (!File.Exists(options.InputPath))
            return OperationResult<BookConversionResult>.Failure($"Вхідний файл не знайдено: {options.InputPath}");

        string inputExt = Path.GetExtension(options.InputPath).ToLowerInvariant();
        string targetFormat = (options.TargetFormat ?? "epub").Trim().ToLowerInvariant();

        // 1. Перевіряємо, чи є зовнішній плагін IFormatConverterPlugin для специфічної комбінації форматів
        var converterPlugins = PluginManagerService.Shared.GetActiveConverterPlugins();
        var matchingPlugin = converterPlugins.FirstOrDefault(p => p.CanConvert(inputExt, targetFormat));
        if (matchingPlugin != null)
        {
            onProgress?.Invoke(0.05, $"Конвертація через плагін «{matchingPlugin.Name}»...");
            return await matchingPlugin.ConvertBookAsync(options, onProgress, ct);
        }

        // 2. Стандартна ізольована конвертація через BookSafeRescue.exe --convert
        string? exePath = LocateWorkerExecutable();
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            return OperationResult<BookConversionResult>.Failure("Не знайдено воркер BookSafeRescue.exe для безпечної Out-of-Process конвертації.");
        }

        string outputPath = options.OutputPath;
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            string outExt = GetExtensionForTargetFormat(targetFormat);
            string dir = Path.GetDirectoryName(options.InputPath) ?? AppContext.BaseDirectory;
            string baseName = Path.GetFileNameWithoutExtension(options.InputPath);
            string suffix = targetFormat switch
            {
                "clean-pdf" => "_clean",
                "eink-pdf" => $"_{options.PagePreset}",
                _ => "_converted"
            };
            outputPath = Path.Combine(dir, $"{baseName}{suffix}{outExt}");
        }

        var argsSb = new StringBuilder();
        argsSb.Append("--convert ");
        argsSb.Append($"--input \"{options.InputPath}\" ");
        argsSb.Append($"--output \"{outputPath}\" ");
        argsSb.Append($"--format \"{targetFormat}\" ");
        argsSb.Append($"--preset \"{options.PagePreset ?? "eink6"}\" ");
        if (options.UseAiStructureRepair) argsSb.Append("--use-ai-repair ");
        if (options.AutoCropMargins) argsSb.Append("--auto-crop ");
        if (options.EnhanceScanContrast) argsSb.Append("--enhance-contrast ");
        if (options.DeleteOriginalToRecycleBin) argsSb.Append("--delete-original ");
        argsSb.Append("--report-json");

        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            Arguments = argsSb.ToString(),
            WorkingDirectory = Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        using var process = new Process { StartInfo = psi };
        string? lastJsonLine = null;
        var errorSb = new StringBuilder();

        process.OutputDataReceived += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Data)) return;
            string line = e.Data.Trim();

            if (line.StartsWith("::PROGRESS::", StringComparison.Ordinal))
            {
                string payload = line.Substring("::PROGRESS::".Length);
                int sep = payload.IndexOf('|');
                if (sep > 0 &&
                    double.TryParse(payload.Substring(0, sep), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double pct))
                {
                    string status = payload.Substring(sep + 1);
                    onProgress?.Invoke(Math.Clamp(pct, 0.0, 1.0), status);
                }
            }
            else if (line.StartsWith("::CONVERT_JSON::", StringComparison.Ordinal))
            {
                lastJsonLine = line.Substring("::CONVERT_JSON::".Length).Trim();
            }
            else if (line.StartsWith("{") && line.EndsWith("}"))
            {
                lastJsonLine = line;
            }
        };

        process.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data))
                errorSb.AppendLine(e.Data);
        };

        try
        {
            if (!process.Start())
                return OperationResult<BookConversionResult>.Failure("Не вдалося запустити процес BookSafeRescue.exe.");

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(180)); // 3 хвилини на великі книги

            await process.WaitForExitAsync(timeoutCts.Token);

            if (process.ExitCode == 0)
            {
                if (!string.IsNullOrWhiteSpace(lastJsonLine))
                {
                    try
                    {
                        var parsed = JsonSerializer.Deserialize<BookConversionResult>(lastJsonLine, new JsonSerializerOptions
                        {
                            PropertyNameCaseInsensitive = true
                        });
                        if (parsed != null && File.Exists(parsed.OutputPath))
                        {
                            return OperationResult<BookConversionResult>.Success(parsed);
                        }
                    }
                    catch (Exception ex) { BookHub.Core.Reliability.AppLogger.Debug(ex, "BookConversionService cleanup/kill failed."); }
                }

                if (File.Exists(outputPath))
                {
                    var fi = new FileInfo(outputPath);
                    return OperationResult<BookConversionResult>.Success(new BookConversionResult
                    {
                        Success = true,
                        InputPath = options.InputPath,
                        OutputPath = outputPath,
                        TargetFormat = targetFormat,
                        OutputSizeBytes = fi.Length,
                        XmlValidated = true,
                        SummaryMessage = $"Книгу успішно сконвертовано ({fi.Length / 1024:N0} КБ)."
                    });
                }
            }

            string errMsg = errorSb.Length > 0 ? errorSb.ToString().Trim() : $"Код завершення воркера: {process.ExitCode}";
            return OperationResult<BookConversionResult>.Failure($"Помилка конвертації: {errMsg}");
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (Exception killEx) { BookHub.Core.Reliability.AppLogger.Debug(killEx, "Failed to kill conversion worker process."); }

            return OperationResult<BookConversionResult>.Failure("Конвертацію скасовано користувачем або за таймаутом.");
        }
        catch (Exception ex)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (Exception killEx) { BookHub.Core.Reliability.AppLogger.Debug(killEx, "Failed to kill conversion worker process."); }

            return OperationResult<BookConversionResult>.Failure($"Помилка виклику воркера конвертації: {ex.Message}");
        }
    }

    public static string GetExtensionForTargetFormat(string targetFormat)
    {
        return (targetFormat ?? "epub").ToLowerInvariant() switch
        {
            "epub" => ".epub",
            "fb2" => ".fb2",
            "pdf" or "clean-pdf" or "eink-pdf" => ".pdf",
            "md" or "markdown" => ".md",
            "txt" => ".txt",
            _ => ".epub"
        };
    }
}
