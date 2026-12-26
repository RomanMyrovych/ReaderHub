using System;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;

namespace BookHub.Core.Plugins;

/// <summary>
/// Ізольований, вивантажуваний контекст завантаження збірок для плагінів ReaderHub.
/// Завантажує .dll через потік у пам'яті (LoadFromStream), щоб Windows ніколи не блокувала файли у папці plugins/,
/// а також підтримує повне вивантаження з пам'яті (isCollectible: true).
/// </summary>
public sealed class PluginLoadContext : AssemblyLoadContext
{
    private readonly string _pluginDirectory;
    private readonly AssemblyDependencyResolver _resolver;

    public PluginLoadContext(string pluginId, string entryAssemblyPath)
        : base(name: $"ReaderHubPlugin_{pluginId}_{Guid.NewGuid():N}", isCollectible: true)
    {
        _pluginDirectory = Path.GetDirectoryName(entryAssemblyPath) ?? AppContext.BaseDirectory;
        _resolver = new AssemblyDependencyResolver(entryAssemblyPath);
    }

    public Assembly LoadPluginEntryAssembly(string entryAssemblyPath)
    {
        return LoadAssemblyNonLocking(entryAssemblyPath);
    }

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        // Спільні контракти BookHub.Core завжди резолвляться з дефолтного контексту хоста,
        // щоб типи інтерфейсів IBookHubPlugin / IMetadataSourcePlugin збігалися за ідентичністю!
        if (string.Equals(assemblyName.Name, "BookHub.Core", StringComparison.OrdinalIgnoreCase) ||
            assemblyName.Name?.StartsWith("System.", StringComparison.OrdinalIgnoreCase) == true ||
            assemblyName.Name?.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase) == true ||
            string.Equals(assemblyName.Name, "netstandard", StringComparison.OrdinalIgnoreCase))
        {
            return null; // Делегуємо у AssemblyLoadContext.Default
        }

        string? resolvedPath = _resolver.ResolveAssemblyToPath(assemblyName);
        if (!string.IsNullOrWhiteSpace(resolvedPath) && File.Exists(resolvedPath))
        {
            return LoadAssemblyNonLocking(resolvedPath);
        }

        string fallbackCandidate = Path.Combine(_pluginDirectory, $"{assemblyName.Name}.dll");
        if (File.Exists(fallbackCandidate))
        {
            return LoadAssemblyNonLocking(fallbackCandidate);
        }

        return null;
    }

    protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
    {
        string? libraryPath = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
        if (!string.IsNullOrWhiteSpace(libraryPath) && File.Exists(libraryPath))
        {
            return LoadUnmanagedDllFromPath(libraryPath);
        }

        return IntPtr.Zero;
    }

    private Assembly LoadAssemblyNonLocking(string assemblyPath)
    {
        byte[] dllBytes = File.ReadAllBytes(assemblyPath);
        using var dllStream = new MemoryStream(dllBytes, writable: false);

        string pdbPath = Path.ChangeExtension(assemblyPath, ".pdb");
        if (File.Exists(pdbPath))
        {
            try
            {
                byte[] pdbBytes = File.ReadAllBytes(pdbPath);
                using var pdbStream = new MemoryStream(pdbBytes, writable: false);
                return LoadFromStream(dllStream, pdbStream);
            }
            catch (Exception logEx)
            {
                BookHub.Core.Reliability.AppLogger.Debug(logEx, "PluginLoadContext.cs catch fallback.");
                dllStream.Position = 0;
            }
        }

        return LoadFromStream(dllStream);
    }
}
