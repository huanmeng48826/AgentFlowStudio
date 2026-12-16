using System.Diagnostics;
using System.Text;
using AgentFlowStudio.Core.Models;

namespace AgentFlowStudio.Core.Services;

public sealed class CliAgentExecutor
{
    public async Task<AgentExecutionResult> ExecuteAsync(
        StepAgentConfig config,
        AgentExecutionContext context,
        Action<PipelineLogEntry> log,
        CancellationToken cancellationToken)
    {
        var agentPath = config.Path.Trim();
        if (string.IsNullOrWhiteSpace(agentPath))
        {
            return new AgentExecutionResult
            {
                Success = false,
                ExitCode = -1,
                SessionId = context.SessionId,
                ErrorText = "未指定 Agent 文件路径。"
            };
        }

        var resolvedPath = ResolveExecutablePath(agentPath);
        if (resolvedPath is null)
        {
            return new AgentExecutionResult
            {
                Success = false,
                ExitCode = -1,
                SessionId = context.SessionId,
                ErrorText = $"找不到指定的 Agent 文件或程序：{agentPath}"
            };
        }

        var perm = context.Permissions;
        var (argsTemplate, suggestedStdin, presetLabel) = StepAgentConfig.SuggestCliPreset(resolvedPath, perm);
        var effectiveArgsTemplate = string.IsNullOrWhiteSpace(config.ArgumentsTemplate)
            ? argsTemplate
            : config.ArgumentsTemplate;
        var useStdin = config.PassPromptViaStdin || (string.IsNullOrWhiteSpace(config.ArgumentsTemplate) && suggestedStdin);

        var shortPrompt = $"请阅读任务文件并完成步骤({context.StepKey})：{context.TaskFilePath}";
        var expandedArgs = ExpandTemplate(effectiveArgsTemplate, context, shortPrompt);

        var (fileName, processArgs) = BuildProcessCommand(resolvedPath, expandedArgs);
        var openWindow = OperatingSystem.IsWindows() && context.AutoOpenSessionWindow;

        log(new PipelineLogEntry
        {
            Stage = context.Stage,
            Level = PipelineLogLevel.Info,
            Message = $"创建新会话 [{context.SessionId[..8]}] 启动 [{presetLabel}]：{Path.GetFileName(resolvedPath)} | 权限：{perm.PresetDisplayName()}（{perm.ToDisplaySummary()}）"
        });

        var env = BuildSessionEnvironment(context, config);
        var timeout = config.ResolveTimeout();

        (int ExitCode, string Stdout, string Stderr, bool TimedOut) result;
        if (openWindow)
        {
            log(new PipelineLogEntry
            {
                Stage = context.Stage,
                Level = PipelineLogLevel.Info,
                Message = $"正在自动打开独立 Agent 新会话窗口（Session: {context.SessionId[..8]}）..."
            });

            result = await RunInVisibleSessionWindowAsync(
                fileName,
                processArgs,
                context,
                env,
                useStdin,
                timeout,
                log,
                cancellationToken);
        }
        else
        {
            result = await RunProcessSilentAsync(
                fileName,
                processArgs,
                context.WorkspacePath,
                env,
                useStdin ? context.PromptText : null,
                timeout,
                context.Stage,
                log,
                cancellationToken);

            await SaveSessionLogAsync(context.SessionLogPath, result.Stdout, result.Stderr, cancellationToken);
        }

        var writtenFiles = new List<string>();
        var outputText = result.Stdout;
        if (File.Exists(context.OutputFilePath))
        {
            var fileOut = await File.ReadAllTextAsync(context.OutputFilePath, cancellationToken);
            if (!string.IsNullOrWhiteSpace(fileOut))
            {
                outputText = string.IsNullOrWhiteSpace(outputText)
                    ? fileOut
                    : $"{outputText}\n{fileOut}";
            }
        }

        var blocks = FileProtocolParser.ParseFileBlocks(outputText);
        if (blocks.Count > 0)
        {
            if (perm.AllowFileWrite || context.Stage == PipelineStage.RequirementAnalysis)
            {
                writtenFiles = await FileProtocolParser.ApplyFileBlocksAsync(context.WorkspacePath, blocks, cancellationToken);
            }
            else
            {
                log(new PipelineLogEntry
                {
                    Stage = context.Stage,
                    Level = PipelineLogLevel.Warning,
                    Message = "当前新会话权限已禁用「写文件」，已拦截输出中的代码写入指令。"
                });
            }
        }

        return new AgentExecutionResult
        {
            Success = result.ExitCode == 0 && !result.TimedOut,
            ExitCode = result.ExitCode,
            SessionId = context.SessionId,
            OutputText = outputText,
            ErrorText = result.Stderr,
            WrittenFiles = writtenFiles
        };
    }

    public async Task<(int ExitCode, string Output)> RunShellCommandAsync(
        string command,
        string workingDirectory,
        PipelineStage stage,
        Action<PipelineLogEntry> log,
        CancellationToken cancellationToken,
        int timeoutSeconds = 1800)
    {
        log(new PipelineLogEntry
        {
            Stage = stage,
            Level = PipelineLogLevel.Info,
            Message = $"执行测试命令：{command}"
        });

        var isWindows = OperatingSystem.IsWindows();
        var shell = isWindows ? "powershell.exe" : "/bin/sh";
        var encodedArgs = isWindows
            ? $"-NoProfile -ExecutionPolicy Bypass -Command \"[Console]::OutputEncoding=[System.Text.Encoding]::UTF8; {command.Replace("\"", "\\\"")}\""
            : $"-c \"{command.Replace("\"", "\\\"")}\"";

        var result = await RunProcessSilentAsync(
            shell,
            encodedArgs,
            workingDirectory,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["PYTHONIOENCODING"] = "utf-8",
                ["PYTHONUTF8"] = "1"
            },
            null,
            timeoutSeconds <= 0
                ? Timeout.InfiniteTimeSpan
                : TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 10, 14400)),
            stage,
            log,
            cancellationToken);

        var combined = string.IsNullOrWhiteSpace(result.Stderr)
            ? result.Stdout
            : $"{result.Stdout}\n[STDERR]\n{result.Stderr}".Trim();

        return (result.ExitCode, combined);
    }

    private static Dictionary<string, string> BuildSessionEnvironment(AgentExecutionContext context, StepAgentConfig config)
    {
        var perm = context.Permissions;
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["AGENTFLOW_SESSION_ID"] = context.SessionId,
            ["AGENTFLOW_NEW_SESSION"] = "1",
            ["AGENTFLOW_STEP"] = context.StepKey,
            ["AGENTFLOW_PROJECT_NAME"] = context.ProjectName,
            ["AGENTFLOW_WORKSPACE"] = context.WorkspacePath,
            ["AGENTFLOW_TASK_FILE"] = context.TaskFilePath,
            ["AGENTFLOW_SPEC_FILE"] = context.SpecFilePath,
            ["AGENTFLOW_OUTPUT_FILE"] = context.OutputFilePath,
            ["AGENTFLOW_SESSION_LOG"] = context.SessionLogPath,
            ["AGENTFLOW_ROUND"] = context.Round.ToString(),
            ["AGENTFLOW_PERMISSION_PRESET"] = perm.Preset.ToString(),
            ["AGENTFLOW_PERM_FILE_READ"] = perm.AllowFileRead ? "1" : "0",
            ["AGENTFLOW_PERM_FILE_WRITE"] = perm.AllowFileWrite ? "1" : "0",
            ["AGENTFLOW_PERM_SHELL_EXEC"] = perm.AllowShellExecute ? "1" : "0",
            ["AGENTFLOW_PERM_NETWORK"] = perm.AllowNetworkAccess ? "1" : "0",
            ["AGENTFLOW_SEARCH_FRONTIER_ARCH"] = context.SearchFrontierArchitecture ? "1" : "0",
            ["AGENTFLOW_PERM_AUTO_APPROVE"] = perm.AutoApproveActions ? "1" : "0",
            ["AGENTFLOW_PERM_RESTRICT_PROJECT_DIR"] = perm.RestrictToProjectFolder ? "1" : "0",
            ["PYTHONIOENCODING"] = "utf-8",
            ["PYTHONUTF8"] = "1"
        };

        foreach (var pair in config.ExtraEnvironment)
        {
            env[pair.Key] = pair.Value;
        }

        return env;
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr, bool TimedOut)> RunInVisibleSessionWindowAsync(
        string fileName,
        string arguments,
        AgentExecutionContext context,
        Dictionary<string, string> env,
        bool useStdin,
        TimeSpan timeout,
        Action<PipelineLogEntry> log,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(context.SessionDirPath);
        var shortId = context.SessionId[..8];
        var launcherPath = Path.Combine(context.SessionDirPath, $"launch_{context.StepKey}_r{context.Round}_{shortId}.ps1");
        var exitCodePath = Path.Combine(context.SessionDirPath, $"exit_{context.StepKey}_r{context.Round}_{shortId}.txt");
        var logFilePath = context.SessionLogPath;

        if (File.Exists(exitCodePath)) File.Delete(exitCodePath);
        await File.WriteAllTextAsync(logFilePath, string.Empty, new UTF8Encoding(false), cancellationToken);

        var windowTitle = $"[AgentFlow 新会话] {PipelineLogEntry.StageLabel(context.Stage)} | Session {shortId} | 权限: {context.Permissions.PresetDisplayName()}";
        var scriptBuilder = new StringBuilder();
        scriptBuilder.AppendLine("[Console]::InputEncoding = [System.Text.Encoding]::UTF8");
        scriptBuilder.AppendLine("[Console]::OutputEncoding = [System.Text.Encoding]::UTF8");
        scriptBuilder.AppendLine($"$Host.UI.RawUI.WindowTitle = '{EscapePsSingleQuoted(windowTitle)}'");
        scriptBuilder.AppendLine($"Set-Location -LiteralPath '{EscapePsSingleQuoted(context.WorkspacePath)}'");

        foreach (var kv in env)
        {
            scriptBuilder.AppendLine($"$env:{kv.Key} = '{EscapePsSingleQuoted(kv.Value)}'");
        }

        scriptBuilder.AppendLine("Write-Host '======================================================================' -ForegroundColor DarkCyan");
        scriptBuilder.AppendLine($"Write-Host ' AgentFlow Studio - 自动创建全新 Agent 会话' -ForegroundColor Cyan");
        scriptBuilder.AppendLine($"Write-Host ' 步骤: {EscapePsSingleQuoted(PipelineLogEntry.StageLabel(context.Stage))} (第 {context.Round} 轮)' -ForegroundColor White");
        scriptBuilder.AppendLine($"Write-Host ' Session ID: {EscapePsSingleQuoted(context.SessionId)}' -ForegroundColor Green");
        scriptBuilder.AppendLine($"Write-Host ' 会话权限: {EscapePsSingleQuoted(context.Permissions.PresetDisplayName())} ({EscapePsSingleQuoted(context.Permissions.ToDisplaySummary())})' -ForegroundColor Yellow");
        scriptBuilder.AppendLine($"Write-Host ' 项目目录: {EscapePsSingleQuoted(context.WorkspacePath)}' -ForegroundColor Gray");
        scriptBuilder.AppendLine("Write-Host '======================================================================' -ForegroundColor DarkCyan");
        scriptBuilder.AppendLine();
        scriptBuilder.AppendLine($"$logPath = '{EscapePsSingleQuoted(logFilePath)}'");
        scriptBuilder.AppendLine($"$exitPath = '{EscapePsSingleQuoted(exitCodePath)}'");
        scriptBuilder.AppendLine("$utf8NoBom = New-Object System.Text.UTF8Encoding($false)");
        scriptBuilder.AppendLine("$psi = New-Object System.Diagnostics.ProcessStartInfo");
        scriptBuilder.AppendLine($"$psi.FileName = '{EscapePsSingleQuoted(fileName)}'");
        scriptBuilder.AppendLine($"$psi.Arguments = '{EscapePsSingleQuoted(arguments)}'");
        scriptBuilder.AppendLine($"$psi.WorkingDirectory = '{EscapePsSingleQuoted(context.WorkspacePath)}'");
        scriptBuilder.AppendLine("$psi.UseShellExecute = $false");
        scriptBuilder.AppendLine("$psi.RedirectStandardOutput = $true");
        scriptBuilder.AppendLine("$psi.RedirectStandardError = $true");
        scriptBuilder.AppendLine($"$psi.RedirectStandardInput = {(useStdin ? "$true" : "$false")}");
        scriptBuilder.AppendLine("$psi.StandardOutputEncoding = [System.Text.Encoding]::UTF8");
        scriptBuilder.AppendLine("$psi.StandardErrorEncoding = [System.Text.Encoding]::UTF8");
        scriptBuilder.AppendLine("$proc = New-Object System.Diagnostics.Process");
        scriptBuilder.AppendLine("$proc.StartInfo = $psi");
        scriptBuilder.AppendLine("$outQueue = [System.Collections.Concurrent.ConcurrentQueue[string]]::new()");
        scriptBuilder.AppendLine("$errQueue = [System.Collections.Concurrent.ConcurrentQueue[string]]::new()");
        scriptBuilder.AppendLine("$proc.add_OutputDataReceived({ param($s, $e) if ($null -ne $e.Data) { $outQueue.Enqueue($e.Data) } })");
        scriptBuilder.AppendLine("$proc.add_ErrorDataReceived({ param($s, $e) if ($null -ne $e.Data) { $errQueue.Enqueue($e.Data) } })");
        scriptBuilder.AppendLine("$null = $proc.Start()");

        if (useStdin)
        {
            scriptBuilder.AppendLine($"$promptContent = [System.IO.File]::ReadAllText('{EscapePsSingleQuoted(context.TaskFilePath)}', [System.Text.Encoding]::UTF8)");
            scriptBuilder.AppendLine("$writer = New-Object System.IO.StreamWriter($proc.StandardInput.BaseStream, $utf8NoBom)");
            scriptBuilder.AppendLine("$writer.Write($promptContent)");
            scriptBuilder.AppendLine("$writer.Flush()");
            scriptBuilder.AppendLine("$writer.Close()");
        }

        scriptBuilder.AppendLine("$proc.BeginOutputReadLine()");
        scriptBuilder.AppendLine("$proc.BeginErrorReadLine()");
        scriptBuilder.AppendLine("function Flush-Queues {");
        scriptBuilder.AppendLine("    $line = $null");
        scriptBuilder.AppendLine("    while ($outQueue.TryDequeue([ref]$line)) {");
        scriptBuilder.AppendLine("        Write-Host $line");
        scriptBuilder.AppendLine("        [System.IO.File]::AppendAllText($logPath, $line + \"`n\", $utf8NoBom)");
        scriptBuilder.AppendLine("    }");
        scriptBuilder.AppendLine("    while ($errQueue.TryDequeue([ref]$line)) {");
        scriptBuilder.AppendLine("        Write-Host $line -ForegroundColor Yellow");
        scriptBuilder.AppendLine("        [System.IO.File]::AppendAllText($logPath, \"[stderr] \" + $line + \"`n\", $utf8NoBom)");
        scriptBuilder.AppendLine("    }");
        scriptBuilder.AppendLine("}");
        scriptBuilder.AppendLine("while (-not $proc.HasExited) { Flush-Queues; Start-Sleep -Milliseconds 120 }");
        scriptBuilder.AppendLine("$proc.WaitForExit()");
        scriptBuilder.AppendLine("Start-Sleep -Milliseconds 100");
        scriptBuilder.AppendLine("Flush-Queues");
        scriptBuilder.AppendLine("$code = $proc.ExitCode");
        scriptBuilder.AppendLine("[System.IO.File]::WriteAllText($exitPath, $code.ToString(), $utf8NoBom)");
        scriptBuilder.AppendLine("Write-Host \"`n[会话结束] ExitCode=$code\" -ForegroundColor Cyan");

        if (context.CloseSessionWindowOnExit)
        {
            scriptBuilder.AppendLine("Start-Sleep -Milliseconds 900");
        }
        else
        {
            scriptBuilder.AppendLine("Write-Host '流水线已自动继续执行下一步。按 Enter 可关闭此会话窗口。' -ForegroundColor DarkGray");
            scriptBuilder.AppendLine("$null = Read-Host");
        }

        await File.WriteAllTextAsync(launcherPath, scriptBuilder.ToString(), new UTF8Encoding(true), cancellationToken);

        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{launcherPath}\"",
            WorkingDirectory = context.WorkspacePath,
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Normal
        };

        using var consoleProc = Process.Start(psi);
        if (consoleProc is null)
        {
            return (-1, string.Empty, "无法打开 Agent 独立会话控制台窗口。", false);
        }

        using var timeoutCts = timeout == Timeout.InfiniteTimeSpan
            ? new CancellationTokenSource()
            : new CancellationTokenSource(timeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

        long lastReadPos = 0;
        var timedOut = false;

        try
        {
            while (!File.Exists(exitCodePath) && !consoleProc.HasExited)
            {
                lastReadPos = await StreamNewLogLinesAsync(logFilePath, lastReadPos, context.Stage, log, linkedCts.Token);
                await Task.Delay(200, linkedCts.Token);
            }
        }
        catch (OperationCanceledException)
        {
            TryKillTree(consoleProc);
            if (timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                timedOut = true;
                log(new PipelineLogEntry
                {
                    Stage = context.Stage,
                    Level = PipelineLogLevel.Error,
                    Message = $"Agent 新会话执行超过 {timeout.TotalSeconds:0} 秒，已终止窗口。"
                });
            }
            else
            {
                throw;
            }
        }

        // Flush final log lines
        await StreamNewLogLinesAsync(logFilePath, lastReadPos, context.Stage, log, CancellationToken.None);

        var fullLog = File.Exists(logFilePath)
            ? await File.ReadAllTextAsync(logFilePath, Encoding.UTF8, CancellationToken.None)
            : string.Empty;

        int exitCode;
        if (timedOut)
        {
            exitCode = -2;
        }
        else if (File.Exists(exitCodePath) &&
                 int.TryParse((await File.ReadAllTextAsync(exitCodePath, CancellationToken.None)).Trim(), out var parsedCode))
        {
            exitCode = parsedCode;
        }
        else
        {
            exitCode = consoleProc.HasExited ? consoleProc.ExitCode : -1;
        }

        return (exitCode, fullLog.Trim(), exitCode == 0 ? string.Empty : fullLog.Trim(), timedOut);
    }

    private static async Task<long> StreamNewLogLinesAsync(
        string logFilePath,
        long lastPosition,
        PipelineStage stage,
        Action<PipelineLogEntry> log,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(logFilePath)) return lastPosition;

        try
        {
            await using var fs = new FileStream(logFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (fs.Length <= lastPosition) return lastPosition;
            fs.Seek(lastPosition, SeekOrigin.Begin);
            using var reader = new StreamReader(fs, Encoding.UTF8);
            var chunk = await reader.ReadToEndAsync(cancellationToken);
            var newPos = fs.Position;

            foreach (var rawLine in chunk.Split('\n'))
            {
                var line = rawLine.TrimEnd('\r');
                if (string.IsNullOrWhiteSpace(line)) continue;
                log(new PipelineLogEntry
                {
                    Stage = stage,
                    Level = line.StartsWith("[stderr]", StringComparison.OrdinalIgnoreCase)
                        ? PipelineLogLevel.Warning
                        : PipelineLogLevel.AgentOutput,
                    Message = line
                });
            }

            return newPos;
        }
        catch
        {
            return lastPosition;
        }
    }

    private static async Task SaveSessionLogAsync(string logPath, string stdout, string stderr, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(logPath)) return;
        var dir = Path.GetDirectoryName(logPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var content = string.IsNullOrWhiteSpace(stderr)
            ? stdout
            : $"{stdout}\n[STDERR]\n{stderr}".Trim();
        await File.WriteAllTextAsync(logPath, content, new UTF8Encoding(false), cancellationToken);
    }

    private static string EscapePsSingleQuoted(string input) => input.Replace("'", "''");

    public static string? ResolveExecutablePath(string inputPath)
    {
        var trimmed = (inputPath ?? string.Empty).Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(trimmed)) return null;

        if (File.Exists(trimmed))
        {
            var full = Path.GetFullPath(trimmed);
            // On Windows, npm/pnpm/yarn install extensionless Unix #!/bin/sh shims next to .cmd/.ps1 wrappers.
            // Prefer the Windows .cmd/.exe/.ps1 wrapper so Process.Start never fails with Win32Exception.
            if (OperatingSystem.IsWindows() && string.IsNullOrEmpty(Path.GetExtension(full)) && LooksLikeUnixShebang(full))
            {
                foreach (var winExt in new[] { ".exe", ".cmd", ".bat", ".ps1" })
                {
                    if (File.Exists(full + winExt))
                    {
                        return full + winExt;
                    }
                }
            }

            return full;
        }

        // Collect PATH plus common Windows CLI install locations (npm, bun, cargo, local bin, antigravity)
        var searchDirs = new List<string>();
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var d = dir.Trim().Trim('"');
            if (!string.IsNullOrEmpty(d)) searchDirs.Add(d);
        }

        if (OperatingSystem.IsWindows())
        {
            var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            foreach (var extra in new[]
            {
                Path.Combine(appData, "npm"),
                Path.Combine(userProfile, ".local", "bin"),
                Path.Combine(userProfile, ".bun", "bin"),
                Path.Combine(userProfile, ".cargo", "bin"),
                Path.Combine(userProfile, ".gemini", "antigravity", "bin"),
                Path.Combine(localAppData, "Microsoft", "WinGet", "Links")
            })
            {
                if (!string.IsNullOrEmpty(extra) && Directory.Exists(extra) &&
                    !searchDirs.Contains(extra, StringComparer.OrdinalIgnoreCase))
                {
                    searchDirs.Add(extra);
                }
            }
        }

        // CRITICAL on Windows: search .exe/.cmd/.bat/.ps1 BEFORE extensionless "" to avoid hitting npm Unix bash shims!
        var hasExt = !string.IsNullOrEmpty(Path.GetExtension(trimmed));
        var extensions = OperatingSystem.IsWindows()
            ? (hasExt ? new[] { "" } : new[] { ".exe", ".cmd", ".bat", ".ps1", "" })
            : new[] { "" };

        foreach (var dir in searchDirs)
        {
            foreach (var ext in extensions)
            {
                var candidate = Path.Combine(dir, trimmed + ext);
                if (!File.Exists(candidate)) continue;
                if (OperatingSystem.IsWindows() && string.IsNullOrEmpty(Path.GetExtension(candidate)) && LooksLikeUnixShebang(candidate))
                {
                    continue;
                }

                return candidate;
            }
        }

        return null;
    }

    private static bool LooksLikeUnixShebang(string filePath)
    {
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            Span<byte> header = stackalloc byte[2];
            var read = fs.Read(header);
            return read == 2 && header[0] == (byte)'#' && header[1] == (byte)'!';
        }
        catch
        {
            return false;
        }
    }

    private static (string FileName, string Arguments) BuildProcessCommand(string scriptOrExePath, string expandedArgs)
    {
        var ext = Path.GetExtension(scriptOrExePath).ToLowerInvariant();
        return ext switch
        {
            ".ps1" => (
                "powershell.exe",
                $"-NoProfile -ExecutionPolicy Bypass -File \"{scriptOrExePath}\" {expandedArgs}".Trim()
            ),
            ".py" => (
                "python",
                $"-u \"{scriptOrExePath}\" {expandedArgs}".Trim()
            ),
            ".js" or ".mjs" or ".cjs" => (
                "node",
                $"\"{scriptOrExePath}\" {expandedArgs}".Trim()
            ),
            ".bat" or ".cmd" => (
                "cmd.exe",
                $"/d /s /c \"\"{scriptOrExePath}\" {expandedArgs}\""
            ),
            _ => (scriptOrExePath, expandedArgs)
        };
    }

    private static string ExpandTemplate(string template, AgentExecutionContext ctx, string shortPrompt)
    {
        return template
            .Replace("{session_id}", ctx.SessionId, StringComparison.OrdinalIgnoreCase)
            .Replace("{task_file}", ctx.TaskFilePath, StringComparison.OrdinalIgnoreCase)
            .Replace("{workspace}", ctx.WorkspacePath, StringComparison.OrdinalIgnoreCase)
            .Replace("{spec_file}", ctx.SpecFilePath, StringComparison.OrdinalIgnoreCase)
            .Replace("{output_file}", ctx.OutputFilePath, StringComparison.OrdinalIgnoreCase)
            .Replace("{project_name}", ctx.ProjectName, StringComparison.OrdinalIgnoreCase)
            .Replace("{step}", ctx.StepKey, StringComparison.OrdinalIgnoreCase)
            .Replace("{round}", ctx.Round.ToString(), StringComparison.OrdinalIgnoreCase)
            .Replace("{permission_preset}", ctx.Permissions.Preset.ToString(), StringComparison.OrdinalIgnoreCase)
            .Replace("{prompt}", shortPrompt.Replace("\"", "\\\""), StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr, bool TimedOut)> RunProcessSilentAsync(
        string fileName,
        string arguments,
        string workingDirectory,
        Dictionary<string, string> environment,
        string? stdinContent,
        TimeSpan timeout,
        PipelineStage stage,
        Action<PipelineLogEntry> log,
        CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = stdinContent is not null,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        foreach (var kv in environment)
        {
            psi.Environment[kv.Key] = kv.Value;
        }

        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        var stdoutLock = new object();
        var stderrLock = new object();

        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (stdoutLock) stdout.AppendLine(e.Data);
            log(new PipelineLogEntry
            {
                Stage = stage,
                Level = PipelineLogLevel.AgentOutput,
                Message = e.Data
            });
        };

        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (stderrLock) stderr.AppendLine(e.Data);
            log(new PipelineLogEntry
            {
                Stage = stage,
                Level = PipelineLogLevel.Warning,
                Message = $"[stderr] {e.Data}"
            });
        };

        if (!process.Start())
        {
            return (-1, string.Empty, $"无法启动进程：{fileName}", false);
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        if (stdinContent is not null)
        {
            await using var writer = new StreamWriter(process.StandardInput.BaseStream, new UTF8Encoding(false));
            await writer.WriteAsync(stdinContent);
            await writer.FlushAsync();
        }

        using var timeoutCts = timeout == Timeout.InfiniteTimeSpan
            ? new CancellationTokenSource()
            : new CancellationTokenSource(timeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

        var timedOut = false;
        try
        {
            await process.WaitForExitAsync(linkedCts.Token);
        }
        catch (OperationCanceledException)
        {
            TryKillTree(process);
            if (timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                timedOut = true;
                log(new PipelineLogEntry
                {
                    Stage = stage,
                    Level = PipelineLogLevel.Error,
                    Message = $"Agent 执行超过 {timeout.TotalSeconds:0} 秒，已自动终止进程。"
                });
            }
            else
            {
                throw;
            }
        }

        if (!timedOut)
        {
            process.WaitForExit();
        }

        string outStr;
        string errStr;
        lock (stdoutLock) outStr = stdout.ToString().Trim();
        lock (stderrLock) errStr = stderr.ToString().Trim();

        return (timedOut ? -2 : process.ExitCode, outStr, errStr, timedOut);
    }

    private static void TryKillTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Ignore cleanup errors.
        }
    }
}
