using System;
using System.Collections.Generic;

namespace BookHub.Core.Observability;

public enum FileScanStep
{
    SignatureValidation,
    HashComputation,
    MetadataExtraction,
    CoverRendering,
    FtsExtraction,
    DatabaseUpsert,
    AiEnrichment
}

public class FileScanTrace
{
    public string FilePath { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string Extension { get; set; } = string.Empty;
    public long FileSizeBytes { get; set; }
    public int PageCount { get; set; }
    public Dictionary<string, double> StepDurationsMs { get; set; } = new();
    public double TotalDurationMs { get; set; }
    public bool IsSlow { get; set; }
    public string? DominantBottleneckStep { get; set; }
    public double DominantBottleneckMs { get; set; }
    public bool IsSuccess { get; set; } = true;
    public string? FailedStep { get; set; }
    public string? ErrorMessage { get; set; }
    public bool HadMojibake { get; set; }
    public bool WasAutoRepaired { get; set; }
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
}
