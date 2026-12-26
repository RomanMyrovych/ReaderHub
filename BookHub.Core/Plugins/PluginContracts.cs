using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using BookHub.Core.Models;
using BookHub.Core.Reliability;

namespace BookHub.Core.Plugins;

/// <summary>
/// Опис можливостей (Capabilities) плагіна у маніфесті plugin.json.
/// </summary>
public enum PluginCapability
{
    MetadataSource,
    FormatConverter,
    Exporter
}

/// <summary>
/// Поточний стан плагіна в PluginManagerService.
/// </summary>
public enum PluginRuntimeState
{
    Unloaded,
    Active,
    Disabled,
    Faulted
}

/// <summary>
/// Маніфест плагіна (plugin.json), який перевіряється до завантаження .dll у пам'ять.
/// </summary>
public sealed class PluginManifest
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("version")]
    public string Version { get; set; } = "1.0.0";

    [JsonPropertyName("apiVersion")]
    public string ApiVersion { get; set; } = "1.0";

    [JsonPropertyName("author")]
    public string Author { get; set; } = "ReaderHub Community";

    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;

    [JsonPropertyName("entryAssembly")]
    public string EntryAssembly { get; set; } = string.Empty;

    [JsonPropertyName("entryType")]
    public string? EntryType { get; set; }

    [JsonPropertyName("capabilities")]
    public List<string> Capabilities { get; set; } = [];

    [JsonIgnore]
    public bool IsBuiltIn { get; set; }

    [JsonIgnore]
    public string? PluginDirectory { get; set; }
}

/// <summary>
/// Контекст хоста, що передається плагіну під час ініціалізації.
/// Надає безпечний доступ до логування та робочої директорії без прямого доступу до внутрішніх сервісів UI.
/// </summary>
public interface IPluginHostContext
{
    string HostApiVersion { get; }
    string PluginDataDirectory { get; }
    void LogInfo(string pluginId, string message);
    void LogWarning(string pluginId, string message);
    void LogError(string pluginId, string message, Exception? ex = null);
}

/// <summary>
/// Базовий контракт для всіх плагінів ReaderHub.
/// </summary>
public interface IBookHubPlugin : IAsyncDisposable
{
    string Id { get; }
    string Name { get; }
    string Version { get; }
    string Author { get; }
    string Description { get; }

    Task InitializeAsync(IPluginHostContext context, CancellationToken ct = default);
}

/// <summary>
/// Кандидат метаданих книги, отриманий із зовнішнього (мережевого або локального) джерела.
/// </summary>
public sealed class OnlineMetadataCandidate
{
    public string SourceId { get; set; } = string.Empty;
    public string SourceName { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Author { get; set; } = string.Empty;
    public string? Publisher { get; set; }
    public int? PublishYear { get; set; }
    public string? Isbn { get; set; }
    public string? Doi { get; set; }
    public string? Language { get; set; }
    public string? CategoryOrSubject { get; set; }
    public string? Description { get; set; }
    public int? PageCount { get; set; }
    public string? CoverUrl { get; set; }
    public string? InfoUrl { get; set; }

    /// <summary>
    /// Попередня оцінка релевантності (0.0 .. 1.0), яка уточнюється локальним ШІ Qwen2.5-Coder-1.5B.
    /// </summary>
    public double Confidence { get; set; }

    /// <summary>
    /// Пояснення збігу (від евристичного скорера або локального ШІ).
    /// </summary>
    public string MatchReason { get; set; } = string.Empty;

    [JsonIgnore]
    public string DisplayHeadline =>
        $"{Title} — {Author}" +
        (PublishYear.HasValue ? $" ({PublishYear})" : string.Empty) +
        (!string.IsNullOrWhiteSpace(Publisher) ? $" [{Publisher}]" : string.Empty);

    [JsonIgnore]
    public string ConfidenceBadge => $"{SourceName} • {Math.Round(Confidence * 100)}%";
}

/// <summary>
/// Запит на пошук метаданих у джерелах IMetadataSourcePlugin.
/// </summary>
public sealed class MetadataLookupQuery
{
    public string? Isbn { get; set; }
    public string? Doi { get; set; }
    public string? Title { get; set; }
    public string? Author { get; set; }
    public int? Year { get; set; }
    public string? FileName { get; set; }
    public int MaxResults { get; set; } = 5;
}

/// <summary>
/// Точка розширення 1: Джерела метаданих (OpenLibrary, Google Books, CrossRef, власні корпоративні каталоги).
/// </summary>
public interface IMetadataSourcePlugin : IBookHubPlugin
{
    IReadOnlyList<string> SupportedSources { get; }

    Task<OperationResult<IReadOnlyList<OnlineMetadataCandidate>>> SearchMetadataAsync(
        MetadataLookupQuery query,
        CancellationToken ct = default);
}

/// <summary>
/// Параметри конвертації для IFormatConverterPlugin та BookConversionService.
/// </summary>
public sealed class BookConversionOptions
{
    public string InputPath { get; set; } = string.Empty;
    public string OutputPath { get; set; } = string.Empty;
    public string TargetFormat { get; set; } = "epub"; // epub, fb2, clean-pdf, eink-pdf, md, txt
    public string PagePreset { get; set; } = "eink6";  // eink6, eink78, eink103, a4
    public bool UseAiStructureRepair { get; set; } = true;
    public bool AutoCropMargins { get; set; } = true;
    public bool EnhanceScanContrast { get; set; } = true;
    public bool AddConvertedToLibrary { get; set; } = true;
    public bool DeleteOriginalToRecycleBin { get; set; }
}

/// <summary>
/// Результат конвертації книги.
/// </summary>
public sealed class BookConversionResult
{
    public bool Success { get; set; }
    public string InputPath { get; set; } = string.Empty;
    public string OutputPath { get; set; } = string.Empty;
    public string TargetFormat { get; set; } = string.Empty;
    public long OutputSizeBytes { get; set; }
    public int ChaptersOrPagesCount { get; set; }
    public int HeadersFootersStripped { get; set; }
    public int HeadingsReconstructed { get; set; }
    public bool XmlValidated { get; set; }
    public string SummaryMessage { get; set; } = string.Empty;
}

/// <summary>
/// Точка розширення 2: Конвертери специфічних або кастомних форматів книг.
/// </summary>
public interface IFormatConverterPlugin : IBookHubPlugin
{
    IReadOnlyList<string> SupportedInputExtensions { get; }
    IReadOnlyList<string> SupportedTargetFormats { get; }

    bool CanConvert(string inputExtension, string targetFormat);

    Task<OperationResult<BookConversionResult>> ConvertBookAsync(
        BookConversionOptions options,
        Action<double, string>? onProgress = null,
        CancellationToken ct = default);
}

/// <summary>
/// Контекст експорту книги, її цитат, нотаток та закладок для IExportPlugin.
/// </summary>
public sealed class BookExportPayload
{
    public BookRecord Book { get; set; } = new();
    public IReadOnlyList<AnnotationRecord> Annotations { get; set; } = [];
    public string TargetDirectory { get; set; } = string.Empty;
    public string ExportFormatId { get; set; } = string.Empty;
}

/// <summary>
/// Результат роботи плагіна експорту.
/// </summary>
public sealed class BookExportResult
{
    public string OutputFilePath { get; set; } = string.Empty;
    public int ExportedItemsCount { get; set; }
    public string Summary { get; set; } = string.Empty;
}

/// <summary>
/// Опис формату експорту, який підтримує плагін.
/// </summary>
public sealed record ExportFormatDescriptor(
    string FormatId,
    string DisplayName,
    string FileExtension,
    string Description);

/// <summary>
/// Точка розширення 3: Експорт нотаток, цитат та карток (Anki, Obsidian, Notion, Readwise).
/// </summary>
public interface IExportPlugin : IBookHubPlugin
{
    IReadOnlyList<ExportFormatDescriptor> SupportedFormats { get; }

    Task<OperationResult<BookExportResult>> ExportAsync(
        BookExportPayload payload,
        CancellationToken ct = default);
}
