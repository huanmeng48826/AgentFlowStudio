using System.Text.Json.Serialization;

namespace AgentFlowStudio.Core.Models;

public sealed class SessionPermissionSettings
{
    public SessionPermissionPreset Preset { get; set; } = SessionPermissionPreset.DevAndTest;
    public bool AllowFileRead { get; set; } = true;
    public bool AllowFileWrite { get; set; } = true;
    public bool AllowShellExecute { get; set; } = true;
    public bool AllowNetworkAccess { get; set; } = true;
    public bool AutoApproveActions { get; set; } = true;
    public bool RestrictToProjectFolder { get; set; } = true;

    public static SessionPermissionSettings FromPreset(SessionPermissionPreset preset) => preset switch
    {
        SessionPermissionPreset.ReadOnly => new SessionPermissionSettings
        {
            Preset = SessionPermissionPreset.ReadOnly,
            AllowFileRead = true,
            AllowFileWrite = false,
            AllowShellExecute = false,
            AllowNetworkAccess = true,
            AutoApproveActions = false,
            RestrictToProjectFolder = true
        },
        SessionPermissionPreset.WorkspaceWrite => new SessionPermissionSettings
        {
            Preset = SessionPermissionPreset.WorkspaceWrite,
            AllowFileRead = true,
            AllowFileWrite = true,
            AllowShellExecute = false,
            AllowNetworkAccess = true,
            AutoApproveActions = true,
            RestrictToProjectFolder = true
        },
        SessionPermissionPreset.FullAuto => new SessionPermissionSettings
        {
            Preset = SessionPermissionPreset.FullAuto,
            AllowFileRead = true,
            AllowFileWrite = true,
            AllowShellExecute = true,
            AllowNetworkAccess = true,
            AutoApproveActions = true,
            RestrictToProjectFolder = false
        },
        _ => new SessionPermissionSettings
        {
            Preset = SessionPermissionPreset.DevAndTest,
            AllowFileRead = true,
            AllowFileWrite = true,
            AllowShellExecute = true,
            AllowNetworkAccess = true,
            AutoApproveActions = true,
            RestrictToProjectFolder = true
        }
    };

    public SessionPermissionSettings Clone() => new()
    {
        Preset = Preset,
        AllowFileRead = AllowFileRead,
        AllowFileWrite = AllowFileWrite,
        AllowShellExecute = AllowShellExecute,
        AllowNetworkAccess = AllowNetworkAccess,
        AutoApproveActions = AutoApproveActions,
        RestrictToProjectFolder = RestrictToProjectFolder
    };

    public string ToDisplaySummary()
    {
        var tags = new List<string>();
        if (AllowFileRead) tags.Add("读文件");
        if (AllowFileWrite) tags.Add("写文件");
        if (AllowShellExecute) tags.Add("执行命令");
        if (AllowNetworkAccess) tags.Add("联网调研");
        if (AutoApproveActions) tags.Add("自动审批");
        if (RestrictToProjectFolder) tags.Add("限定项目目录");
        return tags.Count == 0 ? "无权限" : string.Join(" / ", tags);
    }

    public string PresetDisplayName() => Preset switch
    {
        SessionPermissionPreset.ReadOnly => "只读规划",
        SessionPermissionPreset.WorkspaceWrite => "工作区读写",
        SessionPermissionPreset.DevAndTest => "开发与测试",
        SessionPermissionPreset.FullAuto => "完全自主",
        SessionPermissionPreset.Custom => "自定义权限",
        _ => "开发与测试"
    };
}

public sealed class GlobalApiSettings
{
    public ApiProvider Provider { get; set; } = ApiProvider.OpenAiCompatible;
    public string BaseUrl { get; set; } = "https://api.openai.com/v1";
    public string ApiKey { get; set; } = string.Empty;
    public string Model { get; set; } = "gpt-4o";
    public double Temperature { get; set; } = 0.2;
    public int TimeoutSeconds { get; set; } = 3600;
}

public sealed class StepAgentConfig
{
    public const int DefaultTimeoutSeconds = 7200;
    public const int MaxTimeoutSeconds = 86400;

    public string Path { get; set; } = string.Empty;
    public AgentMode Mode { get; set; } = AgentMode.AutoDetect;
    public string ArgumentsTemplate { get; set; } = string.Empty;
    public bool PassPromptViaStdin { get; set; } = false;
    public int TimeoutSeconds { get; set; } = DefaultTimeoutSeconds;
    public bool AutoOpenNewSession { get; set; } = true;
    public bool CloseSessionWindowOnExit { get; set; } = true;
    public bool GuiAutoPasteAndSend { get; set; } = true;
    public string GuiNewSessionShortcut { get; set; } = "自动";
    public bool UseCustomPermissions { get; set; } = false;
    public SessionPermissionSettings Permissions { get; set; } = SessionPermissionSettings.FromPreset(SessionPermissionPreset.DevAndTest);
    public Dictionary<string, string> ExtraEnvironment { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public TimeSpan ResolveTimeout(int fallbackSeconds = DefaultTimeoutSeconds)
    {
        if (TimeoutSeconds == 0)
        {
            return Timeout.InfiniteTimeSpan;
        }

        var effective = TimeoutSeconds < 0 ? fallbackSeconds : TimeoutSeconds;
        if (effective <= 0)
        {
            return Timeout.InfiniteTimeSpan;
        }

        return TimeSpan.FromSeconds(Math.Clamp(effective, 10, MaxTimeoutSeconds));
    }

    public static string FormatTimeoutDisplay(int timeoutSeconds)
    {
        if (timeoutSeconds == 0)
        {
            return "不限时";
        }

        var effective = timeoutSeconds < 0 ? DefaultTimeoutSeconds : Math.Clamp(timeoutSeconds, 10, MaxTimeoutSeconds);
        if (effective >= 3600 && effective % 3600 == 0)
        {
            return $"{effective / 3600} 小时（{effective / 60} 分钟）";
        }

        if (effective >= 60 && effective % 60 == 0)
        {
            return $"{effective / 60} 分钟";
        }

        return $"{effective} 秒";
    }

    private static readonly HashSet<string> ConfigExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".json", ".md", ".txt", ".prompt", ".yaml", ".yml"
    };

    public AgentMode ResolveEffectiveMode()
    {
        if (Mode != AgentMode.AutoDetect)
        {
            return Mode;
        }

        if (string.IsNullOrWhiteSpace(Path))
        {
            return AgentMode.CliExecutable;
        }

        var trimmed = Path.Trim();
        var ext = System.IO.Path.GetExtension(trimmed);
        if (ConfigExtensions.Contains(ext))
        {
            return AgentMode.ConfigFile;
        }

        if (Services.ExecutableInspector.IsDesktopGuiApp(trimmed))
        {
            return AgentMode.DesktopGuiApp;
        }

        return AgentMode.CliExecutable;
    }

    public SessionPermissionSettings ResolveEffectivePermissions(SessionPermissionSettings? defaultPermissions)
    {
        if (UseCustomPermissions)
        {
            return Permissions ?? SessionPermissionSettings.FromPreset(SessionPermissionPreset.DevAndTest);
        }

        return defaultPermissions ?? Permissions ?? SessionPermissionSettings.FromPreset(SessionPermissionPreset.DevAndTest);
    }

    public static (string ArgsTemplate, bool UseStdin, string PresetLabel) SuggestCliPreset(
        string agentPath,
        SessionPermissionSettings? permissions = null)
    {
        var adapter = Services.AgentAdapterRegistry.ResolveCliAdapter(agentPath, permissions);
        return (adapter.ArgumentsTemplate, adapter.UseStdin, adapter.DisplayName);
    }

    public static string BuildClaudePermissionFlags(SessionPermissionSettings perm)
    {
        if (perm.AutoApproveActions && perm.AllowFileWrite && perm.AllowShellExecute)
        {
            return "--dangerously-skip-permissions";
        }

        if (!perm.AllowFileWrite && !perm.AllowShellExecute)
        {
            return "--permission-mode plan";
        }

        if (perm.AllowFileWrite && !perm.AllowShellExecute)
        {
            return "--permission-mode acceptEdits";
        }

        return "--permission-mode default";
    }

    public static string BuildCodexPermissionFlags(SessionPermissionSettings perm)
    {
        var sandbox = (!perm.AllowFileWrite && !perm.AllowShellExecute)
            ? "--sandbox read-only"
            : perm.RestrictToProjectFolder
                ? "--sandbox workspace-write"
                : "--sandbox danger-full-access";

        var approval = perm.AutoApproveActions ? "--ask-for-approval never" : "--ask-for-approval on-request";
        return $"{sandbox} {approval}";
    }

    public static string BuildGeminiPermissionFlags(SessionPermissionSettings perm)
    {
        if (perm.AutoApproveActions && perm.AllowFileWrite)
        {
            return "--yolo";
        }

        return string.Empty;
    }
}

public sealed class AgentProfileJson
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("provider")]
    public string? Provider { get; set; }

    [JsonPropertyName("baseUrl")]
    public string? BaseUrl { get; set; }

    [JsonPropertyName("apiKey")]
    public string? ApiKey { get; set; }

    [JsonPropertyName("model")]
    public string? Model { get; set; }

    [JsonPropertyName("temperature")]
    public double? Temperature { get; set; }

    [JsonPropertyName("maxTokens")]
    public int? MaxTokens { get; set; }

    [JsonPropertyName("timeoutSeconds")]
    public int? TimeoutSeconds { get; set; }

    [JsonPropertyName("systemPrompt")]
    public string? SystemPrompt { get; set; }

    [JsonPropertyName("extraHeaders")]
    public Dictionary<string, string>? ExtraHeaders { get; set; }
}
