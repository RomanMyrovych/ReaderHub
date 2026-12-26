using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using BookHub.Core.Observability;
using BookHub.Core.Reliability;
using LLama;
using LLama.Common;
using LLama.Sampling;

namespace BookHub.Core.Ai;

public class LocalAiInferenceService : ILocalAiInferenceService
{
    public static LocalAiInferenceService Shared { get; } = new(idleTimeoutSeconds: 120);

    private static int _activeUserTasksCount;
    private static long _preemptUntilTick64;

    public static bool IsUserTaskActive =>
        Volatile.Read(ref _activeUserTasksCount) > 0 ||
        Environment.TickCount64 < Interlocked.Read(ref _preemptUntilTick64);

    public static void PreemptBackgroundAiForUserTask(int milliseconds = 3500)
    {
        long target = Environment.TickCount64 + Math.Max(500, milliseconds);
        long current = Interlocked.Read(ref _preemptUntilTick64);
        if (target > current)
        {
            Interlocked.Exchange(ref _preemptUntilTick64, target);
        }
    }

    public static IDisposable BeginUserPriorityScope()
    {
        Interlocked.Increment(ref _activeUserTasksCount);
        PreemptBackgroundAiForUserTask(4000);
        return new UserTaskPriorityScope();
    }

    private sealed class UserTaskPriorityScope : IDisposable
    {
        private int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                Interlocked.Decrement(ref _activeUserTasksCount);
            }
        }
    }

    private readonly IModelLocatorService _locator;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly System.Timers.Timer _idleTimer;
    private readonly int _idleTimeoutMs;

    private LLamaWeights? _weights;
    private LLamaContext? _context;
    private StatelessExecutor? _executor;
    private string? _loadedModelPath;
    private bool _isDisposed;

    private static readonly JsonSerializerOptions LaxJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        NumberHandling = JsonNumberHandling.AllowReadingFromString
    };

    public string? ConfiguredModelPath { get; set; }

    public LocalAiInferenceService(IModelLocatorService? locator = null, int idleTimeoutSeconds = 120)
    {
        _locator = locator ?? new ModelLocatorService();
        _idleTimeoutMs = Math.Max(15, idleTimeoutSeconds) * 1000;

        _idleTimer = new System.Timers.Timer(_idleTimeoutMs)
        {
            AutoReset = false
        };
        _idleTimer.Elapsed += (_, _) => UnloadModel();
    }

    public AiEngineStatus GetStatus(string? configuredModelPath = null)
    {
        var path = _locator.LocateModel(configuredModelPath ?? ConfiguredModelPath);
        var present = !string.IsNullOrWhiteSpace(path) && File.Exists(path);
        long size = 0;
        if (present && path != null)
        {
            try
            {
                size = new FileInfo(path).Length;
            }
            catch (Exception logEx)
            {
                BookHub.Core.Reliability.AppLogger.Debug(logEx, "LocalAiInferenceService.cs catch fallback.");
                // Ignored
            }
        }

        return new AiEngineStatus
        {
            IsModelPresent = present,
            IsModelLoaded = _weights != null,
            ModelPath = path,
            ModelFileName = path != null ? Path.GetFileName(path) : ModelLocatorService.DefaultPrimaryModelFileName,
            ModelSizeBytes = size,
            BackendInfo = "LLamaSharp CPU (Qwen2.5-Coder-1.5B-Instruct Q4_K_M / Context=2048)"
        };
    }

    private void TouchActivity()
    {
        try
        {
            _idleTimer.Stop();
            _idleTimer.Start();
        }
        catch (Exception logEx)
        {
            BookHub.Core.Reliability.AppLogger.Debug(logEx, "LocalAiInferenceService.cs catch fallback.");
            // Ignore timer state exceptions
        }
    }

    public async Task<bool> EnsureLoadedAsync(CancellationToken ct = default)
    {
        if (_weights != null && _context != null && _executor != null)
        {
            TouchActivity();
            return true;
        }

        await _lock.WaitAsync(ct);
        try
        {
            if (_weights != null && _context != null && _executor != null)
            {
                TouchActivity();
                return true;
            }

            var modelPath = _locator.LocateModel(ConfiguredModelPath);
            if (string.IsNullOrWhiteSpace(modelPath) || !File.Exists(modelPath))
            {
                return false;
            }

            int physicalThreads = Environment.ProcessorCount > 4
                ? Math.Clamp(Environment.ProcessorCount - 1, 2, 8)
                : Math.Max(2, Environment.ProcessorCount);

            var parameters = new ModelParams(modelPath)
            {
                ContextSize = 1024, // Fast 1024 context window for low-latency CPU execution
                GpuLayerCount = 0,  // Universal CPU execution
                Threads = physicalThreads,
                BatchSize = 512
            };

            _weights = await Task.Run(() => LLamaWeights.LoadFromFile(parameters), ct);
            _context = _weights.CreateContext(parameters);
            _executor = new StatelessExecutor(_weights, parameters);
            _loadedModelPath = modelPath;

            TouchActivity();
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<OperationResult<string>> GenerateTextAsync(
        string prompt,
        string? systemPrompt = null,
        int maxTokens = 512,
        float temperature = 0.2f,
        CancellationToken ct = default,
        string taskType = "General")
    {
        if (_isDisposed)
            return OperationResult<string>.Failure("AI Service has been disposed.");

        var sw = Stopwatch.StartNew();
        if (!await EnsureLoadedAsync(ct))
        {
            return OperationResult<string>.Failure(
                $"Модель ШІ не знайдена на диску. Розмістіть {ModelLocatorService.DefaultPrimaryModelFileName} у папці model/ або налаштуйте шлях.");
        }

        await _lock.WaitAsync(ct);
        try
        {
            var formattedPrompt = FormatQwenPrompt(prompt, systemPrompt);
            bool expectJson = (systemPrompt != null && systemPrompt.Contains("JSON", StringComparison.OrdinalIgnoreCase)) ||
                              prompt.Contains("JSON", StringComparison.OrdinalIgnoreCase);

            var inferenceParams = new InferenceParams
            {
                MaxTokens = maxTokens,
                SamplingPipeline = new DefaultSamplingPipeline
                {
                    Temperature = temperature,
                    TopP = 0.9f
                },
                AntiPrompts = new[] { "<|im_end|>", "<|endoftext|>" }
            };

            var sb = new StringBuilder();
            if (_executor != null)
            {
                bool insideJson = false;
                int braceDepth = 0;

                await foreach (var token in _executor.InferAsync(formattedPrompt, inferenceParams, ct))
                {
                    if (token.Contains("<|im_end|>") || token.Contains("<|endoftext|>"))
                    {
                        var stripped = token.Replace("<|im_end|>", "").Replace("<|endoftext|>", "");
                        if (!string.IsNullOrEmpty(stripped))
                        {
                            sb.Append(stripped);
                        }
                        break;
                    }

                    sb.Append(token);

                    if (expectJson)
                    {
                        foreach (char c in token)
                        {
                            if (c == '{')
                            {
                                insideJson = true;
                                braceDepth++;
                            }
                            else if (c == '}' && insideJson)
                            {
                                braceDepth--;
                                if (braceDepth == 0)
                                {
                                    insideJson = false;
                                    break;
                                }
                            }
                        }

                        if (!insideJson && braceDepth == 0 && sb.ToString().Contains('{'))
                        {
                            break; // Completed root JSON object early
                        }
                    }
                }
            }

            sw.Stop();
            TouchActivity();
            string output = sb.ToString().Trim();
            string modelName = _loadedModelPath != null ? Path.GetFileName(_loadedModelPath) : ModelLocatorService.DefaultPrimaryModelFileName;

            if (taskType != "MetadataExtraction")
            {
                DevObservabilityEngine.Instance.RecordAiInference(
                    filePath: $"[AI:{taskType}]",
                    elapsedMs: sw.Elapsed.TotalMilliseconds,
                    isSuccess: true,
                    promptPreview: TruncatePreview(prompt, 320),
                    outputPreview: TruncatePreview(output, 400),
                    modelName: modelName,
                    taskType: taskType);
            }

            return OperationResult<string>.Success(output);
        }
        catch (OperationCanceledException)
        {
            sw.Stop();
            return OperationResult<string>.Failure("Операцію скасовано користувачем або за тайм-аутом.");
        }
        catch (Exception ex)
        {
            sw.Stop();
            DevObservabilityEngine.Instance.InterceptException(ex, nameof(GenerateTextAsync), taskType, true);
            return OperationResult<string>.Failure($"Помилка інференсу моделі: {ex.Message}");
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<OperationResult<AiBookMetadataResult>> ExtractBookMetadataAsync(
        string rawContext,
        string? fileName = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(rawContext) && string.IsNullOrWhiteSpace(fileName))
            return OperationResult<AiBookMetadataResult>.Failure("Порожній контекст для аналізу метаданих.");

        var sysPrompt =
            "You are Qwen2.5-Coder, a strict bibliographic metadata extractor. " +
            "Ignore library stamps ('1 м 2269932'), OCR noise, and table-of-contents lines. " +
            "If author, publisher, or isbn is NOT explicitly written in the text (e.g. technical documentation, manual, tax form), set it to null. " +
            "NEVER guess or invent placeholder names or fake ISBNs. Return ONLY one compact JSON object.";

        var userPrompt = new StringBuilder();
        userPrompt.AppendLine("Return compact JSON with keys: title, author, year, publisher, isbn, language (uk/en/ru/pl), tags (max 2 short strings).");
        if (!string.IsNullOrWhiteSpace(fileName))
        {
            userPrompt.AppendLine($"Filename: {fileName.Trim()}");
        }
        userPrompt.AppendLine("Frontmatter:");

        string clampedContext = CompactFrontmatterForAi(rawContext, maxChars: 480);
        if (!string.IsNullOrWhiteSpace(clampedContext))
        {
            userPrompt.AppendLine(clampedContext);
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(25));

        var genResult = await GenerateTextAsync(
            userPrompt.ToString(),
            sysPrompt,
            maxTokens: 135,
            temperature: 0.05f,
            ct: cts.Token,
            taskType: "MetadataExtraction");

        if (!genResult.IsSuccess)
            return OperationResult<AiBookMetadataResult>.Failure(genResult.ErrorMessage ?? "Помилка виконання моделі.");

        if (string.IsNullOrWhiteSpace(genResult.Value))
            return OperationResult<AiBookMetadataResult>.Failure("Модель повернула порожній текст.");

        try
        {
            var json = CleanJsonOutput(genResult.Value);
            var parsed = JsonSerializer.Deserialize<AiBookMetadataResult>(json, LaxJsonOptions);
            if (parsed == null)
                return OperationResult<AiBookMetadataResult>.Failure("Помилка десеріалізації JSON метаданих.");

            // Anti-hallucination ground-truth checks against actual source text and filename
            if (!BookHub.Core.Sanity.MetadataSanityValidator.IsValidAuthor(parsed.Author) ||
                !BookHub.Core.Sanity.MetadataSanityValidator.IsGroundedInSource(parsed.Author, rawContext, fileName))
            {
                parsed.Author = null;
            }

            if (!BookHub.Core.Sanity.MetadataSanityValidator.IsGroundedInSource(parsed.Publisher, rawContext, fileName))
            {
                parsed.Publisher = null;
            }

            if (!BookHub.Core.Sanity.MetadataSanityValidator.IsValidIsbn(parsed.Isbn, rawContext))
            {
                parsed.Isbn = null;
            }

            parsed.Confidence = 0.92f;
            return OperationResult<AiBookMetadataResult>.Success(parsed);
        }
        catch (Exception ex)
        {
            DevObservabilityEngine.Instance.InterceptException(ex, nameof(ExtractBookMetadataAsync), fileName, true);
            return OperationResult<AiBookMetadataResult>.Failure($"Помилка парсингу JSON відповіді моделі: {ex.Message}. Відповідь: {genResult.Value}");
        }
    }

    /// <summary>
    /// Strips Table-of-Contents dot leaders ('. . . . 12') and numbered TOC lines so the SLM only evaluates clean title/imprint lines.
    /// </summary>
    public static string CompactFrontmatterForAi(string? rawContext, int maxChars = 480)
    {
        if (string.IsNullOrWhiteSpace(rawContext)) return string.Empty;

        var lines = rawContext.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        var compacted = new StringBuilder();
        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            if (string.IsNullOrWhiteSpace(trimmed)) continue;

            // Stop at Table of Contents header once we have at least the title line
            if (compacted.Length >= 25 &&
                (trimmed.Equals("Оглавление", StringComparison.OrdinalIgnoreCase) ||
                 trimmed.Equals("Содержание", StringComparison.OrdinalIgnoreCase) ||
                 trimmed.Equals("Зміст", StringComparison.OrdinalIgnoreCase) ||
                 trimmed.Equals("Table of Contents", StringComparison.OrdinalIgnoreCase) ||
                 trimmed.Equals("Contents", StringComparison.OrdinalIgnoreCase)))
            {
                break;
            }

            // Skip TOC dot-leader lines and numbered TOC rows
            if (trimmed.Contains(". . .", StringComparison.Ordinal) ||
                trimmed.Contains("....", StringComparison.Ordinal) ||
                System.Text.RegularExpressions.Regex.IsMatch(trimmed, @"^\d+(?:\.\d+)*\s+\S+.+\s+\d+$"))
            {
                continue;
            }

            compacted.AppendLine(trimmed);
            if (compacted.Length >= maxChars)
                break;
        }

        return compacted.Length > maxChars ? compacted.ToString(0, maxChars) : compacted.ToString().Trim();
    }

    public async Task<OperationResult<string>> CleanOcrTextAsync(string rawOcrText, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(rawOcrText))
            return OperationResult<string>.Success(string.Empty);

        var sysPrompt =
            "You are an expert OCR post-processing engine. " +
            "Fix broken hyphenation across linebreaks, fix OCR typos (like rn -> m, l -> 1 or vice versa in context), " +
            "remove library inventory stamps, and preserve original language, paragraphs, and technical terms. Return ONLY the cleaned text.";

        var clamped = rawOcrText.Length > 2800 ? rawOcrText.Substring(0, 2800) : rawOcrText;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(60));

        return await GenerateTextAsync(clamped, sysPrompt, maxTokens: 900, temperature: 0.1f, ct: cts.Token, taskType: "OcrClean");
    }

    public async Task<OperationResult<string>> RepairXmlSnippetAsync(string brokenXmlSnippet, string? errorMessage = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(brokenXmlSnippet))
            return OperationResult<string>.Failure("Порожній фрагмент XML.");

        var sysPrompt =
            "You are Qwen2.5-Coder, an XML/FB2/EPUB structural repair specialist. " +
            "Fix unclosed tags, mismatched nesting, unescaped ampersands (& -> &amp;), and invalid attributes in the XML snippet. " +
            "Return ONLY the repaired, well-formed XML snippet without markdown fences or explanations.";

        var clamped = brokenXmlSnippet.Length > 3200 ? brokenXmlSnippet.Substring(0, 3200) : brokenXmlSnippet;
        var prompt = $"[Parser Error]: {errorMessage ?? "XML syntax error"}\n[Broken XML Snippet]:\n{clamped}";

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(60));

        return await GenerateTextAsync(prompt, sysPrompt, maxTokens: 1024, temperature: 0.05f, ct: cts.Token, taskType: "XmlRepair");
    }

    public async Task<OperationResult<string>> RestoreTextToMarkdownAsync(string rawScrapedText, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(rawScrapedText))
            return OperationResult<string>.Success(string.Empty);

        var sysPrompt =
            "You are an expert technical document restorer. " +
            "Convert this raw book excerpt into clean GitHub-flavored Markdown. " +
            "Detect chapter/section headings (#, ##), format lists, code blocks, and reconstruct broken paragraphs. " +
            "Output ONLY the converted Markdown.";

        var clamped = rawScrapedText.Length > 3200 ? rawScrapedText.Substring(0, 3200) : rawScrapedText;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(45));

        return await GenerateTextAsync(clamped, sysPrompt, maxTokens: 1200, temperature: 0.15f, ct: cts.Token, taskType: "MarkdownRestore");
    }

    public async Task<OperationResult<AiCodeAutopsyResult>> AnalyzeExceptionOrHangAutopsyAsync(
        string triggerType,
        string callerMethod,
        string? callerFilePath,
        int callerLineNumber,
        string exceptionOrHangSummary,
        string? stackTrace,
        string? sourceCodeSnippet,
        string? knownIssuesContext = null,
        CancellationToken ct = default)
    {
        var sysPrompt =
            "You are Qwen2.5-Coder, a senior .NET 9 / C# / WPF diagnostics and root-cause analysis (RCA) engineer. " +
            "Analyze the runtime exception or watchdog hang together with the exact C# source code snippet. " +
            "Return ONLY a valid JSON object with keys: rootCauseHypothesis, proposedCodeFix, severity (LOW|MEDIUM|HIGH|CRITICAL), matchedIssueCode (or null).";

        var sb = new StringBuilder();
        sb.AppendLine($"Trigger: {triggerType}");
        sb.AppendLine($"Caller: {callerMethod} ({Path.GetFileName(callerFilePath ?? "unknown")}:{callerLineNumber})");
        sb.AppendLine($"Error/Event: {exceptionOrHangSummary}");

        if (!string.IsNullOrWhiteSpace(sourceCodeSnippet))
        {
            sb.AppendLine("C# Source Code Context:");
            sb.AppendLine(TruncatePreview(sourceCodeSnippet, 1100));
        }
        else if (!string.IsNullOrWhiteSpace(stackTrace))
        {
            sb.AppendLine("StackTrace:");
            sb.AppendLine(TruncatePreview(stackTrace, 700));
        }

        if (!string.IsNullOrWhiteSpace(knownIssuesContext))
        {
            sb.AppendLine("Known Issues Ledger Codes:");
            sb.AppendLine(TruncatePreview(knownIssuesContext, 350));
        }

        var gen = await GenerateTextAsync(sb.ToString(), sysPrompt, maxTokens: 260, temperature: 0.1f, ct: ct, taskType: "CodeAutopsy");
        if (!gen.IsSuccess || string.IsNullOrWhiteSpace(gen.Value))
            return OperationResult<AiCodeAutopsyResult>.Failure(gen.ErrorMessage ?? "Empty autopsy response.");

        try
        {
            var json = CleanJsonOutput(gen.Value);
            var parsed = JsonSerializer.Deserialize<AiCodeAutopsyResult>(json, LaxJsonOptions);
            if (parsed == null)
                return OperationResult<AiCodeAutopsyResult>.Failure("Failed to deserialize AiCodeAutopsyResult.");

            return OperationResult<AiCodeAutopsyResult>.Success(parsed);
        }
        catch (Exception ex)
        {
            return OperationResult<AiCodeAutopsyResult>.Success(new AiCodeAutopsyResult
            {
                RootCauseHypothesis = gen.Value,
                ProposedCodeFix = $"[Raw output fallback: {ex.Message}]",
                Severity = "MEDIUM"
            });
        }
    }

    public async Task<OperationResult<AiSemanticMetadataAuditResult>> AuditMetadataSemanticsAsync(
        string fileName,
        string? currentTitle,
        string? currentAuthor,
        int? currentYear,
        string? pageTextPreview,
        CancellationToken ct = default)
    {
        var sysPrompt =
            "You are Qwen2.5-Coder, a strict bibliographic quality auditor. " +
            "Detect semantic metadata bugs that regexes miss: " +
            "1) FIELD_OR_ROLE_SWAP (title and author swapped, or translator/editor/city/institute placed in author when a real person author exists), " +
            "2) FILENAME_CONFLICT (current title/author is garbage or unrelated header while filename clearly states Author - Title), " +
            "3) BROKEN_FONT_CMAP (garbled/spaced-out letters from broken PDF font mapping), " +
            "4) NONE (if current metadata is semantically valid). " +
            "Return ONLY JSON with keys: hasAnomaly (bool), anomalyType (string), suggestedTitle (string|null), suggestedAuthor (string|null), suggestedYear (int|null), confidence (0.0-1.0), reasoning (string).";

        var sb = new StringBuilder();
        sb.AppendLine($"Filename: {fileName}");
        sb.AppendLine($"Current Title: {currentTitle ?? "(empty)"}");
        sb.AppendLine($"Current Author: {currentAuthor ?? "(empty)"}");
        sb.AppendLine($"Current Year: {(currentYear.HasValue ? currentYear.Value.ToString() : "(empty)")}");
        if (!string.IsNullOrWhiteSpace(pageTextPreview))
        {
            sb.AppendLine("Page 1-2 Text Snippet:");
            sb.AppendLine(CompactFrontmatterForAi(pageTextPreview, 420));
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(20));

        var gen = await GenerateTextAsync(sb.ToString(), sysPrompt, maxTokens: 130, temperature: 0.05f, ct: cts.Token, taskType: "SemanticAudit");
        if (!gen.IsSuccess || string.IsNullOrWhiteSpace(gen.Value))
            return OperationResult<AiSemanticMetadataAuditResult>.Failure(gen.ErrorMessage ?? "Empty semantic audit response.");

        try
        {
            var json = CleanJsonOutput(gen.Value);
            var parsed = JsonSerializer.Deserialize<AiSemanticMetadataAuditResult>(json, LaxJsonOptions);
            if (parsed == null)
                return OperationResult<AiSemanticMetadataAuditResult>.Failure("Failed to parse AiSemanticMetadataAuditResult.");

            if (!BookHub.Core.Sanity.MetadataSanityValidator.IsValidAuthor(parsed.SuggestedAuthor) ||
                !BookHub.Core.Sanity.MetadataSanityValidator.IsGroundedInSource(parsed.SuggestedAuthor, pageTextPreview, fileName))
            {
                parsed.SuggestedAuthor = null;
            }

            return OperationResult<AiSemanticMetadataAuditResult>.Success(parsed);
        }
        catch (Exception ex)
        {
            return OperationResult<AiSemanticMetadataAuditResult>.Failure($"JSON parse error in SemanticAudit: {ex.Message}");
        }
    }

    public async Task<OperationResult<AiResourceLeakDiagnosisResult>> DiagnoseResourceLeakAsync(
        string operationName,
        string? targetFilePath,
        double deltaWorkingSetMb,
        double deltaLohMb,
        int deltaGdiObjects,
        int deltaUserObjects,
        string? sourceCodeSnippet,
        CancellationToken ct = default)
    {
        var sysPrompt =
            "You are Qwen2.5-Coder, a .NET 9 memory, LOH, and Windows GDI/USER handle leak investigator. " +
            "Analyze the resource delta after the operation and return ONLY JSON with keys: suspectedSourceClass, leakDiagnosis, recommendedDisposalFix.";

        var sb = new StringBuilder();
        sb.AppendLine($"Operation: {operationName}");
        if (!string.IsNullOrWhiteSpace(targetFilePath))
            sb.AppendLine($"Target File: {Path.GetFileName(targetFilePath)}");
        sb.AppendLine($"Deltas: WorkingSet={deltaWorkingSetMb:+0.0;-0.0;0}MB, LOH={deltaLohMb:+0.0;-0.0;0}MB, GDI={deltaGdiObjects:+0;-0;0}, USER={deltaUserObjects:+0;-0;0}");
        if (!string.IsNullOrWhiteSpace(sourceCodeSnippet))
        {
            sb.AppendLine("Related C# Code:");
            sb.AppendLine(TruncatePreview(sourceCodeSnippet, 900));
        }

        var gen = await GenerateTextAsync(sb.ToString(), sysPrompt, maxTokens: 220, temperature: 0.1f, ct: ct, taskType: "LeakCorrelation");
        if (!gen.IsSuccess || string.IsNullOrWhiteSpace(gen.Value))
            return OperationResult<AiResourceLeakDiagnosisResult>.Failure(gen.ErrorMessage ?? "Empty leak diagnosis.");

        try
        {
            var json = CleanJsonOutput(gen.Value);
            var parsed = JsonSerializer.Deserialize<AiResourceLeakDiagnosisResult>(json, LaxJsonOptions);
            if (parsed == null)
                return OperationResult<AiResourceLeakDiagnosisResult>.Failure("Failed to deserialize AiResourceLeakDiagnosisResult.");

            return OperationResult<AiResourceLeakDiagnosisResult>.Success(parsed);
        }
        catch (Exception logEx)
        {
            BookHub.Core.Reliability.AppLogger.Debug(logEx, "LocalAiInferenceService.cs catch fallback.");
            return OperationResult<AiResourceLeakDiagnosisResult>.Success(new AiResourceLeakDiagnosisResult
            {
                SuspectedSourceClass = operationName,
                LeakDiagnosis = gen.Value,
                RecommendedDisposalFix = "Ensure deterministic Dispose() on native bitmaps/handles and pool large buffers."
            });
        }
    }

    public async Task<OperationResult<AiSessionTriageResult>> GenerateSessionTriageSummaryAsync(
        string telemetrySummaryText,
        CancellationToken ct = default)
    {
        var sysPrompt =
            "You are Qwen2.5-Coder, lead performance & reliability architect for ReaderHub. " +
            "Analyze the session telemetry summary and return ONLY JSON with keys: executiveSummary, topBottleneckAnalysis, recommendedNextFixes.";

        var gen = await GenerateTextAsync(
            TruncatePreview(telemetrySummaryText, 1200),
            sysPrompt,
            maxTokens: 280,
            temperature: 0.15f,
            ct: ct,
            taskType: "SessionTriage");

        if (!gen.IsSuccess || string.IsNullOrWhiteSpace(gen.Value))
            return OperationResult<AiSessionTriageResult>.Failure(gen.ErrorMessage ?? "Empty session triage.");

        try
        {
            var json = CleanJsonOutput(gen.Value);
            var parsed = JsonSerializer.Deserialize<AiSessionTriageResult>(json, LaxJsonOptions);
            if (parsed == null)
                return OperationResult<AiSessionTriageResult>.Failure("Failed to parse AiSessionTriageResult.");

            return OperationResult<AiSessionTriageResult>.Success(parsed);
        }
        catch (Exception logEx)
        {
            BookHub.Core.Reliability.AppLogger.Debug(logEx, "LocalAiInferenceService.cs catch fallback.");
            return OperationResult<AiSessionTriageResult>.Success(new AiSessionTriageResult
            {
                ExecutiveSummary = gen.Value,
                TopBottleneckAnalysis = "See raw summary.",
                RecommendedNextFixes = "Inspect AiDiagnosticAutopsies and SemanticMetadataAudits tables."
            });
        }
    }

    private static string TruncatePreview(string? text, int maxLen)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        return text.Length <= maxLen ? text : text.Substring(0, maxLen) + "...";
    }

    private static string FormatQwenPrompt(string prompt, string? systemPrompt)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(systemPrompt))
        {
            sb.Append("<|im_start|>system\n");
            sb.Append(systemPrompt.Trim());
            sb.Append("<|im_end|>\n");
        }
        sb.Append("<|im_start|>user\n");
        sb.Append(prompt.Trim());
        sb.Append("<|im_end|>\n");
        sb.Append("<|im_start|>assistant\n");
        return sb.ToString();
    }

    private static string CleanJsonOutput(string raw)
    {
        var cleaned = raw.Trim();
        if (cleaned.StartsWith("```json", StringComparison.OrdinalIgnoreCase))
        {
            cleaned = cleaned.Substring(7);
        }
        else if (cleaned.StartsWith("```"))
        {
            cleaned = cleaned.Substring(3);
        }

        if (cleaned.EndsWith("```"))
        {
            cleaned = cleaned.Substring(0, cleaned.Length - 3);
        }

        cleaned = cleaned.Trim();

        var firstBrace = cleaned.IndexOf('{');
        if (firstBrace < 0)
            return cleaned;

        cleaned = cleaned.Substring(firstBrace);

        // Track strings, escapes, and open containers ({ and [) to safely repair truncated JSON
        bool inString = false;
        bool escaped = false;
        var containerStack = new System.Collections.Generic.Stack<char>();
        int lastTopLevelCommaIndex = -1;
        int rootCloseIndex = -1;

        for (int i = 0; i < cleaned.Length; i++)
        {
            char c = cleaned[i];
            if (escaped)
            {
                escaped = false;
                continue;
            }
            if (c == '\\' && inString)
            {
                escaped = true;
                continue;
            }
            if (c == '"')
            {
                inString = !inString;
                continue;
            }
            if (inString)
                continue;

            if (c == '{')
            {
                containerStack.Push('}');
            }
            else if (c == '[')
            {
                containerStack.Push(']');
            }
            else if (c == '}' || c == ']')
            {
                if (containerStack.Count > 0 && containerStack.Peek() == c)
                {
                    containerStack.Pop();
                    if (containerStack.Count == 0)
                    {
                        rootCloseIndex = i;
                        break;
                    }
                }
            }
            else if (c == ',' && containerStack.Count == 1)
            {
                lastTopLevelCommaIndex = i;
            }
        }

        if (rootCloseIndex > 0)
        {
            return cleaned.Substring(0, rootCloseIndex + 1);
        }

        // If truncated mid-generation and we have at least one completed top-level property,
        // cutting at lastTopLevelCommaIndex and closing '}' produces 100% valid JSON of all completed properties.
        if (lastTopLevelCommaIndex > 0)
        {
            return cleaned.Substring(0, lastTopLevelCommaIndex) + "\n}";
        }

        // Otherwise close open string and all open containers in reverse order
        var sb = new StringBuilder(cleaned);
        if (inString)
        {
            sb.Append('"');
        }
        while (containerStack.Count > 0)
        {
            sb.Append(containerStack.Pop());
        }
        return sb.ToString();
    }

    private sealed class BatchClassificationResponseWrapper
    {
        [System.Text.Json.Serialization.JsonPropertyName("items")]
        public List<BookHub.Core.Models.RawAiClassificationItem>? Items { get; set; }
    }

    /// <summary>
    /// Класифікує мікро-батч книг (1–2 книги) у дерево (Section -> Category -> Shelf) через Qwen2.5-Coder-1.5B.
    /// Повертає список RawAiClassificationItem.
    /// </summary>
    public async Task<OperationResult<List<BookHub.Core.Models.RawAiClassificationItem>>> ClassifyBookBatchWithAiAsync(
        IReadOnlyList<BookHub.Core.Models.BookClassificationProfile> batch,
        IReadOnlyList<string> canonicalSectionsAndCategories,
        CancellationToken ct = default)
    {
        if (batch == null || batch.Count == 0)
            return OperationResult<List<BookHub.Core.Models.RawAiClassificationItem>>.Success([]);

        var sysPrompt =
            "You are Qwen2.5-Coder, a fast Ukrainian library taxonomy classifier. " +
            "Classify into 3 levels: section, category, shelf, confidence (0.0..1.0), reason (short Ukrainian phrase). " +
            "If insufficient data, return section:null, category:null, shelf:null, confidence:0.25, reason:\"недостатньо даних\". " +
            "Return ONLY compact JSON: {\"items\":[{\"id\":1,\"section\":\"ІТ\",\"category\":\"Програмування\",\"shelf\":\"Python\",\"confidence\":0.88,\"reason\":\"...\"}]}";

        var userSb = new StringBuilder();
        if (canonicalSectionsAndCategories != null && canonicalSectionsAndCategories.Count > 0)
        {
            userSb.AppendLine("Branches: " + string.Join("; ", canonicalSectionsAndCategories.Take(10)));
        }

        foreach (var b in batch.Take(2))
        {
            string t = b.Title.Length > 75 ? b.Title.Substring(0, 75) : b.Title;
            string a = string.IsNullOrWhiteSpace(b.Author) ? "" : (b.Author.Length > 35 ? b.Author.Substring(0, 35) : b.Author);
            string fn = string.IsNullOrWhiteSpace(b.FilePath) ? "" : Path.GetFileNameWithoutExtension(b.FilePath);
            if (fn.Length > 55) fn = fn.Substring(0, 55);
            userSb.AppendLine($"id={b.BookId} | title=\"{t}\" | author=\"{a}\" | file=\"{fn}\"");
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(10));

        var genResult = await GenerateTextAsync(
            userSb.ToString(),
            sysPrompt,
            maxTokens: Math.Min(160, 80 * batch.Count + 25),
            temperature: 0.0f,
            ct: cts.Token,
            taskType: "AutoClassification");

        if (!genResult.IsSuccess || string.IsNullOrWhiteSpace(genResult.Value))
            return OperationResult<List<BookHub.Core.Models.RawAiClassificationItem>>.Failure(genResult.ErrorMessage ?? "Empty AI output");

        try
        {
            string cleaned = CleanJsonOutput(genResult.Value);
            var wrapper = JsonSerializer.Deserialize<BatchClassificationResponseWrapper>(cleaned, LaxJsonOptions);
            if (wrapper?.Items != null && wrapper.Items.Count > 0)
            {
                return OperationResult<List<BookHub.Core.Models.RawAiClassificationItem>>.Success(wrapper.Items);
            }

            var single = JsonSerializer.Deserialize<BookHub.Core.Models.RawAiClassificationItem>(cleaned, LaxJsonOptions);
            if (single != null)
            {
                return OperationResult<List<BookHub.Core.Models.RawAiClassificationItem>>.Success([single]);
            }
        }
        catch (Exception ex)
        {
            return OperationResult<List<BookHub.Core.Models.RawAiClassificationItem>>.Failure($"JSON parse error: {ex.Message}");
        }

        return OperationResult<List<BookHub.Core.Models.RawAiClassificationItem>>.Failure("No valid items in AI response.");
    }

    private sealed class HeadingHierarchyWrapper
    {
        [JsonPropertyName("items")]
        public List<AiHeadingLevelItem>? Items { get; set; }
    }

    /// <summary>
    /// Точковий семантичний арбітраж між 3–5 онлайн-кандидатами (Google Books / OpenLibrary / CrossRef)
    /// та першими ~400 словами титульної сторінки книги.
    /// </summary>
    public async Task<OperationResult<AiOnlineMetadataDisambiguationResult>> DisambiguateOnlineMetadataAsync(
        string fileName,
        string? frontmatterExcerpt,
        System.Collections.Generic.IReadOnlyList<BookHub.Core.Plugins.OnlineMetadataCandidate> candidates,
        CancellationToken ct = default)
    {
        if (candidates == null || candidates.Count == 0)
        {
            return OperationResult<AiOnlineMetadataDisambiguationResult>.Failure("Список кандидатів порожній.");
        }

        string safeExcerpt = string.IsNullOrWhiteSpace(frontmatterExcerpt)
            ? string.Empty
            : (frontmatterExcerpt.Length > 1200 ? frontmatterExcerpt.Substring(0, 1200) : frontmatterExcerpt);

        var sysPrompt =
            "You are Qwen2.5-Coder, a precise bibliographic edition matcher. " +
            "Compare the book file name and title page excerpt against the numbered online metadata candidates. " +
            "Select the index (0..N-1) that best matches the title, author, publisher, year, and ISBN, or -1 if none match. " +
            "Return ONLY compact JSON: {\"bestCandidateIndex\":0,\"confidence\":0.95,\"matchReason\":\"Збігається назва, автор та видавництво\"}";

        var sb = new StringBuilder();
        sb.AppendLine($"File: {Path.GetFileName(fileName)}");
        if (!string.IsNullOrWhiteSpace(safeExcerpt))
        {
            sb.AppendLine("TitlePageExcerpt:");
            sb.AppendLine(safeExcerpt);
        }
        sb.AppendLine("Candidates:");
        for (int i = 0; i < Math.Min(5, candidates.Count); i++)
        {
            var c = candidates[i];
            sb.AppendLine($"[{i}] source={c.SourceName} | title=\"{c.Title}\" | author=\"{c.Author}\" | year={c.PublishYear} | publisher=\"{c.Publisher}\" | isbn=\"{c.Isbn}\"");
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(10));

        var gen = await GenerateTextAsync(
            sb.ToString(),
            sysPrompt,
            maxTokens: 140,
            temperature: 0.0f,
            ct: cts.Token,
            taskType: "OnlineMetadataDisambiguation");

        if (!gen.IsSuccess || string.IsNullOrWhiteSpace(gen.Value))
        {
            return OperationResult<AiOnlineMetadataDisambiguationResult>.Failure(gen.ErrorMessage ?? "Empty AI response");
        }

        try
        {
            string cleaned = CleanJsonOutput(gen.Value);
            var parsed = JsonSerializer.Deserialize<AiOnlineMetadataDisambiguationResult>(cleaned, LaxJsonOptions);
            if (parsed != null)
            {
                return OperationResult<AiOnlineMetadataDisambiguationResult>.Success(parsed);
            }
        }
        catch (Exception ex)
        {
            return OperationResult<AiOnlineMetadataDisambiguationResult>.Failure($"JSON parse error: {ex.Message}");
        }

        return OperationResult<AiOnlineMetadataDisambiguationResult>.Failure("Could not parse disambiguation result.");
    }

    /// <summary>
    /// Точковий аналіз граничних рядків сторінок (перші/останні 2 рядки) для видалення колонтитулів і номерів сторінок.
    /// </summary>
    public async Task<OperationResult<AiHeaderFooterFilterResult>> DetectHeaderFooterPatternsAsync(
        System.Collections.Generic.IReadOnlyList<string> boundaryLines,
        CancellationToken ct = default)
    {
        if (boundaryLines == null || boundaryLines.Count == 0)
            return OperationResult<AiHeaderFooterFilterResult>.Success(new AiHeaderFooterFilterResult());

        var sysPrompt =
            "You are Qwen2.5-Coder, a document layout cleaner. " +
            "Given numbered boundary lines from top/bottom of book pages, return indices of lines that are running headers, footers, watermarks, or standalone page numbers. " +
            "Return ONLY compact JSON: {\"headerFooterIndices\":[0,2,5]}";

        var sb = new StringBuilder();
        for (int i = 0; i < Math.Min(25, boundaryLines.Count); i++)
        {
            string line = boundaryLines[i];
            if (line.Length > 90) line = line.Substring(0, 90);
            sb.AppendLine($"[{i}] {line}");
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(9));

        var gen = await GenerateTextAsync(
            sb.ToString(),
            sysPrompt,
            maxTokens: 110,
            temperature: 0.0f,
            ct: cts.Token,
            taskType: "HeaderFooterFilter");

        if (!gen.IsSuccess || string.IsNullOrWhiteSpace(gen.Value))
            return OperationResult<AiHeaderFooterFilterResult>.Failure(gen.ErrorMessage ?? "Empty AI response");

        try
        {
            string cleaned = CleanJsonOutput(gen.Value);
            var parsed = JsonSerializer.Deserialize<AiHeaderFooterFilterResult>(cleaned, LaxJsonOptions);
            if (parsed != null)
                return OperationResult<AiHeaderFooterFilterResult>.Success(parsed);
        }
        catch (Exception ex)
        {
            return OperationResult<AiHeaderFooterFilterResult>.Failure(ex.Message);
        }

        return OperationResult<AiHeaderFooterFilterResult>.Failure("Failed to parse header/footer indices.");
    }

    /// <summary>
    /// Точкове відновлення ієрархії заголовків (H1/H2/H3) зі списку коротких рядків-кандидатів.
    /// </summary>
    public async Task<OperationResult<List<AiHeadingLevelItem>>> ReconstructHeadingHierarchyAsync(
        System.Collections.Generic.IReadOnlyList<string> candidateLines,
        CancellationToken ct = default)
    {
        if (candidateLines == null || candidateLines.Count == 0)
            return OperationResult<List<AiHeadingLevelItem>>.Success([]);

        var sysPrompt =
            "You are Qwen2.5-Coder, a book TOC hierarchy reconstructor. " +
            "Assign heading levels to numbered candidate lines: level 1 (Part/Chapter H1), level 2 (Section H2), level 3 (Sub-section H3), or 0 (normal paragraph). " +
            "Return ONLY compact JSON: {\"items\":[{\"index\":0,\"level\":1},{\"index\":1,\"level\":2}]}";

        var sb = new StringBuilder();
        for (int i = 0; i < Math.Min(25, candidateLines.Count); i++)
        {
            string line = candidateLines[i];
            if (line.Length > 85) line = line.Substring(0, 85);
            sb.AppendLine($"[{i}] {line}");
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(10));

        var gen = await GenerateTextAsync(
            sb.ToString(),
            sysPrompt,
            maxTokens: 160,
            temperature: 0.0f,
            ct: cts.Token,
            taskType: "HeadingHierarchy");

        if (!gen.IsSuccess || string.IsNullOrWhiteSpace(gen.Value))
            return OperationResult<List<AiHeadingLevelItem>>.Failure(gen.ErrorMessage ?? "Empty AI response");

        try
        {
            string cleaned = CleanJsonOutput(gen.Value);
            var wrapper = JsonSerializer.Deserialize<HeadingHierarchyWrapper>(cleaned, LaxJsonOptions);
            if (wrapper?.Items != null)
                return OperationResult<List<AiHeadingLevelItem>>.Success(wrapper.Items);
        }
        catch (Exception ex)
        {
            return OperationResult<List<AiHeadingLevelItem>>.Failure(ex.Message);
        }

        return OperationResult<List<AiHeadingLevelItem>>.Failure("Failed to parse heading hierarchy.");
    }

    private sealed class QueryExpansionWrapper
    {
        [JsonPropertyName("terms")]
        public System.Collections.Generic.List<string>? Terms { get; set; }
    }

    private sealed class SnippetScoreItem
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonPropertyName("score")]
        public double Score { get; set; }
    }

    private sealed class SnippetRerankWrapper
    {
        [JsonPropertyName("scores")]
        public System.Collections.Generic.List<SnippetScoreItem>? Scores { get; set; }
    }

    /// <summary>
    /// Етап А (Hybrid AI Search): Семантичне та крос-мовне розширення пошукового запиту (UA / EN / PL)
    /// на базі Qwen2.5-Coder-1.5B (MaxTokens = 96, Temperature = 0.1).
    /// </summary>
    public async Task<OperationResult<System.Collections.Generic.List<string>>> ExpandQueryWithAiAsync(
        string userQuery,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(userQuery))
            return OperationResult<System.Collections.Generic.List<string>>.Success([]);

        using var _ = BeginUserPriorityScope();

        const string sysPrompt =
            "You are Qwen2.5-Coder, a multilingual technical search query expander. " +
            "Given a user search query, generate 3 to 5 concise related technical terms, synonyms, and direct translations in Ukrainian, English, and Polish. " +
            "Return ONLY compact JSON: {\"terms\":[\"memory leak\",\"thread safety\",\"витік пам'яті\",\"багатопоточність\",\"wyciek pamięci\"]}";

        string userPrompt = $"Query: {userQuery.Trim()}\nReturn JSON with 3-5 synonyms/translations (UA/EN/PL):";

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(8));

        var gen = await GenerateTextAsync(
            userPrompt,
            sysPrompt,
            maxTokens: 96,
            temperature: 0.1f,
            ct: cts.Token,
            taskType: "HybridQueryExpansion");

        if (!gen.IsSuccess || string.IsNullOrWhiteSpace(gen.Value))
            return OperationResult<System.Collections.Generic.List<string>>.Failure(gen.ErrorMessage ?? "Empty AI expansion");

        try
        {
            string cleaned = CleanJsonOutput(gen.Value);
            var wrapper = JsonSerializer.Deserialize<QueryExpansionWrapper>(cleaned, LaxJsonOptions);
            if (wrapper?.Terms != null && wrapper.Terms.Count > 0)
            {
                var list = wrapper.Terms
                    .Where(t => !string.IsNullOrWhiteSpace(t))
                    .Select(t => t.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(6)
                    .ToList();
                return OperationResult<System.Collections.Generic.List<string>>.Success(list);
            }
        }
        catch (Exception ex)
        {
            return OperationResult<System.Collections.Generic.List<string>>.Failure(ex.Message);
        }

        return OperationResult<System.Collections.Generic.List<string>>.Failure("Could not parse expanded terms.");
    }

    /// <summary>
    /// Етап Б (Hybrid AI Search): Семантичне переранжування топ-15 знайдених FTS5-сніпетів за шкалою [0..10].
    /// </summary>
    public async Task<OperationResult<System.Collections.Generic.Dictionary<int, double>>> RerankSnippetsWithAiAsync(
        string userQuery,
        System.Collections.Generic.IReadOnlyList<string> numberedSnippets,
        CancellationToken ct = default)
    {
        var scores = new System.Collections.Generic.Dictionary<int, double>();
        if (string.IsNullOrWhiteSpace(userQuery) || numberedSnippets == null || numberedSnippets.Count == 0)
            return OperationResult<System.Collections.Generic.Dictionary<int, double>>.Success(scores);

        using var _ = BeginUserPriorityScope();

        const string sysPrompt =
            "You are Qwen2.5-Coder, a semantic search reranker. " +
            "Score how well each numbered book snippet answers or defines the user query on a scale from 0 to 10. " +
            "Return ONLY compact JSON: {\"scores\":[{\"id\":0,\"score\":9.5},{\"id\":1,\"score\":6.0}]}";

        var sb = new StringBuilder();
        sb.AppendLine($"Query: {userQuery.Trim()}");
        sb.AppendLine("Snippets:");
        int count = Math.Min(15, numberedSnippets.Count);
        for (int i = 0; i < count; i++)
        {
            string s = numberedSnippets[i].Replace('\r', ' ').Replace('\n', ' ').Trim();
            if (s.Length > 180) s = s[..180];
            sb.AppendLine($"[{i}] {s}");
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(12));

        var gen = await GenerateTextAsync(
            sb.ToString(),
            sysPrompt,
            maxTokens: 180,
            temperature: 0.05f,
            ct: cts.Token,
            taskType: "HybridSnippetRerank");

        if (!gen.IsSuccess || string.IsNullOrWhiteSpace(gen.Value))
            return OperationResult<System.Collections.Generic.Dictionary<int, double>>.Failure(gen.ErrorMessage ?? "Empty rerank response");

        try
        {
            string cleaned = CleanJsonOutput(gen.Value);
            var wrapper = JsonSerializer.Deserialize<SnippetRerankWrapper>(cleaned, LaxJsonOptions);
            if (wrapper?.Scores != null)
            {
                foreach (var item in wrapper.Scores)
                {
                    if (item.Id >= 0 && item.Id < count)
                    {
                        scores[item.Id] = Math.Clamp(item.Score, 0.0, 10.0);
                    }
                }
                return OperationResult<System.Collections.Generic.Dictionary<int, double>>.Success(scores);
            }
        }
        catch (Exception ex)
        {
            return OperationResult<System.Collections.Generic.Dictionary<int, double>>.Failure(ex.Message);
        }

        return OperationResult<System.Collections.Generic.Dictionary<int, double>>.Failure("Failed to parse rerank JSON.");
    }

    /// <summary>
    /// Етап В (Local RAG Synthesis): Генерація стислої зведеної відповіді (3–5 речень) виключно за топ-5 знайденими фрагментами
    /// з обов'язковим цитуванням джерел [Назва книги, Стор. X].
    /// </summary>
    public async Task<OperationResult<string>> SynthesizeRagAnswerWithAiAsync(
        string userQuery,
        System.Collections.Generic.IReadOnlyList<(string BookTitle, int PageNumber, string SnippetText)> topSources,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(userQuery) || topSources == null || topSources.Count == 0)
            return OperationResult<string>.Failure("Немає знайдених фрагментів для синтезу відповіді.");

        using var _ = BeginUserPriorityScope();

        const string sysPrompt =
            "Ти — локальний бібліотечний асистент BookHub (Qwen2.5-Coder). " +
            "Дай стислу, точну відповідь (3–5 речень) українською мовою ВИКЛЮЧНО на основі наведених фрагментів книг. " +
            "Обов'язково вказуй точні посилання у квадратних дужках у форматі [Назва книги, Стор. X] після тверджень. " +
            "Категорично заборонено вигадувати факти або книги, яких немає у фрагментах.";

        var sb = new StringBuilder();
        sb.AppendLine($"Запит користувача: {userQuery.Trim()}");
        sb.AppendLine("Знайдені фрагменти з бібліотеки:");
        foreach (var src in topSources.Take(5))
        {
            string cleanSnippet = src.SnippetText.Replace("【", "").Replace("】", "").Trim();
            if (cleanSnippet.Length > 340) cleanSnippet = cleanSnippet[..340];
            sb.AppendLine($"- [{src.BookTitle}, Стор. {src.PageNumber}]: {cleanSnippet}");
        }
        sb.AppendLine("\nСформулюй зведену відповідь (3–5 речень) з цитатами [Назва книги, Стор. X]:");

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(18));

        return await GenerateTextAsync(
            sb.ToString(),
            sysPrompt,
            maxTokens: 240,
            temperature: 0.15f,
            ct: cts.Token,
            taskType: "HybridRagSynthesis");
    }

    public void UnloadModel()
    {
        if (_weights == null && _context == null)
            return;

        bool lockTaken = false;
        try
        {
            lockTaken = _lock.Wait(1000);
            if (!lockTaken)
                return;

            _context?.Dispose();
            _context = null;

            _weights?.Dispose();
            _weights = null;

            _executor = null;
            _loadedModelPath = null;

            GC.Collect(2, GCCollectionMode.Aggressive, false, false);
        }
        catch (Exception logEx)
        {
            BookHub.Core.Reliability.AppLogger.Debug(logEx, "LocalAiInferenceService.cs catch fallback.");
            // Suppress background unload errors
        }
        finally
        {
            if (lockTaken)
            {
                _lock.Release();
            }
        }
    }

    public void Dispose()
    {
        if (_isDisposed || ReferenceEquals(this, Shared))
            return;

        _isDisposed = true;
        _idleTimer.Stop();
        _idleTimer.Dispose();

        UnloadModel();
        _lock.Dispose();
    }
}
