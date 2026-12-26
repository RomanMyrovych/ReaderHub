using System;
using System.Collections.Generic;

namespace BookHub.Core.Observability;

public class ScanSessionSummary
{
    public DateTime StartTime { get; set; }
    public DateTime EndTime { get; set; }
    public TimeSpan TotalTime { get; set; }
    public int TotalFilesDiscovered { get; set; }
    public int TotalFilesProcessed { get; set; }
    public int SlowFilesCount { get; set; }
    public double AverageMsPerFile { get; set; }
    public double ThroughputFilesPerSec { get; set; }
    public Dictionary<string, double> FormatTotalTimeMs { get; set; } = new();
    public Dictionary<string, int> FormatCounts { get; set; } = new();
    public Dictionary<string, double> StepTotalTimeMs { get; set; } = new();
    public List<FileScanTrace> TopSlowestFiles { get; set; } = new();
}
