#if DEV_OBSERVABILITY
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace BookHub.Core.Observability;

/// <summary>
/// Extracts real C# source code windows (±N lines) from local developer workspace (.cs files)
/// around an exception, watchdog hang, or resource leak site so Qwen2.5-Coder-1.5B can perform
/// code-aware Root Cause Analysis (RCA) and propose concrete C# patches.
/// </summary>
public static class SourceCodeContextExtractor
{
    private static readonly Regex StackFrameFileLineRegex = new(
        @"(?:in|в)\s+(?<file>[A-Za-z]:\\[^:\r\n]+\.cs):(?:line|строка)\s+(?<line>\d+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static (string? FilePath, int LineNumber, string? CodeSnippet) ExtractContext(
        string? callerFilePath,
        int callerLineNumber,
        string? stackTrace = null,
        int radiusLines = 16)
    {
        string? resolvedPath = ResolveSourceFilePath(callerFilePath);
        int targetLine = callerLineNumber;

        // If caller file path wasn't provided or doesn't exist, inspect StackTrace frames
        if ((string.IsNullOrWhiteSpace(resolvedPath) || targetLine <= 0) && !string.IsNullOrWhiteSpace(stackTrace))
        {
            var matches = StackFrameFileLineRegex.Matches(stackTrace);
            foreach (Match m in matches)
            {
                string candidateFile = m.Groups["file"].Value.Trim();
                if (int.TryParse(m.Groups["line"].Value, out int parsedLine))
                {
                    string? candidateResolved = ResolveSourceFilePath(candidateFile);
                    if (!string.IsNullOrWhiteSpace(candidateResolved))
                    {
                        resolvedPath = candidateResolved;
                        targetLine = parsedLine;
                        break;
                    }
                }
            }
        }

        if (string.IsNullOrWhiteSpace(resolvedPath) || !File.Exists(resolvedPath) || targetLine <= 0)
        {
            return (callerFilePath, callerLineNumber, null);
        }

        try
        {
            string[] allLines = File.ReadAllLines(resolvedPath, Encoding.UTF8);
            if (allLines.Length == 0)
                return (resolvedPath, targetLine, null);

            int zeroBasedTarget = Math.Clamp(targetLine - 1, 0, allLines.Length - 1);
            int startIdx = Math.Max(0, zeroBasedTarget - radiusLines);
            int endIdx = Math.Min(allLines.Length - 1, zeroBasedTarget + radiusLines);

            var sb = new StringBuilder();
            sb.AppendLine($"// File: {resolvedPath} (Line {targetLine})");
            for (int i = startIdx; i <= endIdx; i++)
            {
                int currentLineNo = i + 1;
                string marker = currentLineNo == targetLine ? ">>> " : "    ";
                sb.AppendLine($"{marker}{currentLineNo,4}: {allLines[i]}");
            }

            return (resolvedPath, targetLine, sb.ToString().TrimEnd());
        }
        catch
        {
            return (resolvedPath, targetLine, null);
        }
    }

    public static string? ResolveSourceFilePath(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            return null;

        try
        {
            if (File.Exists(rawPath))
                return Path.GetFullPath(rawPath);

            // Attempt to resolve relative to workspace root (walking up from BaseDirectory)
            string fileName = Path.GetFileName(rawPath);
            var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            for (int i = 0; i < 5 && dir != null; i++)
            {
                if (File.Exists(Path.Combine(dir.FullName, "BookHub.sln")))
                {
                    var found = Directory.EnumerateFiles(dir.FullName, fileName, SearchOption.AllDirectories)
                        .FirstOrDefault(f => !f.Contains("\\obj\\", StringComparison.OrdinalIgnoreCase) &&
                                             !f.Contains("\\bin\\", StringComparison.OrdinalIgnoreCase));
                    if (found != null)
                        return found;
                }
                dir = dir.Parent;
            }
        }
        catch
        {
            // Ignore path resolution errors
        }

        return null;
    }
}
#endif
