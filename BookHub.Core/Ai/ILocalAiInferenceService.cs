using System;
using System.Threading;
using System.Threading.Tasks;
using BookHub.Core.Reliability;

namespace BookHub.Core.Ai;

public interface ILocalAiInferenceService : IDisposable
{
    AiEngineStatus GetStatus(string? configuredModelPath = null);

    Task<OperationResult<string>> GenerateTextAsync(
        string prompt,
        string? systemPrompt = null,
        int maxTokens = 512,
        float temperature = 0.2f,
        CancellationToken ct = default,
        string taskType = "General");

    Task<OperationResult<AiBookMetadataResult>> ExtractBookMetadataAsync(
        string rawContext,
        string? fileName = null,
        CancellationToken ct = default);

    Task<OperationResult<string>> CleanOcrTextAsync(
        string rawOcrText,
        CancellationToken ct = default);

    Task<OperationResult<string>> RepairXmlSnippetAsync(
        string brokenXmlSnippet,
        string? errorMessage = null,
        CancellationToken ct = default);

    Task<OperationResult<string>> RestoreTextToMarkdownAsync(
        string rawScrapedText,
        CancellationToken ct = default);

    Task<OperationResult<AiCodeAutopsyResult>> AnalyzeExceptionOrHangAutopsyAsync(
        string triggerType,
        string callerMethod,
        string? callerFilePath,
        int callerLineNumber,
        string exceptionOrHangSummary,
        string? stackTrace,
        string? sourceCodeSnippet,
        string? knownIssuesContext = null,
        CancellationToken ct = default);

    Task<OperationResult<AiSemanticMetadataAuditResult>> AuditMetadataSemanticsAsync(
        string fileName,
        string? currentTitle,
        string? currentAuthor,
        int? currentYear,
        string? pageTextPreview,
        CancellationToken ct = default);

    Task<OperationResult<AiResourceLeakDiagnosisResult>> DiagnoseResourceLeakAsync(
        string operationName,
        string? targetFilePath,
        double deltaWorkingSetMb,
        double deltaLohMb,
        int deltaGdiObjects,
        int deltaUserObjects,
        string? sourceCodeSnippet,
        CancellationToken ct = default);

    Task<OperationResult<AiSessionTriageResult>> GenerateSessionTriageSummaryAsync(
        string telemetrySummaryText,
        CancellationToken ct = default);

    Task<OperationResult<AiOnlineMetadataDisambiguationResult>> DisambiguateOnlineMetadataAsync(
        string fileName,
        string? frontmatterExcerpt,
        System.Collections.Generic.IReadOnlyList<BookHub.Core.Plugins.OnlineMetadataCandidate> candidates,
        CancellationToken ct = default);

    Task<OperationResult<AiHeaderFooterFilterResult>> DetectHeaderFooterPatternsAsync(
        System.Collections.Generic.IReadOnlyList<string> boundaryLines,
        CancellationToken ct = default);

    Task<OperationResult<System.Collections.Generic.List<AiHeadingLevelItem>>> ReconstructHeadingHierarchyAsync(
        System.Collections.Generic.IReadOnlyList<string> candidateLines,
        CancellationToken ct = default);

    Task<OperationResult<System.Collections.Generic.List<string>>> ExpandQueryWithAiAsync(
        string userQuery,
        CancellationToken ct = default);

    Task<OperationResult<System.Collections.Generic.Dictionary<int, double>>> RerankSnippetsWithAiAsync(
        string userQuery,
        System.Collections.Generic.IReadOnlyList<string> numberedSnippets,
        CancellationToken ct = default);

    Task<OperationResult<string>> SynthesizeRagAnswerWithAiAsync(
        string userQuery,
        System.Collections.Generic.IReadOnlyList<(string BookTitle, int PageNumber, string SnippetText)> topSources,
        CancellationToken ct = default);

    void UnloadModel();
}
