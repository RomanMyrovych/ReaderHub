using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Globalization;

namespace BookHub.Core.Ocr;

public sealed record OcrLanguageOption(string LanguageTag, string DisplayName);

public sealed record OcrRecognitionResult(
    bool Success,
    string FullText,
    IReadOnlyList<string> Lines,
    string LanguageTag,
    string? ErrorMessage = null)
{
    public string Text => FullText;

    public static OcrRecognitionResult Failed(string message) =>
        new(false, string.Empty, Array.Empty<string>(), string.Empty, message);
}

public sealed class WindowsOcrService
{
    private static readonly Lazy<WindowsOcrService> _instance = new(() => new WindowsOcrService());
    public static WindowsOcrService Instance => _instance.Value;

    private readonly IReadOnlyList<OcrLanguageOption> _availableLanguages;
    private readonly bool _isOcrSupported;

    public bool IsOcrSupported => _isOcrSupported;
    public IReadOnlyList<OcrLanguageOption> AvailableLanguages => _availableLanguages;

    public WindowsOcrService()
    {
        try
        {
            var langs = OcrEngine.AvailableRecognizerLanguages;
            _availableLanguages = langs
                .Select(l => new OcrLanguageOption(l.LanguageTag, l.DisplayName))
                .ToList();
            _isOcrSupported = _availableLanguages.Count > 0;
        }
        catch (Exception logEx)
        {
            BookHub.Core.Reliability.AppLogger.Debug(logEx, "WindowsOcrService.cs catch fallback.");
            _availableLanguages = Array.Empty<OcrLanguageOption>();
            _isOcrSupported = false;
        }
    }

    public OcrLanguageOption? GetBestMatchingLanguage(string? preferredLanguageTag = null)
    {
        if (_availableLanguages.Count == 0) return null;
        if (!string.IsNullOrWhiteSpace(preferredLanguageTag))
        {
            var match = _availableLanguages.FirstOrDefault(l =>
                l.LanguageTag.Equals(preferredLanguageTag, StringComparison.OrdinalIgnoreCase) ||
                l.LanguageTag.StartsWith(preferredLanguageTag, StringComparison.OrdinalIgnoreCase));
            if (match != null) return match;
        }

        // Check Cyrillic (covers Ukrainian, Bulgarian, etc. via ru/uk OCR packs)
        var cyrillic = _availableLanguages.FirstOrDefault(l =>
            l.LanguageTag.StartsWith("ru", StringComparison.OrdinalIgnoreCase) ||
            l.LanguageTag.StartsWith("uk", StringComparison.OrdinalIgnoreCase));
        if (cyrillic != null) return cyrillic;

        // Check English
        var en = _availableLanguages.FirstOrDefault(l =>
            l.LanguageTag.StartsWith("en", StringComparison.OrdinalIgnoreCase));
        if (en != null) return en;

        return _availableLanguages[0];
    }

    /// <summary>
    /// Performs native offline OCR on the given 32bpp BGRA pixel buffer.
    /// </summary>
    public async Task<OcrRecognitionResult> RecognizeAsync(
        byte[] bgraPixels,
        int width,
        int height,
        string? preferredLanguageTag = null)
    {
        if (!_isOcrSupported || width <= 4 || height <= 4 || bgraPixels.Length < width * height * 4)
        {
            return OcrRecognitionResult.Failed("Windows OCR не підтримується або зображення має некоректний розмір.");
        }

        try
        {
            OcrEngine? engine = null;

            if (!string.IsNullOrWhiteSpace(preferredLanguageTag))
            {
                var match = OcrEngine.AvailableRecognizerLanguages
                    .FirstOrDefault(l => l.LanguageTag.Equals(preferredLanguageTag, StringComparison.OrdinalIgnoreCase));
                if (match != null && OcrEngine.IsLanguageSupported(match))
                {
                    engine = OcrEngine.TryCreateFromLanguage(match);
                }
            }

            if (engine == null)
            {
                // Fallback: Try Cyrillic first (covers uk/ru), then English, then User Profile, then first available
                var cyrillic = OcrEngine.AvailableRecognizerLanguages
                    .FirstOrDefault(l => l.LanguageTag.StartsWith("ru", StringComparison.OrdinalIgnoreCase) ||
                                         l.LanguageTag.StartsWith("uk", StringComparison.OrdinalIgnoreCase));
                if (cyrillic != null && OcrEngine.IsLanguageSupported(cyrillic))
                {
                    engine = OcrEngine.TryCreateFromLanguage(cyrillic);
                }
            }

            if (engine == null)
            {
                engine = OcrEngine.TryCreateFromUserProfileLanguages();
            }

            if (engine == null && _availableLanguages.Count > 0)
            {
                var first = OcrEngine.AvailableRecognizerLanguages[0];
                if (OcrEngine.IsLanguageSupported(first))
                {
                    engine = OcrEngine.TryCreateFromLanguage(first);
                }
            }

            if (engine == null)
            {
                return OcrRecognitionResult.Failed("Не знайдено підтримуваного мовного пакета Windows OCR.");
            }

            var softwareBitmap = new SoftwareBitmap(BitmapPixelFormat.Bgra8, width, height, BitmapAlphaMode.Premultiplied);
            softwareBitmap.CopyFromBuffer(bgraPixels.AsBuffer());

            var ocrResult = await engine.RecognizeAsync(softwareBitmap);
            var lines = ocrResult.Lines.Select(l => l.Text.Trim()).Where(t => !string.IsNullOrEmpty(t)).ToList();
            string fullText = string.Join(Environment.NewLine, lines);

            return new OcrRecognitionResult(
                Success: true,
                FullText: fullText,
                Lines: lines,
                LanguageTag: engine.RecognizerLanguage.LanguageTag);
        }
        catch (Exception ex)
        {
            return OcrRecognitionResult.Failed($"Помилка розпізнавання OCR: {ex.Message}");
        }
    }
}
