using System.IO;
using System.Windows;
using AgentFlowStudio.Core.Models;

namespace AgentFlowStudio.App.Views;

public partial class AgentSessionWindow : Window
{
    public AgentSessionWindow(AgentSessionRecord session)
    {
        InitializeComponent();
        Title = $"[AgentFlow 新会话] {session.StageTitle} (第 {session.Round} 轮) | Session {session.ShortSessionId}";
        SessionTitleText.Text = $"{session.StageTitle} — 独立新会话（第 {session.Round} 轮）";
        SessionMetaText.Text = $"Session ID: {session.SessionId}  |  Agent: {Path.GetFileName(session.AgentPath)} ({session.EffectiveMode})";
        PermissionText.Text = $"生效权限：{session.PermissionSummary}";
        TranscriptBox.Text = $"[{session.StartedAt:HH:mm:ss}] 已为「{session.StageTitle}」创建全新独立会话 ({session.SessionId})。\n";
    }

    public void AppendLiveLine(string line)
    {
        TranscriptBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {line}\n");
        TranscriptBox.ScrollToEnd();
    }

    public void UpdateCompleted(AgentSessionRecord session)
    {
        StatusBadgeText.Text = session.Status;
        TranscriptBox.AppendText($"\n[{DateTime.Now:HH:mm:ss}] === 会话结束：{session.Status} ===\n");
        TranscriptBox.AppendText($"日志归档：{session.LogFilePath}\n");
        TranscriptBox.ScrollToEnd();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
