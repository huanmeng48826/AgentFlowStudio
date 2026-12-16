using System.Text;
using AgentFlowStudio.Core.Models;

namespace AgentFlowStudio.Core.Services;

public sealed class ProjectDeliveryService
{
    public async Task<(string DeliveredPath, string ReportPath, List<string> DeliveredFiles)> DeliverAsync(
        PipelineRequest request,
        string workspacePath,
        bool testsVerifiedPassed,
        IReadOnlyList<TestRoundResult> testRounds,
        IReadOnlyList<AgentSessionRecord> sessions,
        Action<PipelineLogEntry> log,
        CancellationToken cancellationToken)
    {
        if (!testsVerifiedPassed)
        {
            throw new InvalidOperationException("测试尚未全部通过，系统已阻止提交到目标文件夹。");
        }

        if (string.IsNullOrWhiteSpace(request.OutputFolderPath))
        {
            throw new InvalidOperationException("未指定交付目标文件夹路径。");
        }

        var fullWorkspace = Path.GetFullPath(workspacePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var outputRoot = Path.GetFullPath(request.OutputFolderPath.Trim()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        Directory.CreateDirectory(outputRoot);

        var safeProjectName = SanitizeDirectoryName(request.ProjectName);
        var destinationDir = request.CreateProjectSubfolder
            ? Path.Combine(outputRoot, safeProjectName)
            : outputRoot;
        var fullDestination = Path.GetFullPath(destinationDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        var isSameDirectory = string.Equals(fullWorkspace, fullDestination, StringComparison.OrdinalIgnoreCase);

        if (!isSameDirectory)
        {
            if (request.CreateProjectSubfolder && Directory.Exists(fullDestination))
            {
                if (request.OverwriteExistingOutput)
                {
                    log(new PipelineLogEntry
                    {
                        Stage = PipelineStage.Delivery,
                        Level = PipelineLogLevel.Info,
                        Message = $"目标目录已存在，将覆盖更新：{fullDestination}"
                    });
                    Directory.Delete(fullDestination, recursive: true);
                }
                else
                {
                    fullDestination = Path.Combine(outputRoot, $"{safeProjectName}_{DateTime.Now:yyyyMMdd_HHmmss}");
                    log(new PipelineLogEntry
                    {
                        Stage = PipelineStage.Delivery,
                        Level = PipelineLogLevel.Info,
                        Message = $"目标目录已存在，已自动创建新版本目录：{fullDestination}"
                    });
                }
            }

            Directory.CreateDirectory(fullDestination);
        }
        else
        {
            log(new PipelineLogEntry
            {
                Stage = PipelineStage.Delivery,
                Level = PipelineLogLevel.Info,
                Message = $"全流程存放目录与最终提交目录一致，将就地完成最终归档与验收报告生成：{fullDestination}"
            });
        }

        var deliveredFiles = new List<string>();
        foreach (var sourceFile in Directory.EnumerateFiles(fullWorkspace, "*", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relPath = Path.GetRelativePath(fullWorkspace, sourceFile);
            var normalizedRel = relPath.Replace('\\', '/');

            if (ShouldExcludeFromDelivery(normalizedRel, request.IncludeSpecAndReport, request.IncludeAllLifecycleFilesInDelivery))
            {
                continue;
            }

            if (!isSameDirectory)
            {
                var targetFile = Path.Combine(fullDestination, relPath);
                var targetParent = Path.GetDirectoryName(targetFile);
                if (!string.IsNullOrEmpty(targetParent))
                {
                    Directory.CreateDirectory(targetParent);
                }

                File.Copy(sourceFile, targetFile, overwrite: true);
            }

            deliveredFiles.Add(normalizedRel);
        }

        deliveredFiles.Sort(StringComparer.OrdinalIgnoreCase);

        var reportPath = string.Empty;
        if (request.IncludeSpecAndReport || request.IncludeAllLifecycleFilesInDelivery)
        {
            reportPath = Path.Combine(fullDestination, "DELIVERY_REPORT.md");
            var reportContent = BuildDeliveryReport(request, fullWorkspace, fullDestination, testRounds, sessions, deliveredFiles);
            await File.WriteAllTextAsync(reportPath, reportContent, new UTF8Encoding(false), cancellationToken);

            // Also keep a copy inside fullWorkspace if different
            if (!isSameDirectory)
            {
                await File.WriteAllTextAsync(Path.Combine(fullWorkspace, "DELIVERY_REPORT.md"), reportContent, new UTF8Encoding(false), cancellationToken);
            }

            if (!deliveredFiles.Contains("DELIVERY_REPORT.md", StringComparer.OrdinalIgnoreCase))
            {
                deliveredFiles.Add("DELIVERY_REPORT.md");
            }
        }

        log(new PipelineLogEntry
        {
            Stage = PipelineStage.Delivery,
            Level = PipelineLogLevel.Success,
            Message = $"项目已提交至目标文件夹：{fullDestination}（共 {deliveredFiles.Count} 个文件）"
        });

        return (fullDestination, reportPath, deliveredFiles);
    }

    public static string SanitizeDirectoryName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return $"Project_{DateTime.Now:yyyyMMdd_HHmmss}";
        }

        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Trim().Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray()).Trim('.', ' ');
        return string.IsNullOrWhiteSpace(cleaned) ? $"Project_{DateTime.Now:yyyyMMdd_HHmmss}" : cleaned;
    }

    private static bool ShouldExcludeFromDelivery(string normalizedRelativePath, bool includeSpec, bool includeLifecycle)
    {
        if (normalizedRelativePath.StartsWith(".agentflow/", StringComparison.OrdinalIgnoreCase) ||
            normalizedRelativePath.Equals(".agentflow", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Skip transient launcher shims & completion sentinel flags inside agent_sessions/
        if (normalizedRelativePath.StartsWith("agent_sessions/", StringComparison.OrdinalIgnoreCase))
        {
            var fileName = Path.GetFileName(normalizedRelativePath);
            if (fileName.StartsWith("launch_", StringComparison.OrdinalIgnoreCase) ||
                fileName.StartsWith("exit_", StringComparison.OrdinalIgnoreCase) ||
                fileName.EndsWith("_done.flag", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return !includeLifecycle;
        }

        if (!includeLifecycle && normalizedRelativePath.Equals("requirement.md", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!includeSpec && !includeLifecycle && normalizedRelativePath.Equals("docs/PROJECT_SPEC.md", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private static string BuildDeliveryReport(
        PipelineRequest request,
        string storageDir,
        string destinationDir,
        IReadOnlyList<TestRoundResult> testRounds,
        IReadOnlyList<AgentSessionRecord> sessions,
        IReadOnlyList<string> deliveredFiles)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# 项目全生命周期交付验收报告：{request.ProjectName}");
        sb.AppendLine();
        sb.AppendLine($"- **交付时间**：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"- **项目全流程存放目录**：`{storageDir}`");
        sb.AppendLine($"- **最终提交目录**：`{destinationDir}`");
        sb.AppendLine($"- **前沿架构优先策略**：{(request.PrioritizeFrontierArchitecture ? "✅ 已启用" : "未启用")}{(string.IsNullOrWhiteSpace(request.FrontierArchitectureHint) ? "" : $"（方向偏好：{request.FrontierArchitectureHint}）")}");
        sb.AppendLine($"- **联网搜索前沿架构**：{(request.SearchFrontierArchitecture ? "✅ 已开启（执行搜索）" : "已关闭（未搜索）")}");
        sb.AppendLine($"- **测试结论**：✅ 全部通过（无 Bug）");
        sb.AppendLine($"- **测试与修复轮次**：{testRounds.Count} 轮");
        sb.AppendLine();
        sb.AppendLine("## 各步骤 Agent 新会话与权限审计记录");
        sb.AppendLine();
        sb.AppendLine("| 步骤 | 轮次 | 新会话 ID | Agent 路径 | 权限策略 | 状态 |");
        sb.AppendLine("| :--- | :--- | :--- | :--- | :--- | :--- |");
        foreach (var s in sessions)
        {
            sb.AppendLine($"| {s.StageTitle} | 第 {s.Round} 轮 | `{s.ShortSessionId}` | `{Path.GetFileName(s.AgentPath)}` | {s.PermissionSummary} | {s.Status} |");
        }

        sb.AppendLine();
        sb.AppendLine("## 测试与修复记录");
        sb.AppendLine();
        foreach (var round in testRounds)
        {
            var badge = round.Passed ? "✅ 通过" : round.NeedsRetest ? "🔧 已修复待复测" : "❌ 发现问题";
            sb.AppendLine($"### 第 {round.Round} 轮 — {badge}");
            if (round.TestCommandExitCode.HasValue)
            {
                sb.AppendLine($"- 测试命令退出码：`{round.TestCommandExitCode.Value}`");
            }

            if (round.ModifiedFiles.Count > 0)
            {
                sb.AppendLine($"- 修复变更文件：{string.Join(", ", round.ModifiedFiles.Select(f => $"`{f}`"))}");
            }

            if (!string.IsNullOrWhiteSpace(round.AgentSummary))
            {
                var brief = round.AgentSummary.Length > 600 ? round.AgentSummary[..600] + "..." : round.AgentSummary;
                sb.AppendLine("```text");
                sb.AppendLine(brief.Trim());
                sb.AppendLine("```");
            }

            sb.AppendLine();
        }

        sb.AppendLine("## 交付文件清单");
        sb.AppendLine();
        foreach (var file in deliveredFiles)
        {
            sb.AppendLine($"- `{file}`");
        }

        return sb.ToString();
    }
}
