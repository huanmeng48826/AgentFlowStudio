using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using AgentFlowStudio.App.Services;
using AgentFlowStudio.App.Views;
using AgentFlowStudio.Core.Models;
using AgentFlowStudio.Core.Services;
using Microsoft.Win32;

namespace AgentFlowStudio.App.ViewModels;

public sealed class StageIndicatorViewModel : ViewModelBase
{
    private StageStatus _status = StageStatus.Pending;
    private string _detail = "等待启动";

    public string StepNumber { get; }
    public string Title { get; }

    public StageIndicatorViewModel(string stepNumber, string title)
    {
        StepNumber = stepNumber;
        Title = title;
    }

    public StageStatus Status
    {
        get => _status;
        set => SetField(ref _status, value);
    }

    public string Detail
    {
        get => _detail;
        set => SetField(ref _detail, value);
    }
}

public sealed class MainViewModel : ViewModelBase
{
    private readonly PipelineOrchestrator _orchestrator = new();
    private readonly Dictionary<string, AgentSessionWindow> _openApiSessionWindows = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _runCts;
    private readonly StringBuilder _logBuilder = new();

    private string _projectName = "MyProject";
    private string _requirementText = string.Empty;
    private bool _prioritizeFrontierArchitecture = true;
    private bool _searchFrontierArchitecture = true;
    private string _frontierArchitectureHint = string.Empty;
    private string _testCommand = string.Empty;
    private int _maxFixRounds = 3;

    private bool _autoOpenAgentSessions = true;
    private bool _closeSessionWindowOnExit = true;
    private bool _guiAutoPasteAndSend = true;
    private int _guiStartupDelaySeconds = 4;
    private readonly HashSet<string> _appsAlreadyRunningBeforeLaunch = new(StringComparer.OrdinalIgnoreCase);
    private string _desktopWaitAutoSendStatus = string.Empty;
    private SessionPermissionSettings _defaultSessionPermissions =
        SessionPermissionSettings.FromPreset(SessionPermissionPreset.DevAndTest);

    private string _projectStorageFolderPath = string.Empty;
    private string _outputFolderPath = string.Empty;
    private bool _createProjectSubfolder = true;
    private bool _overwriteExistingOutput = true;
    private bool _includeSpecAndReport = true;
    private bool _includeAllLifecycleFilesInDelivery = true;

    private GlobalApiSettings _globalApi = new();

    private bool _isRunning;
    private int _selectedTabIndex;
    private string _logText = "就绪。请在步骤 1 手动填写项目需求，指定各步骤 Agent 路径、新会话权限以及项目全流程存放与提交目录，然后点击「启动全自动流水线」。\n";
    private string _specContent = "尚未生成项目前沿架构方案文档。步骤 2 完成后将自动在此展示 docs/PROJECT_SPEC.md。";
    private string _currentWorkspacePath = string.Empty;
    private string? _selectedWorkspaceFile;
    private string _selectedFilePreview = "在左侧文件列表中点击任意文件可预览项目从开始到落地产生的所有文件。";
    private AgentSessionRecord? _selectedSession;
    private string _selectedSessionDetail = "启动流水线后，每个步骤自动创建的全新 Agent 会话及其生效权限将实时显示在此。";
    private string _deliveryReportText = "尚未开始测试与交付。测试确认无 Bug 后，项目将自动提交到您指定的目标文件夹，并在此生成全生命周期验收报告。";
    private string _deliveredPath = string.Empty;
    private string _statusBannerText = "待命 · 手动输入需求 → 前沿架构分析 → 自动开新会话编程测试 → 全量落地交付";
    private DesktopAgentWaitRequest? _activeDesktopWait;

    public StepAgentViewModel AnalysisAgent { get; }
    public StepAgentViewModel CodingAgent { get; }
    public StepAgentViewModel TestingAgent { get; }

    public StageIndicatorViewModel Stage1 { get; } = new("1", "手动输入需求");
    public StageIndicatorViewModel Stage2 { get; } = new("2", "前沿架构与方案");
    public StageIndicatorViewModel Stage3 { get; } = new("3", "代码编程");
    public StageIndicatorViewModel Stage4 { get; } = new("4", "测试与 Bug 修复");
    public StageIndicatorViewModel Stage5 { get; } = new("5", "交付与全量归档");

    public ObservableCollection<string> WorkspaceFiles { get; } = [];
    public ObservableCollection<AgentSessionRecord> ActiveSessions { get; } = [];

    public RelayCommand RunOrStopCommand { get; }
    public RelayCommand ClearRequirementCommand { get; }
    public RelayCommand BrowseProjectStorageFolderCommand { get; }
    public RelayCommand BrowseOutputFolderCommand { get; }
    public RelayCommand SyncOutputToStorageFolderCommand { get; }
    public RelayCommand QuickSetupBuiltInAgentsCommand { get; }
    public RelayCommand FillDemoAgentsCommand { get; }
    public RelayCommand OpenTemplatesFolderCommand { get; }
    public RelayCommand OpenApiSettingsCommand { get; }
    public RelayCommand OpenGlobalPermissionsCommand { get; }
    public RelayCommand ApplyAllTimeout60MinCommand { get; }
    public RelayCommand ApplyAllTimeout120MinCommand { get; }
    public RelayCommand ApplyAllTimeout240MinCommand { get; }
    public RelayCommand ApplyAllTimeoutUnlimitedCommand { get; }
    public RelayCommand SaveProfileCommand { get; }
    public RelayCommand LoadProfileCommand { get; }
    public RelayCommand ClearLogCommand { get; }
    public RelayCommand CopyLogCommand { get; }
    public RelayCommand RefreshWorkspaceFilesCommand { get; }
    public RelayCommand OpenDeliveredFolderCommand { get; }
    public RelayCommand OpenWorkspaceFolderCommand { get; }
    public RelayCommand CopyDesktopWaitPromptCommand { get; }
    public RelayCommand FocusDesktopAgentCommand { get; }
    public RelayCommand RetryAutoPasteCommand { get; }
    public RelayCommand SaveClipboardAsSpecAndContinueCommand { get; }
    public RelayCommand ConfirmDesktopStepDoneCommand { get; }
    public RelayCommand ConfirmDesktopTestRetestCommand { get; }

    public MainViewModel()
    {
        AnalysisAgent = new StepAgentViewModel(
            "步骤 2",
            "需求分析与前沿架构方案 Agent",
            "优先联网调研前沿架构并输出 docs/PROJECT_SPEC.md",
            "step2_architect_agent.json",
            "你是一名拥有国际视野的首席软件架构师。请先调用 web_search 调研业界最新前沿架构（若具备联网权限），对比至少 2~3 套现代前沿架构方案后，使用 write_file 将完整、可直接指导开发的 Markdown 技术方案写入 `docs/PROJECT_SPEC.md`，最后调用 `finish_step`。",
            () => _defaultSessionPermissions,
            () => _globalApi);

        CodingAgent = new StepAgentViewModel(
            "步骤 3",
            "代码编程 Agent",
            "自动读取方案文档并调用文件工具编写完整可运行项目源码",
            "step3_coder_agent.json",
            "你是一名顶级全栈/游戏/软件工程专家。请先调用 read_file 阅读 `docs/PROJECT_SPEC.md`，然后使用 write_file 编写完整、精致、可直接运行的所有项目源代码、样式与自动化测试脚本（严禁省略代码或写占位符），全部写入完成后调用 `finish_step`。",
            () => _defaultSessionPermissions,
            () => _globalApi);

        TestingAgent = new StepAgentViewModel(
            "步骤 4",
            "测试与 Bug 修复 Agent",
            "自动读取代码、执行真实测试命令、循环定位修复 Bug 至 0 Bug",
            "step4_tester_agent.json",
            "你是一名严谨的 QA 测试与调试专家。请调用 list_files 和 read_file 检查全部代码，并调用 run_command 运行真实语法检查与测试验证；若发现任何 Bug，直接用 edit_file 或 write_file 修复并重新验证，确认 0 Bug 全部通过后调用 `finish_step(summary, verdict='PASS')`。",
            () => _defaultSessionPermissions,
            () => _globalApi);

        RunOrStopCommand = new RelayCommand(async () => await OnRunOrStopAsync());
        ClearRequirementCommand = new RelayCommand(() => RequirementText = string.Empty, () => !IsRunning);
        BrowseProjectStorageFolderCommand = new RelayCommand(BrowseProjectStorageFolder, () => !IsRunning);
        BrowseOutputFolderCommand = new RelayCommand(BrowseOutputFolder, () => !IsRunning);
        SyncOutputToStorageFolderCommand = new RelayCommand(() =>
        {
            if (!string.IsNullOrWhiteSpace(ProjectStorageFolderPath))
            {
                OutputFolderPath = ProjectStorageFolderPath;
            }
        }, () => !IsRunning);

        QuickSetupBuiltInAgentsCommand = new RelayCommand(QuickSetupBuiltInAgents, () => !IsRunning);
        FillDemoAgentsCommand = new RelayCommand(FillDemoAgents, () => !IsRunning);
        OpenTemplatesFolderCommand = new RelayCommand(OpenTemplatesFolder);
        OpenApiSettingsCommand = new RelayCommand(OpenApiSettings, () => !IsRunning);
        OpenGlobalPermissionsCommand = new RelayCommand(OpenGlobalPermissionsDialog, () => !IsRunning);
        ApplyAllTimeout60MinCommand = new RelayCommand(() => ApplyTimeoutToAllSteps(3600), () => !IsRunning);
        ApplyAllTimeout120MinCommand = new RelayCommand(() => ApplyTimeoutToAllSteps(7200), () => !IsRunning);
        ApplyAllTimeout240MinCommand = new RelayCommand(() => ApplyTimeoutToAllSteps(14400), () => !IsRunning);
        ApplyAllTimeoutUnlimitedCommand = new RelayCommand(() => ApplyTimeoutToAllSteps(0), () => !IsRunning);
        SaveProfileCommand = new RelayCommand(SaveProfileToFile);
        LoadProfileCommand = new RelayCommand(LoadProfileFromFile, () => !IsRunning);
        ClearLogCommand = new RelayCommand(() =>
        {
            _logBuilder.Clear();
            LogText = string.Empty;
        });
        CopyLogCommand = new RelayCommand(() =>
        {
            if (!string.IsNullOrEmpty(LogText))
            {
                Clipboard.SetText(LogText);
            }
        });
        RefreshWorkspaceFilesCommand = new RelayCommand(RefreshWorkspaceFiles);
        OpenDeliveredFolderCommand = new RelayCommand(() => OpenFolderInExplorer(DeliveredPath), () => !string.IsNullOrWhiteSpace(DeliveredPath) && Directory.Exists(DeliveredPath));
        OpenWorkspaceFolderCommand = new RelayCommand(() => OpenFolderInExplorer(_currentWorkspacePath), () => !string.IsNullOrWhiteSpace(_currentWorkspacePath) && Directory.Exists(_currentWorkspacePath));
        CopyDesktopWaitPromptCommand = new RelayCommand(() =>
        {
            if (_activeDesktopWait is not null)
            {
                DesktopWindowHelper.TrySetClipboardTextWithRetry(_activeDesktopWait.PromptText);
                StatusBannerText = $"已将「{PipelineLogEntry.StageLabel(_activeDesktopWait.Stage)}」完整任务指令复制到剪贴板，请直接粘贴到 {_activeDesktopWait.AgentName} 新会话中发送。";
            }
        });
        FocusDesktopAgentCommand = new RelayCommand(() =>
        {
            if (_activeDesktopWait is not null && !DesktopWindowHelper.TryBringProcessToFront(_activeDesktopWait.AgentPath))
            {
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = _activeDesktopWait.AgentPath,
                        WorkingDirectory = _activeDesktopWait.WorkspacePath,
                        UseShellExecute = true
                    });
                }
                catch { }
            }
        });
        RetryAutoPasteCommand = new RelayCommand(() =>
        {
            if (_activeDesktopWait is null) return;
            TriggerAutoPasteForWait(_activeDesktopWait, forceFastMode: true);
        });
        SaveClipboardAsSpecAndContinueCommand = new RelayCommand(() =>
        {
            if (_activeDesktopWait is null) return;
            try
            {
                var clip = Clipboard.ContainsText() ? Clipboard.GetText() : string.Empty;
                if (string.IsNullOrWhiteSpace(clip) || clip.Trim().Length < 20)
                {
                    MessageBox.Show("剪贴板中暂无有效的方案文档内容，请先在桌面 Agent 中复制生成的方案文本后再点击此按钮。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                if (string.Equals(clip.Trim(), _activeDesktopWait.PromptText.Trim(), StringComparison.Ordinal))
                {
                    MessageBox.Show("剪贴板当前还是软件自动复制的任务指令，请先复制桌面 Agent 回复的方案文档内容后再点此按钮。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                var specPath = _activeDesktopWait.SpecFilePath;
                var dir = Path.GetDirectoryName(specPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(specPath, clip, new UTF8Encoding(false));
                _activeDesktopWait.ManualCompletion.TrySetResult(new DesktopAgentCompletionSignal(true, null, "已从剪贴板保存方案文档至 docs/PROJECT_SPEC.md。"));
            }
            catch (Exception ex)
            {
                MessageBox.Show($"保存剪贴板方案失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        });
        ConfirmDesktopStepDoneCommand = new RelayCommand(() =>
        {
            if (_activeDesktopWait is null) return;
            var verdict = _activeDesktopWait.Stage == PipelineStage.TestingAndBugFix ? "PASS" : null;
            _activeDesktopWait.ManualCompletion.TrySetResult(new DesktopAgentCompletionSignal(true, verdict, "用户已确认当前步骤完成。"));
        });
        ConfirmDesktopTestRetestCommand = new RelayCommand(() =>
        {
            if (_activeDesktopWait is null) return;
            _activeDesktopWait.ManualCompletion.TrySetResult(new DesktopAgentCompletionSignal(true, "FIXED_RETEST", "用户要求继续下一轮测试修复。"));
        });

        LoadPersistedSettings();
    }

    public string ProjectName
    {
        get => _projectName;
        set => SetField(ref _projectName, value);
    }

    public string RequirementText
    {
        get => _requirementText;
        set
        {
            if (SetField(ref _requirementText, value))
            {
                OnPropertyChanged(nameof(RequirementLengthLabel));
            }
        }
    }

    public string RequirementLengthLabel => $"手动输入 · 已填 {RequirementText.Trim().Length} 字";

    public bool PrioritizeFrontierArchitecture
    {
        get => _prioritizeFrontierArchitecture;
        set
        {
            if (SetField(ref _prioritizeFrontierArchitecture, value))
            {
                OnPropertyChanged(nameof(IsFrontierHintEnabled));
            }
        }
    }

    public bool SearchFrontierArchitecture
    {
        get => _searchFrontierArchitecture;
        set
        {
            if (SetField(ref _searchFrontierArchitecture, value))
            {
                OnPropertyChanged(nameof(IsFrontierHintEnabled));
            }
        }
    }

    public bool IsFrontierHintEnabled => PrioritizeFrontierArchitecture || SearchFrontierArchitecture;

    public string FrontierArchitectureHint
    {
        get => _frontierArchitectureHint;
        set => SetField(ref _frontierArchitectureHint, value);
    }

    public bool AutoOpenAgentSessions
    {
        get => _autoOpenAgentSessions;
        set => SetField(ref _autoOpenAgentSessions, value);
    }

    public bool CloseSessionWindowOnExit
    {
        get => _closeSessionWindowOnExit;
        set => SetField(ref _closeSessionWindowOnExit, value);
    }

    public bool GuiAutoPasteAndSend
    {
        get => _guiAutoPasteAndSend;
        set => SetField(ref _guiAutoPasteAndSend, value);
    }

    public int GuiStartupDelaySeconds
    {
        get => _guiStartupDelaySeconds;
        set => SetField(ref _guiStartupDelaySeconds, Math.Clamp(value, 1, 60));
    }

    public string GlobalPermissionSummaryBadge =>
        $"默认新会话权限：{_defaultSessionPermissions.PresetDisplayName()}（{_defaultSessionPermissions.ToDisplaySummary()}）";

    public string TestCommand
    {
        get => _testCommand;
        set => SetField(ref _testCommand, value);
    }

    public int MaxFixRounds
    {
        get => _maxFixRounds;
        set => SetField(ref _maxFixRounds, Math.Clamp(value, 1, 10));
    }

    public string ProjectStorageFolderPath
    {
        get => _projectStorageFolderPath;
        set => SetField(ref _projectStorageFolderPath, value);
    }

    public string OutputFolderPath
    {
        get => _outputFolderPath;
        set => SetField(ref _outputFolderPath, value);
    }

    public bool CreateProjectSubfolder
    {
        get => _createProjectSubfolder;
        set => SetField(ref _createProjectSubfolder, value);
    }

    public bool OverwriteExistingOutput
    {
        get => _overwriteExistingOutput;
        set => SetField(ref _overwriteExistingOutput, value);
    }

    public bool IncludeSpecAndReport
    {
        get => _includeSpecAndReport;
        set => SetField(ref _includeSpecAndReport, value);
    }

    public bool IncludeAllLifecycleFilesInDelivery
    {
        get => _includeAllLifecycleFilesInDelivery;
        set => SetField(ref _includeAllLifecycleFilesInDelivery, value);
    }

    public bool IsRunning
    {
        get => _isRunning;
        set
        {
            if (SetField(ref _isRunning, value))
            {
                OnPropertyChanged(nameof(RunButtonText));
                ClearRequirementCommand.RaiseCanExecuteChanged();
                BrowseProjectStorageFolderCommand.RaiseCanExecuteChanged();
                BrowseOutputFolderCommand.RaiseCanExecuteChanged();
                SyncOutputToStorageFolderCommand.RaiseCanExecuteChanged();
                QuickSetupBuiltInAgentsCommand.RaiseCanExecuteChanged();
                FillDemoAgentsCommand.RaiseCanExecuteChanged();
                OpenApiSettingsCommand.RaiseCanExecuteChanged();
                OpenGlobalPermissionsCommand.RaiseCanExecuteChanged();
                ApplyAllTimeout60MinCommand.RaiseCanExecuteChanged();
                ApplyAllTimeout120MinCommand.RaiseCanExecuteChanged();
                ApplyAllTimeout240MinCommand.RaiseCanExecuteChanged();
                ApplyAllTimeoutUnlimitedCommand.RaiseCanExecuteChanged();
                LoadProfileCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string RunButtonText => IsRunning ? "■ 停止流水线" : "▶ 启动全自动流水线（自动开新会话）";

    public int SelectedTabIndex
    {
        get => _selectedTabIndex;
        set => SetField(ref _selectedTabIndex, value);
    }

    public string LogText
    {
        get => _logText;
        set => SetField(ref _logText, value);
    }

    public string SpecContent
    {
        get => _specContent;
        set => SetField(ref _specContent, value);
    }

    public string? SelectedWorkspaceFile
    {
        get => _selectedWorkspaceFile;
        set
        {
            if (SetField(ref _selectedWorkspaceFile, value))
            {
                LoadSelectedFilePreview();
            }
        }
    }

    public string SelectedFilePreview
    {
        get => _selectedFilePreview;
        set => SetField(ref _selectedFilePreview, value);
    }

    public AgentSessionRecord? SelectedSession
    {
        get => _selectedSession;
        set
        {
            if (SetField(ref _selectedSession, value))
            {
                LoadSelectedSessionDetail();
            }
        }
    }

    public string SelectedSessionDetail
    {
        get => _selectedSessionDetail;
        set => SetField(ref _selectedSessionDetail, value);
    }

    public string DeliveryReportText
    {
        get => _deliveryReportText;
        set => SetField(ref _deliveryReportText, value);
    }

    public string DeliveredPath
    {
        get => _deliveredPath;
        set
        {
            if (SetField(ref _deliveredPath, value))
            {
                OnPropertyChanged(nameof(HasDeliveredPath));
                OpenDeliveredFolderCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool HasDeliveredPath => !string.IsNullOrWhiteSpace(DeliveredPath) && Directory.Exists(DeliveredPath);

    public bool HasActiveDesktopWait => _activeDesktopWait is not null;

    public bool IsDesktopWaitAnalysisStage => _activeDesktopWait?.Stage == PipelineStage.RequirementAnalysis;

    public bool IsDesktopWaitTestingStage => _activeDesktopWait?.Stage == PipelineStage.TestingAndBugFix;

    public string DesktopWaitHeadline => _activeDesktopWait is null
        ? string.Empty
        : $"⏳ 正在与桌面软件 Agent「{_activeDesktopWait.AgentName}」协同执行：{PipelineLogEntry.StageLabel(_activeDesktopWait.Stage)}（第 {_activeDesktopWait.Round} 轮）";

    public string DesktopWaitDetail => _activeDesktopWait is null
        ? string.Empty
        : $"{_desktopWaitAutoSendStatus}（本步超时限制：{StepAgentConfig.FormatTimeoutDisplay(_activeDesktopWait.TimeoutSeconds)}；任务指令已同步到剪贴板，Agent 写入完成标记 {Path.GetFileName(_activeDesktopWait.DoneFlagPath)} 后将自动流转，也可随时点击下方按钮手动推进）";

    public string DesktopWaitConfirmButtonText => IsDesktopWaitTestingStage
        ? "✅ 确认测试无 Bug，立即提交"
        : "✅ 我已确认完成，进入下一步";

    public string StatusBannerText
    {
        get => _statusBannerText;
        set => SetField(ref _statusBannerText, value);
    }

    public string ApiSummaryBadge => string.IsNullOrWhiteSpace(_globalApi.Model)
        ? "全局 API：未配置"
        : $"全局 API：{_globalApi.Provider} / {_globalApi.Model}";

    public void SavePersistedSettings()
    {
        SettingsStore.Save(BuildSettingsSnapshot());
    }

    private void LoadPersistedSettings()
    {
        var saved = SettingsStore.Load();
        ApplySettingsSnapshot(saved);
    }

    private AppSettings BuildSettingsSnapshot() => new()
    {
        LastProjectName = ProjectName,
        LastRequirementText = RequirementText,
        PrioritizeFrontierArchitecture = PrioritizeFrontierArchitecture,
        SearchFrontierArchitecture = SearchFrontierArchitecture,
        FrontierArchitectureHint = FrontierArchitectureHint,
        AutoOpenAgentSessions = AutoOpenAgentSessions,
        CloseSessionWindowOnExit = CloseSessionWindowOnExit,
        GuiAutoPasteAndSend = GuiAutoPasteAndSend,
        GuiStartupDelaySeconds = GuiStartupDelaySeconds,
        DefaultSessionPermissions = _defaultSessionPermissions.Clone(),
        LastTestCommand = TestCommand,
        LastMaxFixRounds = MaxFixRounds,
        LastProjectStorageFolderPath = ProjectStorageFolderPath,
        LastOutputFolderPath = OutputFolderPath,
        CreateProjectSubfolder = CreateProjectSubfolder,
        OverwriteExistingOutput = OverwriteExistingOutput,
        IncludeSpecAndReport = IncludeSpecAndReport,
        IncludeAllLifecycleFilesInDelivery = IncludeAllLifecycleFilesInDelivery,
        AnalysisAgent = AnalysisAgent.ToConfig(),
        CodingAgent = CodingAgent.ToConfig(),
        TestingAgent = TestingAgent.ToConfig(),
        GlobalApi = _globalApi
    };

    private void ApplySettingsSnapshot(AppSettings settings)
    {
        ProjectName = string.IsNullOrWhiteSpace(settings.LastProjectName) ? "MyProject" : settings.LastProjectName;
        RequirementText = settings.LastRequirementText ?? string.Empty;
        PrioritizeFrontierArchitecture = settings.PrioritizeFrontierArchitecture;
        SearchFrontierArchitecture = settings.SearchFrontierArchitecture;
        FrontierArchitectureHint = settings.FrontierArchitectureHint ?? string.Empty;
        AutoOpenAgentSessions = settings.AutoOpenAgentSessions;
        CloseSessionWindowOnExit = settings.CloseSessionWindowOnExit;
        GuiAutoPasteAndSend = settings.GuiAutoPasteAndSend;
        GuiStartupDelaySeconds = settings.GuiStartupDelaySeconds <= 0 ? 4 : settings.GuiStartupDelaySeconds;
        _defaultSessionPermissions = settings.DefaultSessionPermissions ?? SessionPermissionSettings.FromPreset(SessionPermissionPreset.DevAndTest);
        TestCommand = settings.LastTestCommand ?? string.Empty;
        MaxFixRounds = settings.LastMaxFixRounds <= 0 ? 3 : settings.LastMaxFixRounds;
        ProjectStorageFolderPath = settings.LastProjectStorageFolderPath ?? string.Empty;
        OutputFolderPath = settings.LastOutputFolderPath ?? string.Empty;
        CreateProjectSubfolder = settings.CreateProjectSubfolder;
        OverwriteExistingOutput = settings.OverwriteExistingOutput;
        IncludeSpecAndReport = settings.IncludeSpecAndReport;
        IncludeAllLifecycleFilesInDelivery = settings.IncludeAllLifecycleFilesInDelivery;

        AnalysisAgent.LoadFromConfig(settings.AnalysisAgent);
        CodingAgent.LoadFromConfig(settings.CodingAgent);
        TestingAgent.LoadFromConfig(settings.TestingAgent);
        _globalApi = settings.GlobalApi ?? new GlobalApiSettings();

        NotifyPermissionBadges();
        OnPropertyChanged(nameof(ApiSummaryBadge));
    }

    private void NotifyPermissionBadges()
    {
        OnPropertyChanged(nameof(GlobalPermissionSummaryBadge));
        AnalysisAgent.NotifyGlobalPermissionsChanged();
        CodingAgent.NotifyGlobalPermissionsChanged();
        TestingAgent.NotifyGlobalPermissionsChanged();
    }

    private void ApplyTimeoutToAllSteps(int timeoutSeconds)
    {
        AnalysisAgent.TimeoutSeconds = timeoutSeconds;
        CodingAgent.TimeoutSeconds = timeoutSeconds;
        TestingAgent.TimeoutSeconds = timeoutSeconds;
        StatusBannerText = $"已将步骤 2 / 3 / 4 的单步等待超时统一设为：{StepAgentConfig.FormatTimeoutDisplay(timeoutSeconds)}。";
    }

    private async Task OnRunOrStopAsync()
    {
        if (IsRunning)
        {
            _runCts?.Cancel();
            StatusBannerText = "正在停止流水线与当前 Agent 会话...";
            return;
        }

        // Default storage folder to output folder if user only filled one of them
        var storageFolder = string.IsNullOrWhiteSpace(ProjectStorageFolderPath)
            ? OutputFolderPath.Trim()
            : ProjectStorageFolderPath.Trim();

        var outputFolder = string.IsNullOrWhiteSpace(OutputFolderPath)
            ? storageFolder
            : OutputFolderPath.Trim();

        var request = new PipelineRequest
        {
            ProjectName = ProjectName.Trim(),
            RequirementText = RequirementText.Trim(),
            PrioritizeFrontierArchitecture = PrioritizeFrontierArchitecture,
            SearchFrontierArchitecture = SearchFrontierArchitecture,
            FrontierArchitectureHint = FrontierArchitectureHint.Trim(),
            AutoOpenAgentSessions = AutoOpenAgentSessions,
            CloseSessionWindowOnExit = CloseSessionWindowOnExit,
            GuiAutoPasteAndSend = GuiAutoPasteAndSend,
            GuiStartupDelaySeconds = GuiStartupDelaySeconds,
            DefaultSessionPermissions = _defaultSessionPermissions.Clone(),
            AnalysisAgent = AnalysisAgent.ToConfig(),
            CodingAgent = CodingAgent.ToConfig(),
            TestingAgent = TestingAgent.ToConfig(),
            ProjectStorageFolderPath = storageFolder,
            OutputFolderPath = outputFolder,
            CreateProjectSubfolder = CreateProjectSubfolder,
            OverwriteExistingOutput = OverwriteExistingOutput,
            IncludeSpecAndReport = IncludeSpecAndReport,
            IncludeAllLifecycleFilesInDelivery = IncludeAllLifecycleFilesInDelivery,
            TestCommand = TestCommand.Trim(),
            MaxFixRounds = MaxFixRounds,
            GlobalApi = _globalApi
        };

        var validationError = PipelineOrchestrator.ValidateRequest(request);
        if (validationError is not null)
        {
            MessageBox.Show(validationError, "请完善配置", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        SavePersistedSettings();
        ResetRunState();

        _appsAlreadyRunningBeforeLaunch.Clear();
        foreach (var path in new[] { request.AnalysisAgent.Path, request.CodingAgent.Path, request.TestingAgent.Path })
        {
            if (!string.IsNullOrWhiteSpace(path) && DesktopWindowHelper.IsTargetAppRunning(path))
            {
                _appsAlreadyRunningBeforeLaunch.Add(path.Trim());
            }
        }

        IsRunning = true;
        SelectedTabIndex = 0;
        StatusBannerText = "全自动流水线执行中（正在依次自动创建各 Agent 全新会话）...";
        _runCts = new CancellationTokenSource();

        try
        {
            var result = await Task.Run(() => _orchestrator.RunAsync(
                request,
                onLog: AppendLog,
                onStageChanged: UpdateStageIndicator,
                onSpecUpdated: spec => DispatchUi(() => SpecContent = spec),
                onWorkspaceUpdated: ws => DispatchUi(() =>
                {
                    _currentWorkspacePath = ws;
                    OpenWorkspaceFolderCommand.RaiseCanExecuteChanged();
                    RefreshWorkspaceFiles();
                }),
                onTestRoundCompleted: _ => { },
                onSessionStarted: HandleSessionStarted,
                onSessionUpdated: HandleSessionUpdated,
                onSessionLiveEvent: HandleSessionLiveEvent,
                onDesktopAgentWaiting: HandleDesktopAgentWaiting,
                cancellationToken: _runCts.Token));

            DispatchUi(() =>
            {
                if (result.Success)
                {
                    DeliveredPath = result.DeliveredPath;
                    StatusBannerText = $"✅ 流水线执行成功 · 耗时 {result.Duration.TotalSeconds:0.1}s · 共创建 {result.Sessions.Count} 个新会话 · 已交付";
                    if (!string.IsNullOrWhiteSpace(result.DeliveryReportPath) && File.Exists(result.DeliveryReportPath))
                    {
                        DeliveryReportText = File.ReadAllText(result.DeliveryReportPath, Encoding.UTF8);
                    }
                    else
                    {
                        DeliveryReportText = $"项目已通过全部测试（共 {result.TestRounds.Count} 轮）并提交至：\n{result.DeliveredPath}\n\n交付文件数：{result.DeliveredFiles.Count}";
                    }

                    SelectedTabIndex = 4;
                }
                else
                {
                    StatusBannerText = $"❌ 流水线未完成：{result.ErrorMessage}";
                    DeliveryReportText = $"流水线未能通过最终交付条件：\n{result.ErrorMessage}\n\n（测试未全部通过时，系统不会向最终目标文件夹提交有 Bug 的代码；过程文件已保留在项目存放文件夹内便于排查）";
                }
            });
        }
        finally
        {
            _runCts?.Dispose();
            _runCts = null;
            IsRunning = false;
        }
    }

    private void HandleDesktopAgentWaiting(DesktopAgentWaitRequest? waitRequest)
    {
        DispatchUi(() =>
        {
            _activeDesktopWait = waitRequest;
            _desktopWaitAutoSendStatus = waitRequest is null
                ? string.Empty
                : waitRequest.AutoPasteAndSend
                    ? $"正在等待 {waitRequest.AgentName} 渲染就绪并自动新建会话粘贴发送..."
                    : $"已唤起 {waitRequest.AgentName}，请直接在新会话中按 Ctrl+V 粘贴发送任务指令。";

            OnPropertyChanged(nameof(HasActiveDesktopWait));
            OnPropertyChanged(nameof(IsDesktopWaitAnalysisStage));
            OnPropertyChanged(nameof(IsDesktopWaitTestingStage));
            OnPropertyChanged(nameof(DesktopWaitHeadline));
            OnPropertyChanged(nameof(DesktopWaitDetail));
            OnPropertyChanged(nameof(DesktopWaitConfirmButtonText));

            if (waitRequest is null)
            {
                return;
            }

            DesktopWindowHelper.TrySetClipboardTextWithRetry(waitRequest.PromptText);

            StatusBannerText = $"已唤起 {waitRequest.AgentName} 并复制本步任务指令到剪贴板...";

            if (waitRequest.AutoPasteAndSend)
            {
                var wasRunning = _appsAlreadyRunningBeforeLaunch.Contains(waitRequest.AgentPath.Trim());
                _appsAlreadyRunningBeforeLaunch.Add(waitRequest.AgentPath.Trim());
                TriggerAutoPasteForWait(waitRequest, forceFastMode: wasRunning);
            }
        });
    }

    private void TriggerAutoPasteForWait(DesktopAgentWaitRequest waitRequest, bool forceFastMode)
    {
        DesktopWindowHelper.TrySetClipboardTextWithRetry(waitRequest.PromptText);

        var token = _runCts?.Token ?? CancellationToken.None;
        _ = Task.Run(async () =>
        {
            try
            {
                var (sent, reason) = await DesktopWindowHelper.TryAutoNewSessionAndPasteAsync(
                    waitRequest.AgentPath,
                    waitRequest.PromptText,
                    waitRequest.NewSessionShortcut,
                    wasAlreadyRunning: forceFastMode,
                    coldStartupDelaySeconds: waitRequest.StartupDelaySeconds,
                    cancellationToken: token);

                DispatchUi(() =>
                {
                    if (_activeDesktopWait?.SessionId != waitRequest.SessionId) return;
                    _desktopWaitAutoSendStatus = sent
                        ? $"✅ {reason}（等待 Agent 完成中...）"
                        : $"⚠️ {reason}（任务已复制，可直接切换窗口 Ctrl+V 粘贴或点「⚡ 重新自动粘贴发送」）";
                    OnPropertyChanged(nameof(DesktopWaitDetail));
                    StatusBannerText = _desktopWaitAutoSendStatus;
                });

                AppendLog(new PipelineLogEntry
                {
                    Stage = waitRequest.Stage,
                    Level = sent ? PipelineLogLevel.Success : PipelineLogLevel.Warning,
                    Message = $"[桌面自动交互] {waitRequest.AgentName}: {reason}"
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                AppendLog(new PipelineLogEntry
                {
                    Stage = waitRequest.Stage,
                    Level = PipelineLogLevel.Warning,
                    Message = $"[桌面自动交互] {waitRequest.AgentName} 自动按键未完成：{ex.Message}（可手动 Ctrl+V 粘贴）"
                });
            }
        }, token);
    }

    private void HandleSessionLiveEvent(string sessionId, string line)
    {
        DispatchUi(() =>
        {
            if (_openApiSessionWindows.TryGetValue(sessionId, out var win))
            {
                win.AppendLiveLine(line);
            }
        });
    }

    private void HandleSessionStarted(AgentSessionRecord session)
    {
        DispatchUi(() =>
        {
            ActiveSessions.Add(session);
            SelectedSession = session;

            // For Config/API agents, auto-open an independent live WPF session window when enabled
            if (session.OpenedSessionWindow && session.EffectiveMode == AgentMode.ConfigFile)
            {
                var win = new AgentSessionWindow(session);
                win.Closed += (_, _) => _openApiSessionWindows.Remove(session.SessionId);
                _openApiSessionWindows[session.SessionId] = win;
                win.Show();
            }
        });
    }

    private void HandleSessionUpdated(AgentSessionRecord session)
    {
        DispatchUi(async () =>
        {
            // Force refresh of ListBox item display
            var idx = ActiveSessions.IndexOf(session);
            if (idx >= 0)
            {
                ActiveSessions[idx] = session;
            }

            if (SelectedSession?.SessionId == session.SessionId)
            {
                LoadSelectedSessionDetail();
            }

            if (_openApiSessionWindows.TryGetValue(session.SessionId, out var win))
            {
                win.UpdateCompleted(session);
                if (CloseSessionWindowOnExit)
                {
                    await Task.Delay(1200);
                    if (win.IsVisible)
                    {
                        win.Close();
                    }
                }
            }
        });
    }

    private void ResetRunState()
    {
        _logBuilder.Clear();
        LogText = string.Empty;
        SpecContent = "正在等待步骤 2 开启新会话并生成前沿架构方案文档...";
        WorkspaceFiles.Clear();
        ActiveSessions.Clear();
        SelectedSession = null;
        SelectedSessionDetail = "正在等待各步骤 Agent 创建新会话...";
        SelectedFilePreview = "正在等待项目全流程文件写入...";
        DeliveryReportText = "流水线运行中，测试通过并完成交付后将在此展示验收报告...";
        DeliveredPath = string.Empty;
        _currentWorkspacePath = string.Empty;
        OpenWorkspaceFolderCommand.RaiseCanExecuteChanged();

        foreach (var stage in new[] { Stage1, Stage2, Stage3, Stage4, Stage5 })
        {
            stage.Status = StageStatus.Pending;
            stage.Detail = "等待执行";
        }
    }

    private void AppendLog(PipelineLogEntry entry)
    {
        DispatchUi(() =>
        {
            _logBuilder.AppendLine(entry.FormattedLine);
            LogText = _logBuilder.ToString();
        });
    }

    private void UpdateStageIndicator(StageStateChangedEvent ev)
    {
        DispatchUi(() =>
        {
            var target = ev.Stage switch
            {
                PipelineStage.RequirementInput => Stage1,
                PipelineStage.RequirementAnalysis => Stage2,
                PipelineStage.CodeImplementation => Stage3,
                PipelineStage.TestingAndBugFix => Stage4,
                PipelineStage.Delivery => Stage5,
                _ => Stage1
            };

            target.Status = ev.Status;
            target.Detail = ev.Detail;
        });
    }

    private void RefreshWorkspaceFiles()
    {
        WorkspaceFiles.Clear();
        if (string.IsNullOrWhiteSpace(_currentWorkspacePath) || !Directory.Exists(_currentWorkspacePath))
        {
            return;
        }

        var files = Directory.EnumerateFiles(_currentWorkspacePath, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(_currentWorkspacePath, f).Replace('\\', '/'))
            .Where(rel => !rel.StartsWith(".agentflow/", StringComparison.OrdinalIgnoreCase))
            .OrderBy(rel => rel, StringComparer.OrdinalIgnoreCase);

        foreach (var file in files)
        {
            WorkspaceFiles.Add(file);
        }

        if (WorkspaceFiles.Count > 0 && (SelectedWorkspaceFile is null || !WorkspaceFiles.Contains(SelectedWorkspaceFile)))
        {
            SelectedWorkspaceFile = WorkspaceFiles[0];
        }
    }

    private void LoadSelectedFilePreview()
    {
        if (string.IsNullOrWhiteSpace(_currentWorkspacePath) || string.IsNullOrWhiteSpace(SelectedWorkspaceFile))
        {
            return;
        }

        var fullPath = Path.Combine(_currentWorkspacePath, SelectedWorkspaceFile.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(fullPath))
        {
            SelectedFilePreview = "文件不存在或已被移除。";
            return;
        }

        try
        {
            var info = new FileInfo(fullPath);
            if (info.Length > 300_000)
            {
                SelectedFilePreview = $"文件体积较大（{info.Length / 1024.0:0.1} KB），请点击「打开项目目录」查看完整内容。";
                return;
            }

            SelectedFilePreview = File.ReadAllText(fullPath, Encoding.UTF8);
        }
        catch (Exception ex)
        {
            SelectedFilePreview = $"无法预览该文件：{ex.Message}";
        }
    }

    private void LoadSelectedSessionDetail()
    {
        if (SelectedSession is null)
        {
            SelectedSessionDetail = "在左侧列表中点击任意会话记录可查看完整会话 ID、权限策略与输出日志。";
            return;
        }

        var s = SelectedSession;
        var sb = new StringBuilder();
        sb.AppendLine($"步骤阶段   ：{s.StageTitle}（第 {s.Round} 轮）");
        sb.AppendLine($"新会话 ID  ：{s.SessionId}");
        sb.AppendLine($"当前状态   ：{s.Status}");
        sb.AppendLine($"Agent 路径 ：{s.AgentPath}");
        sb.AppendLine($"调用模式   ：{s.EffectiveMode} | 自动弹出独立会话窗口：{(s.OpenedSessionWindow ? "是" : "否")}");
        sb.AppendLine($"生效权限   ：{s.PermissionSummary}");
        sb.AppendLine($"开始时间   ：{s.StartedAt:yyyy-MM-dd HH:mm:ss}");
        if (s.EndedAt.HasValue)
        {
            sb.AppendLine($"结束时间   ：{s.EndedAt.Value:yyyy-MM-dd HH:mm:ss}");
        }

        sb.AppendLine($"权限清单   ：{s.ManifestFilePath}");
        sb.AppendLine($"会话日志   ：{s.LogFilePath}");
        sb.AppendLine();
        sb.AppendLine("=== 会话输出记录 ===");
        if (!string.IsNullOrWhiteSpace(s.LogFilePath) && File.Exists(s.LogFilePath))
        {
            try
            {
                sb.AppendLine(File.ReadAllText(s.LogFilePath, Encoding.UTF8));
            }
            catch
            {
                sb.AppendLine(s.TranscriptPreview);
            }
        }
        else
        {
            sb.AppendLine(string.IsNullOrWhiteSpace(s.TranscriptPreview) ? "（正在执行中...）" : s.TranscriptPreview);
        }

        SelectedSessionDetail = sb.ToString();
    }

    private void BrowseProjectStorageFolder()
    {
        var dialog = new OpenFolderDialog
        {
            Title = "选择项目全流程文件存放文件夹（从开始到落地所有文件）"
        };

        if (!string.IsNullOrWhiteSpace(ProjectStorageFolderPath) && Directory.Exists(ProjectStorageFolderPath))
        {
            dialog.InitialDirectory = ProjectStorageFolderPath;
        }

        if (dialog.ShowDialog() == true)
        {
            ProjectStorageFolderPath = dialog.FolderName;
            if (string.IsNullOrWhiteSpace(OutputFolderPath))
            {
                OutputFolderPath = dialog.FolderName;
            }
        }
    }

    private void BrowseOutputFolder()
    {
        var dialog = new OpenFolderDialog
        {
            Title = "选择测试无 Bug 后的最终项目提交文件夹"
        };

        if (!string.IsNullOrWhiteSpace(OutputFolderPath) && Directory.Exists(OutputFolderPath))
        {
            dialog.InitialDirectory = OutputFolderPath;
        }

        if (dialog.ShowDialog() == true)
        {
            OutputFolderPath = dialog.FolderName;
        }
    }

    private void QuickSetupBuiltInAgents()
    {
        // Prompt user for Global API (DeepSeek / Gemini / Claude / OpenAI / Ollama) if key not set yet
        var isLocal = _globalApi.BaseUrl.Contains("localhost", StringComparison.OrdinalIgnoreCase) ||
                      _globalApi.BaseUrl.Contains("127.0.0.1", StringComparison.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(_globalApi.ApiKey) && !isLocal)
        {
            var apiWin = new ApiSettingsWindow(_globalApi)
            {
                Owner = Application.Current.MainWindow
            };
            if (apiWin.ShowDialog() != true)
            {
                return;
            }

            _globalApi = apiWin.ResultSettings;
            OnPropertyChanged(nameof(ApiSummaryBadge));
        }

        var agentsDir = Path.Combine(AppContext.BaseDirectory, "Agents");
        Directory.CreateDirectory(agentsDir);

        var providerStr = _globalApi.Provider switch
        {
            ApiProvider.Anthropic => "anthropic",
            ApiProvider.Gemini => "gemini",
            _ => "openai"
        };

        var jsonOpts = new System.Text.Json.JsonSerializerOptions { WriteIndented = true };
        var utf8 = new UTF8Encoding(false);

        string WriteAgentJson(string fileName, string name, double temp, string prompt)
        {
            var path = Path.Combine(agentsDir, fileName);
            var profile = new AgentProfileJson
            {
                Name = name,
                Provider = providerStr,
                BaseUrl = _globalApi.BaseUrl,
                ApiKey = _globalApi.ApiKey,
                Model = _globalApi.Model,
                Temperature = temp,
                SystemPrompt = prompt
            };
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(profile, jsonOpts), utf8);
            return path;
        }

        AnalysisAgent.AgentPath = WriteAgentJson(
            "step2_architect_agent.json",
            "前沿架构需求分析 Agent",
            0.25,
            "你是一名拥有国际视野的首席软件架构师。请先调用 web_search 调研业界最新前沿架构（若具备联网权限），对比至少 2~3 套现代前沿架构方案后，使用 write_file 将完整、可直接指导编码落地的 Markdown 项目方案写入 `docs/PROJECT_SPEC.md`，最后调用 `finish_step`。");
        AnalysisAgent.Mode = AgentMode.AutoDetect;

        CodingAgent.AgentPath = WriteAgentJson(
            "step3_coder_agent.json",
            "全自动代码编程 Agent",
            0.15,
            "你是一名顶级全栈与游戏工程专家。请先调用 read_file 阅读 `docs/PROJECT_SPEC.md`，再使用 write_file 编写完整、精致、可直接运行的所有项目源代码与测试文件（严禁省略或写 TODO 占位符），全部写入完成后调用 `finish_step`。");
        CodingAgent.Mode = AgentMode.AutoDetect;

        TestingAgent.AgentPath = WriteAgentJson(
            "step4_tester_agent.json",
            "自动化测试与 Bug 修复 Agent",
            0.1,
            "你是一名严谨的 QA 测试与调试专家。请调用 list_files 和 read_file 检查全部项目文件，并调用 run_command 执行真实语法检查与测试验证；若发现任何 Bug，直接调用 edit_file/write_file 修复并重新验证，确认 0 Bug 全部通过后调用 `finish_step(summary, verdict='PASS')`。");
        TestingAgent.Mode = AgentMode.AutoDetect;

        SavePersistedSettings();
        StatusBannerText = $"✨ 已一键生成并绑定三步内置真 Agent 配置（{_globalApi.Provider} / {_globalApi.Model}），现在点击「启动全自动流水线」即可真正一键全自动执行！";
    }

    private void FillDemoAgents()
    {
        var bundle = DemoAgentGenerator.EnsureTemplatesExist(AppContext.BaseDirectory);
        AnalysisAgent.AgentPath = bundle.AnalystScriptPath;
        AnalysisAgent.Mode = AgentMode.AutoDetect;
        AnalysisAgent.ArgumentsTemplate = string.Empty;
        AnalysisAgent.PassPromptViaStdin = false;

        CodingAgent.AgentPath = bundle.CoderScriptPath;
        CodingAgent.Mode = AgentMode.AutoDetect;
        CodingAgent.ArgumentsTemplate = string.Empty;
        CodingAgent.PassPromptViaStdin = false;

        TestingAgent.AgentPath = bundle.TesterScriptPath;
        TestingAgent.Mode = AgentMode.AutoDetect;
        TestingAgent.ArgumentsTemplate = string.Empty;
        TestingAgent.PassPromptViaStdin = false;

        if (string.IsNullOrWhiteSpace(ProjectName))
        {
            ProjectName = "DemoFrontierApp";
        }

        if (string.IsNullOrWhiteSpace(ProjectStorageFolderPath))
        {
            ProjectStorageFolderPath = Path.Combine(AppContext.BaseDirectory, "ProjectArchive");
        }

        if (string.IsNullOrWhiteSpace(OutputFolderPath))
        {
            OutputFolderPath = Path.Combine(AppContext.BaseDirectory, "DeliveredProjects");
        }

        TestCommand = string.Empty;
        MaxFixRounds = 3;
        StatusBannerText = string.IsNullOrWhiteSpace(RequirementText)
            ? "已填入演示 Agent 路径！请在「步骤 1」手动填写你的项目需求后，点击启动全自动流水线。"
            : "已填入演示 Agent 路径并保留你手动填写的需求，点击「启动全自动流水线」即可自动打开各 Agent 新会话执行！";
    }

    private void OpenTemplatesFolder()
    {
        var bundle = DemoAgentGenerator.EnsureTemplatesExist(AppContext.BaseDirectory);
        OpenFolderInExplorer(bundle.RootFolder);
    }

    private void OpenApiSettings()
    {
        var window = new ApiSettingsWindow(_globalApi)
        {
            Owner = Application.Current.MainWindow
        };

        if (window.ShowDialog() == true)
        {
            _globalApi = window.ResultSettings;
            OnPropertyChanged(nameof(ApiSummaryBadge));
            SavePersistedSettings();
        }
    }

    private void OpenGlobalPermissionsDialog()
    {
        var window = new SessionPermissionsWindow(
            "全局默认新会话权限策略",
            _defaultSessionPermissions,
            isStepScope: false,
            useCustomPermissions: true)
        {
            Owner = Application.Current.MainWindow
        };

        if (window.ShowDialog() == true)
        {
            _defaultSessionPermissions = window.ResultPermissions;
            NotifyPermissionBadges();
            SavePersistedSettings();
        }
    }

    private void SaveProfileToFile()
    {
        var dialog = new SaveFileDialog
        {
            Title = "导出当前流水线配置方案",
            Filter = "AgentFlow 配置 (*.agentflow.json)|*.agentflow.json|JSON 文件 (*.json)|*.json",
            FileName = $"{ProjectDeliveryService.SanitizeDirectoryName(ProjectName)}.agentflow.json"
        };

        if (dialog.ShowDialog() == true)
        {
            SettingsStore.Save(BuildSettingsSnapshot(), dialog.FileName);
            StatusBannerText = $"已保存配置方案：{Path.GetFileName(dialog.FileName)}";
        }
    }

    private void LoadProfileFromFile()
    {
        var dialog = new OpenFileDialog
        {
            Title = "导入流水线配置方案",
            Filter = "AgentFlow 配置 (*.agentflow.json;*.json)|*.agentflow.json;*.json|所有文件 (*.*)|*.*"
        };

        if (dialog.ShowDialog() == true)
        {
            var loaded = SettingsStore.Load(dialog.FileName);
            ApplySettingsSnapshot(loaded);
            SavePersistedSettings();
            StatusBannerText = $"已载入配置方案：{Path.GetFileName(dialog.FileName)}";
        }
    }

    private static void OpenFolderInExplorer(string? folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath)) return;
        if (!Directory.Exists(folderPath))
        {
            Directory.CreateDirectory(folderPath);
        }

        Process.Start(new ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = $"\"{folderPath}\"",
            UseShellExecute = true
        });
    }

    private static void DispatchUi(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            dispatcher.BeginInvoke(action);
        }
    }
}
