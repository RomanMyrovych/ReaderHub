using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace BookHub.Core.Observability;

public sealed class PipelineStepProfiler
{
    private readonly string _filePath;
    private readonly long _fileSize;
    private readonly Dictionary<string, double> _stepTimes = new();
    private readonly long _fileStartTimestamp;
    private long _currentStepStartTimestamp;
    private string? _currentStepName;
    private int _pageCount;
    private bool _isSuccess = true;
    private string? _failedStep;
    private string? _errorMessage;
    private bool _hadMojibake;
    private bool _wasAutoRepaired;

    public string? CurrentStepName => _currentStepName;

    public PipelineStepProfiler(string filePath, long fileSize)
    {
        _filePath = filePath;
        _fileSize = fileSize;
        _fileStartTimestamp = Stopwatch.GetTimestamp();
    }

    public void StartStep(string stepName)
    {
        if (_currentStepName != null)
        {
            StopStep();
        }
        _currentStepName = stepName;
        _currentStepStartTimestamp = Stopwatch.GetTimestamp();
    }

    public void StartStep(FileScanStep step) => StartStep(step.ToString());

    public void StopStep()
    {
        if (_currentStepName == null) return;
        var elapsed = Stopwatch.GetElapsedTime(_currentStepStartTimestamp).TotalMilliseconds;
        _stepTimes[_currentStepName] = elapsed;
        _currentStepName = null;
    }

    public void SetPageCount(int pageCount)
    {
        _pageCount = pageCount;
    }

    public void SetRepairFlags(bool hadMojibake, bool wasAutoRepaired)
    {
        _hadMojibake = hadMojibake;
        _wasAutoRepaired = wasAutoRepaired;
    }

    public void MarkFailed(Exception ex, string? explicitStep = null)
    {
        _isSuccess = false;
        _failedStep = explicitStep ?? _currentStepName ?? "PipelineGeneral";
        _errorMessage = ex.Message;
    }

    public FileScanTrace Complete(double slowThresholdMs = 1000.0)
    {
        if (_currentStepName != null)
        {
            StopStep();
        }

        double totalMs = Stopwatch.GetElapsedTime(_fileStartTimestamp).TotalMilliseconds;
        string? dominantStep = null;
        double maxStepMs = 0;

        foreach (var kv in _stepTimes)
        {
            if (kv.Value > maxStepMs)
            {
                maxStepMs = kv.Value;
                dominantStep = kv.Key;
            }
        }

        bool isSlow = totalMs >= slowThresholdMs || maxStepMs >= (slowThresholdMs * 0.6);

        return new FileScanTrace
        {
            FilePath = _filePath,
            FileName = Path.GetFileName(_filePath),
            Extension = Path.GetExtension(_filePath).ToLowerInvariant(),
            FileSizeBytes = _fileSize,
            PageCount = _pageCount,
            StepDurationsMs = new Dictionary<string, double>(_stepTimes),
            TotalDurationMs = Math.Round(totalMs, 2),
            IsSlow = isSlow,
            DominantBottleneckStep = isSlow ? dominantStep : null,
            DominantBottleneckMs = isSlow ? Math.Round(maxStepMs, 2) : 0,
            IsSuccess = _isSuccess,
            FailedStep = _failedStep,
            ErrorMessage = _errorMessage,
            HadMojibake = _hadMojibake,
            WasAutoRepaired = _wasAutoRepaired,
            Timestamp = DateTime.UtcNow
        };
    }
}
