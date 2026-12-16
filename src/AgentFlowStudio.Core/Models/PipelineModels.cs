namespace AgentFlowStudio.Core.Models;

public sealed class AgentSessionRecord
{
    public string SessionId { get; init; } = Guid.NewGuid().ToString();
    public PipelineStage Stage { get; init; }
    public string StepKey { get; init; } = string.Empty;
    public int Round { get; init; } = 1;
    public string AgentPath { get; init; } = string.Empty;
    public AgentMode EffectiveMode { get; init; }
    public bool OpenedSessionWindow { get; init; }
    public SessionPermissionSettings Permissions { get; init; } = new();
    public DateTimeOffset StartedAt { get; init; } = DateTimeOffset.Now;
    public DateTimeOffset? EndedAt { get; set; }
    public string Status { get; set; } = "运行中";
    public string LogFilePath { get; init; } = string.Empty;
    public string ManifestFilePath { get; init; } = string.Empty;
    public string TranscriptPreview { get; set; } = string.Empty;

    public string ShortSessionId => SessionId.Length >= 8 ? SessionId[..8] : SessionId;
    public string StageTitle => PipelineLogEntry.StageLabel(Stage);
    public string PermissionSummary => $"{Permissions.PresetDisplayName()}（{Permissions.ToDisplaySummary()}）";
}

public sealed class PipelineRequest
{
    public string ProjectName { get; set; } = string.Empty;
    public string RequirementText { get; set; } = string.Empty;

    // Frontier architecture preference & web-search toggle during Step 2 analysis & design
    public bool PrioritizeFrontierArchitecture { get; set; } = true;
    public bool SearchFrontierArchitecture { get; set; } = true;
    public string FrontierArchitectureHint { get; set; } = string.Empty;

    // Auto-open fresh sessions & default session permissions
    public bool AutoOpenAgentSessions { get; set; } = true;
    public bool CloseSessionWindowOnExit { get; set; } = true;
    public bool GuiAutoPasteAndSend { get; set; } = true;
    public int GuiStartupDelaySeconds { get; set; } = 4;
    public SessionPermissionSettings DefaultSessionPermissions { get; set; } =
        SessionPermissionSettings.FromPreset(SessionPermissionPreset.DevAndTest);

    public StepAgentConfig AnalysisAgent { get; set; } = new();
    public StepAgentConfig CodingAgent { get; set; } = new();
    public StepAgentConfig TestingAgent { get; set; } = new();

    // Folder storing ALL project files generated from start to finish
    public string ProjectStorageFolderPath { get; set; } = string.Empty;

    // Final target folder when tests pass with zero bugs
    public string OutputFolderPath { get; set; } = string.Empty;
    public bool CreateProjectSubfolder { get; set; } = true;
    public bool OverwriteExistingOutput { get; set; } = true;
    public bool IncludeSpecAndReport { get; set; } = true;
    public bool IncludeAllLifecycleFilesInDelivery { get; set; } = true;

    public string TestCommand { get; set; } = string.Empty;
    public int MaxFixRounds { get; set; } = 3;

    // Kept for backwards compatibility; falls back to ProjectStorageFolderPath
    public string WorkspaceRootPath { get; set; } = string.Empty;

    public GlobalApiSettings GlobalApi { get; set; } = new();
}

public sealed class PipelineLogEntry
{
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.Now;
    public PipelineStage Stage { get; init; }
    public PipelineLogLevel Level { get; init; }
    public string Message { get; init; } = string.Empty;

    public string FormattedLine => $"[{Timestamp:HH:mm:ss}] [{StageLabel(Stage)}] {Message}";

    public static string StageLabel(PipelineStage stage) => stage switch
    {
        PipelineStage.RequirementInput => "需求输入",
        PipelineStage.RequirementAnalysis => "需求分析",
        PipelineStage.CodeImplementation => "代码编程",
        PipelineStage.TestingAndBugFix => "测试修复",
        PipelineStage.Delivery => "项目交付",
        _ => "系统"
    };
}

public sealed class StageStateChangedEvent
{
    public PipelineStage Stage { get; init; }
    public StageStatus Status { get; init; }
    public string Detail { get; init; } = string.Empty;
}

public sealed class TestRoundResult
{
    public int Round { get; init; }
    public bool Passed { get; init; }
    public bool NeedsRetest { get; init; }
    public int? TestCommandExitCode { get; init; }
    public string TestCommandOutput { get; init; } = string.Empty;
    public string AgentSummary { get; init; } = string.Empty;
    public List<string> ModifiedFiles { get; init; } = [];
}

public sealed class PipelineResult
{
    public bool Success { get; set; }
    public string WorkspacePath { get; set; } = string.Empty;
    public string SpecFilePath { get; set; } = string.Empty;
    public string DeliveredPath { get; set; } = string.Empty;
    public string DeliveryReportPath { get; set; } = string.Empty;
    public string ErrorMessage { get; set; } = string.Empty;
    public List<TestRoundResult> TestRounds { get; set; } = [];
    public List<AgentSessionRecord> Sessions { get; set; } = [];
    public List<string> DeliveredFiles { get; set; } = [];
    public TimeSpan Duration { get; set; }
}

public sealed class DesktopAgentWaitRequest
{
    public string SessionId { get; init; } = string.Empty;
    public PipelineStage Stage { get; init; }
    public int Round { get; init; } = 1;
    public string AgentPath { get; init; } = string.Empty;
    public string AgentName { get; init; } = string.Empty;
    public string WorkspacePath { get; init; } = string.Empty;
    public string PromptText { get; init; } = string.Empty;
    public string DoneFlagPath { get; init; } = string.Empty;
    public string SpecFilePath { get; init; } = string.Empty;
    public bool AutoPasteAndSend { get; init; }
    public int StartupDelaySeconds { get; init; } = 4;
    public int TimeoutSeconds { get; init; } = StepAgentConfig.DefaultTimeoutSeconds;
    public string NewSessionShortcut { get; init; } = "自动";
    public SessionPermissionSettings Permissions { get; init; } = new();
    public TaskCompletionSource<DesktopAgentCompletionSignal> ManualCompletion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}

public sealed record DesktopAgentCompletionSignal(bool Passed, string? VerdictTag = null, string? Note = null);

public sealed class AgentExecutionContext
{
    public string SessionId { get; init; } = Guid.NewGuid().ToString();
    public PipelineStage Stage { get; init; }
    public string StepKey { get; init; } = string.Empty;
    public string ProjectName { get; init; } = string.Empty;
    public string WorkspacePath { get; init; } = string.Empty;
    public string SessionDirPath { get; init; } = string.Empty;
    public string SessionLogPath { get; init; } = string.Empty;
    public string DoneFlagPath { get; init; } = string.Empty;
    public string SpecFilePath { get; init; } = string.Empty;
    public string TaskFilePath { get; init; } = string.Empty;
    public string OutputFilePath { get; init; } = string.Empty;
    public string PromptText { get; init; } = string.Empty;
    public int Round { get; init; } = 1;
    public bool AutoOpenSessionWindow { get; init; } = true;
    public bool CloseSessionWindowOnExit { get; init; } = true;
    public bool GuiAutoPasteAndSend { get; init; } = true;
    public int GuiStartupDelaySeconds { get; init; } = 4;
    public bool SearchFrontierArchitecture { get; init; } = true;
    public SessionPermissionSettings Permissions { get; init; } = SessionPermissionSettings.FromPreset(SessionPermissionPreset.DevAndTest);
    public GlobalApiSettings GlobalApi { get; init; } = new();
}

public sealed class AgentExecutionResult
{
    public bool Success { get; init; }
    public int ExitCode { get; init; }
    public string SessionId { get; init; } = string.Empty;
    public string OutputText { get; init; } = string.Empty;
    public string ErrorText { get; init; } = string.Empty;
    public List<string> WrittenFiles { get; init; } = [];
}

public sealed class AppSettings
{
    public string LastProjectName { get; set; } = "MyProject";
    public string LastRequirementText { get; set; } = string.Empty;
    public bool PrioritizeFrontierArchitecture { get; set; } = true;
    public bool SearchFrontierArchitecture { get; set; } = true;
    public string FrontierArchitectureHint { get; set; } = string.Empty;
    public bool AutoOpenAgentSessions { get; set; } = true;
    public bool CloseSessionWindowOnExit { get; set; } = true;
    public bool GuiAutoPasteAndSend { get; set; } = true;
    public int GuiStartupDelaySeconds { get; set; } = 4;
    public SessionPermissionSettings DefaultSessionPermissions { get; set; } =
        SessionPermissionSettings.FromPreset(SessionPermissionPreset.DevAndTest);

    public string LastTestCommand { get; set; } = string.Empty;
    public int LastMaxFixRounds { get; set; } = 3;
    public string LastProjectStorageFolderPath { get; set; } = string.Empty;
    public string LastOutputFolderPath { get; set; } = string.Empty;
    public bool CreateProjectSubfolder { get; set; } = true;
    public bool OverwriteExistingOutput { get; set; } = true;
    public bool IncludeSpecAndReport { get; set; } = true;
    public bool IncludeAllLifecycleFilesInDelivery { get; set; } = true;

    public StepAgentConfig AnalysisAgent { get; set; } = new();
    public StepAgentConfig CodingAgent { get; set; } = new();
    public StepAgentConfig TestingAgent { get; set; } = new();
    public GlobalApiSettings GlobalApi { get; set; } = new();
}
