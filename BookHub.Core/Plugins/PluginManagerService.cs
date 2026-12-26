using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using BookHub.Core.Observability;
using BookHub.Core.Plugins.BuiltIn;
using BookHub.Core.Reliability;

namespace BookHub.Core.Plugins;

/// <summary>
/// Дескриптор зареєстрованого плагіна для відображення в UI (SettingsWindow -> вкладка Плагіни).
/// </summary>
public sealed class RegisteredPluginDescriptor : INotifyPropertyChanged
{
    private PluginRuntimeState _state = PluginRuntimeState.Active;
    private string? _lastError;

    public required PluginManifest Manifest { get; init; }
    public IBookHubPlugin? Instance { get; set; }
    public PluginLoadContext? LoadContext { get; set; }
    public WeakReference? UnloadTracker { get; set; }
    public Type? BuiltInPluginType { get; init; }

    public PluginRuntimeState State
    {
        get => _state;
        set
        {
            if (_state != value)
            {
                _state = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(StateDisplay));
                OnPropertyChanged(nameof(StateBadgeColor));
                OnPropertyChanged(nameof(IsActive));
                OnPropertyChanged(nameof(ToggleButtonText));
            }
        }
    }

    public string? LastError
    {
        get => _lastError;
        set
        {
            if (_lastError != value)
            {
                _lastError = value;
                OnPropertyChanged();
            }
        }
    }

    public bool IsActive => State == PluginRuntimeState.Active && Instance != null;

    public string CapabilitiesDisplay => Manifest.Capabilities.Count > 0
        ? string.Join(" • ", Manifest.Capabilities)
        : "General";

    public string OriginDisplay => Manifest.IsBuiltIn ? "Вбудований модуль" : "Зовнішній .dll (Isolated ALC)";

    public string StateDisplay => State switch
    {
        PluginRuntimeState.Active => "Активний",
        PluginRuntimeState.Disabled => "Вимкнено (Вивантажено)",
        PluginRuntimeState.Faulted => "Збій ізольовано",
        _ => "Не завантажено"
    };

    public string StateBadgeColor => State switch
    {
        PluginRuntimeState.Active => "#10B981",
        PluginRuntimeState.Disabled => "#64748B",
        PluginRuntimeState.Faulted => "#EF4444",
        _ => "#F59E0B"
    };

    public string ToggleButtonText => IsActive ? "⏸ Вивантажити" : "▶ Увімкнути";

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? propName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propName));
}

/// <summary>
/// Реалізація контексту хоста для плагінів.
/// </summary>
internal sealed class DefaultPluginHostContext : IPluginHostContext
{
    public string HostApiVersion => "1.0";
    public string PluginDataDirectory { get; }

    public DefaultPluginHostContext(string pluginDataDir)
    {
        PluginDataDirectory = pluginDataDir;
        Directory.CreateDirectory(pluginDataDir);
    }

    public void LogInfo(string pluginId, string message)
    {
        DevObservabilityEngine.Instance.RecordIntegrityAudit(
            "PluginInfo", pluginId, true, message, "OK");
    }

    public void LogWarning(string pluginId, string message)
    {
        DevObservabilityEngine.Instance.RecordIntegrityAudit(
            "PluginWarning", pluginId, true, message, "WARN");
    }

    public void LogError(string pluginId, string message, Exception? ex = null)
    {
        DevObservabilityEngine.Instance.RecordIntegrityAudit(
            "PluginError", pluginId, false, $"{message} ({ex?.Message})", "ERROR");
    }
}

/// <summary>
/// Менеджер плагінів ReaderHub із підтримкою:
/// - Валідації маніфесту plugin.json перед завантаженням;
/// - Ізольованого Collectible AssemblyLoadContext без блокування .dll на диску;
/// - Гарячого вивантаження (UnloadPluginAsync) та повторного увімкнення без перезапуску програми;
/// - Захисту головного процесу від необроблених винятків у плагінах.
/// </summary>
public sealed class PluginManagerService
{
    public static PluginManagerService Shared { get; } = new();

    private readonly ConcurrentDictionary<string, RegisteredPluginDescriptor> _plugins = new(StringComparer.OrdinalIgnoreCase);
    private readonly IPluginHostContext _hostContext;
    private bool _initialized;

    public string PluginsRootDirectory { get; }

    public PluginManagerService()
    {
        PluginsRootDirectory = Path.Combine(AppContext.BaseDirectory, "plugins");
        string dataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "BookHub",
            "PluginData");

        _hostContext = new DefaultPluginHostContext(dataDir);
    }

    public IReadOnlyList<RegisteredPluginDescriptor> GetAllPlugins()
    {
        EnsureInitialized();
        return _plugins.Values
            .OrderByDescending(p => p.Manifest.IsBuiltIn)
            .ThenBy(p => p.Manifest.Name)
            .ToList();
    }

    public IReadOnlyList<IMetadataSourcePlugin> GetActiveMetadataPlugins()
    {
        EnsureInitialized();
        return _plugins.Values
            .Where(p => p.IsActive && p.Instance is IMetadataSourcePlugin)
            .Select(p => (IMetadataSourcePlugin)p.Instance!)
            .ToList();
    }

    public IReadOnlyList<IExportPlugin> GetActiveExportPlugins()
    {
        EnsureInitialized();
        return _plugins.Values
            .Where(p => p.IsActive && p.Instance is IExportPlugin)
            .Select(p => (IExportPlugin)p.Instance!)
            .ToList();
    }

    public IReadOnlyList<IFormatConverterPlugin> GetActiveConverterPlugins()
    {
        EnsureInitialized();
        return _plugins.Values
            .Where(p => p.IsActive && p.Instance is IFormatConverterPlugin)
            .Select(p => (IFormatConverterPlugin)p.Instance!)
            .ToList();
    }

    public void EnsureInitialized()
    {
        if (_initialized) return;
        lock (_plugins)
        {
            if (_initialized) return;
            _initialized = true;

            try
            {
                Directory.CreateDirectory(PluginsRootDirectory);
                WriteSampleReadmeManifestIfEmpty();
            }
            catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Debug(logEx, "PluginManagerService fallback."); }

            // 1. Реєструємо вбудовані еталонні плагіни
            RegisterBuiltInPlugin(typeof(OpenLibraryGoogleBooksMetadataPlugin), ["MetadataSource"]);
            RegisterBuiltInPlugin(typeof(AnkiObsidianExportPlugin), ["Exporter"]);

            // 2. Скануємо зовнішні плагіни у папці plugins/*/plugin.json
            DiscoverExternalPlugins();
        }
    }

    private void RegisterBuiltInPlugin(Type pluginType, IEnumerable<string> capabilities)
    {
        try
        {
            if (Activator.CreateInstance(pluginType) is not IBookHubPlugin instance)
                return;

            instance.InitializeAsync(_hostContext).GetAwaiter().GetResult();

            var manifest = new PluginManifest
            {
                Id = instance.Id,
                Name = instance.Name,
                Version = instance.Version,
                ApiVersion = "1.0",
                Author = instance.Author,
                Description = instance.Description,
                EntryAssembly = "BookHub.Core.dll",
                EntryType = pluginType.FullName,
                Capabilities = capabilities.ToList(),
                IsBuiltIn = true,
                PluginDirectory = PluginsRootDirectory
            };

            _plugins[manifest.Id] = new RegisteredPluginDescriptor
            {
                Manifest = manifest,
                Instance = instance,
                BuiltInPluginType = pluginType,
                State = PluginRuntimeState.Active
            };
        }
        catch (Exception ex)
        {
            _hostContext.LogError(pluginType.Name, "Не вдалося зареєструвати вбудований плагін", ex);
        }
    }

    public int DiscoverExternalPlugins()
    {
        int discovered = 0;
        if (!Directory.Exists(PluginsRootDirectory))
            return 0;

        foreach (var dir in Directory.GetDirectories(PluginsRootDirectory))
        {
            string manifestPath = Path.Combine(dir, "plugin.json");
            if (!File.Exists(manifestPath))
                continue;

            try
            {
                string json = File.ReadAllText(manifestPath);
                var manifest = JsonSerializer.Deserialize<PluginManifest>(json, new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                    ReadCommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true
                });

                if (manifest == null || string.IsNullOrWhiteSpace(manifest.Id) || string.IsNullOrWhiteSpace(manifest.EntryAssembly))
                    continue;

                manifest.PluginDirectory = dir;
                manifest.IsBuiltIn = false;

                if (_plugins.ContainsKey(manifest.Id))
                    continue;

                var descriptor = new RegisteredPluginDescriptor
                {
                    Manifest = manifest,
                    State = PluginRuntimeState.Unloaded
                };

                _plugins[manifest.Id] = descriptor;
                if (LoadDescriptorInstance(descriptor))
                {
                    discovered++;
                }
            }
            catch (Exception ex)
            {
                _hostContext.LogError(Path.GetFileName(dir), "Помилка читання plugin.json", ex);
            }
        }

        return discovered;
    }

    public async Task<bool> TogglePluginAsync(string pluginId, CancellationToken ct = default)
    {
        EnsureInitialized();
        if (!_plugins.TryGetValue(pluginId, out var desc))
            return false;

        if (desc.IsActive)
        {
            return await UnloadPluginAsync(pluginId);
        }
        else
        {
            return await EnablePluginAsync(pluginId, ct);
        }
    }

    public async Task<bool> EnablePluginAsync(string pluginId, CancellationToken ct = default)
    {
        EnsureInitialized();
        if (!_plugins.TryGetValue(pluginId, out var desc))
            return false;

        if (desc.IsActive)
            return true;

        try
        {
            if (desc.Manifest.IsBuiltIn && desc.BuiltInPluginType != null)
            {
                if (Activator.CreateInstance(desc.BuiltInPluginType) is IBookHubPlugin builtInInstance)
                {
                    await builtInInstance.InitializeAsync(_hostContext, ct);
                    desc.Instance = builtInInstance;
                    desc.State = PluginRuntimeState.Active;
                    desc.LastError = null;
                    return true;
                }
            }
            else
            {
                return LoadDescriptorInstance(desc);
            }
        }
        catch (Exception ex)
        {
            desc.State = PluginRuntimeState.Faulted;
            desc.LastError = ex.Message;
            _hostContext.LogError(pluginId, "Не вдалося увімкнути плагін", ex);
        }

        return false;
    }

    public async Task<bool> UnloadPluginAsync(string pluginId)
    {
        EnsureInitialized();
        if (!_plugins.TryGetValue(pluginId, out var desc))
            return false;

        try
        {
            if (desc.Instance != null)
            {
                await desc.Instance.DisposeAsync();
                desc.Instance = null;
            }

            if (desc.LoadContext != null)
            {
                var weakRef = new WeakReference(desc.LoadContext, trackResurrection: true);
                desc.UnloadTracker = weakRef;
                desc.LoadContext.Unload();
                desc.LoadContext = null;

                for (int i = 0; i < 4 && weakRef.IsAlive; i++)
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                }
            }

            desc.State = PluginRuntimeState.Disabled;
            desc.LastError = null;
            _hostContext.LogInfo(pluginId, "Плагін безпечно вивантажено з пам'яті (Collectible ALC).");
            return true;
        }
        catch (Exception ex)
        {
            desc.State = PluginRuntimeState.Faulted;
            desc.LastError = ex.Message;
            return false;
        }
    }

    private bool LoadDescriptorInstance(RegisteredPluginDescriptor desc)
    {
        var manifest = desc.Manifest;
        if (string.IsNullOrWhiteSpace(manifest.PluginDirectory))
            return false;

        // Перевірка сумісності версії API
        if (!string.IsNullOrWhiteSpace(manifest.ApiVersion) &&
            !manifest.ApiVersion.StartsWith("1.", StringComparison.OrdinalIgnoreCase))
        {
            desc.State = PluginRuntimeState.Faulted;
            desc.LastError = $"Несумісна версія API плагіна: {manifest.ApiVersion} (очікується 1.x)";
            return false;
        }

        string dllPath = Path.Combine(manifest.PluginDirectory, manifest.EntryAssembly);
        if (!File.Exists(dllPath))
        {
            desc.State = PluginRuntimeState.Faulted;
            desc.LastError = $"Не знайдено точку входу: {manifest.EntryAssembly}";
            return false;
        }

        try
        {
            var alc = new PluginLoadContext(manifest.Id, dllPath);
            Assembly asm = alc.LoadPluginEntryAssembly(dllPath);

            Type? targetType = null;
            if (!string.IsNullOrWhiteSpace(manifest.EntryType))
            {
                targetType = asm.GetType(manifest.EntryType, throwOnError: false, ignoreCase: true);
            }

            targetType ??= asm.GetExportedTypes()
                .FirstOrDefault(t => !t.IsAbstract && !t.IsInterface && typeof(IBookHubPlugin).IsAssignableFrom(t));

            if (targetType == null)
            {
                alc.Unload();
                desc.State = PluginRuntimeState.Faulted;
                desc.LastError = "У збірці не знайдено публічного класу, що реалізує IBookHubPlugin.";
                return false;
            }

            var instance = (IBookHubPlugin?)Activator.CreateInstance(targetType);
            if (instance == null)
            {
                alc.Unload();
                desc.State = PluginRuntimeState.Faulted;
                desc.LastError = "Не вдалося створити екземпляр плагіна.";
                return false;
            }

            instance.InitializeAsync(_hostContext).GetAwaiter().GetResult();

            desc.LoadContext = alc;
            desc.UnloadTracker = new WeakReference(alc);
            desc.Instance = instance;
            desc.State = PluginRuntimeState.Active;
            desc.LastError = null;
            return true;
        }
        catch (Exception ex)
        {
            desc.State = PluginRuntimeState.Faulted;
            desc.LastError = ex.Message;
            _hostContext.LogError(manifest.Id, "Збій завантаження зовнішнього плагіна", ex);
            return false;
        }
    }

    private void WriteSampleReadmeManifestIfEmpty()
    {
        string readmePath = Path.Combine(PluginsRootDirectory, "README_PLUGINS.md");
        if (File.Exists(readmePath)) return;

        string content = """
            # Плагінна система ReaderHub (Collectible AssemblyLoadContext)

            Кожен зовнішній плагін розміщується в окремій підпапці `plugins/<plugin-id>/` і має містити файл `plugin.json`:

            ```json
            {
              "id": "company.plugin.custom-source",
              "name": "Мій плагін джерела метаданих",
              "version": "1.0.0",
              "apiVersion": "1.0",
              "author": "Author Name",
              "description": "Опис можливостей плагіна",
              "entryAssembly": "MyCustomPlugin.dll",
              "capabilities": [ "MetadataSource", "Exporter", "FormatConverter" ]
            }
            ```

            Усі `.dll` завантажуються через потік у пам'яті (`LoadFromStream`) у вивантажуваному контексті `AssemblyLoadContext(isCollectible: true)`,
            тому файли на диску не блокуються Windows і можуть оновлюватися або вимикатися на льоту без перезапуску `ReaderHub.exe`.
            """;

        File.WriteAllText(readmePath, content);
    }
}
