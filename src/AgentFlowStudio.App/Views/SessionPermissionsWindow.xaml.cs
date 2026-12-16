using System.Windows;
using AgentFlowStudio.Core.Models;

namespace AgentFlowStudio.App.Views;

public partial class SessionPermissionsWindow : Window
{
    private readonly bool _isStepScope;
    private bool _suppressFlagEvent;
    private SessionPermissionPreset _currentPreset;

    public SessionPermissionSettings ResultPermissions { get; private set; }
    public bool ResultUseCustomPermissions { get; private set; }

    public SessionPermissionsWindow(
        string scopeTitle,
        SessionPermissionSettings current,
        bool isStepScope,
        bool useCustomPermissions = true)
    {
        InitializeComponent();
        _isStepScope = isStepScope;
        HeaderTitle.Text = scopeTitle;
        ResultPermissions = current.Clone();
        ResultUseCustomPermissions = useCustomPermissions;
        _currentPreset = current.Preset;

        UseCustomCheck.Visibility = isStepScope ? Visibility.Visible : Visibility.Collapsed;
        UseCustomCheck.IsChecked = !isStepScope || useCustomPermissions;

        ApplyToUi(ResultPermissions);
        UpdateFlagsPanelEnabled();
    }

    private void ApplyToUi(SessionPermissionSettings p)
    {
        _suppressFlagEvent = true;
        _currentPreset = p.Preset;
        AllowReadCheck.IsChecked = p.AllowFileRead;
        AllowWriteCheck.IsChecked = p.AllowFileWrite;
        AllowShellCheck.IsChecked = p.AllowShellExecute;
        AllowNetworkCheck.IsChecked = p.AllowNetworkAccess;
        AutoApproveCheck.IsChecked = p.AutoApproveActions;
        RestrictDirCheck.IsChecked = p.RestrictToProjectFolder;
        _suppressFlagEvent = false;
        UpdatePreview();
    }

    private SessionPermissionSettings ReadFromUi() => new()
    {
        Preset = _currentPreset,
        AllowFileRead = AllowReadCheck.IsChecked == true,
        AllowFileWrite = AllowWriteCheck.IsChecked == true,
        AllowShellExecute = AllowShellCheck.IsChecked == true,
        AllowNetworkAccess = AllowNetworkCheck.IsChecked == true,
        AutoApproveActions = AutoApproveCheck.IsChecked == true,
        RestrictToProjectFolder = RestrictDirCheck.IsChecked == true
    };

    private void UpdatePreview()
    {
        var p = ReadFromUi();
        var claude = StepAgentConfig.BuildClaudePermissionFlags(p);
        var codex = StepAgentConfig.BuildCodexPermissionFlags(p);
        var gemini = StepAgentConfig.BuildGeminiPermissionFlags(p);

        PreviewText.Text =
            $"当前档位：{p.PresetDisplayName()}（{p.ToDisplaySummary()}）\n" +
            $"• Claude CLI: --session-id <uuid> {claude}\n" +
            $"• Codex CLI : exec {codex} -\n" +
            $"• Gemini CLI: {(string.IsNullOrEmpty(gemini) ? "(默认受控确认)" : gemini)}\n" +
            $"• 脚本/API  : 注入 AGENTFLOW_PERM_* 环境变量并实时拦截未授权写文件/联网/命令";
    }

    private void UpdateFlagsPanelEnabled()
    {
        FlagsPanel.IsEnabled = !_isStepScope || UseCustomCheck.IsChecked == true;
    }

    private void OnCustomToggleChanged(object sender, RoutedEventArgs e) => UpdateFlagsPanelEnabled();

    private void OnFlagChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressFlagEvent) return;
        _currentPreset = SessionPermissionPreset.Custom;
        UpdatePreview();
    }

    private void OnPresetReadOnly(object sender, RoutedEventArgs e) =>
        ApplyToUi(SessionPermissionSettings.FromPreset(SessionPermissionPreset.ReadOnly));

    private void OnPresetWorkspaceWrite(object sender, RoutedEventArgs e) =>
        ApplyToUi(SessionPermissionSettings.FromPreset(SessionPermissionPreset.WorkspaceWrite));

    private void OnPresetDevAndTest(object sender, RoutedEventArgs e) =>
        ApplyToUi(SessionPermissionSettings.FromPreset(SessionPermissionPreset.DevAndTest));

    private void OnPresetFullAuto(object sender, RoutedEventArgs e) =>
        ApplyToUi(SessionPermissionSettings.FromPreset(SessionPermissionPreset.FullAuto));

    private void OnSave(object sender, RoutedEventArgs e)
    {
        ResultUseCustomPermissions = !_isStepScope || UseCustomCheck.IsChecked == true;
        ResultPermissions = ReadFromUi();
        DialogResult = true;
        Close();
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
