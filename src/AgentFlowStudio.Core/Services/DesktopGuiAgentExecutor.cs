using System.Diagnostics;
using System.Text;
using AgentFlowStudio.Core.Models;

namespace AgentFlowStudio.Core.Services;

public sealed class DesktopGuiAgentExecutor
{
    public async Task<AgentExecutionResult> ExecuteAsync(
        StepAgentConfig config,
        AgentExecutionContext context,
        Action<PipelineLogEntry> log,
        Action<DesktopAgentWaitRequest?>? onDesktopAgentWaiting,
        CancellationToken cancellationToken)
    {
        var rawAgentPath = config.Path.Trim();
        if (string.IsNullOrWhiteSpace(rawAgentPath) || !File.Exists(rawAgentPath))
        {
            return new AgentExecutionResult
            {
                Success = false,
                ExitCode = -1,
                SessionId = context.SessionId,
                ErrorText = $"找不到指定的桌面 Agent 软件：{rawAgentPath}"
            };
        }

        // Resolve Windows .lnk desktop shortcuts to their real target .exe so window matching & app profile work accurately
        var resolvedTarget = ExecutableInspector.TryResolveShortcutTarget(rawAgentPath);
        var agentPath = !string.IsNullOrWhiteSpace(resolvedTarget) && File.Exists(resolvedTarget)
            ? resolvedTarget
            : rawAgentPath;

        var agentName = Path.GetFileName(agentPath);
        var doneFlagPath = context.DoneFlagPath;
        if (!string.IsNullOrWhiteSpace(doneFlagPath) && File.Exists(doneFlagPath))
        {
            File.Delete(doneFlagPath);
        }

        log(new PipelineLogEntry
        {
            Stage = context.Stage,
            Level = PipelineLogLevel.Info,
            Message = $"识别为桌面软件 Agent [{agentName}] | 新会话 [{context.SessionId[..8]}] | 权限：{context.Permissions.PresetDisplayName()}"
        });

        // Launch or activate desktop GUI app without injecting broken CLI flags
        if (context.AutoOpenSessionWindow)
        {
            try
            {
                var launchArgs = string.IsNullOrWhiteSpace(config.ArgumentsTemplate)
                    ? string.Empty
                    : config.ArgumentsTemplate
                        .Replace("{workspace}", context.WorkspacePath, StringComparison.OrdinalIgnoreCase)
                        .Replace("{task_file}", context.TaskFilePath, StringComparison.OrdinalIgnoreCase)
                        .Replace("{spec_file}", context.SpecFilePath, StringComparison.OrdinalIgnoreCase)
                        .Replace("{session_id}", context.SessionId, StringComparison.OrdinalIgnoreCase);

                Process.Start(new ProcessStartInfo
                {
                    FileName = agentPath,
                    Arguments = launchArgs,
                    WorkingDirectory = context.WorkspacePath,
                    UseShellExecute = true
                });

                log(new PipelineLogEntry
                {
                    Stage = context.Stage,
                    Level = PipelineLogLevel.Info,
                    Message = $"已自动启动/唤起桌面软件：{agentName}，任务指令将自动复制到剪贴板。"
                });
            }
            catch (Exception ex)
            {
                return new AgentExecutionResult
                {
                    Success = false,
                    ExitCode = -1,
                    SessionId = context.SessionId,
                    ErrorText = $"无法启动桌面 Agent 软件 ({agentName})：{ex.Message}"
                };
            }
        }

        log(new PipelineLogEntry
        {
            Stage = context.Stage,
            Level = PipelineLogLevel.Info,
            Message = $"正在等待 [{agentName}] 完成当前步骤（超时限制：{StepAgentConfig.FormatTimeoutDisplay(config.TimeoutSeconds)}；检测到完成哨兵文件 {Path.GetFileName(doneFlagPath)} 将自动流转，也可点击界面确认按钮立即继续）..."
        });

        var dispatchPrompt = BuildDesktopDispatchPrompt(context);
        var waitRequest = new DesktopAgentWaitRequest
        {
            SessionId = context.SessionId,
            Stage = context.Stage,
            Round = context.Round,
            AgentPath = agentPath,
            AgentName = agentName,
            WorkspacePath = context.WorkspacePath,
            PromptText = dispatchPrompt,
            DoneFlagPath = doneFlagPath,
            SpecFilePath = context.SpecFilePath,
            AutoPasteAndSend = context.GuiAutoPasteAndSend && config.GuiAutoPasteAndSend,
            StartupDelaySeconds = context.GuiStartupDelaySeconds,
            TimeoutSeconds = config.TimeoutSeconds,
            NewSessionShortcut = string.IsNullOrWhiteSpace(config.GuiNewSessionShortcut) ? "自动" : config.GuiNewSessionShortcut.Trim(),
            Permissions = context.Permissions.Clone()
        };

        onDesktopAgentWaiting?.Invoke(waitRequest);

        try
        {
            var timeout = config.ResolveTimeout();
            using var timeoutCts = timeout == Timeout.InfiniteTimeSpan
                ? new CancellationTokenSource()
                : new CancellationTokenSource(timeout);
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

            var watchTask = WaitForDoneFlagFileAsync(doneFlagPath, linkedCts.Token);
            var manualTask = waitRequest.ManualCompletion.Task;

            var completedTask = await Task.WhenAny(watchTask, manualTask);

            string outputSummary;
            bool succeeded;

            if (completedTask == manualTask)
            {
                var signal = await manualTask;
                succeeded = signal.Passed;
                var verdictLine = string.IsNullOrWhiteSpace(signal.VerdictTag)
                    ? string.Empty
                    : $"\n<<<VERDICT:{signal.VerdictTag}>>>";
                outputSummary = $"[桌面 Agent 协同确认] {agentName} 已由用户确认完成。{signal.Note}{verdictLine}".Trim();
            }
            else
            {
                var flagContent = await watchTask;
                succeeded = true;
                var verdictLine = DeriveVerdictTagFromFlag(context.Stage, flagContent);
                outputSummary = $"[桌面 Agent 自动完成] 检测到 {agentName} 已写入完成标记 ({Path.GetFileName(doneFlagPath)})：\n{flagContent}\n{verdictLine}".Trim();
            }

            if (!string.IsNullOrWhiteSpace(context.SessionLogPath))
            {
                var logDir = Path.GetDirectoryName(context.SessionLogPath);
                if (!string.IsNullOrEmpty(logDir)) Directory.CreateDirectory(logDir);
                var logDoc = $"""
                    === AgentFlow 桌面软件 Agent 新会话记录 ===
                    Session ID : {context.SessionId}
                    Agent      : {agentPath}
                    Stage      : {PipelineLogEntry.StageLabel(context.Stage)} (第 {context.Round} 轮)
                    Permissions: {context.Permissions.PresetDisplayName()} ({context.Permissions.ToDisplaySummary()})
                    Done Flag  : {doneFlagPath}

                    --- 下发任务指令 ---
                    {context.PromptText}

                    --- 完成回执 ---
                    {outputSummary}
                    """;
                await File.WriteAllTextAsync(context.SessionLogPath, logDoc, new UTF8Encoding(false), CancellationToken.None);
            }

            log(new PipelineLogEntry
            {
                Stage = context.Stage,
                Level = succeeded ? PipelineLogLevel.Success : PipelineLogLevel.Warning,
                Message = $"桌面 Agent [{agentName}] 本轮会话已结束。"
            });

            return new AgentExecutionResult
            {
                Success = succeeded,
                ExitCode = succeeded ? 0 : 1,
                SessionId = context.SessionId,
                OutputText = outputSummary,
                ErrorText = succeeded ? string.Empty : outputSummary
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new AgentExecutionResult
            {
                Success = false,
                ExitCode = -2,
                SessionId = context.SessionId,
                ErrorText = $"等待桌面 Agent ({agentName}) 完成超时（已达 {StepAgentConfig.FormatTimeoutDisplay(config.TimeoutSeconds)}）。可在该步骤高级设置或顶部快捷栏调大超时分钟数，或设为「不限时」。"
            };
        }
        finally
        {
            onDesktopAgentWaiting?.Invoke(null);
        }
    }

    public static string BuildDesktopDispatchPrompt(AgentExecutionContext context)
    {
        // Keep short prompts verbatim; for large Coding / Testing prompts (which embed full specs or code snapshots),
        // dispatch a crisp file-referenced prompt to avoid choking Electron/WebView rich-text composers on Ctrl+V.
        if (context.PromptText.Length <= 2200 || string.IsNullOrWhiteSpace(context.TaskFilePath))
        {
            return context.PromptText;
        }

        if (context.Stage == PipelineStage.CodeImplementation)
        {
            return $"""
                【AgentFlow 流水线 · 步骤 3：代码编程】
                - 项目名称：{context.ProjectName}
                - 项目目录：{context.WorkspacePath}
                - 前沿方案文档：{context.SpecFilePath}
                - 完整任务说明：{context.TaskFilePath}
                - 权限策略：{context.Permissions.PresetDisplayName()}（{context.Permissions.ToDisplaySummary()}）

                请立即按以下步骤完成编程：
                1. 先阅读项目方案文档 `{context.SpecFilePath}`（完整任务书见 `{context.TaskFilePath}`）。
                2. 严格按照方案中的前沿架构与目录结构，在 `{context.WorkspacePath}` 内完整编写所有可运行的源代码、配置文件与自动化测试（严禁省略代码或写占位符）。
                3. 全部代码写入完毕后，请务必创建完成信号文件 `{context.DoneFlagPath}` 并写入内容 `DONE`，AgentFlow Studio 检测到该文件后将自动启动下一步「测试与 Bug 修复 Agent」。
                """;
        }

        if (context.Stage == PipelineStage.TestingAndBugFix)
        {
            return $"""
                【AgentFlow 流水线 · 步骤 4：测试与 Bug 修复（第 {context.Round} 轮）】
                - 项目名称：{context.ProjectName}
                - 项目目录：{context.WorkspacePath}
                - 前沿方案文档：{context.SpecFilePath}
                - 完整任务与测试详情：{context.TaskFilePath}
                - 权限策略：{context.Permissions.PresetDisplayName()}（{context.Permissions.ToDisplaySummary()}）

                请立即按以下步骤完成测试与修复：
                1. 先阅读 `{context.TaskFilePath}` 与 `{context.SpecFilePath}`，全面检查 `{context.WorkspacePath}` 中的所有源码并运行真实测试/语法检查。
                2. 若发现任何 Bug，直接修改源码修复并重新验证，直至确认 0 Bug 全部通过。
                3. 完成后请务必创建信号文件 `{context.DoneFlagPath}`：
                   - 全部通过无 Bug 写入：`PASS`
                   - 已修复需再复测一轮写入：`FIXED_RETEST`
                   - 存在阻塞问题写入：`FAIL`
                """;
        }

        return context.PromptText;
    }

    private static async Task<string> WaitForDoneFlagFileAsync(string doneFlagPath, CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!string.IsNullOrWhiteSpace(doneFlagPath) && File.Exists(doneFlagPath))
            {
                // Brief settle delay so the agent finishes flushing file writes
                await Task.Delay(300, cancellationToken);
                try
                {
                    return (await File.ReadAllTextAsync(doneFlagPath, Encoding.UTF8, cancellationToken)).Trim();
                }
                catch
                {
                    // File might still be locked briefly; retry on next poll
                }
            }

            await Task.Delay(500, cancellationToken);
        }
    }

    private static string DeriveVerdictTagFromFlag(PipelineStage stage, string flagContent)
    {
        if (stage != PipelineStage.TestingAndBugFix)
        {
            return string.Empty;
        }

        if (flagContent.Contains("<<<VERDICT:", StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        var upper = flagContent.Trim().ToUpperInvariant();
        if (upper.Contains("FIXED_RETEST") || upper.Contains("RETEST"))
        {
            return "<<<VERDICT:FIXED_RETEST>>>";
        }

        if (upper.Contains("FAIL") || upper.Contains("BUG"))
        {
            return "<<<VERDICT:FAIL>>>";
        }

        return "<<<VERDICT:PASS>>>";
    }
}
