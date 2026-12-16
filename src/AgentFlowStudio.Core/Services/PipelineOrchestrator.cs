using System.Diagnostics;
using System.Text;
using System.Text.Json;
using AgentFlowStudio.Core.Models;

namespace AgentFlowStudio.Core.Services;

public sealed class PipelineOrchestrator
{
    private readonly CliAgentExecutor _cliExecutor;
    private readonly ConfigApiAgentExecutor _configExecutor;
    private readonly DesktopGuiAgentExecutor _desktopGuiExecutor;
    private readonly ProjectDeliveryService _deliveryService;

    private static readonly JsonSerializerOptions ManifestJsonOptions = new()
    {
        WriteIndented = true
    };

    public PipelineOrchestrator(
        CliAgentExecutor? cliExecutor = null,
        ConfigApiAgentExecutor? configExecutor = null,
        DesktopGuiAgentExecutor? desktopGuiExecutor = null,
        ProjectDeliveryService? deliveryService = null)
    {
        _cliExecutor = cliExecutor ?? new CliAgentExecutor();
        _configExecutor = configExecutor ?? new ConfigApiAgentExecutor();
        _desktopGuiExecutor = desktopGuiExecutor ?? new DesktopGuiAgentExecutor();
        _deliveryService = deliveryService ?? new ProjectDeliveryService();
    }

    public async Task<PipelineResult> RunAsync(
        PipelineRequest request,
        Action<PipelineLogEntry>? onLog = null,
        Action<StageStateChangedEvent>? onStageChanged = null,
        Action<string>? onSpecUpdated = null,
        Action<string>? onWorkspaceUpdated = null,
        Action<TestRoundResult>? onTestRoundCompleted = null,
        Action<AgentSessionRecord>? onSessionStarted = null,
        Action<AgentSessionRecord>? onSessionUpdated = null,
        Action<string, string>? onSessionLiveEvent = null,
        Action<DesktopAgentWaitRequest?>? onDesktopAgentWaiting = null,
        CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        var log = onLog ?? (_ => { });
        var stageChanged = onStageChanged ?? (_ => { });
        var result = new PipelineResult();

        try
        {
            // Stage 1: Validate manually entered requirement & initialize user-selected full-lifecycle folder
            stageChanged(new StageStateChangedEvent
            {
                Stage = PipelineStage.RequirementInput,
                Status = StageStatus.Running,
                Detail = "正在校验手动输入的需求、权限与存放路径..."
            });

            var validationError = ValidateRequest(request);
            if (validationError is not null)
            {
                stageChanged(new StageStateChangedEvent
                {
                    Stage = PipelineStage.RequirementInput,
                    Status = StageStatus.Failed,
                    Detail = validationError
                });
                log(new PipelineLogEntry
                {
                    Stage = PipelineStage.RequirementInput,
                    Level = PipelineLogLevel.Error,
                    Message = validationError
                });
                result.ErrorMessage = validationError;
                return result;
            }

            var safeProjectName = ProjectDeliveryService.SanitizeDirectoryName(request.ProjectName);
            var workspacePath = ResolveProjectStorageDirectory(request, safeProjectName);
            var sessionsDir = Path.Combine(workspacePath, "agent_sessions");
            var docsDir = Path.Combine(workspacePath, "docs");
            var specFilePath = Path.Combine(docsDir, "PROJECT_SPEC.md");
            var requirementFilePath = Path.Combine(workspacePath, "requirement.md");

            Directory.CreateDirectory(workspacePath);
            Directory.CreateDirectory(sessionsDir);
            Directory.CreateDirectory(docsDir);

            await File.WriteAllTextAsync(
                requirementFilePath,
                BuildRequirementMarkdown(request),
                new UTF8Encoding(false),
                cancellationToken);

            result.WorkspacePath = workspacePath;
            result.SpecFilePath = specFilePath;

            log(new PipelineLogEntry
            {
                Stage = PipelineStage.RequirementInput,
                Level = PipelineLogLevel.Success,
                Message = $"项目全流程存放目录初始化完成（从开始到落地所有文件将存于此）：{workspacePath}"
            });

            stageChanged(new StageStateChangedEvent
            {
                Stage = PipelineStage.RequirementInput,
                Status = StageStatus.Passed,
                Detail = $"已保存 requirement.md"
            });

            onWorkspaceUpdated?.Invoke(workspacePath);

            // Stage 2: Requirement Analysis & Frontier Architecture Spec Writing
            var analysisPerms = request.AnalysisAgent.ResolveEffectivePermissions(request.DefaultSessionPermissions);
            stageChanged(new StageStateChangedEvent
            {
                Stage = PipelineStage.RequirementAnalysis,
                Status = StageStatus.Running,
                Detail = request.SearchFrontierArchitecture
                    ? "正在开启新会话：联网搜索前沿架构并编写方案文档..."
                    : request.PrioritizeFrontierArchitecture
                        ? "正在开启新会话：基于现有知识进行前沿架构选型并编写方案..."
                        : "正在开启新会话：编写需求分析与技术方案..."
            });

            var analysisDoneFlag = Path.Combine(sessionsDir, "step2_analysis_r1_done.flag");
            var analysisIsGui = request.AnalysisAgent.ResolveEffectiveMode() == AgentMode.DesktopGuiApp;
            var analysisPrompt = BuildAnalysisPrompt(request, specFilePath, analysisPerms, analysisIsGui ? analysisDoneFlag : null);
            var (analysisResult, analysisSession) = await RunAgentSessionAsync(
                request,
                request.AnalysisAgent,
                PipelineStage.RequirementAnalysis,
                "analysis",
                1,
                workspacePath,
                sessionsDir,
                analysisDoneFlag,
                specFilePath,
                analysisPrompt,
                analysisPerms,
                log,
                onSessionStarted,
                onSessionUpdated,
                onSessionLiveEvent,
                onDesktopAgentWaiting,
                cancellationToken);

            result.Sessions.Add(analysisSession);

            if (!analysisResult.Success)
            {
                var err = $"需求分析与前沿架构方案编写失败：{FirstNonEmpty(analysisResult.ErrorText, analysisResult.OutputText, $"退出码 {analysisResult.ExitCode}")}";
                FailStage(PipelineStage.RequirementAnalysis, err, stageChanged, log);
                result.ErrorMessage = err;
                return result;
            }

            if (!File.Exists(specFilePath) || new FileInfo(specFilePath).Length == 0)
            {
                // Auto-discover any newly created .md/.txt spec document in project folder when a desktop agent saves under another filename
                var adoptedPath = await TryAutoAdoptSpecDocumentAsync(workspacePath, specFilePath, cancellationToken);
                if (adoptedPath is not null)
                {
                    log(new PipelineLogEntry
                    {
                        Stage = PipelineStage.RequirementAnalysis,
                        Level = PipelineLogLevel.Info,
                        Message = $"已自动识别方案文档 `{adoptedPath}` 并归档为 docs/PROJECT_SPEC.md"
                    });
                }
            }

            if (!File.Exists(specFilePath) || new FileInfo(specFilePath).Length == 0)
            {
                if (!analysisIsGui &&
                    !string.IsNullOrWhiteSpace(analysisResult.OutputText) &&
                    !ExecutableInspector.LooksLikeLauncherStubOutput(analysisResult.OutputText))
                {
                    await File.WriteAllTextAsync(specFilePath, analysisResult.OutputText, new UTF8Encoding(false), cancellationToken);
                }
                else
                {
                    var err = analysisIsGui
                        ? $"桌面 Agent ({Path.GetFileName(request.AnalysisAgent.Path)}) 结束后，未在项目目录找到方案文档 ({specFilePath} 或其他 .md/.txt 文档)。你也可以复制其回复后点击「从剪贴板保存方案并继续」。"
                        : "需求分析 Agent 仅输出了桌面启动器日志而未生成真实方案文档 (docs/PROJECT_SPEC.md)。若该程序是桌面软件（如 WorkBuddy / Antigravity），请将调用模式设为「桌面 Agent 软件」。";
                    FailStage(PipelineStage.RequirementAnalysis, err, stageChanged, log);
                    result.ErrorMessage = err;
                    return result;
                }
            }

            var specContent = await File.ReadAllTextAsync(specFilePath, cancellationToken);
            onSpecUpdated?.Invoke(specContent);
            onWorkspaceUpdated?.Invoke(workspacePath);

            log(new PipelineLogEntry
            {
                Stage = PipelineStage.RequirementAnalysis,
                Level = PipelineLogLevel.Success,
                Message = $"前沿架构方案文档已生成：docs/PROJECT_SPEC.md（{specContent.Length} 字符，会话 {analysisSession.ShortSessionId}）"
            });

            stageChanged(new StageStateChangedEvent
            {
                Stage = PipelineStage.RequirementAnalysis,
                Status = StageStatus.Passed,
                Detail = $"新会话 {analysisSession.ShortSessionId} 完成方案文档"
            });

            // Stage 3: Code Implementation
            var codingPerms = request.CodingAgent.ResolveEffectivePermissions(request.DefaultSessionPermissions);
            stageChanged(new StageStateChangedEvent
            {
                Stage = PipelineStage.CodeImplementation,
                Status = StageStatus.Running,
                Detail = $"正在开启新会话：{Path.GetFileName(request.CodingAgent.Path)} 编写代码..."
            });

            var preCodeSnapshot = CaptureWorkspaceSnapshot(workspacePath);
            var codingDoneFlag = Path.Combine(sessionsDir, "step3_coding_r1_done.flag");
            var codingIsGui = request.CodingAgent.ResolveEffectiveMode() == AgentMode.DesktopGuiApp;
            var codingPrompt = BuildCodingPrompt(request, specContent, workspacePath, codingPerms, codingIsGui ? codingDoneFlag : null);
            var (codingResult, codingSession) = await RunAgentSessionAsync(
                request,
                request.CodingAgent,
                PipelineStage.CodeImplementation,
                "coding",
                1,
                workspacePath,
                sessionsDir,
                codingDoneFlag,
                specFilePath,
                codingPrompt,
                codingPerms,
                log,
                onSessionStarted,
                onSessionUpdated,
                onSessionLiveEvent,
                onDesktopAgentWaiting,
                cancellationToken);

            result.Sessions.Add(codingSession);

            if (!codingResult.Success)
            {
                var err = $"代码编程阶段失败：{FirstNonEmpty(codingResult.ErrorText, codingResult.OutputText, $"退出码 {codingResult.ExitCode}")}";
                FailStage(PipelineStage.CodeImplementation, err, stageChanged, log);
                result.ErrorMessage = err;
                return result;
            }

            var postCodeSnapshot = CaptureWorkspaceSnapshot(workspacePath);
            var codedFiles = DiffSnapshots(preCodeSnapshot, postCodeSnapshot);
            onWorkspaceUpdated?.Invoke(workspacePath);

            var existingNonDocCount = postCodeSnapshot.Keys.Count(k => !k.Equals("docs/PROJECT_SPEC.md", StringComparison.OrdinalIgnoreCase));
            if (codedFiles.Count == 0 && codingResult.WrittenFiles.Count == 0 && !(codingIsGui && existingNonDocCount > 0))
            {
                var err = "代码编程 Agent 新会话执行完毕，但未在项目目录生成任何代码文件。";
                FailStage(PipelineStage.CodeImplementation, err, stageChanged, log);
                result.ErrorMessage = err;
                return result;
            }

            var totalCreated = codedFiles.Count > 0
                ? codedFiles.Count
                : codingResult.WrittenFiles.Count > 0
                    ? codingResult.WrittenFiles.Count
                    : existingNonDocCount;
            log(new PipelineLogEntry
            {
                Stage = PipelineStage.CodeImplementation,
                Level = PipelineLogLevel.Success,
                Message = $"代码编程完成，共生成/更新 {totalCreated} 个文件（会话 {codingSession.ShortSessionId}）。"
            });

            stageChanged(new StageStateChangedEvent
            {
                Stage = PipelineStage.CodeImplementation,
                Status = StageStatus.Passed,
                Detail = $"新会话 {codingSession.ShortSessionId} 生成 {totalCreated} 个文件"
            });

            // Stage 4: Testing & Bug-Fix Loop
            var testingPerms = request.TestingAgent.ResolveEffectivePermissions(request.DefaultSessionPermissions);
            var maxRounds = Math.Clamp(request.MaxFixRounds, 1, 10);
            var allTestsPassed = false;

            for (var round = 1; round <= maxRounds; round++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                stageChanged(new StageStateChangedEvent
                {
                    Stage = PipelineStage.TestingAndBugFix,
                    Status = StageStatus.Running,
                    Detail = $"第 {round}/{maxRounds} 轮：开启测试修复新会话..."
                });

                log(new PipelineLogEntry
                {
                    Stage = PipelineStage.TestingAndBugFix,
                    Level = PipelineLogLevel.Info,
                    Message = $"===== 开始第 {round}/{maxRounds} 轮测试与 Bug 修复 ====="
                });

                int? testExitCode = null;
                var testCommandOutput = string.Empty;

                if (!string.IsNullOrWhiteSpace(request.TestCommand))
                {
                    if (!testingPerms.AllowShellExecute)
                    {
                        log(new PipelineLogEntry
                        {
                            Stage = PipelineStage.TestingAndBugFix,
                            Level = PipelineLogLevel.Warning,
                            Message = "当前测试会话权限已禁用「执行命令」，已跳过外部测试命令并交由测试 Agent 静态审查。"
                        });
                    }
                    else
                    {
                        var (code, output) = await _cliExecutor.RunShellCommandAsync(
                            request.TestCommand.Trim(),
                            workspacePath,
                            PipelineStage.TestingAndBugFix,
                            log,
                            cancellationToken);
                        testExitCode = code;
                        testCommandOutput = output;
                    }
                }

                var preFixSnapshot = CaptureWorkspaceSnapshot(workspacePath);
                var workspaceBundle = BuildWorkspaceCodeSummary(workspacePath);
                var testingDoneFlag = Path.Combine(sessionsDir, $"step4_testing_r{round}_done.flag");
                var testingIsGui = request.TestingAgent.ResolveEffectiveMode() == AgentMode.DesktopGuiApp;
                var testingPrompt = BuildTestingPrompt(
                    request,
                    specContent,
                    workspaceBundle,
                    round,
                    maxRounds,
                    testExitCode,
                    testCommandOutput,
                    testingPerms,
                    testingIsGui ? testingDoneFlag : null);

                var (testAgentResult, testSession) = await RunAgentSessionAsync(
                    request,
                    request.TestingAgent,
                    PipelineStage.TestingAndBugFix,
                    "testing",
                    round,
                    workspacePath,
                    sessionsDir,
                    testingDoneFlag,
                    specFilePath,
                    testingPrompt,
                    testingPerms,
                    log,
                    onSessionStarted,
                    onSessionUpdated,
                    onSessionLiveEvent,
                    onDesktopAgentWaiting,
                    cancellationToken);

                result.Sessions.Add(testSession);

                var postFixSnapshot = CaptureWorkspaceSnapshot(workspacePath);
                var modifiedFiles = DiffSnapshots(preFixSnapshot, postFixSnapshot);
                onWorkspaceUpdated?.Invoke(workspacePath);

                var verdict = FileProtocolParser.ParseVerdict(testAgentResult.OutputText);

                if (!string.IsNullOrWhiteSpace(request.TestCommand) &&
                    testingPerms.AllowShellExecute &&
                    (modifiedFiles.Count > 0 || testExitCode != 0))
                {
                    log(new PipelineLogEntry
                    {
                        Stage = PipelineStage.TestingAndBugFix,
                        Level = PipelineLogLevel.Info,
                        Message = "正在重新执行测试命令以验证修复结果..."
                    });
                    var (postCode, postOutput) = await _cliExecutor.RunShellCommandAsync(
                        request.TestCommand.Trim(),
                        workspacePath,
                        PipelineStage.TestingAndBugFix,
                        log,
                        cancellationToken);
                    testExitCode = postCode;
                    testCommandOutput = postOutput;
                }

                bool roundPassed;
                bool needsRetest = false;

                if (!string.IsNullOrWhiteSpace(request.TestCommand) && testingPerms.AllowShellExecute)
                {
                    if (verdict == ParsedTestVerdict.FixedNeedsRetest && round < maxRounds)
                    {
                        roundPassed = false;
                        needsRetest = true;
                    }
                    else
                    {
                        roundPassed = testAgentResult.Success &&
                                      verdict != ParsedTestVerdict.Fail &&
                                      testExitCode == 0;
                    }
                }
                else
                {
                    if (!testAgentResult.Success || verdict == ParsedTestVerdict.Fail)
                    {
                        roundPassed = false;
                    }
                    else if (verdict == ParsedTestVerdict.Pass)
                    {
                        roundPassed = true;
                    }
                    else if (verdict == ParsedTestVerdict.FixedNeedsRetest)
                    {
                        roundPassed = false;
                        needsRetest = true;
                    }
                    else
                    {
                        if (modifiedFiles.Count > 0 && round < maxRounds)
                        {
                            roundPassed = false;
                            needsRetest = true;
                        }
                        else
                        {
                            roundPassed = true;
                        }
                    }
                }

                var roundRecord = new TestRoundResult
                {
                    Round = round,
                    Passed = roundPassed,
                    NeedsRetest = needsRetest,
                    TestCommandExitCode = testExitCode,
                    TestCommandOutput = testCommandOutput,
                    AgentSummary = FirstNonEmpty(testAgentResult.OutputText, testAgentResult.ErrorText, "无文本摘要"),
                    ModifiedFiles = modifiedFiles
                };

                result.TestRounds.Add(roundRecord);
                onTestRoundCompleted?.Invoke(roundRecord);

                if (roundPassed)
                {
                    allTestsPassed = true;
                    log(new PipelineLogEntry
                    {
                        Stage = PipelineStage.TestingAndBugFix,
                        Level = PipelineLogLevel.Success,
                        Message = $"第 {round} 轮验证通过，确认无 Bug！（会话 {testSession.ShortSessionId}）"
                    });
                    break;
                }

                log(new PipelineLogEntry
                {
                    Stage = PipelineStage.TestingAndBugFix,
                    Level = PipelineLogLevel.Warning,
                    Message = needsRetest
                        ? $"第 {round} 轮已修复 Bug（修改 {modifiedFiles.Count} 个文件），准备开启第 {round + 1} 轮复测新会话..."
                        : $"第 {round} 轮测试未通过，{(round < maxRounds ? "继续开启下一轮修复新会话..." : "已达最大修复轮次。")}"
                });
            }

            if (!allTestsPassed)
            {
                var err = $"经过 {maxRounds} 轮测试与修复后仍未完全通过，已中止提交到最终目标文件夹。";
                FailStage(PipelineStage.TestingAndBugFix, err, stageChanged, log);
                stageChanged(new StageStateChangedEvent
                {
                    Stage = PipelineStage.Delivery,
                    Status = StageStatus.Skipped,
                    Detail = "因测试未通过已取消提交"
                });
                result.ErrorMessage = err;
                return result;
            }

            stageChanged(new StageStateChangedEvent
            {
                Stage = PipelineStage.TestingAndBugFix,
                Status = StageStatus.Passed,
                Detail = $"第 {result.TestRounds.Count} 轮测试通过，无 Bug"
            });

            // Stage 5: Deliver verified project to target folder
            stageChanged(new StageStateChangedEvent
            {
                Stage = PipelineStage.Delivery,
                Status = StageStatus.Running,
                Detail = $"正在提交至：{request.OutputFolderPath}"
            });

            var (deliveredPath, reportPath, deliveredFiles) = await _deliveryService.DeliverAsync(
                request,
                workspacePath,
                allTestsPassed,
                result.TestRounds,
                result.Sessions,
                log,
                cancellationToken);

            result.DeliveredPath = deliveredPath;
            result.DeliveryReportPath = reportPath;
            result.DeliveredFiles = deliveredFiles;
            result.Success = true;
            onWorkspaceUpdated?.Invoke(workspacePath);

            stageChanged(new StageStateChangedEvent
            {
                Stage = PipelineStage.Delivery,
                Status = StageStatus.Passed,
                Detail = $"已交付 {deliveredFiles.Count} 个文件"
            });

            return result;
        }
        catch (OperationCanceledException)
        {
            log(new PipelineLogEntry
            {
                Stage = PipelineStage.RequirementInput,
                Level = PipelineLogLevel.Warning,
                Message = "流水线已被用户手动停止。"
            });
            result.Success = false;
            result.ErrorMessage = "任务已被用户取消。";
            return result;
        }
        catch (Exception ex)
        {
            log(new PipelineLogEntry
            {
                Stage = PipelineStage.Delivery,
                Level = PipelineLogLevel.Error,
                Message = $"流水线发生异常：{ex.Message}"
            });
            result.Success = false;
            result.ErrorMessage = ex.Message;
            return result;
        }
        finally
        {
            sw.Stop();
            result.Duration = sw.Elapsed;
        }
    }

    private async Task<(AgentExecutionResult Result, AgentSessionRecord Session)> RunAgentSessionAsync(
        PipelineRequest request,
        StepAgentConfig config,
        PipelineStage stage,
        string stepKey,
        int round,
        string workspacePath,
        string sessionsDir,
        string doneFlagPath,
        string specFilePath,
        string prompt,
        SessionPermissionSettings effectivePermissions,
        Action<PipelineLogEntry> log,
        Action<AgentSessionRecord>? onSessionStarted,
        Action<AgentSessionRecord>? onSessionUpdated,
        Action<string, string>? onSessionLiveEvent,
        Action<DesktopAgentWaitRequest?>? onDesktopAgentWaiting,
        CancellationToken cancellationToken)
    {
        var sessionId = Guid.NewGuid().ToString();
        var shortId = sessionId[..8];
        var prefix = $"{stepKey}_r{round}_{shortId}";
        var taskFile = Path.Combine(sessionsDir, $"{prefix}_task.md");
        var outputFile = Path.Combine(sessionsDir, $"{prefix}_output.md");
        var logFile = Path.Combine(sessionsDir, $"{prefix}.log");
        var manifestFile = Path.Combine(sessionsDir, $"{prefix}.manifest.json");

        await File.WriteAllTextAsync(taskFile, prompt, new UTF8Encoding(false), cancellationToken);

        var openWindow = request.AutoOpenAgentSessions && config.AutoOpenNewSession;
        var effectiveMode = config.ResolveEffectiveMode();
        var sessionRecord = new AgentSessionRecord
        {
            SessionId = sessionId,
            Stage = stage,
            StepKey = stepKey,
            Round = round,
            AgentPath = config.Path.Trim(),
            EffectiveMode = effectiveMode,
            OpenedSessionWindow = openWindow,
            Permissions = effectivePermissions.Clone(),
            StartedAt = DateTimeOffset.Now,
            Status = effectiveMode == AgentMode.DesktopGuiApp ? "等待桌面 Agent 完成" : "新会话运行中",
            LogFilePath = logFile,
            ManifestFilePath = manifestFile
        };

        await SaveManifestAsync(manifestFile, sessionRecord, cancellationToken);
        onSessionStarted?.Invoke(sessionRecord);

        var ctx = new AgentExecutionContext
        {
            SessionId = sessionId,
            Stage = stage,
            StepKey = stepKey,
            ProjectName = request.ProjectName,
            WorkspacePath = workspacePath,
            SessionDirPath = sessionsDir,
            SessionLogPath = logFile,
            DoneFlagPath = doneFlagPath,
            SpecFilePath = specFilePath,
            TaskFilePath = taskFile,
            OutputFilePath = outputFile,
            PromptText = prompt,
            Round = round,
            AutoOpenSessionWindow = openWindow,
            CloseSessionWindowOnExit = request.CloseSessionWindowOnExit && config.CloseSessionWindowOnExit,
            GuiAutoPasteAndSend = request.GuiAutoPasteAndSend,
            GuiStartupDelaySeconds = Math.Clamp(request.GuiStartupDelaySeconds, 1, 60),
            SearchFrontierArchitecture = request.SearchFrontierArchitecture,
            Permissions = effectivePermissions.Clone(),
            GlobalApi = request.GlobalApi
        };

        var execResult = effectiveMode switch
        {
            AgentMode.ConfigFile => await _configExecutor.ExecuteAsync(config, ctx, log, cancellationToken, onSessionLiveEvent),
            AgentMode.DesktopGuiApp => await _desktopGuiExecutor.ExecuteAsync(config, ctx, log, onDesktopAgentWaiting, cancellationToken),
            _ => await _cliExecutor.ExecuteAsync(config, ctx, log, cancellationToken)
        };

        sessionRecord.EndedAt = DateTimeOffset.Now;
        sessionRecord.Status = execResult.Success ? "✅ 会话已完成" : $"❌ 失败 (Exit={execResult.ExitCode})";
        sessionRecord.TranscriptPreview = FirstNonEmpty(execResult.OutputText, execResult.ErrorText, "（无文本输出）");

        await SaveManifestAsync(manifestFile, sessionRecord, cancellationToken);
        onSessionUpdated?.Invoke(sessionRecord);

        return (execResult, sessionRecord);
    }

    private static async Task SaveManifestAsync(string path, AgentSessionRecord record, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(new
        {
            record.SessionId,
            Stage = record.StageTitle,
            record.StepKey,
            record.Round,
            record.AgentPath,
            EffectiveMode = record.EffectiveMode.ToString(),
            record.OpenedSessionWindow,
            record.StartedAt,
            record.EndedAt,
            record.Status,
            record.LogFilePath,
            Permissions = record.Permissions
        }, ManifestJsonOptions);

        await File.WriteAllTextAsync(path, json, new UTF8Encoding(false), cancellationToken);
    }

    private static string ResolveProjectStorageDirectory(PipelineRequest request, string safeProjectName)
    {
        var chosenRoot = !string.IsNullOrWhiteSpace(request.ProjectStorageFolderPath)
            ? request.ProjectStorageFolderPath.Trim()
            : !string.IsNullOrWhiteSpace(request.WorkspaceRootPath)
                ? request.WorkspaceRootPath.Trim()
                : !string.IsNullOrWhiteSpace(request.OutputFolderPath)
                    ? request.OutputFolderPath.Trim()
                    : Path.Combine(AppContext.BaseDirectory, "Projects");

        var fullRoot = Path.GetFullPath(chosenRoot);
        if (!request.CreateProjectSubfolder)
        {
            return fullRoot;
        }

        var candidate = Path.Combine(fullRoot, safeProjectName);
        if (Directory.Exists(candidate) && !request.OverwriteExistingOutput)
        {
            return Path.Combine(fullRoot, $"{safeProjectName}_{DateTime.Now:yyyyMMdd_HHmmss}");
        }

        return candidate;
    }

    public static string? ValidateRequest(PipelineRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.ProjectName))
            return "请输入项目名称。";
        if (string.IsNullOrWhiteSpace(request.RequirementText))
            return "请先在步骤 1 手动填写项目需求描述。";
        if (string.IsNullOrWhiteSpace(request.AnalysisAgent.Path))
            return "请为「需求分析与方案编写」步骤指定 Agent 路径。";
        if (string.IsNullOrWhiteSpace(request.CodingAgent.Path))
            return "请为「代码编程」步骤指定 Agent 路径。";
        if (string.IsNullOrWhiteSpace(request.TestingAgent.Path))
            return "请为「测试与 Bug 修复」步骤指定 Agent 路径。";
        if (string.IsNullOrWhiteSpace(request.ProjectStorageFolderPath) &&
            string.IsNullOrWhiteSpace(request.WorkspaceRootPath) &&
            string.IsNullOrWhiteSpace(request.OutputFolderPath))
            return "请指定项目全流程文件存放文件夹路径。";
        if (string.IsNullOrWhiteSpace(request.OutputFolderPath))
            return "请指定测试通过后的项目提交目标文件夹路径。";
        return null;
    }

    private static void FailStage(
        PipelineStage stage,
        string error,
        Action<StageStateChangedEvent> stageChanged,
        Action<PipelineLogEntry> log)
    {
        stageChanged(new StageStateChangedEvent
        {
            Stage = stage,
            Status = StageStatus.Failed,
            Detail = error
        });
        log(new PipelineLogEntry
        {
            Stage = stage,
            Level = PipelineLogLevel.Error,
            Message = error
        });
    }

    private static string BuildRequirementMarkdown(PipelineRequest request)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# 项目需求：{request.ProjectName}");
        sb.AppendLine();
        sb.AppendLine($"- **创建时间**：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"- **需求来源**：用户手动填写");
        sb.AppendLine($"- **前沿架构优先**：{(request.PrioritizeFrontierArchitecture ? "是" : "否")}");
        sb.AppendLine($"- **联网搜索前沿架构**：{(request.SearchFrontierArchitecture ? "是（允许并要求搜索）" : "否（禁止搜索）")}");
        if (!string.IsNullOrWhiteSpace(request.FrontierArchitectureHint))
        {
            sb.AppendLine($"- **前沿架构偏好方向**：{request.FrontierArchitectureHint.Trim()}");
        }

        sb.AppendLine();
        sb.AppendLine("## 详细需求描述");
        sb.AppendLine();
        sb.AppendLine(request.RequirementText.Trim());
        return sb.ToString();
    }

    private static string BuildPermissionDirectiveBlock(SessionPermissionSettings perm, bool? searchFrontierArch = null)
    {
        var netLine = searchFrontierArch == false
            ? "禁止搜索前沿架构（用户已关闭「联网搜索前沿架构」开关，严禁执行网页搜索）"
            : perm.AllowNetworkAccess ? "允许" : "禁止";
        return $"""
            ## 本次新会话权限策略（由 AgentFlow Studio 下发）
            - 权限档位：{perm.PresetDisplayName()}
            - 读取项目文件：{(perm.AllowFileRead ? "允许" : "禁止")}
            - 创建/修改项目文件：{(perm.AllowFileWrite ? "允许" : "禁止")}
            - 执行终端/构建测试命令：{(perm.AllowShellExecute ? "允许" : "禁止")}
            - 联网检索前沿架构/资料：{netLine}
            - 自动审批操作：{(perm.AutoApproveActions ? "允许（全自动）" : "需谨慎/受控")}
            - 严格限定在项目文件夹内：{(perm.RestrictToProjectFolder ? "是（严禁修改项目目录外文件）" : "否")}
            """;
    }

    public static string BuildAnalysisPrompt(
        PipelineRequest request,
        string specFilePath,
        SessionPermissionSettings perm,
        string? desktopDoneFlagPath = null)
    {
        var hintSuffix = string.IsNullOrWhiteSpace(request.FrontierArchitectureHint)
            ? string.Empty
            : $"（用户重点关注方向：{request.FrontierArchitectureHint.Trim()}）";

        var searchDirective = request.SearchFrontierArchitecture
            ? $"""
            ## 联网搜索前沿架构开关：✅ 已开启（必须执行搜索）
            - 在编写技术方案之前，**请务必主动联网搜索当前业界最新的前沿架构实践、主流框架版本与工程最佳实践**{hintSuffix}（当前会话联网权限：{(perm.AllowNetworkAccess ? "已开启" : "未开启")}），并结合搜索到的最新资料进行选型论证。
            """
            : """
            ## 联网搜索前沿架构开关：⛔ 已关闭（严禁联网搜索）
            - 用户已明确关闭前沿架构联网搜索！**请勿调用 `web_search` 或任何联网搜索/网页抓取功能**，直接基于你已有的技术知识快速完成架构设计与方案编写。
            """;

        var frontierSection = request.PrioritizeFrontierArchitecture
            ? $"""
            ## 前沿架构优先策略（已启用）
            1. 优先评估并采用现代、高可维护且具备稳定落地能力的架构范式与技术栈{hintSuffix}，避免沿用陈旧过时的架构模式。
            2. 在项目方案文档中单列 **「架构选型与多方案对比」** 章节：至少对比 2~3 套候选架构（说明核心优势、复杂度、生态成熟度与选型权衡），并明确最终推荐架构及落地理由。
            """
            : "## 架构选型要求\n请结合项目需求选择清晰稳健、易于落地的技术架构。";

        var archOutlineItem = (request.PrioritizeFrontierArchitecture || request.SearchFrontierArchitecture)
            ? "2. 前沿架构调研/候选方案对比与最终架构选型理由"
            : "2. 系统技术架构设计与选型说明（无需联网搜索前沿架构）";

        var doneFlagSection = string.IsNullOrWhiteSpace(desktopDoneFlagPath)
            ? string.Empty
            : $"""

            ## ⚡ 自动化流水线完成信号（请务必在最后一步执行）
            将完整项目方案文档写入 `{specFilePath}` 后，请创建文件：
            `{desktopDoneFlagPath}`
            并写入内容 `DONE`。AgentFlow Studio 检测到该文件后将自动启动下一步「代码编程 Agent」！
            """;

        return $"""
            # 任务：需求分析与技术方案编写（独立新会话）

            ## 项目名称
            {request.ProjectName}

            ## 用户手动填写的原始需求
            {request.RequirementText.Trim()}

            {searchDirective}

            {frontierSection}

            {BuildPermissionDirectiveBlock(perm, request.SearchFrontierArchitecture)}

            ## 输出要求
            请输出一份完整、可直接指导代码编程与测试验收的 Markdown 项目方案文档，写入 `{specFilePath}`，包含：
            1. 项目背景与核心目标
            {archOutlineItem}
            3. 功能模块清单与边界说明
            4. 现代工程目录结构设计
            5. 核心模块/接口与数据结构设计
            6. 测试用例与无 Bug 验收标准
            {doneFlagSection}

            如果你是 API 配置型 Agent，请直接输出完整 Markdown 文档或使用：
            <<<FILE:docs/PROJECT_SPEC.md>>>
            ...文档内容...
            <<<END_FILE>>>
            """;
    }

    private static string BuildCodingPrompt(
        PipelineRequest request,
        string specContent,
        string workspacePath,
        SessionPermissionSettings perm,
        string? desktopDoneFlagPath = null)
    {
        var doneFlagSection = string.IsNullOrWhiteSpace(desktopDoneFlagPath)
            ? string.Empty
            : $"""

            ## ⚡ 自动化流水线完成信号（请务必在全部编码完成后执行）
            所有代码文件写入 `{workspacePath}` 完毕后，请创建文件：
            `{desktopDoneFlagPath}`
            并写入内容 `DONE`。AgentFlow Studio 检测到该文件后将自动启动下一步「测试与 Bug 修复 Agent」！
            """;

        return $"""
            # 任务：根据前沿架构方案完成代码编程（独立新会话）

            ## 项目名称
            {request.ProjectName}

            ## 项目目录路径
            {workspacePath}

            ## 用户原始需求
            {request.RequirementText.Trim()}

            ## 项目需求与前沿架构方案文档 (docs/PROJECT_SPEC.md)
            {specContent}

            {BuildPermissionDirectiveBlock(perm)}

            ## 输出要求
            1. 严格按照方案文档中的前沿架构设计与目录结构，在 `{workspacePath}` 内完整实现所有源代码、配置文件与自动化测试文件。
            2. 如果你是 API 配置型 Agent，请严格使用以下格式输出每一个文件（可输出多个）：
            <<<FILE:相对路径/文件名>>>
            文件完整内容
            <<<END_FILE>>>
            {doneFlagSection}
            """;
    }

    private static string BuildTestingPrompt(
        PipelineRequest request,
        string specContent,
        string workspaceCodeSummary,
        int round,
        int maxRounds,
        int? testExitCode,
        string testCommandOutput,
        SessionPermissionSettings perm,
        string? desktopDoneFlagPath = null)
    {
        var cmdSection = string.IsNullOrWhiteSpace(request.TestCommand)
            ? "（未指定外部测试命令，请自行检查所有代码逻辑并运行或编写验证测试）"
            : !perm.AllowShellExecute
                ? $"（外部测试命令 `{request.TestCommand}` 因当前会话禁用命令执行权限而被跳过，请进行静态代码审查）"
                : $"测试命令：`{request.TestCommand}`\n退出码：{testExitCode}\n输出：\n```text\n{Truncate(testCommandOutput, 4000)}\n```";

        var doneFlagSection = string.IsNullOrWhiteSpace(desktopDoneFlagPath)
            ? string.Empty
            : $"""

            ## ⚡ 自动化流水线完成信号（请务必在完成测试与修复后执行）
            请创建文件：`{desktopDoneFlagPath}`
            - 若全部测试通过、确认无 Bug，写入：`PASS`
            - 若刚修复完 Bug 需要再复测一轮，写入：`FIXED_RETEST`
            - 若存在阻塞性 Bug 尚未解决，写入：`FAIL`
            AgentFlow Studio 检测到 `PASS` 后将自动把项目提交至最终目标文件夹！
            """;

        return $"""
            # 任务：代码测试与 Bug 修复（独立新会话 · 第 {round}/{maxRounds} 轮）

            ## 项目名称
            {request.ProjectName}

            ## 项目目录路径
            {Path.GetDirectoryName(Path.GetDirectoryName(desktopDoneFlagPath ?? request.ProjectStorageFolderPath)) ?? request.ProjectStorageFolderPath}

            ## 用户原始需求
            {request.RequirementText.Trim()}

            ## 项目前沿架构方案文档
            {Truncate(specContent, 4000)}

            {BuildPermissionDirectiveBlock(perm)}

            ## 当前测试命令结果
            {cmdSection}

            ## 当前项目代码快照
            {workspaceCodeSummary}

            ## 执行与判定协议（非常重要）
            1. 仔细检查代码是否存在语法错误、逻辑 Bug、架构偏差或边界条件遗漏，并在权限允许下运行测试验证。
            2. 如果发现 Bug：
               - 本地 CLI / 桌面 Agent：直接修改项目目录内的源码文件修复 Bug。
               - API 配置型 Agent：使用 `<<<FILE:相对路径>>> ... <<<END_FILE>>>` 输出修复后的完整文件内容。
               - 修复后请在回复末尾输出：`<<<VERDICT:FIXED_RETEST>>>`。
            3. 如果全部测试通过、确认无任何 Bug：
               - 请在回复末尾明确输出：`<<<VERDICT:PASS>>>`
            4. 如果存在无法解决的阻塞性问题：
               - 请说明原因并在末尾输出：`<<<VERDICT:FAIL>>>`
            {doneFlagSection}
            """;
    }

    private static async Task<string?> TryAutoAdoptSpecDocumentAsync(
        string workspacePath,
        string specFilePath,
        CancellationToken cancellationToken)
    {
        if (!Directory.Exists(workspacePath)) return null;

        var candidates = Directory.EnumerateFiles(workspacePath, "*", SearchOption.AllDirectories)
            .Select(f => (FullPath: f, RelPath: Path.GetRelativePath(workspacePath, f).Replace('\\', '/'), Info: new FileInfo(f)))
            .Where(x => !IsMetaRelativePath(x.RelPath) &&
                        !x.RelPath.Equals("docs/PROJECT_SPEC.md", StringComparison.OrdinalIgnoreCase) &&
                        x.Info.Length > 20 &&
                        (x.RelPath.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ||
                         x.RelPath.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(x => x.Info.LastWriteTimeUtc)
            .ThenByDescending(x => x.Info.Length)
            .ToList();

        if (candidates.Count == 0) return null;

        var chosen = candidates[0];
        var content = await File.ReadAllTextAsync(chosen.FullPath, Encoding.UTF8, cancellationToken);
        if (string.IsNullOrWhiteSpace(content) || ExecutableInspector.LooksLikeLauncherStubOutput(content))
        {
            return null;
        }

        var specDir = Path.GetDirectoryName(specFilePath);
        if (!string.IsNullOrEmpty(specDir)) Directory.CreateDirectory(specDir);
        await File.WriteAllTextAsync(specFilePath, content, new UTF8Encoding(false), cancellationToken);
        return chosen.RelPath;
    }

    private static Dictionary<string, (long Length, DateTime LastWriteUtc)> CaptureWorkspaceSnapshot(string workspacePath)
    {
        var snapshot = new Dictionary<string, (long, DateTime)>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(workspacePath)) return snapshot;

        foreach (var file in Directory.EnumerateFiles(workspacePath, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(workspacePath, file).Replace('\\', '/');
            if (IsMetaRelativePath(rel)) continue;
            var info = new FileInfo(file);
            snapshot[rel] = (info.Length, info.LastWriteTimeUtc);
        }

        return snapshot;
    }

    private static bool IsMetaRelativePath(string rel) =>
        rel.StartsWith(".agentflow/", StringComparison.OrdinalIgnoreCase) ||
        rel.StartsWith("agent_sessions/", StringComparison.OrdinalIgnoreCase) ||
        rel.Equals("requirement.md", StringComparison.OrdinalIgnoreCase);

    private static List<string> DiffSnapshots(
        Dictionary<string, (long Length, DateTime LastWriteUtc)> before,
        Dictionary<string, (long Length, DateTime LastWriteUtc)> after)
    {
        var changed = new List<string>();
        foreach (var kv in after)
        {
            if (!before.TryGetValue(kv.Key, out var oldVal) ||
                oldVal.Length != kv.Value.Length ||
                oldVal.LastWriteUtc != kv.Value.LastWriteUtc)
            {
                changed.Add(kv.Key);
            }
        }

        changed.Sort(StringComparer.OrdinalIgnoreCase);
        return changed;
    }

    private static string BuildWorkspaceCodeSummary(string workspacePath, int maxTotalChars = 24000)
    {
        var sb = new StringBuilder();
        var files = Directory.EnumerateFiles(workspacePath, "*", SearchOption.AllDirectories)
            .Select(f => (FullPath: f, RelPath: Path.GetRelativePath(workspacePath, f).Replace('\\', '/')))
            .Where(x => !IsMetaRelativePath(x.RelPath))
            .OrderBy(x => x.RelPath, StringComparer.OrdinalIgnoreCase)
            .ToList();

        sb.AppendLine($"文件总数：{files.Count}");
        foreach (var item in files)
        {
            sb.AppendLine($"- {item.RelPath}");
        }

        sb.AppendLine();
        foreach (var item in files)
        {
            if (item.RelPath.Equals("docs/PROJECT_SPEC.md", StringComparison.OrdinalIgnoreCase)) continue;
            var fi = new FileInfo(item.FullPath);
            if (fi.Length > 60_000 || IsLikelyBinary(item.FullPath)) continue;

            var content = File.ReadAllText(item.FullPath);
            var block = $"### File: {item.RelPath}\n```\n{content}\n```\n\n";
            if (sb.Length + block.Length > maxTotalChars)
            {
                sb.AppendLine("...（部分较长文件已省略）...");
                break;
            }

            sb.Append(block);
        }

        return sb.ToString();
    }

    private static bool IsLikelyBinary(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext is ".exe" or ".dll" or ".png" or ".jpg" or ".jpeg" or ".gif" or ".ico" or ".zip" or ".pdf" or ".bin";
    }

    private static string FirstNonEmpty(params string?[] candidates) =>
        candidates.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s))?.Trim() ?? string.Empty;

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..max] + "\n...（已截断）";
}
