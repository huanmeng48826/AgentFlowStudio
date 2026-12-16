using System.Text;
using System.Text.Json;
using AgentFlowStudio.Core.Models;

namespace AgentFlowStudio.Core.Services;

public static class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static string GetDefaultSettingsPath(string? baseDirectory = null)
    {
        var dir = string.IsNullOrWhiteSpace(baseDirectory) ? AppContext.BaseDirectory : baseDirectory;
        return Path.Combine(dir, "agentflow.settings.json");
    }

    public static AppSettings Load(string? path = null)
    {
        var filePath = string.IsNullOrWhiteSpace(path) ? GetDefaultSettingsPath() : path;
        if (!File.Exists(filePath))
        {
            return new AppSettings();
        }

        try
        {
            var json = File.ReadAllText(filePath, Encoding.UTF8);
            return JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
    }

    public static void Save(AppSettings settings, string? path = null)
    {
        var filePath = string.IsNullOrWhiteSpace(path) ? GetDefaultSettingsPath() : path;
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(filePath, json, new UTF8Encoding(false));
    }
}
