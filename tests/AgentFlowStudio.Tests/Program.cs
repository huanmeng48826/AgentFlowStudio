using System.Net;
using System.Text;
using System.Text.Json;
using AgentFlowStudio.Core.Models;
using AgentFlowStudio.Core.Services;

var passed = 0;
var failed = 0;

async Task RunTest(string name, Func<Task> body)
{
    try
    {
        await body();
        passed++;
        Console.WriteLine($"[PASS] {name}");
    }
    catch (Exception ex)
    {
        failed++;
        Console.WriteLine($"[FAIL] {name}: {ex.Message}");
    }
}

void Assert(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

var tempRoot = Path.Combine(Path.GetTempPath(), $"AgentFlowTests_{Guid.NewGuid():N}");
Directory.CreateDirectory(tempRoot);

try
{
    await RunTest("FileProtocolParser parses explicit blocks & blocks path traversal + agent_sessions", async () =>
    {
        var text = """
            <<<FILE:src/main.js>>>
            console.log("ok");
            <<<END_FILE>>>
            <<<FILE:../escape.txt>>>
            bad
            <<<END_FILE>>>
            <<<FILE:agent_sessions/fake.log>>>
            bad2
            <<<END_FILE>>>
            <<<VERDICT:FIXED_RETEST>>>
            """;

        var blocks = FileProtocolParser.ParseFileBlocks(text);
        Assert(blocks.Count == 1, $"Expected 1 safe block, got {blocks.Count}");
        Assert(blocks[0].RelativePath.Replace('\\', '/') == "src/main.js", $"Unexpected path: {blocks[0].RelativePath}");
        Assert(FileProtocolParser.ParseVerdict(text) == ParsedTestVerdict.FixedNeedsRetest, "Expected FixedNeedsRetest verdict");

        var ws = Path.Combine(tempRoot, "parser_ws");
        Directory.CreateDirectory(ws);
        var written = await FileProtocolParser.ApplyFileBlocksAsync(ws, blocks, CancellationToken.None);
        Assert(written.Count == 1 && File.Exists(Path.Combine(ws, "src", "main.js")), "Expected written src/main.js");
    });

    await RunTest("StepAgentConfig maps session permissions to Claude / Codex / Gemini CLI new-session flags", () =>
    {
        var readOnly = SessionPermissionSettings.FromPreset(SessionPermissionPreset.ReadOnly);
        var fullAuto = SessionPermissionSettings.FromPreset(SessionPermissionPreset.FullAuto);

        var claudeRo = StepAgentConfig.SuggestCliPreset(@"C:\bin\claude.exe", readOnly);
        Assert(claudeRo.ArgsTemplate.Contains("--session-id {session_id}"), "Claude must create a fresh session id");
        Assert(claudeRo.ArgsTemplate.Contains("--permission-mode plan"), $"Expected plan mode, got {claudeRo.ArgsTemplate}");

        var claudeFull = StepAgentConfig.SuggestCliPreset(@"C:\bin\claude.exe", fullAuto);
        Assert(claudeFull.ArgsTemplate.Contains("--dangerously-skip-permissions"), $"Expected skip permissions, got {claudeFull.ArgsTemplate}");

        var codexRo = StepAgentConfig.SuggestCliPreset(@"C:\bin\codex.cmd", readOnly);
        Assert(codexRo.ArgsTemplate.Contains("--sandbox read-only"), $"Expected read-only sandbox, got {codexRo.ArgsTemplate}");

        var geminiAuto = StepAgentConfig.SuggestCliPreset(@"C:\bin\gemini.cmd", fullAuto);
        Assert(geminiAuto.ArgsTemplate.Contains("--yolo"), $"Expected --yolo, got {geminiAuto.ArgsTemplate}");
        return Task.CompletedTask;
    });

    await RunTest("End-to-End CLI pipeline stores ALL lifecycle files in designated folder, creates fresh sessions, uses frontier arch, fixes bug & delivers", async () =>
    {
        var templatesDir = Path.Combine(tempRoot, "e2e_cli_templates");
        var bundle = DemoAgentGenerator.EnsureTemplatesExist(templatesDir);
        var storageDir = Path.Combine(tempRoot, "e2e_lifecycle_storage");
        var outputDir = Path.Combine(tempRoot, "e2e_cli_output");

        var orchestrator = new PipelineOrchestrator();
        var request = new PipelineRequest
        {
            ProjectName = "FrontierCalc",
            RequirementText = "手动编写需求：构建一个高可靠网页计算器并经过完整自动化验证",
            PrioritizeFrontierArchitecture = true,
            FrontierArchitectureHint = "Local-First 模块化架构",
            AutoOpenAgentSessions = false, // headless in automated test
            DefaultSessionPermissions = SessionPermissionSettings.FromPreset(SessionPermissionPreset.DevAndTest),
            AnalysisAgent = new StepAgentConfig { Path = bundle.AnalystScriptPath },
            CodingAgent = new StepAgentConfig { Path = bundle.CoderScriptPath },
            TestingAgent = new StepAgentConfig { Path = bundle.TesterScriptPath },
            ProjectStorageFolderPath = storageDir,
            OutputFolderPath = outputDir,
            CreateProjectSubfolder = true,
            OverwriteExistingOutput = true,
            IncludeSpecAndReport = true,
            IncludeAllLifecycleFilesInDelivery = true,
            MaxFixRounds = 3
        };

        var result = await orchestrator.RunAsync(request);
        Assert(result.Success, $"Expected success, got error: {result.ErrorMessage}");
        Assert(result.TestRounds.Count == 2, $"Expected 2 test rounds, got {result.TestRounds.Count}");
        Assert(result.Sessions.Count == 4, $"Expected 4 fresh sessions (analysis + coding + 2 testing rounds), got {result.Sessions.Count}");
        Assert(result.Sessions.Select(s => s.SessionId).Distinct().Count() == 4, "Every session must have a unique fresh SessionId");

        // Verify full-lifecycle storage folder contains requirement, frontier spec, sessions, and code
        var projectStorage = Path.Combine(storageDir, "FrontierCalc");
        Assert(File.Exists(Path.Combine(projectStorage, "requirement.md")), "requirement.md missing in storage folder");
        Assert(File.Exists(Path.Combine(projectStorage, "docs", "PROJECT_SPEC.md")), "PROJECT_SPEC.md missing in storage folder");
        var specText = await File.ReadAllTextAsync(Path.Combine(projectStorage, "docs", "PROJECT_SPEC.md"));
        Assert(specText.Contains("前沿架构"), "Spec should contain frontier architecture analysis");

        var sessionDir = Path.Combine(projectStorage, "agent_sessions");
        Assert(Directory.Exists(sessionDir), "agent_sessions folder missing");
        Assert(Directory.GetFiles(sessionDir, "*.manifest.json").Length == 4, "Expected 4 session manifest files");
        Assert(Directory.GetFiles(sessionDir, "*.log").Length == 4, "Expected 4 session log files");

        // Verify analysis task prompt explicitly included frontier architecture instructions
        var analysisTaskFile = Directory.GetFiles(sessionDir, "analysis_*_task.md").Single();
        var analysisPrompt = await File.ReadAllTextAsync(analysisTaskFile);
        Assert(analysisPrompt.Contains("前沿架构优先策略") && analysisPrompt.Contains("Local-First 模块化架构"),
            "Analysis prompt must include frontier architecture strategy and hint");

        // Verify delivered folder contains fixed code + archived lifecycle files + delivery report
        var deliveredDir = Path.Combine(outputDir, "FrontierCalc");
        Assert(File.Exists(Path.Combine(deliveredDir, "DELIVERY_REPORT.md")), "DELIVERY_REPORT.md missing");
        Assert(File.Exists(Path.Combine(deliveredDir, "requirement.md")), "requirement.md missing in delivered archive");
        Assert(Directory.Exists(Path.Combine(deliveredDir, "agent_sessions")), "agent_sessions missing in delivered archive");
        var appJs = await File.ReadAllTextAsync(Path.Combine(deliveredDir, "src", "app.js"));
        Assert(appJs.Contains("case '*': return a * b;"), "Bug in src/app.js was not fixed!");
    });

    await RunTest("Same-folder storage & delivery works cleanly in-place without deleting project files", async () =>
    {
        var templatesDir = Path.Combine(tempRoot, "same_dir_templates");
        var bundle = DemoAgentGenerator.EnsureTemplatesExist(templatesDir);
        var unifiedDir = Path.Combine(tempRoot, "unified_project_root");

        var orchestrator = new PipelineOrchestrator();
        var request = new PipelineRequest
        {
            ProjectName = "UnifiedApp",
            RequirementText = "把从开始到落地所有文件放在同一个指定目录中",
            AutoOpenAgentSessions = false,
            AnalysisAgent = new StepAgentConfig { Path = bundle.AnalystScriptPath },
            CodingAgent = new StepAgentConfig { Path = bundle.CoderScriptPath },
            TestingAgent = new StepAgentConfig { Path = bundle.TesterScriptPath },
            ProjectStorageFolderPath = unifiedDir,
            OutputFolderPath = unifiedDir,
            CreateProjectSubfolder = true,
            OverwriteExistingOutput = true,
            IncludeAllLifecycleFilesInDelivery = true,
            MaxFixRounds = 3
        };

        var result = await orchestrator.RunAsync(request);
        Assert(result.Success, $"Expected unified-folder success, got: {result.ErrorMessage}");
        var expectedPath = Path.Combine(unifiedDir, "UnifiedApp");
        Assert(string.Equals(Path.GetFullPath(result.DeliveredPath), Path.GetFullPath(expectedPath), StringComparison.OrdinalIgnoreCase),
            "Delivered path should match unified folder");
        Assert(File.Exists(Path.Combine(expectedPath, "DELIVERY_REPORT.md")), "DELIVERY_REPORT.md missing");
        Assert(File.Exists(Path.Combine(expectedPath, "src", "app.js")), "src/app.js missing");
    });

    await RunTest("Session permissions actively enforce read-only file-write block & offline network block in ConfigApiAgentExecutor", async () =>
    {
        var cfgDir = Path.Combine(tempRoot, "perm_api_configs");
        Directory.CreateDirectory(cfgDir);

        var analystJson = Path.Combine(cfgDir, "analyst.json");
        var coderMd = Path.Combine(cfgDir, "coder_role.md");
        var testerJson = Path.Combine(cfgDir, "tester.json");

        var cfgContent = """
            {
              "name": "API Agent",
              "provider": "openai",
              "baseUrl": "https://mock.remote.example/v1",
              "apiKey": "test-key",
              "model": "mock-gpt",
              "systemPrompt": "Test agent."
            }
            """;
        await File.WriteAllTextAsync(analystJson, cfgContent);
        await File.WriteAllTextAsync(coderMd, "Coder system prompt.");
        await File.WriteAllTextAsync(testerJson, cfgContent);

        var mockHandler = new StubHttpHandler(_ =>
        {
            var json = JsonSerializer.Serialize(new
            {
                choices = new[] { new { message = new { content = "<<<FILE:hello.txt>>>\nblocked write\n<<<END_FILE>>>" } } }
            });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        });

        var executor = new ConfigApiAgentExecutor(mockHandler);
        var ws = Path.Combine(tempRoot, "perm_ws");
        Directory.CreateDirectory(ws);

        // 1. Network blocked for remote API
        var noNetPerms = SessionPermissionSettings.FromPreset(SessionPermissionPreset.DevAndTest);
        noNetPerms.AllowNetworkAccess = false;
        var netRes = await executor.ExecuteAsync(
            new StepAgentConfig { Path = analystJson },
            new AgentExecutionContext
            {
                Stage = PipelineStage.RequirementAnalysis,
                StepKey = "analysis",
                WorkspacePath = ws,
                SpecFilePath = Path.Combine(ws, "docs", "PROJECT_SPEC.md"),
                PromptText = "test",
                Permissions = noNetPerms
            },
            _ => { },
            CancellationToken.None);
        Assert(!netRes.Success && netRes.ErrorText.Contains("权限拦截"), $"Expected network permission block, got: {netRes.ErrorText}");

        // 2. File write blocked for read-only coding session
        var readOnlyPerms = SessionPermissionSettings.FromPreset(SessionPermissionPreset.ReadOnly);
        var writeRes = await executor.ExecuteAsync(
            new StepAgentConfig { Path = coderMd },
            new AgentExecutionContext
            {
                Stage = PipelineStage.CodeImplementation,
                StepKey = "coding",
                WorkspacePath = ws,
                SpecFilePath = Path.Combine(ws, "docs", "PROJECT_SPEC.md"),
                PromptText = "test",
                Permissions = readOnlyPerms,
                GlobalApi = new GlobalApiSettings
                {
                    Provider = ApiProvider.OpenAiCompatible,
                    BaseUrl = "https://mock.remote.example/v1",
                    ApiKey = "global-key",
                    Model = "mock-gpt"
                }
            },
            _ => { },
            CancellationToken.None);
        Assert(!writeRes.Success && writeRes.ErrorText.Contains("权限拦截"), $"Expected file-write permission block, got: {writeRes.ErrorText}");
        Assert(!File.Exists(Path.Combine(ws, "hello.txt")), "hello.txt must NOT have been written under ReadOnly permission");
    });

    await RunTest("Pipeline refuses to deliver when bugs remain after MaxFixRounds", async () =>
    {
        var templatesDir = Path.Combine(tempRoot, "fail_templates");
        var bundle = DemoAgentGenerator.EnsureTemplatesExist(templatesDir);
        var failingTester = Path.Combine(templatesDir, "always_fail_tester.ps1");
        await File.WriteAllTextAsync(failingTester, "Write-Output 'Bug still present'\nWrite-Output '<<<VERDICT:FAIL>>>'\nexit 1", new UTF8Encoding(true));

        var storageDir = Path.Combine(tempRoot, "fail_storage");
        var outputDir = Path.Combine(tempRoot, "fail_output");
        var orchestrator = new PipelineOrchestrator();
        var request = new PipelineRequest
        {
            ProjectName = "BuggyApp",
            RequirementText = "测试未通过时绝不提交",
            AutoOpenAgentSessions = false,
            AnalysisAgent = new StepAgentConfig { Path = bundle.AnalystScriptPath },
            CodingAgent = new StepAgentConfig { Path = bundle.CoderScriptPath },
            TestingAgent = new StepAgentConfig { Path = failingTester },
            ProjectStorageFolderPath = storageDir,
            OutputFolderPath = outputDir,
            MaxFixRounds = 2
        };

        var result = await orchestrator.RunAsync(request);
        Assert(!result.Success, "Pipeline must fail when tests never pass");
        Assert(!Directory.Exists(Path.Combine(outputDir, "BuggyApp")), "Buggy project must NOT be delivered to output folder!");
    });

    await RunTest("SettingsStore round-trips permissions, frontier architecture, and storage path cleanly", () =>
    {
        var file = Path.Combine(tempRoot, "settings.json");
        var s = new AppSettings
        {
            LastProjectName = "SavedProj",
            PrioritizeFrontierArchitecture = true,
            FrontierArchitectureHint = "AI Native",
            AutoOpenAgentSessions = true,
            LastProjectStorageFolderPath = @"D:\ProjectsAll",
            LastOutputFolderPath = @"D:\Output",
            DefaultSessionPermissions = SessionPermissionSettings.FromPreset(SessionPermissionPreset.WorkspaceWrite),
            AnalysisAgent = new StepAgentConfig
            {
                Path = @"C:\a.ps1",
                UseCustomPermissions = true,
                Permissions = SessionPermissionSettings.FromPreset(SessionPermissionPreset.ReadOnly)
            }
        };
        SettingsStore.Save(s, file);
        var loaded = SettingsStore.Load(file);
        Assert(loaded.PrioritizeFrontierArchitecture && loaded.FrontierArchitectureHint == "AI Native", "Frontier settings mismatch");
        Assert(loaded.LastProjectStorageFolderPath == @"D:\ProjectsAll", "Storage folder mismatch");
        Assert(loaded.DefaultSessionPermissions.Preset == SessionPermissionPreset.WorkspaceWrite, "Default permission mismatch");
        Assert(loaded.AnalysisAgent.UseCustomPermissions && !loaded.AnalysisAgent.Permissions.AllowFileWrite, "Step custom permission mismatch");
        return Task.CompletedTask;
    });

    await RunTest("ExecutableInspector detects WorkBuddy / Antigravity / PE GUI vs CUI & launcher stub logs", () =>
    {
        Assert(new StepAgentConfig { Path = @"C:\Apps\WorkBuddy.exe" }.ResolveEffectiveMode() == AgentMode.DesktopGuiApp,
            "WorkBuddy.exe must auto-detect as DesktopGuiApp");
        Assert(new StepAgentConfig { Path = @"C:\Apps\Antigravity.exe" }.ResolveEffectiveMode() == AgentMode.DesktopGuiApp,
            "Antigravity.exe must auto-detect as DesktopGuiApp");
        Assert(ExecutableInspector.LooksLikeLauncherStubOutput("activation-log launch version=5.13.1\nactivation-log launch child-started pid=38936"),
            "Should detect Velopack/Electron launcher stub output");

        var notepad = Path.Combine(Environment.SystemDirectory, "notepad.exe");
        var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        if (File.Exists(notepad))
        {
            Assert(new StepAgentConfig { Path = notepad }.ResolveEffectiveMode() == AgentMode.DesktopGuiApp,
                "PE GUI subsystem notepad.exe must detect as DesktopGuiApp");
        }
        if (File.Exists(cmd))
        {
            Assert(new StepAgentConfig { Path = cmd }.ResolveEffectiveMode() == AgentMode.CliExecutable,
                "PE CUI subsystem cmd.exe must detect as CliExecutable");
        }
        return Task.CompletedTask;
    });

    await RunTest("End-to-End DesktopGuiApp sentinel handoff auto-advances WorkBuddy -> Antigravity -> Delivery without premature exit", async () =>
    {
        var fakeAppsDir = Path.Combine(tempRoot, "fake_gui_apps");
        Directory.CreateDirectory(fakeAppsDir);
        var fakeWorkBuddy = Path.Combine(fakeAppsDir, "WorkBuddy.exe");
        var fakeAntigravity = Path.Combine(fakeAppsDir, "Antigravity.exe");
        await File.WriteAllBytesAsync(fakeWorkBuddy, [0x4D, 0x5A]);
        await File.WriteAllBytesAsync(fakeAntigravity, [0x4D, 0x5A]);

        var storageDir = Path.Combine(tempRoot, "gui_storage");
        var outputDir = Path.Combine(tempRoot, "gui_output");

        var orchestrator = new PipelineOrchestrator();
        var request = new PipelineRequest
        {
            ProjectName = "GuiFlowDemo",
            RequirementText = "用 WorkBuddy 做架构分析，Antigravity 写代码与测试",
            AutoOpenAgentSessions = false, // don't spawn fake exe in test; test full sentinel handoff protocol
            AnalysisAgent = new StepAgentConfig { Path = fakeWorkBuddy },
            CodingAgent = new StepAgentConfig { Path = fakeAntigravity },
            TestingAgent = new StepAgentConfig { Path = fakeAntigravity },
            ProjectStorageFolderPath = storageDir,
            OutputFolderPath = outputDir,
            MaxFixRounds = 3
        };

        var result = await orchestrator.RunAsync(
            request,
            onDesktopAgentWaiting: waitReq =>
            {
                if (waitReq is null) return;
                _ = Task.Run(async () =>
                {
                    await Task.Delay(120);
                    if (waitReq.Stage == PipelineStage.RequirementAnalysis)
                    {
                        var specPath = Path.Combine(waitReq.WorkspacePath, "docs", "PROJECT_SPEC.md");
                        Directory.CreateDirectory(Path.GetDirectoryName(specPath)!);
                        await File.WriteAllTextAsync(specPath, "# 前沿架构方案\n\n采用现代模块化架构。");
                        await File.WriteAllTextAsync(waitReq.DoneFlagPath, "DONE");
                    }
                    else if (waitReq.Stage == PipelineStage.CodeImplementation)
                    {
                        var srcPath = Path.Combine(waitReq.WorkspacePath, "src", "main.ts");
                        Directory.CreateDirectory(Path.GetDirectoryName(srcPath)!);
                        await File.WriteAllTextAsync(srcPath, "export const ok = true;");
                        await File.WriteAllTextAsync(waitReq.DoneFlagPath, "DONE");
                    }
                    else if (waitReq.Stage == PipelineStage.TestingAndBugFix)
                    {
                        await File.WriteAllTextAsync(waitReq.DoneFlagPath, waitReq.Round == 1 ? "FIXED_RETEST" : "PASS");
                    }
                });
            });

        Assert(result.Success, $"Expected DesktopGuiApp pipeline success, got: {result.ErrorMessage}");
        Assert(result.TestRounds.Count == 2, $"Expected 2 test rounds, got {result.TestRounds.Count}");
        var deliveredDir = Path.Combine(outputDir, "GuiFlowDemo");
        Assert(File.Exists(Path.Combine(deliveredDir, "docs", "PROJECT_SPEC.md")), "Spec missing in delivered folder");
        Assert(File.Exists(Path.Combine(deliveredDir, "src", "main.ts")), "src/main.ts missing in delivered folder");
        Assert(File.Exists(Path.Combine(deliveredDir, "DELIVERY_REPORT.md")), "DELIVERY_REPORT.md missing");
        var deliveredFlags = Directory.GetFiles(deliveredDir, "*_done.flag", SearchOption.AllDirectories);
        Assert(deliveredFlags.Length == 0, "Transient *_done.flag files should not be copied into delivery");
    });

    await RunTest("AgentToolSandbox strictly enforces file-write, shell, network, and folder-boundary permissions", async () =>
    {
        var ws = Path.Combine(tempRoot, "sandbox_perm_ws");
        Directory.CreateDirectory(ws);
        var sandbox = new AgentToolSandbox();

        var roCtx = new AgentExecutionContext
        {
            Stage = PipelineStage.CodeImplementation,
            WorkspacePath = ws,
            Permissions = new SessionPermissionSettings
            {
                Preset = SessionPermissionPreset.Custom,
                AllowFileRead = true,
                AllowFileWrite = false,
                AllowShellExecute = false,
                AllowNetworkAccess = false,
                RestrictToProjectFolder = true
            }
        };

        var writeRes = await sandbox.ExecuteToolAsync("write_file", JsonDocument.Parse("""{"path":"a.js","content":"1"}""").RootElement, roCtx, _ => { }, CancellationToken.None);
        Assert(!writeRes.Allowed && writeRes.Output.Contains("PERMISSION_DENIED"), "write_file should be denied");

        var shellRes = await sandbox.ExecuteToolAsync("run_command", JsonDocument.Parse("""{"command":"echo hi"}""").RootElement, roCtx, _ => { }, CancellationToken.None);
        Assert(!shellRes.Allowed && shellRes.Output.Contains("PERMISSION_DENIED"), "run_command should be denied");

        var netRes = await sandbox.ExecuteToolAsync("web_search", JsonDocument.Parse("""{"query":"ecs architecture"}""").RootElement, roCtx, _ => { }, CancellationToken.None);
        Assert(!netRes.Allowed && netRes.Output.Contains("PERMISSION_DENIED"), "web_search should be denied");

        var escapeRes = await sandbox.ExecuteToolAsync("read_file", JsonDocument.Parse("""{"path":"../secret.txt"}""").RootElement, roCtx, _ => { }, CancellationToken.None);
        Assert(!escapeRes.Allowed && escapeRes.Output.Contains("PERMISSION_DENIED"), "path traversal read should be denied");
    });

    await RunTest("Multi-turn Tool-Calling Built-in Agent runs analysis -> coding -> real test+edit_file bug fix -> retest -> delivery", async () =>
    {
        var cfgDir = Path.Combine(tempRoot, "react_agents");
        Directory.CreateDirectory(cfgDir);

        string MakeCfg(string fileName, string role)
        {
            var p = Path.Combine(cfgDir, fileName);
            File.WriteAllText(p, JsonSerializer.Serialize(new
            {
                name = role,
                provider = "openai",
                baseUrl = "https://mock.react.local/v1",
                apiKey = "mock-key",
                model = "mock-tool-model",
                systemPrompt = role
            }));
            return p;
        }

        var analystCfg = MakeCfg("analyst.json", "Architect");
        var coderCfg = MakeCfg("coder.json", "Coder");
        var testerCfg = MakeCfg("tester.json", "Tester");

        var turn = 0;
        HttpResponseMessage ToolCallResp(string id, string fnName, object argsObj)
        {
            var json = JsonSerializer.Serialize(new
            {
                choices = new[]
                {
                    new
                    {
                        message = new
                        {
                            role = "assistant",
                            content = $"Calling {fnName}",
                            tool_calls = new[]
                            {
                                new
                                {
                                    id,
                                    type = "function",
                                    function = new
                                    {
                                        name = fnName,
                                        arguments = JsonSerializer.Serialize(argsObj)
                                    }
                                }
                            }
                        }
                    }
                }
            });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        }

        var handler = new StubHttpHandler(_ =>
        {
            turn++;
            return turn switch
            {
                // Step 2: Analysis Agent writes spec then finishes
                1 => ToolCallResp("c1", "write_file", new { path = "docs/PROJECT_SPEC.md", content = "# 3关造梦西游风格游戏前沿架构方案\n\n采用 ECS 模块化架构。" }),
                2 => ToolCallResp("c2", "finish_step", new { summary = "已完成前沿架构方案编写" }),
                // Step 3: Coding Agent reads spec, writes buggy code, finishes
                3 => ToolCallResp("c3", "read_file", new { path = "docs/PROJECT_SPEC.md" }),
                4 => ToolCallResp("c4", "write_file", new { path = "src/damage.ps1", content = "param($atk, $bonus)\nWrite-Output ($atk - $bonus)\n" }),
                5 => ToolCallResp("c5", "finish_step", new { summary = "已完成初版代码编写" }),
                // Step 4 Round 1: Tester lists files, runs command, edits bug, returns FIXED_RETEST
                6 => ToolCallResp("c6", "list_files", new { }),
                7 => ToolCallResp("c7", "run_command", new { command = "powershell -NoProfile -File src/damage.ps1 10 5" }),
                8 => ToolCallResp("c8", "edit_file", new { path = "src/damage.ps1", target = "$atk - $bonus", replacement = "$atk + $bonus" }),
                9 => ToolCallResp("c9", "finish_step", new { summary = "发现并修复了伤害公式减法Bug", verdict = "FIXED_RETEST" }),
                // Step 4 Round 2: Tester re-runs command, verifies 15, returns PASS
                10 => ToolCallResp("c10", "run_command", new { command = "powershell -NoProfile -File src/damage.ps1 10 5" }),
                _ => ToolCallResp("c11", "finish_step", new { summary = "复测全部通过，无Bug", verdict = "PASS" })
            };
        });

        var liveEvents = new List<string>();
        var orchestrator = new PipelineOrchestrator(
            configExecutor: new ConfigApiAgentExecutor(handler));

        var storageDir = Path.Combine(tempRoot, "react_storage");
        var outputDir = Path.Combine(tempRoot, "react_output");

        var request = new PipelineRequest
        {
            ProjectName = "ZaoMeng3Demo",
            RequirementText = "做一个类似造梦西游3的3关游戏核心伤害计算模块",
            PrioritizeFrontierArchitecture = true,
            AutoOpenAgentSessions = false,
            DefaultSessionPermissions = SessionPermissionSettings.FromPreset(SessionPermissionPreset.DevAndTest),
            AnalysisAgent = new StepAgentConfig { Path = analystCfg },
            CodingAgent = new StepAgentConfig { Path = coderCfg },
            TestingAgent = new StepAgentConfig { Path = testerCfg },
            ProjectStorageFolderPath = storageDir,
            OutputFolderPath = outputDir,
            MaxFixRounds = 3
        };

        var result = await orchestrator.RunAsync(
            request,
            onSessionLiveEvent: (_, line) => liveEvents.Add(line));

        Assert(result.Success, $"Expected ReAct tool-calling pipeline success, got: {result.ErrorMessage}");
        Assert(turn == 11, $"Expected 11 multi-turn API tool turns, got {turn}");
        Assert(liveEvents.Any(l => l.Contains("[工具调用] edit_file")), "Expected live edit_file tool call event");
        Assert(liveEvents.Any(l => l.Contains("[执行命令]")), "Expected live run_command execution event");

        var deliveredScript = await File.ReadAllTextAsync(Path.Combine(outputDir, "ZaoMeng3Demo", "src", "damage.ps1"));
        Assert(deliveredScript.Contains("$atk + $bonus"), $"Bug was not fixed in delivered script: {deliveredScript}");
    });

    await RunTest("DesktopGuiApp auto-detects DeepSeek Harness & auto-adopts non-standard Step 2 spec filenames (e.g. 方案设计.md)", async () =>
    {
        Assert(new StepAgentConfig { Path = @"D:\DSH\DeepSeek Harness.exe" }.ResolveEffectiveMode() == AgentMode.DesktopGuiApp,
            "DeepSeek Harness.exe must auto-detect as DesktopGuiApp");

        var fakeAppsDir = Path.Combine(tempRoot, "adopt_gui_apps");
        Directory.CreateDirectory(fakeAppsDir);
        var fakeWb = Path.Combine(fakeAppsDir, "WorkBuddy.exe");
        var fakeAg = Path.Combine(fakeAppsDir, "Antigravity.exe");
        var fakeDsh = Path.Combine(fakeAppsDir, "DeepSeek Harness.exe");
        await File.WriteAllBytesAsync(fakeWb, [0x4D, 0x5A]);
        await File.WriteAllBytesAsync(fakeAg, [0x4D, 0x5A]);
        await File.WriteAllBytesAsync(fakeDsh, [0x4D, 0x5A]);

        var storageDir = Path.Combine(tempRoot, "adopt_storage");
        var outputDir = Path.Combine(tempRoot, "adopt_output");
        var orchestrator = new PipelineOrchestrator();
        var request = new PipelineRequest
        {
            ProjectName = "AdoptSpecGame",
            RequirementText = "做一个类似造梦西游3的3关游戏",
            AutoOpenAgentSessions = false,
            AnalysisAgent = new StepAgentConfig { Path = fakeWb },
            CodingAgent = new StepAgentConfig { Path = fakeAg },
            TestingAgent = new StepAgentConfig { Path = fakeDsh },
            ProjectStorageFolderPath = storageDir,
            OutputFolderPath = outputDir,
            MaxFixRounds = 2
        };

        var result = await orchestrator.RunAsync(
            request,
            onDesktopAgentWaiting: waitReq =>
            {
                if (waitReq is null) return;
                _ = Task.Run(async () =>
                {
                    await Task.Delay(80);
                    if (waitReq.Stage == PipelineStage.RequirementAnalysis)
                    {
                        // Simulate desktop agent saving spec under a custom Chinese filename instead of docs/PROJECT_SPEC.md
                        await File.WriteAllTextAsync(Path.Combine(waitReq.WorkspacePath, "造梦西游3前沿架构方案.md"),
                            "# 造梦西游3 前沿架构方案\n\n使用 Canvas + ECS 分层架构实现3关横版动作游戏。");
                        await File.WriteAllTextAsync(waitReq.DoneFlagPath, "DONE");
                    }
                    else if (waitReq.Stage == PipelineStage.CodeImplementation)
                    {
                        await File.WriteAllTextAsync(Path.Combine(waitReq.WorkspacePath, "index.html"), "<h1>ZaoMeng3</h1>");
                        await File.WriteAllTextAsync(waitReq.DoneFlagPath, "DONE");
                    }
                    else if (waitReq.Stage == PipelineStage.TestingAndBugFix)
                    {
                        await File.WriteAllTextAsync(waitReq.DoneFlagPath, "PASS");
                    }
                });
            });

        Assert(result.Success, $"Expected auto-adopted spec pipeline success, got: {result.ErrorMessage}");
        var adoptedSpec = await File.ReadAllTextAsync(Path.Combine(outputDir, "AdoptSpecGame", "docs", "PROJECT_SPEC.md"));
        Assert(adoptedSpec.Contains("ECS 分层架构"), "Adopted spec content missing from docs/PROJECT_SPEC.md");
    });

    await RunTest("Extended agent timeouts default to 7200s, support 0 (unlimited), clamp up to 86400s, and run cleanly in DesktopGuiAgentExecutor", async () =>
    {
        var defaultStep = new StepAgentConfig();
        Assert(defaultStep.TimeoutSeconds == 7200, $"Expected default StepAgentConfig.TimeoutSeconds=7200, got {defaultStep.TimeoutSeconds}");
        Assert(defaultStep.ResolveTimeout() == TimeSpan.FromHours(2), "Expected 2h default timeout");
        Assert(StepAgentConfig.FormatTimeoutDisplay(7200).Contains("2 小时"), "Expected 2 hours display");

        var unlimitedStep = new StepAgentConfig { TimeoutSeconds = 0 };
        Assert(unlimitedStep.ResolveTimeout() == Timeout.InfiniteTimeSpan, "Expected 0 to resolve to Timeout.InfiniteTimeSpan");
        Assert(StepAgentConfig.FormatTimeoutDisplay(0) == "不限时", "Expected 0 display as 不限时");

        var hugeStep = new StepAgentConfig { TimeoutSeconds = 200000 };
        Assert(hugeStep.ResolveTimeout() == TimeSpan.FromSeconds(86400), "Expected upper clamp at 86400s (24h)");

        var defaultApi = new GlobalApiSettings();
        Assert(defaultApi.TimeoutSeconds == 3600, $"Expected default GlobalApiSettings.TimeoutSeconds=3600, got {defaultApi.TimeoutSeconds}");

        // SettingsStore round-trips 0 (unlimited) and 14400 (4h)
        var settingsFile = Path.Combine(tempRoot, "timeout_settings.json");
        var toSave = new AppSettings
        {
            AnalysisAgent = new StepAgentConfig { TimeoutSeconds = 0 },
            CodingAgent = new StepAgentConfig { TimeoutSeconds = 14400 },
            TestingAgent = new StepAgentConfig { TimeoutSeconds = 7200 },
            GlobalApi = new GlobalApiSettings { TimeoutSeconds = 0 }
        };
        SettingsStore.Save(toSave, settingsFile);
        var loaded = SettingsStore.Load(settingsFile);
        Assert(loaded.AnalysisAgent.TimeoutSeconds == 0, "Expected 0 timeout preserved on reload");
        Assert(loaded.CodingAgent.TimeoutSeconds == 14400, "Expected 14400 timeout preserved on reload");
        Assert(loaded.GlobalApi.TimeoutSeconds == 0, "Expected GlobalApi 0 timeout preserved on reload");

        // DesktopGuiAgentExecutor runs cleanly with TimeoutSeconds = 0 (unlimited)
        var fakeExe = Path.Combine(tempRoot, "WorkBuddy.exe");
        await File.WriteAllBytesAsync(fakeExe, [0x4D, 0x5A]);
        var wsDir = Path.Combine(tempRoot, "unlimited_ws");
        Directory.CreateDirectory(wsDir);
        var flagPath = Path.Combine(wsDir, "done.flag");
        var executor = new DesktopGuiAgentExecutor();
        var execTask = executor.ExecuteAsync(
            new StepAgentConfig { Path = fakeExe, TimeoutSeconds = 0 },
            new AgentExecutionContext
            {
                Stage = PipelineStage.CodeImplementation,
                WorkspacePath = wsDir,
                DoneFlagPath = flagPath,
                AutoOpenSessionWindow = false
            },
            _ => { },
            waitReq =>
            {
                if (waitReq is null) return;
                Assert(waitReq.TimeoutSeconds == 0, "Expected waitRequest.TimeoutSeconds == 0");
                _ = Task.Run(async () =>
                {
                    await Task.Delay(60);
                    await File.WriteAllTextAsync(flagPath, "DONE");
                });
            },
            CancellationToken.None);

        var execRes = await execTask;
        Assert(execRes.Success, $"Expected unlimited desktop execution success, got: {execRes.ErrorText}");
    });

    await RunTest("DesktopGuiAgentExecutor compacts oversized Coding/Testing clipboard prompts and defaults shortcut to 自动", () =>
    {
        var cfg = new StepAgentConfig();
        Assert(cfg.GuiNewSessionShortcut == "自动", $"Expected default GuiNewSessionShortcut='自动', got '{cfg.GuiNewSessionShortcut}'");

        var hugeSpecPrompt = "# Massive Coding Prompt\n" + new string('A', 6000);
        var codingCtx = new AgentExecutionContext
        {
            Stage = PipelineStage.CodeImplementation,
            ProjectName = "ZaoMeng3",
            WorkspacePath = @"C:\Demo\ZaoMeng3",
            SpecFilePath = @"C:\Demo\ZaoMeng3\docs\PROJECT_SPEC.md",
            TaskFilePath = @"C:\Demo\ZaoMeng3\.agentflow\sessions\coding_task.md",
            DoneFlagPath = @"C:\Demo\ZaoMeng3\.agentflow\sessions\step3_done.flag",
            PromptText = hugeSpecPrompt
        };
        var compactCoding = DesktopGuiAgentExecutor.BuildDesktopDispatchPrompt(codingCtx);
        Assert(compactCoding.Length < 1200, $"Expected compact coding dispatch prompt < 1200 chars, got {compactCoding.Length}");
        Assert(compactCoding.Contains("PROJECT_SPEC.md") && compactCoding.Contains("step3_done.flag"),
            "Compact coding dispatch prompt must include spec path and done flag path");

        var shortCtx = new AgentExecutionContext
        {
            Stage = PipelineStage.RequirementAnalysis,
            PromptText = "Short analysis prompt",
            TaskFilePath = @"C:\Demo\task.md"
        };
        Assert(DesktopGuiAgentExecutor.BuildDesktopDispatchPrompt(shortCtx) == "Short analysis prompt",
            "Short prompts should stay verbatim");
        return Task.CompletedTask;
    });

    await RunTest("SearchFrontierArchitecture toggle enables/disables search prompt, sandbox web_search, tool schema, and settings persistence", async () =>
    {
        var perm = SessionPermissionSettings.FromPreset(SessionPermissionPreset.DevAndTest);
        var reqOn = new PipelineRequest
        {
            ProjectName = "DemoOn",
            RequirementText = "做一个任务管理工具",
            PrioritizeFrontierArchitecture = true,
            SearchFrontierArchitecture = true
        };
        var promptOn = PipelineOrchestrator.BuildAnalysisPrompt(reqOn, @"C:\Demo\docs\PROJECT_SPEC.md", perm);
        Assert(promptOn.Contains("联网搜索前沿架构开关：✅ 已开启"), "Expected search-enabled directive in analysis prompt");

        var reqOff = new PipelineRequest
        {
            ProjectName = "DemoOff",
            RequirementText = "做一个任务管理工具",
            PrioritizeFrontierArchitecture = true,
            SearchFrontierArchitecture = false
        };
        var promptOff = PipelineOrchestrator.BuildAnalysisPrompt(reqOff, @"C:\Demo\docs\PROJECT_SPEC.md", perm);
        Assert(promptOff.Contains("联网搜索前沿架构开关：⛔ 已关闭"), "Expected search-disabled directive in analysis prompt");
        Assert(promptOff.Contains("请勿调用 `web_search`"), "Expected explicit prohibition of web_search when toggle is off");

        // Tool definitions omit web_search when disabled, include when enabled
        var toolsWithSearch = ConfigApiAgentExecutor.BuildToolDefinitions(PipelineStage.RequirementAnalysis, includeWebSearch: true);
        var toolsNoSearch = ConfigApiAgentExecutor.BuildToolDefinitions(PipelineStage.RequirementAnalysis, includeWebSearch: false);
        Assert(toolsWithSearch.Any(t => t.Name == "web_search"), "Expected web_search tool when enabled");
        Assert(!toolsNoSearch.Any(t => t.Name == "web_search"), "Expected web_search tool omitted when disabled");

        // Sandbox hard-blocks web_search during RequirementAnalysis when SearchFrontierArchitecture == false even if AllowNetworkAccess == true
        var sandbox = new AgentToolSandbox();
        var offCtx = new AgentExecutionContext
        {
            Stage = PipelineStage.RequirementAnalysis,
            WorkspacePath = tempRoot,
            SearchFrontierArchitecture = false,
            Permissions = perm
        };
        var blockedRes = await sandbox.ExecuteToolAsync(
            "web_search",
            JsonDocument.Parse("""{"query":"modern ecs architecture"}""").RootElement,
            offCtx,
            _ => { },
            CancellationToken.None);
        Assert(!blockedRes.Allowed && blockedRes.Output.Contains("已关闭「联网搜索前沿架构」开关"),
            $"Expected sandbox to block web_search when SearchFrontierArchitecture=false, got: {blockedRes.Output}");

        // SettingsStore round-trips SearchFrontierArchitecture = false
        var sf = Path.Combine(tempRoot, "search_frontier_settings.json");
        SettingsStore.Save(new AppSettings { SearchFrontierArchitecture = false }, sf);
        var loaded = SettingsStore.Load(sf);
        Assert(!loaded.SearchFrontierArchitecture, "Expected SearchFrontierArchitecture=false persisted cleanly");
    });

    await RunTest("AgentAdapterRegistry adapts 16+ mainstream CLI agents & 25+ desktop AI apps with per-app shortcuts", () =>
    {
        var perm = SessionPermissionSettings.FromPreset(SessionPermissionPreset.FullAuto);
        var cliExpectations = new (string Path, string ExpectedId, string MustContain)[]
        {
            ("claude", "claude", "--dangerously-skip-permissions"),
            ("codex", "codex", "exec"),
            ("gemini", "gemini", "--yolo"),
            ("agy", "agy", "-p"),
            ("opencode", "opencode", "run"),
            ("aider", "aider", "--message-file"),
            ("qwen", "qwen", "--yolo"),
            ("kimi", "kimi", "--print"),
            ("cursor-agent", "cursor-agent", "--force"),
            ("kiro-cli", "kiro-cli", "--trust-all-tools"),
            ("copilot", "copilot", "--allow-all-tools"),
            ("goose", "goose", "run -i"),
            ("amp", "amp", "-x"),
            ("iflow", "iflow", "--yolo"),
            ("droid", "droid", "--auto high"),
            ("auggie", "auggie", "--print")
        };

        foreach (var (path, expectedId, mustContain) in cliExpectations)
        {
            var adapter = AgentAdapterRegistry.ResolveCliAdapter(path, perm);
            Assert(adapter.Id == expectedId, $"Expected CLI adapter '{expectedId}' for '{path}', got '{adapter.Id}'");
            Assert(adapter.ArgumentsTemplate.Contains(mustContain), $"Expected '{mustContain}' in args for '{path}', got '{adapter.ArgumentsTemplate}'");
        }

        Assert(AgentAdapterRegistry.ResolveDesktopProfile(@"C:\Apps\Antigravity.exe").FallbackNewSessionShortcut == "Ctrl+Shift+L", "Antigravity shortcut mismatch");
        Assert(AgentAdapterRegistry.ResolveDesktopProfile(@"C:\Apps\Trae CN.exe").FallbackNewSessionShortcut == "Ctrl+U", "Trae shortcut mismatch");
        Assert(AgentAdapterRegistry.ResolveDesktopProfile(@"C:\Apps\Cursor.exe").FallbackNewSessionShortcut == "Ctrl+L", "Cursor shortcut mismatch");
        Assert(AgentAdapterRegistry.ResolveDesktopProfile(@"C:\Apps\Code.exe").FallbackNewSessionShortcut == "Ctrl+Shift+I", "VS Code shortcut mismatch");
        Assert(AgentAdapterRegistry.ResolveDesktopProfile(@"C:\Apps\ChatGPT.exe").FallbackNewSessionShortcut == "Ctrl+Shift+O", "ChatGPT shortcut mismatch");
        Assert(AgentAdapterRegistry.ResolveDesktopProfile(@"C:\Apps\Cherry Studio.exe").FallbackNewSessionShortcut == "Ctrl+N", "Cherry Studio shortcut mismatch");
        Assert(AgentAdapterRegistry.ResolveDesktopProfile(@"C:\Apps\Doubao.exe").ExtraNewSessionKeywords.Contains("新对话"), "Doubao keywords mismatch");
        Assert(ExecutableInspector.IsDesktopGuiApp(@"C:\Apps\Trae CN.exe"), "Trae CN should detect as DesktopGuiApp");
        Assert(ExecutableInspector.IsDesktopGuiApp(@"C:\Apps\Doubao.exe"), "Doubao should detect as DesktopGuiApp");
        Assert(!ExecutableInspector.IsDesktopGuiApp("claude"), "Bare claude CLI should NOT detect as DesktopGuiApp");
        return Task.CompletedTask;
    });

    await RunTest("CliAgentExecutor skips Windows npm Unix shims & ConfigApiAgentExecutor auto-adapts reasoning models rejecting temperature", async () =>
    {
        // 1. Simulate Windows npm folder with extensionless #!/bin/sh shim next to .cmd wrapper
        var npmDir = Path.Combine(tempRoot, "fake_npm");
        Directory.CreateDirectory(npmDir);
        var unixShim = Path.Combine(npmDir, "mycli");
        var cmdWrapper = Path.Combine(npmDir, "mycli.cmd");
        await File.WriteAllTextAsync(unixShim, "#!/bin/sh\necho unix\n");
        await File.WriteAllTextAsync(cmdWrapper, "@echo off\r\necho windows\r\n");

        var resolvedDirect = CliAgentExecutor.ResolveExecutablePath(unixShim);
        Assert(string.Equals(resolvedDirect, cmdWrapper, StringComparison.OrdinalIgnoreCase),
            $"Expected Windows .cmd wrapper instead of Unix shim, got: {resolvedDirect}");

        // 2. Simulate OpenAI reasoning model (e.g., o3 / deepseek-reasoner) rejecting temperature on 1st call then succeeding
        var callCount = 0;
        var stub = new StubHttpHandler(req =>
        {
            callCount++;
            var body = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            if (callCount == 1 && body.Contains("\"temperature\""))
            {
                return new HttpResponseMessage(System.Net.HttpStatusCode.BadRequest)
                {
                    Content = new StringContent("""{"error":{"message":"Unsupported parameter: 'temperature' is not supported with this model"}}""", Encoding.UTF8, "application/json")
                };
            }

            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("""{"choices":[{"message":{"role":"assistant","content":"# Adapted Spec\nSuccess without temperature"}}]}""", Encoding.UTF8, "application/json")
            };
        });

        var cfgPath = Path.Combine(tempRoot, "reasoning_agent.json");
        await File.WriteAllTextAsync(cfgPath, """{"name":"Reasoning","provider":"siliconflow","baseUrl":"https://api.siliconflow.cn/v1","apiKey":"test-key","model":"custom-reasoner"}""");
        var wsDir = Path.Combine(tempRoot, "reasoning_ws");
        Directory.CreateDirectory(wsDir);
        var specPath = Path.Combine(wsDir, "docs", "PROJECT_SPEC.md");

        var apiExec = new ConfigApiAgentExecutor(stub);
        var res = await apiExec.ExecuteAsync(
            new StepAgentConfig { Path = cfgPath },
            new AgentExecutionContext
            {
                Stage = PipelineStage.RequirementAnalysis,
                WorkspacePath = wsDir,
                SpecFilePath = specPath,
                PromptText = "Write spec",
                Permissions = SessionPermissionSettings.FromPreset(SessionPermissionPreset.DevAndTest)
            },
            _ => { },
            CancellationToken.None);

        Assert(res.Success && callCount == 2, $"Expected reasoning auto-fallback success on 2nd call, got Success={res.Success}, calls={callCount}, err={res.ErrorText}");
        Assert(File.Exists(specPath), "Expected spec file written after reasoning fallback");
    });
}
finally
{
    try { Directory.Delete(tempRoot, recursive: true); } catch { }
}

Console.WriteLine($"\nSummary: {passed} passed, {failed} failed.");
return failed == 0 ? 0 : 1;

sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(responder(request));
}
