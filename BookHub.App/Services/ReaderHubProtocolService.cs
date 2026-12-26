using Microsoft.Win32;
using System;
using System.Diagnostics;
using System.IO;

namespace BookHub.App.Services;

/// <summary>
/// Registers and handles the readerhub:// custom protocol in Windows.
/// Enables deep linking from external tools (Obsidian, Logseq, Markdown notes, browser)
/// directly to a specific book and page: readerhub://open?hash={hash}&page={page}
/// </summary>
public static class ReaderHubProtocolService
{
    private const string UriScheme = "readerhub";
    private const string FriendlyName = "URL:ReaderHub Protocol";

    public static void EnsureProtocolRegistered()
    {
        try
        {
            string exePath = Process.GetCurrentProcess().MainModule?.FileName 
                             ?? Environment.ProcessPath 
                             ?? string.Empty;

            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
                return;

            using var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{UriScheme}");
            if (key != null)
            {
                key.SetValue(string.Empty, FriendlyName);
                key.SetValue("URL Protocol", string.Empty);

                using var defaultIcon = key.CreateSubKey("DefaultIcon");
                defaultIcon?.SetValue(string.Empty, $"{exePath},0");

                using var commandKey = key.CreateSubKey(@"shell\open\command");
                commandKey?.SetValue(string.Empty, $"\"{exePath}\" \"%1\"");
            }
        }
        catch (Exception ex)
        {
            BookHub.Core.Reliability.AppLogger.Warn(ex, "Failed to register readerhub:// protocol handler.");
        }
    }

    public static (string? Hash, long? Id, int? Page) ParseUri(string uriString)
    {
        if (string.IsNullOrWhiteSpace(uriString) || !uriString.StartsWith("readerhub://", StringComparison.OrdinalIgnoreCase))
            return (null, null, null);

        try
        {
            var uri = new Uri(uriString);
            string query = uri.Query.TrimStart('?');
            var parts = query.Split('&', StringSplitOptions.RemoveEmptyEntries);

            string? hash = null;
            long? id = null;
            int? page = null;

            foreach (var part in parts)
            {
                var kv = part.Split('=', 2);
                if (kv.Length == 2)
                {
                    string key = kv[0].Trim().ToLowerInvariant();
                    string val = Uri.UnescapeDataString(kv[1].Trim());

                    if (key == "hash") hash = val;
                    else if (key == "id" && long.TryParse(val, out var parsedId)) id = parsedId;
                    else if (key == "page" && int.TryParse(val, out var parsedPage)) page = parsedPage;
                }
            }

            return (hash, id, page);
        }
        catch (Exception ex)
        {
            BookHub.Core.Reliability.AppLogger.Warn(ex, "Failed to parse readerhub:// protocol URI.");
            return (null, null, null);
        }
    }
}
