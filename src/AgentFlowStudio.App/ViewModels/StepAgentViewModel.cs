using System.IO;
using System.Windows;
using AgentFlowStudio.App.Views;
using AgentFlowStudio.Core.Models;
using Microsoft.Win32;

namespace AgentFlowStudio.App.ViewModels;

public sealed class StepAgentViewModel : ViewModelBase
{
    private readonly Func<SessionPermissionSettings> _getGlobalPermissions;
    private readonly Func<GlobalApiSettings> _getGlobalApi;
    private readonly string _defaultConfigFileName;
    private readonly string _defaultSystemPrompt;
    private string _path = string.Empty;
    private AgentMode _mode = AgentMode.AutoDetect;
    private string _argumentsTemplate = string.Empty;
    private bool _passPromptViaStdin;
    private int _timeoutSeconds = StepAgentConfig.DefaultTimeoutSeconds;
    private bool _autoOpenNewSession = true;
    private bool _closeSessionWindowOnExit = true;
    private bool _guiAutoPasteAndSend = true;
    private string _guiNewSessionShortcut = "自动";
    private bool _useCustomPermissions;
    private SessionPermissionSettings _permissions = SessionPermissionSettings.FromPreset(SessionPermissionPreset.DevAndTest);

    public string StepTitle { get; }
    public string StepBadge { get; }
    public string Description { get; }

    public RelayCommand BrowseCommand { get; }
    public RelayCommand ConfigurePermissionsCommand { get; }
    public RelayCommand ApplyShortcutAutoCommand { get; }
    public RelayCommand ApplyShortcutCtrlNCommand { get; }
    public RelayCommand ApplyShortcutCtrlShiftLCommand { get; }
    public RelayCommand ApplyShortcutCtrlShiftNCommand { get; }
    public RelayCommand ApplyShortcutCtrlLCommand { get; }
    public RelayCommand ApplyShortcutNoneCommand { get; }
    public RelayCommand ApplyTimeout30MinCommand { get; }
    public RelayCommand ApplyTimeout60MinCommand { get; }
    public RelayCommand ApplyTimeout120MinCommand { get; }
    public RelayCommand ApplyTimeoutUnlimitedCommand { get; }
    public RelayCommand ApplyClaudePresetCommand { get; }
    public RelayCommand ApplyCodexPresetCommand { get; }
    public RelayCommand ApplyGeminiPresetCommand { get; }
    public RelayCommand ApplyAgyPresetCommand { get; }
    public RelayCommand ApplyOpenCodePresetCommand { get; }
    public RelayCommand ApplyAiderPresetCommand { get; }
    public RelayCommand ApplyQwenPresetCommand { get; }
    public RelayCommand ApplyScriptPresetCommand { get; }

    public StepAgentViewModel(
        string stepBadge,
        string stepTitle,
        string description,
        string defaultConfigFileName,
        string defaultSystemPrompt,
        Func<SessionPermissionSettings> getGlobalPermissions,
        Func<GlobalApiSettings> getGlobalApi)
    {
        StepBadge = stepBadge;
        StepTitle = stepTitle;
        Description = description;
        _defaultConfigFileName = defaultConfigFileName;
        _defaultSystemPrompt = defaultSystemPrompt;
        _getGlobalPermissions = getGlobalPermissions;
        _getGlobalApi = getGlobalApi;

        BrowseCommand = new RelayCommand(BrowseAgentFile);
        ConfigurePermissionsCommand = new RelayCommand(OpenPermissionsDialog);
        ApplyShortcutAutoCommand = new RelayCommand(() => GuiNewSessionShortcut = "自动");
        ApplyShortcutCtrlNCommand = new RelayCommand(() => GuiNewSessionShortcut = "Ctrl+N");
        ApplyShortcutCtrlShiftLCommand = new RelayCommand(() => GuiNewSessionShortcut = "Ctrl+Shift+L");
        ApplyShortcutCtrlShiftNCommand = new RelayCommand(() => GuiNewSessionShortcut = "Ctrl+Shift+N");
        ApplyShortcutCtrlLCommand = new RelayCommand(() => GuiNewSessionShortcut = "Ctrl+L");
        ApplyShortcutNoneCommand = new RelayCommand(() => GuiNewSessionShortcut = "无");
        ApplyTimeout30MinCommand = new RelayCommand(() => TimeoutSeconds = 1800);
        ApplyTimeout60MinCommand = new RelayCommand(() => TimeoutSeconds = 3600);
        ApplyTimeout120MinCommand = new RelayCommand(() => TimeoutSeconds = 7200);
        ApplyTimeoutUnlimitedCommand = new RelayCommand(() => TimeoutSeconds = 0);
        ApplyClaudePresetCommand = new RelayCommand(() =>
        {
            var perm = GetEffectivePermissions();
            ArgumentsTemplate = $"-p --session-id {{session_id}} {StepAgentConfig.BuildClaudePermissionFlags(perm)}".Trim();
            PassPromptViaStdin = true;
            Mode = AgentMode.CliExecutable;
        });
        ApplyCodexPresetCommand = new RelayCommand(() =>
        {
            var perm = GetEffectivePermissions();
            ArgumentsTemplate = $"exec {StepAgentConfig.BuildCodexPermissionFlags(perm)} -".Trim();
            PassPromptViaStdin = true;
            Mode = AgentMode.CliExecutable;
        });
        ApplyGeminiPresetCommand = new RelayCommand(() => ApplyCliPresetByName("gemini"));
        ApplyAgyPresetCommand = new RelayCommand(() => ApplyCliPresetByName("agy"));
        ApplyOpenCodePresetCommand = new RelayCommand(() => ApplyCliPresetByName("opencode"));
        ApplyAiderPresetCommand = new RelayCommand(() => ApplyCliPresetByName("aider"));
        ApplyQwenPresetCommand = new RelayCommand(() => ApplyCliPresetByName("qwen"));
        ApplyScriptPresetCommand = new RelayCommand(() =>
        {
            ArgumentsTemplate = "--session-id \"{session_id}\" --task-file \"{task_file}\" --workspace \"{workspace}\" --step \"{step}\"";
            PassPromptViaStdin = false;
            Mode = AgentMode.AutoDetect;
        });
    }

    private void ApplyCliPresetByName(string cliName)
    {
        var adapter = Core.Services.AgentAdapterRegistry.ResolveCliAdapter(cliName, GetEffectivePermissions());
        ArgumentsTemplate = adapter.ArgumentsTemplate;
        PassPromptViaStdin = adapter.UseStdin;
        Mode = AgentMode.CliExecutable;
        if (string.IsNullOrWhiteSpace(AgentPath))
        {
            AgentPath = cliName;
        }
    }

    public string AgentPath
    {
        get => _path;
        set
        {
            if (SetField(ref _path, value))
            {
                OnPropertyChanged(nameof(EffectiveModeBadge));
                OnPropertyChanged(nameof(PathStatusHint));
            }
        }
    }

    public AgentMode Mode
    {
        get => _mode;
        set
        {
            if (SetField(ref _mode, value))
            {
                OnPropertyChanged(nameof(ModeIndex));
                OnPropertyChanged(nameof(EffectiveModeBadge));
            }
        }
    }

    public int ModeIndex
    {
        get => (int)_mode;
        set => Mode = value switch
        {
            1 => AgentMode.CliExecutable,
            2 => AgentMode.ConfigFile,
            3 => AgentMode.DesktopGuiApp,
            _ => AgentMode.AutoDetect
        };
    }

    public string ArgumentsTemplate
    {
        get => _argumentsTemplate;
        set => SetField(ref _argumentsTemplate, value);
    }

    public bool PassPromptViaStdin
    {
        get => _passPromptViaStdin;
        set => SetField(ref _passPromptViaStdin, value);
    }

    public int TimeoutSeconds
    {
        get => _timeoutSeconds;
        set
        {
            var normalized = value <= 0 ? 0 : Math.Clamp(value, 10, StepAgentConfig.MaxTimeoutSeconds);
            if (SetField(ref _timeoutSeconds, normalized))
            {
                OnPropertyChanged(nameof(TimeoutMinutes));
                OnPropertyChanged(nameof(TimeoutBadge));
            }
        }
    }

    public int TimeoutMinutes
    {
        get => _timeoutSeconds <= 0 ? 0 : Math.Max(1, (int)Math.Ceiling(_timeoutSeconds / 60.0));
        set
        {
            var seconds = value <= 0 ? 0 : Math.Clamp(value, 1, StepAgentConfig.MaxTimeoutSeconds / 60) * 60;
            TimeoutSeconds = seconds;
        }
    }

    public string TimeoutBadge => $"⏱ {StepAgentConfig.FormatTimeoutDisplay(_timeoutSeconds)}";

    public bool AutoOpenNewSession
    {
        get => _autoOpenNewSession;
        set => SetField(ref _autoOpenNewSession, value);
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

    public string GuiNewSessionShortcut
    {
        get => _guiNewSessionShortcut;
        set => SetField(ref _guiNewSessionShortcut, value);
    }

    public bool UseCustomPermissions
    {
        get => _useCustomPermissions;
        set
        {
            if (SetField(ref _useCustomPermissions, value))
            {
                OnPropertyChanged(nameof(PermissionBadge));
            }
        }
    }

    public SessionPermissionSettings Permissions
    {
        get => _permissions;
        set
        {
            _permissions = value.Clone();
            OnPropertyChanged();
            OnPropertyChanged(nameof(PermissionBadge));
        }
    }

    public string EffectiveModeBadge
    {
        get
        {
            if (string.IsNullOrWhiteSpace(AgentPath))
            {
                return "未指定";
            }

            var cfg = ToConfig();
            return cfg.ResolveEffectiveMode() switch
            {
                AgentMode.DesktopGuiApp => $"桌面 · {Core.Services.AgentAdapterRegistry.ResolveDesktopProfile(Services.DesktopWindowHelper.ResolveEffectiveExePath(AgentPath)).DisplayName}",
                AgentMode.ConfigFile => "配置/API 模式",
                _ => $"CLI · {Core.Services.AgentAdapterRegistry.ResolveCliAdapter(AgentPath, GetEffectivePermissions()).DisplayName}"
            };
        }
    }

    public string PermissionBadge
    {
        get
        {
            var effective = GetEffectivePermissions();
            return UseCustomPermissions
                ? $"独立权限：{effective.PresetDisplayName()}"
                : $"遵循全局：{effective.PresetDisplayName()}";
        }
    }

    public string PathStatusHint
    {
        get
        {
            if (string.IsNullOrWhiteSpace(AgentPath))
            {
                return "支持 .exe/.cmd/.bat/.ps1/.py/.js 或 .json/.md 配置文件";
            }

            return File.Exists(AgentPath.Trim())
                ? $"已就绪：{Path.GetFileName(AgentPath.Trim())}"
                : "提示：若为 PATH 中的命令（如 claude / codex / gemini）可直接填写名称";
        }
    }

    public void NotifyGlobalPermissionsChanged() => OnPropertyChanged(nameof(PermissionBadge));

    public SessionPermissionSettings GetEffectivePermissions() =>
        UseCustomPermissions ? _permissions : _getGlobalPermissions();

    public void LoadFromConfig(StepAgentConfig? config)
    {
        if (config is null) return;
        AgentPath = config.Path ?? string.Empty;
        Mode = config.Mode;
        ArgumentsTemplate = config.ArgumentsTemplate ?? string.Empty;
        PassPromptViaStdin = config.PassPromptViaStdin;
        TimeoutSeconds = config.TimeoutSeconds < 0 ? StepAgentConfig.DefaultTimeoutSeconds : config.TimeoutSeconds;
        AutoOpenNewSession = config.AutoOpenNewSession;
        CloseSessionWindowOnExit = config.CloseSessionWindowOnExit;
        GuiAutoPasteAndSend = config.GuiAutoPasteAndSend;
        GuiNewSessionShortcut = string.IsNullOrWhiteSpace(config.GuiNewSessionShortcut) ? "自动" : config.GuiNewSessionShortcut;
        UseCustomPermissions = config.UseCustomPermissions;
        Permissions = config.Permissions ?? SessionPermissionSettings.FromPreset(SessionPermissionPreset.DevAndTest);
    }

    public StepAgentConfig ToConfig() => new()
    {
        Path = AgentPath.Trim(),
        Mode = Mode,
        ArgumentsTemplate = ArgumentsTemplate.Trim(),
        PassPromptViaStdin = PassPromptViaStdin,
        TimeoutSeconds = TimeoutSeconds,
        AutoOpenNewSession = AutoOpenNewSession,
        CloseSessionWindowOnExit = CloseSessionWindowOnExit,
        GuiAutoPasteAndSend = GuiAutoPasteAndSend,
        GuiNewSessionShortcut = string.IsNullOrWhiteSpace(GuiNewSessionShortcut) ? "自动" : GuiNewSessionShortcut.Trim(),
        UseCustomPermissions = UseCustomPermissions,
        Permissions = _permissions.Clone()
    };

    private void OpenConfigEditorDialog()
    {
        var win = new AgentConfigEditorWindow(
            StepTitle,
            _defaultConfigFileName,
            _defaultSystemPrompt,
            AgentPath,
            _getGlobalApi())
        {
            Owner = Application.Current.MainWindow
        };

        if (win.ShowDialog() == true && !string.IsNullOrWhiteSpace(win.SavedFilePath))
        {
            AgentPath = win.SavedFilePath;
            Mode = AgentMode.AutoDetect;
        }
    }

    private void OpenPermissionsDialog()
    {
        var current = UseCustomPermissions ? _permissions : _getGlobalPermissions();
        var win = new SessionPermissionsWindow($"设置「{StepTitle}」新会话权限", current, isStepScope: true, useCustomPermissions: UseCustomPermissions)
        {
            Owner = Application.Current.MainWindow
        };

        if (win.ShowDialog() == true)
        {
            UseCustomPermissions = win.ResultUseCustomPermissions;
            if (UseCustomPermissions)
            {
                Permissions = win.ResultPermissions;
            }
            else
            {
                OnPropertyChanged(nameof(PermissionBadge));
            }
        }
    }

    private void BrowseAgentFile()
    {
        var dialog = new OpenFileDialog
        {
            Title = $"选择「{StepTitle}」Agent 程序或配置文件",
            Filter = "所有支持的 Agent 文件|*.exe;*.lnk;*.cmd;*.bat;*.ps1;*.py;*.js;*.mjs;*.json;*.md;*.txt|" +
                     "桌面软件与快捷方式 (*.exe;*.lnk)|*.exe;*.lnk|" +
                     "本地程序/脚本 (*.exe;*.cmd;*.bat;*.ps1;*.py;*.js)|*.exe;*.cmd;*.bat;*.ps1;*.py;*.js;*.mjs|" +
                     "Agent 配置文件/提示词 (*.json;*.md;*.txt)|*.json;*.md;*.txt|" +
                     "所有文件 (*.*)|*.*"
        };

        if (!string.IsNullOrWhiteSpace(AgentPath))
        {
            var dir = Path.GetDirectoryName(AgentPath);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                dialog.InitialDirectory = dir;
            }
        }

        if (dialog.ShowDialog() == true)
        {
            AgentPath = dialog.FileName;
            if (Services.DesktopWindowHelper.IsIdeAgentApp(dialog.FileName) &&
                GuiNewSessionShortcut.Equals("Ctrl+N", StringComparison.OrdinalIgnoreCase))
            {
                GuiNewSessionShortcut = "自动";
            }
        }
    }
}
