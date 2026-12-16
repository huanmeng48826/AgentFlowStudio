namespace AgentFlowStudio.Core.Models;

public enum PipelineStage
{
    RequirementInput,
    RequirementAnalysis,
    CodeImplementation,
    TestingAndBugFix,
    Delivery
}

public enum StageStatus
{
    Pending,
    Running,
    Passed,
    Failed,
    Skipped
}

public enum AgentMode
{
    AutoDetect,
    CliExecutable,
    ConfigFile,
    DesktopGuiApp
}

public enum ApiProvider
{
    OpenAiCompatible,
    Anthropic,
    Gemini
}

public enum PipelineLogLevel
{
    Info,
    Success,
    Warning,
    Error,
    AgentOutput
}

public enum SessionPermissionPreset
{
    ReadOnly,
    WorkspaceWrite,
    DevAndTest,
    FullAuto,
    Custom
}
