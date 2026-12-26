using System.Collections.Generic;

namespace BookHub.Core.Ai;

public class AiBookMetadataResult
{
    public string? Title { get; set; }
    public string? Author { get; set; }
    public int? Year { get; set; }
    public string? Publisher { get; set; }
    public string? Isbn { get; set; }
    public string? Series { get; set; }
    public string? Language { get; set; }
    public string? Description { get; set; }
    public List<string> Tags { get; set; } = new();
    public float Confidence { get; set; }
}

public class AiEngineStatus
{
    public bool IsModelPresent { get; set; }
    public bool IsModelLoaded { get; set; }
    public string? ModelPath { get; set; }
    public string? ModelFileName { get; set; }
    public long ModelSizeBytes { get; set; }
    public string? BackendInfo { get; set; }
}

public class AiCodeAutopsyResult
{
    public string RootCauseHypothesis { get; set; } = string.Empty;
    public string ProposedCodeFix { get; set; } = string.Empty;
    public string Severity { get; set; } = "MEDIUM";
    public string? MatchedIssueCode { get; set; }
}

public class AiSemanticMetadataAuditResult
{
    public bool HasAnomaly { get; set; }
    public string AnomalyType { get; set; } = "NONE";
    public string? SuggestedTitle { get; set; }
    public string? SuggestedAuthor { get; set; }
    public int? SuggestedYear { get; set; }
    public float Confidence { get; set; }
    public string Reasoning { get; set; } = string.Empty;
}

public class AiResourceLeakDiagnosisResult
{
    public string SuspectedSourceClass { get; set; } = string.Empty;
    public string LeakDiagnosis { get; set; } = string.Empty;
    public string RecommendedDisposalFix { get; set; } = string.Empty;
}

public class AiSessionTriageResult
{
    public string ExecutiveSummary { get; set; } = string.Empty;
    public string TopBottleneckAnalysis { get; set; } = string.Empty;
    public string RecommendedNextFixes { get; set; } = string.Empty;
}

/// <summary>
/// Результат точкового арбітражу онлайн-кандидатів метаданих через Qwen2.5-Coder-1.5B.
/// </summary>
public class AiOnlineMetadataDisambiguationResult
{
    public int BestCandidateIndex { get; set; } = -1;
    public double Confidence { get; set; }
    public string MatchReason { get; set; } = string.Empty;
}

/// <summary>
/// Результат точкового розпізнавання патернів колонтитулів на межах сторінок через Qwen2.5-Coder-1.5B.
/// </summary>
public class AiHeaderFooterFilterResult
{
    public List<int> HeaderFooterIndices { get; set; } = new();
}

/// <summary>
/// Елемент відновленої ієрархії заголовків (H1/H2/H3 або P).
/// </summary>
public class AiHeadingLevelItem
{
    public int Index { get; set; }
    public int Level { get; set; } // 1 = H1, 2 = H2, 3 = H3, 0 = Paragraph
}

