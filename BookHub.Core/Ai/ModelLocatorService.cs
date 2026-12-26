using System;
using System.IO;
using System.Linq;

namespace BookHub.Core.Ai;

public interface IModelLocatorService
{
    string? LocateModel(string? configuredPath = null);
    bool IsModelAvailable(string? configuredPath = null);
    string GetRecommendedSharedPath();
}

public class ModelLocatorService : IModelLocatorService
{
    public const string DefaultPrimaryModelFileName = "qwen2.5-coder-1.5b-instruct-q4_k_m.gguf";

    private static readonly string[] PreferredModelNames =
    [
        DefaultPrimaryModelFileName,
        "qwen2.5-coder-1.5b-instruct.gguf",
        "qwen2.5-coder-1.5b.gguf"
    ];

    public string? LocateModel(string? configuredPath = null)
    {
        // 1. Configured custom path
        if (!string.IsNullOrWhiteSpace(configuredPath) && File.Exists(configuredPath))
        {
            return Path.GetFullPath(configuredPath);
        }

        // 2. Application BaseDirectory
        var appBase = AppDomain.CurrentDomain.BaseDirectory;
        var appCandidate = FindInDirectory(Path.Combine(appBase, "model"))
            ?? FindInDirectory(Path.Combine(appBase, "models"))
            ?? FindInDirectory(appBase);

        if (appCandidate != null)
        {
            return appCandidate;
        }

        // 3. Development Tree Root (walk up to 5 parent directories to find /model or /models)
        var currentDir = new DirectoryInfo(appBase);
        for (int i = 0; i < 5 && currentDir != null; i++)
        {
            var devModel = Path.Combine(currentDir.FullName, "model");
            var devModels = Path.Combine(currentDir.FullName, "models");

            var candidate = FindInDirectory(devModel) ?? FindInDirectory(devModels);
            if (candidate != null)
            {
                return candidate;
            }

            currentDir = currentDir.Parent;
        }

        // 4. Shared User Data folder (%LOCALAPPDATA%\BookHub\models)
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            var sharedCandidate = FindInDirectory(Path.Combine(localAppData, "BookHub", "model"))
                ?? FindInDirectory(Path.Combine(localAppData, "BookHub", "models"));

            if (sharedCandidate != null)
            {
                return sharedCandidate;
            }
        }

        return null;
    }

    public bool IsModelAvailable(string? configuredPath = null)
    {
        return !string.IsNullOrWhiteSpace(LocateModel(configuredPath));
    }

    public string GetRecommendedSharedPath()
    {
        var appBase = AppDomain.CurrentDomain.BaseDirectory;
        return Path.Combine(appBase, "model", DefaultPrimaryModelFileName);
    }

    private static string? FindInDirectory(string dirPath)
    {
        try
        {
            if (!Directory.Exists(dirPath))
                return null;

            // First check preferred models in exact priority order
            foreach (var prefName in PreferredModelNames)
            {
                var filePath = Path.Combine(dirPath, prefName);
                if (File.Exists(filePath))
                    return Path.GetFullPath(filePath);
            }

            // Fallback: any .gguf file in the directory
            var ggufFiles = Directory.GetFiles(dirPath, "*.gguf");
            return ggufFiles.FirstOrDefault() != null ? Path.GetFullPath(ggufFiles[0]) : null;
        }
        catch (Exception logEx)
        {
            BookHub.Core.Reliability.AppLogger.Debug(logEx, "ModelLocatorService.cs catch fallback.");
            return null;
        }
    }
}
