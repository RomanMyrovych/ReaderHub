#if DEV_OBSERVABILITY
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using BookHub.Core.Ai;
using BookHub.Core.Sanity;

namespace BookHub.Core.Observability;

public sealed class ActiveOperationScope : IDisposable
{
    public long OperationId { get; }
    public string OperationName { get; }
    public string? TargetFilePath { get; }
    public string? CallerFilePath { get; }
    public int CallerLineNumber { get; }
    public long StartTimestamp { get; }
    public double WarnAfterMs { get; }
    public bool Warned { get; set; }

    public double StartWorkingSetMb { get; }
    public double StartLohMb { get; }
    public int StartGdiObjects { get; }
    public int StartUserObjects { get; }

    private readonly Action<ActiveOperationScope> _onDispose;
    private int _disposed;

    public ActiveOperationScope(
        long id,
        string operationName,
        string? targetFilePath,
        double warnAfterMs,
        string? callerFilePath,
        int callerLineNumber,
        (double WorkingSetMb, double PrivateMb, double LohMb, int GdiObjects, int UserObjects) startMetrics,
        Action<ActiveOperationScope> onDispose)
    {
        OperationId = id;
        OperationName = operationName;
        TargetFilePath = targetFilePath;
        CallerFilePath = callerFilePath;
        CallerLineNumber = callerLineNumber;
        StartTimestamp = Stopwatch.GetTimestamp();
        WarnAfterMs = warnAfterMs;
        StartWorkingSetMb = startMetrics.WorkingSetMb;
        StartLohMb = startMetrics.LohMb;
        StartGdiObjects = startMetrics.GdiObjects;
        StartUserObjects = startMetrics.UserObjects;
        _onDispose = onDispose;
    }

    public double ElapsedMs => Stopwatch.GetElapsedTime(StartTimestamp).TotalMilliseconds;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _onDispose(this);
        }
    }
}

public sealed class DevObservabilityEngine
{
    private static readonly Lazy<DevObservabilityEngine> _lazyInstance = new(() => new DevObservabilityEngine());
    public static DevObservabilityEngine Instance => _lazyInstance.Value;

    private readonly object _sessionLock = new();
    private readonly ConcurrentBag<FileScanTrace> _currentSessionTraces = new();
    private readonly ConcurrentDictionary<long, ActiveOperationScope> _activeOperations = new();
    private readonly ConcurrentDictionary<string, DateTime> _recentAutopsyDeduplication = new(StringComparer.OrdinalIgnoreCase);
    private readonly Channel<Func<CancellationToken, Task>> _aiObservabilityQueue;
    private readonly CancellationTokenSource _workerCts = new();
    private CancellationTokenSource? _activeBackgroundJobCts;
    private volatile bool _isUserAiTaskActive;
    private readonly Task _backgroundWorkerTask;
    private int _pendingAiObservabilityJobs;

    private long _nextOpId;
    private readonly Timer _watchdogTimer;
    private int _watchdogTicks;

    private DateTime _sessionStartTime;
    private int _totalDiscovered;
    private readonly string _logsDirectory;
    private long _currentSessionDbId;

    public bool IsEnabled { get; set; } = true;
    public bool IsAiObservabilityEnabled { get; set; } = true;
    public double SlowThresholdMs { get; set; } = 1000.0;
    public string LogsDirectory => _logsDirectory;
    public long CurrentSessionId => _currentSessionDbId;
    public int PendingAiJobsCount => Volatile.Read(ref _pendingAiObservabilityJobs);

    public event Action<string, string, double>? StepProgressUpdated;
    public event Action<FileScanTrace>? SlowFileDetected;

    private DevObservabilityEngine()
    {
        string baseDir = AppDomain.CurrentDomain.BaseDirectory;
        _logsDirectory = Path.Combine(baseDir, "logs", "diagnostics");
        try
        {
            Directory.CreateDirectory(_logsDirectory);
        }
        catch { }

        _currentSessionDbId = DiagnosticsDatabaseService.Instance.CurrentSessionId;

        _aiObservabilityQueue = Channel.CreateBounded<Func<CancellationToken, Task>>(new BoundedChannelOptions(64)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });

        _backgroundWorkerTask = Task.Run(() => ProcessAiObservabilityQueueAsync(_workerCts.Token));

        // Background Watchdog & Memory/GDI Leak Monitor (runs every 1000 ms)
        _watchdogTimer = new Timer(OnWatchdogTick, null, 1500, 1000);
    }

    public void PreemptBackgroundAiForUserTask(bool isActive)
    {
        _isUserAiTaskActive = isActive;
        if (isActive)
        {
            try
            {
                _activeBackgroundJobCts?.Cancel();
            }
            catch { }
        }
    }

    private async Task ProcessAiObservabilityQueueAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var job in _aiObservabilityQueue.Reader.ReadAllAsync(ct))
            {
                while (_isUserAiTaskActive && !ct.IsCancellationRequested)
                {
                    await Task.Delay(350, ct);
                }

                using var jobCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                _activeBackgroundJobCts = jobCts;
                try
                {
                    await job(jobCts.Token);
                }
                catch
                {
                    // Never allow an observability background task to crash the process
                }
                finally
                {
                    _activeBackgroundJobCts = null;
                    Interlocked.Decrement(ref _pendingAiObservabilityJobs);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown
        }
    }

    public void EnqueueAiObservabilityJob(Func<CancellationToken, Task> job)
    {
        if (!IsEnabled || !IsAiObservabilityEnabled || job == null)
            return;

        Interlocked.Increment(ref _pendingAiObservabilityJobs);
        if (!_aiObservabilityQueue.Writer.TryWrite(job))
        {
            Interlocked.Decrement(ref _pendingAiObservabilityJobs);
        }
    }

    public async Task FlushAiObservabilityQueueAsync(TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (Volatile.Read(ref _pendingAiObservabilityJobs) > 0 && sw.Elapsed < timeout)
        {
            await Task.Delay(100);
        }
    }

    private void OnWatchdogTick(object? state)
    {
        if (!IsEnabled) return;

        try
        {
            // 1. Check all active operations for potential hangs, deadlocks, or infinite loops
            foreach (var kv in _activeOperations)
            {
                var op = kv.Value;
                double elapsed = op.ElapsedMs;
                if (!op.Warned && elapsed >= op.WarnAfterMs)
                {
                    op.Warned = true;
                    DiagnosticsDatabaseService.Instance.RecordWatchdogEvent(
                        "STUCK_OR_SLOW_OPERATION",
                        op.OperationName,
                        op.TargetFilePath,
                        elapsed,
                        $"Active operations count: {_activeOperations.Count}",
                        _currentSessionDbId);

                    EnqueueAutopsyIfNovel(
                        triggerType: "WATCHDOG_HANG",
                        callerMethod: op.OperationName,
                        callerFilePath: op.CallerFilePath,
                        callerLineNumber: op.CallerLineNumber,
                        summary: $"Operation '{op.OperationName}' on '{op.TargetFilePath}' exceeded threshold ({elapsed:F0}ms >= {op.WarnAfterMs:F0}ms).",
                        stackTrace: null);
                }
            }

            // 2. Every 20 seconds take an automatic memory + LOH + GDI handles snapshot
            int tick = Interlocked.Increment(ref _watchdogTicks);
            if (tick % 20 == 0 && _currentSessionDbId > 0)
            {
                DiagnosticsDatabaseService.Instance.RecordMemorySnapshot("PeriodicWatchdogHeartbeat", _currentSessionDbId);
            }
        }
        catch { }
    }

    public ActiveOperationScope BeginTrackedOperation(
        string operationName,
        string? targetFilePath = null,
        double warnAfterMs = 8000.0,
        [CallerFilePath] string callerFilePath = "",
        [CallerLineNumber] int callerLineNumber = 0)
    {
        long id = Interlocked.Increment(ref _nextOpId);
        var startMetrics = IsEnabled
            ? DiagnosticsDatabaseService.Instance.CaptureProcessResourceMetrics()
            : (0, 0, 0, 0, 0);

        var scope = new ActiveOperationScope(
            id,
            operationName,
            targetFilePath,
            warnAfterMs,
            callerFilePath,
            callerLineNumber,
            startMetrics,
            OnTrackedOperationCompleted);

        if (IsEnabled)
        {
            _activeOperations[id] = scope;
        }
        return scope;
    }

    private void OnTrackedOperationCompleted(ActiveOperationScope completedScope)
    {
        _activeOperations.TryRemove(completedScope.OperationId, out _);
        if (!IsEnabled) return;

        try
        {
            var endMetrics = DiagnosticsDatabaseService.Instance.CaptureProcessResourceMetrics();
            double deltaWorkingSetMb = Math.Round(endMetrics.WorkingSetMb - completedScope.StartWorkingSetMb, 2);
            double deltaLohMb = Math.Round(endMetrics.LohMb - completedScope.StartLohMb, 2);
            int deltaGdi = endMetrics.GdiObjects - completedScope.StartGdiObjects;
            int deltaUser = endMetrics.UserObjects - completedScope.StartUserObjects;

            // Trigger resource leak investigation if GDI handles jumped by >= 20 or LOH jumped by >= 12 MB
            if (deltaGdi >= 20 || deltaLohMb >= 12.0)
            {
                var (resolvedFile, resolvedLine, snippet) = SourceCodeContextExtractor.ExtractContext(
                    completedScope.CallerFilePath,
                    completedScope.CallerLineNumber);

                long sessionId = _currentSessionDbId;
                EnqueueAiObservabilityJob(async ct =>
                {
                    var leakDiag = await LocalAiInferenceService.Shared.DiagnoseResourceLeakAsync(
                        completedScope.OperationName,
                        completedScope.TargetFilePath,
                        deltaWorkingSetMb,
                        deltaLohMb,
                        deltaGdi,
                        deltaUser,
                        snippet,
                        ct);

                    if (leakDiag.IsSuccess && leakDiag.Value != null)
                    {
                        DiagnosticsDatabaseService.Instance.RecordResourceLeakCorrelation(
                            completedScope.OperationName,
                            completedScope.TargetFilePath,
                            deltaWorkingSetMb,
                            deltaLohMb,
                            deltaGdi,
                            deltaUser,
                            leakDiag.Value.SuspectedSourceClass,
                            leakDiag.Value.LeakDiagnosis,
                            leakDiag.Value.RecommendedDisposalFix,
                            sessionId);
                    }
                    else
                    {
                        DiagnosticsDatabaseService.Instance.RecordResourceLeakCorrelation(
                            completedScope.OperationName,
                            completedScope.TargetFilePath,
                            deltaWorkingSetMb,
                            deltaLohMb,
                            deltaGdi,
                            deltaUser,
                            $"{Path.GetFileName(resolvedFile ?? "Unknown")}:{resolvedLine}",
                            $"Deterministic sensor caught delta: GDI={deltaGdi:+0;-0;0}, LOH={deltaLohMb:+0.0;-0.0;0}MB",
                            "Verify deterministic Dispose() on bitmaps/streams.",
                            sessionId);
                    }
                });
            }
        }
        catch { }
    }

    public void InterceptException(
        Exception ex,
        [CallerMemberName] string callerMethod = "",
        string? filePath = null,
        bool wasRecovered = true,
        [CallerFilePath] string callerFilePath = "",
        [CallerLineNumber] int callerLineNumber = 0)
    {
        if (!IsEnabled || ex == null) return;
        DiagnosticsDatabaseService.Instance.RecordSilentCatch(
            ex, callerMethod, filePath, wasRecovered, _currentSessionDbId, callerFilePath, callerLineNumber);

        EnqueueAutopsyIfNovel(
            triggerType: "SILENT_CATCH_EXCEPTION",
            callerMethod: callerMethod,
            callerFilePath: callerFilePath,
            callerLineNumber: callerLineNumber,
            summary: $"{ex.GetType().Name}: {ex.Message} (Target: {filePath ?? "N/A"})",
            stackTrace: ex.StackTrace);
    }

    public void InterceptException(
        Exception ex,
        string callerMethod,
        string? filePath,
        string recoveryAction,
        [CallerFilePath] string callerFilePath = "",
        [CallerLineNumber] int callerLineNumber = 0)
    {
        if (!IsEnabled || ex == null) return;
        string methodWithAction = $"{callerMethod} [{recoveryAction}]";
        DiagnosticsDatabaseService.Instance.RecordSilentCatch(
            ex, methodWithAction, filePath, true, _currentSessionDbId, callerFilePath, callerLineNumber);

        EnqueueAutopsyIfNovel(
            triggerType: "SILENT_CATCH_EXCEPTION",
            callerMethod: methodWithAction,
            callerFilePath: callerFilePath,
            callerLineNumber: callerLineNumber,
            summary: $"{ex.GetType().Name}: {ex.Message} (Target: {filePath ?? "N/A"})",
            stackTrace: ex.StackTrace);
    }

    private void EnqueueAutopsyIfNovel(
        string triggerType,
        string callerMethod,
        string? callerFilePath,
        int callerLineNumber,
        string summary,
        string? stackTrace)
    {
        if (!IsAiObservabilityEnabled) return;

        string dedupKey = $"{triggerType}:{callerMethod}:{callerLineNumber}:{summary.Substring(0, Math.Min(60, summary.Length))}";
        if (_recentAutopsyDeduplication.TryGetValue(dedupKey, out var lastTime) &&
            (DateTime.UtcNow - lastTime).TotalMinutes < 5)
        {
            return; // Avoid running duplicate LLM autopsies on identical error in the same 5-minute window
        }
        _recentAutopsyDeduplication[dedupKey] = DateTime.UtcNow;

        var (resolvedFile, resolvedLine, codeSnippet) = SourceCodeContextExtractor.ExtractContext(
            callerFilePath, callerLineNumber, stackTrace);

        long sessionId = _currentSessionDbId;
        EnqueueAiObservabilityJob(async ct =>
        {
            var sw = Stopwatch.StartNew();
            string knownIssues = DiagnosticsDatabaseService.Instance.GetKnownIssuesCompactList();

            var autopsy = await LocalAiInferenceService.Shared.AnalyzeExceptionOrHangAutopsyAsync(
                triggerType,
                callerMethod,
                resolvedFile ?? callerFilePath,
                resolvedLine > 0 ? resolvedLine : callerLineNumber,
                summary,
                stackTrace,
                codeSnippet,
                knownIssues,
                ct);
            sw.Stop();

            if (autopsy.IsSuccess && autopsy.Value != null)
            {
                DiagnosticsDatabaseService.Instance.RecordAiDiagnosticAutopsy(
                    triggerType,
                    callerMethod,
                    resolvedFile ?? callerFilePath,
                    resolvedLine > 0 ? resolvedLine : callerLineNumber,
                    codeSnippet,
                    summary,
                    autopsy.Value.RootCauseHypothesis,
                    autopsy.Value.ProposedCodeFix,
                    autopsy.Value.Severity,
                    autopsy.Value.MatchedIssueCode,
                    sw.Elapsed.TotalMilliseconds,
                    sessionId);
            }
        });
    }

    public async Task<AiSemanticMetadataAuditResult?> PerformSemanticMetadataAuditAsync(
        long bookId,
        string filePath,
        string? currentTitle,
        string? currentAuthor,
        int? currentYear,
        string? pageTextPreview,
        Action<string?, string?, int?>? applyCorrectionCallback = null,
        CancellationToken ct = default)
    {
        if (!IsEnabled || !IsAiObservabilityEnabled)
            return null;

        string fileName = Path.GetFileName(filePath);
        var auditResult = await LocalAiInferenceService.Shared.AuditMetadataSemanticsAsync(
            fileName,
            currentTitle,
            currentAuthor,
            currentYear,
            pageTextPreview,
            ct);

        if (!auditResult.IsSuccess || auditResult.Value == null)
            return null;

        var val = auditResult.Value;
        bool autoApplied = false;

        string? validSuggestedTitle = !string.IsNullOrWhiteSpace(val.SuggestedTitle) && MetadataSanityValidator.IsValidTitle(val.SuggestedTitle)
            ? val.SuggestedTitle.Trim()
            : null;
        string? validSuggestedAuthor = !string.IsNullOrWhiteSpace(val.SuggestedAuthor) && MetadataSanityValidator.IsValidAuthor(val.SuggestedAuthor)
            ? val.SuggestedAuthor.Trim()
            : null;
        int? validSuggestedYear = val.SuggestedYear.HasValue && MetadataSanityValidator.IsValidYear(val.SuggestedYear)
            ? val.SuggestedYear
            : null;

        if (val.HasAnomaly && val.Confidence >= 0.80f &&
            (validSuggestedTitle != null || validSuggestedAuthor != null || validSuggestedYear != null))
        {
            if (applyCorrectionCallback != null)
            {
                applyCorrectionCallback(validSuggestedTitle, validSuggestedAuthor, validSuggestedYear);
                autoApplied = true;

                RecordMetadataCorrection(
                    bookId,
                    filePath,
                    currentTitle,
                    validSuggestedTitle ?? currentTitle,
                    currentAuthor,
                    validSuggestedAuthor ?? currentAuthor,
                    currentYear,
                    validSuggestedYear ?? currentYear,
                    $"AI_Coder15B_SemanticAudit:{val.AnomalyType}");
            }
        }

        DiagnosticsDatabaseService.Instance.RecordSemanticMetadataAudit(
            bookId,
            filePath,
            currentTitle,
            currentAuthor,
            string.IsNullOrWhiteSpace(val.AnomalyType) ? (val.HasAnomaly ? "SEMANTIC_ANOMALY" : "NONE") : val.AnomalyType,
            validSuggestedTitle ?? val.SuggestedTitle,
            validSuggestedAuthor ?? val.SuggestedAuthor,
            validSuggestedYear ?? val.SuggestedYear,
            val.Confidence,
            val.Reasoning,
            autoApplied,
            _currentSessionDbId);

        return val;
    }

    public void RecordIntegrityAudit(
        string auditType,
        string targetPath,
        bool isPassed,
        string details,
        string? metricsJson = null,
        [CallerMemberName] string callerMethod = "",
        [CallerFilePath] string callerFilePath = "",
        [CallerLineNumber] int callerLineNumber = 0)
    {
        if (!IsEnabled) return;
        DiagnosticsDatabaseService.Instance.RecordDataIntegrityAudit(
            auditType, targetPath, isPassed, details, metricsJson, _currentSessionDbId);

        if (!isPassed)
        {
            EnqueueAutopsyIfNovel(
                triggerType: $"INTEGRITY_FAILURE:{auditType}",
                callerMethod: callerMethod,
                callerFilePath: callerFilePath,
                callerLineNumber: callerLineNumber,
                summary: $"Integrity audit '{auditType}' failed on '{targetPath}': {details}",
                stackTrace: null);
        }
    }

    public void NotifyStepProgress(string fileName, string stepName, double durationMs)
    {
        if (!IsEnabled) return;
        StepProgressUpdated?.Invoke(fileName, stepName, durationMs);
    }

    public void StartScanSession(int totalDiscovered)
    {
        if (!IsEnabled) return;

        lock (_sessionLock)
        {
            _currentSessionTraces.Clear();
            _totalDiscovered = totalDiscovered;
            _sessionStartTime = DateTime.UtcNow;

            string guid = Guid.NewGuid().ToString("N");
            _currentSessionDbId = DiagnosticsDatabaseService.Instance.StartSession(guid, null, false);

            try
            {
                Directory.CreateDirectory(_logsDirectory);
                string jsonlPath = Path.Combine(_logsDirectory, "perf_pipeline.jsonl");
                File.WriteAllText(jsonlPath, $"# Scan Session Started at {_sessionStartTime:yyyy-MM-dd HH:mm:ss} UTC (Discovered: {totalDiscovered})\n");
            }
            catch { }
        }
    }

    public void RecordFileTrace(FileScanTrace trace, string? author = null, string? title = null, int? year = null, bool hadGarbage = false)
    {
        if (!IsEnabled || trace == null) return;

        _currentSessionTraces.Add(trace);

        if (!trace.IsSuccess)
        {
            RecordAnomaly(
                "PipelineStepFailure",
                "ERROR",
                $"File '{trace.FileName}' failed at step '{trace.FailedStep}': {trace.ErrorMessage}",
                trace.FilePath,
                trace.TotalDurationMs);
        }
        else if (trace.IsSlow)
        {
            SlowFileDetected?.Invoke(trace);
            RecordAnomaly(
                "SlowFileProcessing",
                "WARNING",
                $"File took {trace.TotalDurationMs:F1}ms (dominant bottleneck: {trace.DominantBottleneckStep} {trace.DominantBottleneckMs:F1}ms)",
                trace.FilePath,
                trace.TotalDurationMs);
        }

        // 1. Log to structured SQLite diagnostics.db
        DiagnosticsDatabaseService.Instance.RecordFileTrace(_currentSessionDbId, trace, author, title, year, hadGarbage);

        // 2. Stream to JSONL
        try
        {
            string jsonlPath = Path.Combine(_logsDirectory, "perf_pipeline.jsonl");
            string line = JsonSerializer.Serialize(trace) + "\n";
            File.AppendAllText(jsonlPath, line, Encoding.UTF8);
        }
        catch { }
    }

    public void RecordAiInference(
        string filePath,
        double elapsedMs,
        bool isSuccess,
        string? error = null,
        string? author = null,
        string? title = null,
        int? year = null,
        string? publisher = null,
        string? isbn = null,
        string? promptPreview = null,
        string? outputPreview = null,
        string? modelName = null,
        string? taskType = null)
    {
        if (!IsEnabled) return;

        DiagnosticsDatabaseService.Instance.RecordAiInference(
            _currentSessionDbId, filePath, elapsedMs, isSuccess, error,
            author, title, year, publisher, isbn, promptPreview, outputPreview, modelName, taskType);

        if (elapsedMs > 20000 || !isSuccess)
        {
            RecordAnomaly(
                isSuccess ? "LongAiInference" : "FailedAiInference",
                isSuccess ? "WARNING" : "ERROR",
                $"AI Inference ({taskType ?? "MetadataExtraction"}) on {Path.GetFileName(filePath)} took {elapsedMs:F1}ms. Success={isSuccess}. Error={error}",
                filePath,
                elapsedMs);
        }

        try
        {
            string jsonlPath = Path.Combine(_logsDirectory, "perf_pipeline.jsonl");
            var item = new
            {
                Type = "AiInference",
                Model = modelName ?? ModelLocatorService.DefaultPrimaryModelFileName,
                TaskType = taskType ?? "MetadataExtraction",
                FileName = Path.GetFileName(filePath),
                FilePath = filePath,
                DurationMs = Math.Round(elapsedMs, 2),
                IsSuccess = isSuccess,
                Error = error,
                Timestamp = DateTime.UtcNow
            };
            string line = JsonSerializer.Serialize(item) + "\n";
            File.AppendAllText(jsonlPath, line, Encoding.UTF8);
        }
        catch { }
    }

    public void RecordAppStartup(double durationMs, bool isFirstRun)
    {
        if (!IsEnabled) return;

        string guid = Guid.NewGuid().ToString("N");
        _currentSessionDbId = DiagnosticsDatabaseService.Instance.StartSession(guid, durationMs, isFirstRun);

        if (durationMs > 3000)
        {
            RecordAnomaly("SlowAppStartup", "WARNING", $"App startup took {durationMs:F1}ms (FirstRun={isFirstRun})", durationMs: durationMs);
        }

        try
        {
            Directory.CreateDirectory(_logsDirectory);
            string jsonlPath = Path.Combine(_logsDirectory, "perf_pipeline.jsonl");
            var item = new
            {
                Type = "AppStartup",
                DurationMs = Math.Round(durationMs, 2),
                IsFirstRun = isFirstRun,
                Timestamp = DateTime.UtcNow
            };
            string line = JsonSerializer.Serialize(item) + "\n";
            File.AppendAllText(jsonlPath, line, Encoding.UTF8);
        }
        catch { }
    }

    public void RecordAnomaly(string anomalyType, string severity, string message, string? context = null, double? durationMs = null, string? stackTrace = null)
    {
        if (!IsEnabled) return;
        DiagnosticsDatabaseService.Instance.RecordAnomaly(anomalyType, severity, message, context, durationMs, stackTrace, _currentSessionDbId);
    }

    public void RecordTesterAction(string actionName, string? targetInfo = null, double? durationMs = null)
    {
        if (!IsEnabled) return;
        DiagnosticsDatabaseService.Instance.RecordTesterAction(actionName, targetInfo, durationMs, _currentSessionDbId);
    }

    public void RecordMemorySnapshot(string? context = null)
    {
        if (!IsEnabled) return;
        DiagnosticsDatabaseService.Instance.RecordMemorySnapshot(context, _currentSessionDbId);
    }

    public void RecordMetadataCorrection(long bookId, string filePath, string? oldTitle, string? newTitle, string? oldAuthor, string? newAuthor, int? oldYear, int? newYear, string source)
    {
        if (!IsEnabled) return;
        DiagnosticsDatabaseService.Instance.RecordMetadataCorrection(bookId, filePath, oldTitle, newTitle, oldAuthor, newAuthor, oldYear, newYear, source, _currentSessionDbId);
    }

    public void RecordMetadataCorrection(string filePath, string? oldVal, string? newVal, string source, string? reason = null, bool isRejectedGarbage = false)
    {
        if (!IsEnabled) return;
        DiagnosticsDatabaseService.Instance.RecordMetadataCorrection(0, filePath, oldVal, newVal, reason, source, null, null, source, _currentSessionDbId);
    }

    public async Task<AiSessionTriageResult?> GenerateSessionAiTriageAsync(CancellationToken ct = default)
    {
        if (!IsEnabled || !IsAiObservabilityEnabled)
            return null;

        long sessionId = _currentSessionDbId;
        var (summaryText, totalAnomalies, criticalCount) = DiagnosticsDatabaseService.Instance.BuildSessionTelemetrySummaryForAi(sessionId);

        var triageResult = await LocalAiInferenceService.Shared.GenerateSessionTriageSummaryAsync(summaryText, ct);
        if (!triageResult.IsSuccess || triageResult.Value == null)
            return null;

        DiagnosticsDatabaseService.Instance.RecordSessionAiTriageReport(
            totalAnomalies,
            criticalCount,
            triageResult.Value.ExecutiveSummary,
            triageResult.Value.TopBottleneckAnalysis,
            triageResult.Value.RecommendedNextFixes,
            sessionId);

        try
        {
            var sb = new StringBuilder();
            sb.AppendLine("# Звіт ШІ-Аудитора Сесії (Qwen2.5-Coder-1.5B)");
            sb.AppendLine();
            sb.AppendLine($"> **Сесія ID:** `{sessionId}` | **Проаналізовано аномалій:** `{totalAnomalies}` (Критичних: `{criticalCount}`)");
            sb.AppendLine($"> **Вхідна телеметрія:** {summaryText}");
            sb.AppendLine();
            sb.AppendLine("## 1. Виконавче резюме (Executive Summary)");
            sb.AppendLine(triageResult.Value.ExecutiveSummary);
            sb.AppendLine();
            sb.AppendLine("## 2. Аналіз вузьких місць (Top Bottlenecks)");
            sb.AppendLine(triageResult.Value.TopBottleneckAnalysis);
            sb.AppendLine();
            sb.AppendLine("## 3. Рекомендовані інженерні дії (Recommended Fixes)");
            sb.AppendLine(triageResult.Value.RecommendedNextFixes);

            string reportPath = Path.Combine(_logsDirectory, "latest_ai_triage_report.md");
            File.WriteAllText(reportPath, sb.ToString(), Encoding.UTF8);
        }
        catch { }

        return triageResult.Value;
    }

    public ScanSessionSummary EndScanSession()
    {
        if (!IsEnabled)
        {
            return new ScanSessionSummary();
        }

        lock (_sessionLock)
        {
            var endTime = DateTime.UtcNow;
            var traces = _currentSessionTraces.ToList();
            var totalTime = endTime - _sessionStartTime;
            int count = traces.Count;

            var summary = new ScanSessionSummary
            {
                StartTime = _sessionStartTime,
                EndTime = endTime,
                TotalTime = totalTime,
                TotalFilesDiscovered = _totalDiscovered,
                TotalFilesProcessed = count,
                AverageMsPerFile = count > 0 ? traces.Average(t => t.TotalDurationMs) : 0,
                ThroughputFilesPerSec = totalTime.TotalSeconds > 0 ? Math.Round(count / totalTime.TotalSeconds, 2) : 0,
                SlowFilesCount = traces.Count(t => t.IsSlow),
                TopSlowestFiles = traces.OrderByDescending(t => t.TotalDurationMs).Take(10).ToList()
            };

            foreach (var grp in traces.GroupBy(t => t.Extension))
            {
                summary.FormatCounts[grp.Key] = grp.Count();
                summary.FormatTotalTimeMs[grp.Key] = Math.Round(grp.Sum(t => t.TotalDurationMs), 2);
            }

            var allSteps = traces.SelectMany(t => t.StepDurationsMs).GroupBy(kvp => kvp.Key);
            foreach (var stepGrp in allSteps)
            {
                summary.StepTotalTimeMs[stepGrp.Key] = Math.Round(stepGrp.Sum(kvp => kvp.Value), 2);
            }

            DiagnosticsDatabaseService.Instance.EndSession(
                _currentSessionDbId, _totalDiscovered, count, summary.SlowFilesCount,
                summary.AverageMsPerFile, summary.ThroughputFilesPerSec);

            GenerateMarkdownReport(summary);

            // Enqueue end-of-session AI triage report generation in background
            EnqueueAiObservabilityJob(ct => GenerateSessionAiTriageAsync(ct));

            return summary;
        }
    }

    private void GenerateMarkdownReport(ScanSessionSummary summary)
    {
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine("# Звіт продуктивності сканування: DevObservability Engine");
            sb.AppendLine();
            sb.AppendLine($"> **Час сканування:** {summary.StartTime:yyyy-MM-dd HH:mm:ss} — {summary.EndTime:HH:mm:ss} UTC ({summary.TotalTime.TotalSeconds:F2} сек)");
            sb.AppendLine($"> **Оброблено файлів:** {summary.TotalFilesProcessed} із {summary.TotalFilesDiscovered} знайдених");
            sb.AppendLine($"> **Середня швидкість:** {summary.AverageMsPerFile:F1} мс/файл ({summary.ThroughputFilesPerSec:F1} книг/сек)");
            sb.AppendLine($"> **Виявлено аномальних/важких файлів (> {SlowThresholdMs:F0} мс):** {summary.SlowFilesCount}");
            sb.AppendLine($"> **База даних спостережень:** `logs/diagnostics/diagnostics.db`");
            sb.AppendLine();

            sb.AppendLine("## 1. Сумарний час за етапами конвеєра");
            sb.AppendLine("| Етап обробки | Сумарний час (мс) | Частка від загального |");
            sb.AppendLine("| :--- | :--- | :--- |");

            double totalPipelineMs = summary.StepTotalTimeMs.Values.Sum();
            foreach (var step in summary.StepTotalTimeMs.OrderByDescending(s => s.Value))
            {
                double pct = totalPipelineMs > 0 ? (step.Value / totalPipelineMs) * 100.0 : 0;
                sb.AppendLine($"| **{step.Key}** | {step.Value:F1} мс | {pct:F1}% |");
            }
            sb.AppendLine();

            sb.AppendLine("## 2. Розподіл за форматами файлів");
            sb.AppendLine("| Формат | Кількість | Сумарно (сек) | Середній час на файл |");
            sb.AppendLine("| :--- | :--- | :--- | :--- |");
            foreach (var fmt in summary.FormatCounts.OrderByDescending(f => f.Value))
            {
                double totalSec = summary.FormatTotalTimeMs.TryGetValue(fmt.Key, out var ms) ? ms / 1000.0 : 0;
                double avg = fmt.Value > 0 ? (totalSec * 1000.0) / fmt.Value : 0;
                sb.AppendLine($"| `{fmt.Key}` | {fmt.Value} | {totalSec:F2} с | {avg:F1} мс |");
            }
            sb.AppendLine();

            if (summary.TopSlowestFiles.Count > 0)
            {
                sb.AppendLine("## 3. ТОП-10 найповільніших файлів (Вузькі місця)");
                sb.AppendLine("| Файл | Формат | Розмір | Час (мс) | Головне вузьке місце | Час вузького місця |");
                sb.AppendLine("| :--- | :--- | :--- | :--- | :--- | :--- |");
                foreach (var file in summary.TopSlowestFiles)
                {
                    double sizeMb = file.FileSizeBytes / (1024.0 * 1024.0);
                    sb.AppendLine($"| `{file.FileName}` | `{file.Extension}` | {sizeMb:F2} МБ | **{file.TotalDurationMs:F1} мс** | `{file.DominantBottleneckStep ?? "N/A"}` | {file.DominantBottleneckMs:F1} мс |");
                }
            }

            string mdPath = Path.Combine(_logsDirectory, "scan_performance_report.md");
            File.WriteAllText(mdPath, sb.ToString(), Encoding.UTF8);
        }
        catch { }
    }

    public void Dispose()
    {
        try
        {
            _workerCts.Cancel();
            _watchdogTimer?.Dispose();
        }
        catch { }
    }
}
#else
using System;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using BookHub.Core.Ai;

namespace BookHub.Core.Observability;

/// <summary>
/// Zero-cost no-op scope compiled when DEV_OBSERVABILITY is not defined (Release builds).
/// </summary>
public sealed class ActiveOperationScope : IDisposable
{
    public static readonly ActiveOperationScope Empty = new();
    public long OperationId => 0;
    public string OperationName => string.Empty;
    public string? TargetFilePath => null;
    public double ElapsedMs => 0;
    public void Dispose() { }
}

/// <summary>
/// Zero-cost no-op stub compiled when DEV_OBSERVABILITY is not defined (Release builds).
/// Ensures Release binaries carry no telemetry database, watchdog timer, or AI autopsy overhead.
/// </summary>
public sealed class DevObservabilityEngine : IDisposable
{
    public static DevObservabilityEngine Instance { get; } = new();

    public bool IsEnabled { get => false; set { } }
    public bool IsAiObservabilityEnabled { get => false; set { } }
    public double SlowThresholdMs { get => 1000.0; set { } }
    public string LogsDirectory => string.Empty;
    public long CurrentSessionId => 0;
    public int PendingAiJobsCount => 0;

    public event Action<string, string, double>? StepProgressUpdated { add { } remove { } }
    public event Action<FileScanTrace>? SlowFileDetected { add { } remove { } }

    public void PreemptBackgroundAiForUserTask(bool isActive) { }
    public void EnqueueAiObservabilityJob(Func<CancellationToken, Task> job) { }
    public Task FlushAiObservabilityQueueAsync(TimeSpan timeout) => Task.CompletedTask;

    public ActiveOperationScope BeginTrackedOperation(
        string operationName,
        string? targetFilePath = null,
        double warnAfterMs = 15000.0,
        [CallerFilePath] string callerFilePath = "",
        [CallerLineNumber] int callerLineNumber = 0) => ActiveOperationScope.Empty;

    public void InterceptException(
        Exception ex,
        [CallerMemberName] string callerMethod = "",
        string? filePath = null,
        bool wasRecovered = true,
        [CallerFilePath] string callerFilePath = "",
        [CallerLineNumber] int callerLineNumber = 0) { }

    public void InterceptException(
        Exception ex,
        string callerMethod,
        string? filePath,
        string recoveryAction,
        [CallerFilePath] string callerFilePath = "",
        [CallerLineNumber] int callerLineNumber = 0) { }

    public Task<AiSemanticMetadataAuditResult?> PerformSemanticMetadataAuditAsync(
        long bookId,
        string filePath,
        string? currentTitle,
        string? currentAuthor,
        int? currentYear,
        string? pageTextPreview,
        Action<string?, string?, int?>? applyCorrectionCallback = null,
        CancellationToken ct = default) => Task.FromResult<AiSemanticMetadataAuditResult?>(null);

    public void RecordIntegrityAudit(
        string auditType,
        string targetPath,
        bool isPassed,
        string details,
        string? metricsJson = null,
        [CallerMemberName] string callerMethod = "",
        [CallerFilePath] string callerFilePath = "",
        [CallerLineNumber] int callerLineNumber = 0) { }

    public void NotifyStepProgress(string fileName, string stepName, double durationMs) { }
    public void StartScanSession(int totalDiscovered) { }
    public void RecordFileTrace(FileScanTrace trace, string? author = null, string? title = null, int? year = null, bool hadGarbage = false) { }

    public void RecordAiInference(
        string filePath,
        double elapsedMs,
        bool isSuccess,
        string? error = null,
        string? author = null,
        string? title = null,
        int? year = null,
        string? publisher = null,
        string? isbn = null,
        string? promptPreview = null,
        string? outputPreview = null,
        string? modelName = null,
        string? taskType = null) { }

    public void RecordAppStartup(double durationMs, bool isFirstRun) { }
    public void RecordAnomaly(string anomalyType, string severity, string message, string? context = null, double? durationMs = null, string? stackTrace = null) { }
    public void RecordTesterAction(string actionName, string? targetInfo = null, double? durationMs = null) { }
    public void RecordMemorySnapshot(string? context = null) { }
    public void RecordMetadataCorrection(long bookId, string filePath, string? oldTitle, string? newTitle, string? oldAuthor, string? newAuthor, int? oldYear, int? newYear, string source) { }
    public void RecordMetadataCorrection(string filePath, string? oldVal, string? newVal, string source, string? reason = null, bool isRejectedGarbage = false) { }
    public Task<AiSessionTriageResult?> GenerateSessionAiTriageAsync(CancellationToken ct = default) => Task.FromResult<AiSessionTriageResult?>(null);
    public ScanSessionSummary EndScanSession() => new();
    public void Dispose() { }
}
#endif
