using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgentFlowStudio.Core.Models;

namespace AgentFlowStudio.Core.Services;

public sealed partial class ConfigApiAgentExecutor
{
    private const int MaxToolTurns = 60;
    private readonly HttpClient _httpClient;
    private readonly AgentToolSandbox _sandbox;

    public ConfigApiAgentExecutor(HttpMessageHandler? handler = null, AgentToolSandbox? sandbox = null)
    {
        _httpClient = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: true);
        _httpClient.Timeout = Timeout.InfiniteTimeSpan;
        _sandbox = sandbox ?? new AgentToolSandbox();
    }

    [GeneratedRegex(@"\$\{(?<var>[A-Za-z_][A-Za-z0-9_]*)\}", RegexOptions.Compiled)]
    private static partial Regex EnvVarRegex();

    private sealed record NormalizedToolCall(string Id, string Name, JsonElement Arguments);
    private sealed record NormalizedTurnResponse(string AssistantText, List<NormalizedToolCall> ToolCalls, JsonElement? RawAssistantMessage = null);

    public async Task<AgentExecutionResult> ExecuteAsync(
        StepAgentConfig config,
        AgentExecutionContext context,
        Action<PipelineLogEntry> log,
        CancellationToken cancellationToken,
        Action<string, string>? onSessionLiveEvent = null)
    {
        var configPath = config.Path.Trim();
        if (!File.Exists(configPath))
        {
            return new AgentExecutionResult
            {
                Success = false,
                ExitCode = -1,
                SessionId = context.SessionId,
                ErrorText = $"找不到指定的 Agent 配置文件：{configPath}"
            };
        }

        var profile = await LoadProfileAsync(configPath, context.GlobalApi, cancellationToken);
        var provider = ParseProvider(profile.Provider, context.GlobalApi.Provider);
        var baseUrl = ResolveEnvVars(profile.BaseUrl ?? context.GlobalApi.BaseUrl).Trim().TrimEnd('/');
        var apiKey = ResolveEnvVars(profile.ApiKey ?? context.GlobalApi.ApiKey).Trim();
        var model = ResolveEnvVars(profile.Model ?? context.GlobalApi.Model).Trim();
        var temperature = profile.Temperature ?? context.GlobalApi.Temperature;
        var effectiveTimeout = profile.TimeoutSeconds.HasValue
            ? (profile.TimeoutSeconds.Value <= 0
                ? Timeout.InfiniteTimeSpan
                : TimeSpan.FromSeconds(Math.Clamp(profile.TimeoutSeconds.Value, 10, StepAgentConfig.MaxTimeoutSeconds)))
            : (config.TimeoutSeconds == 0 || context.GlobalApi.TimeoutSeconds == 0
                ? Timeout.InfiniteTimeSpan
                : TimeSpan.FromSeconds(Math.Clamp(Math.Max(config.TimeoutSeconds, context.GlobalApi.TimeoutSeconds), 10, StepAgentConfig.MaxTimeoutSeconds)));
        var effectiveTimeoutDisplay = effectiveTimeout == Timeout.InfiniteTimeSpan
            ? "不限时"
            : StepAgentConfig.FormatTimeoutDisplay((int)effectiveTimeout.TotalSeconds);
        var baseSystemPrompt = string.IsNullOrWhiteSpace(profile.SystemPrompt)
            ? GetDefaultSystemPrompt(context.Stage, context.SearchFrontierArchitecture)
            : profile.SystemPrompt!;

        // Enforce network permission for external API calls
        if (!context.Permissions.AllowNetworkAccess && !IsLocalEndpoint(baseUrl))
        {
            return new AgentExecutionResult
            {
                Success = false,
                ExitCode = -1,
                SessionId = context.SessionId,
                ErrorText = $"权限拦截：当前新会话 [{context.SessionId[..8]}] 未开启「联网调研/访问」权限，已禁止调用外部 API ({baseUrl})。"
            };
        }

        if (string.IsNullOrWhiteSpace(model))
        {
            return new AgentExecutionResult
            {
                Success = false,
                ExitCode = -1,
                SessionId = context.SessionId,
                ErrorText = $"Agent 配置 ({Path.GetFileName(configPath)}) 和全局 API 设置均未填写模型名称 (model)。"
            };
        }

        if (string.IsNullOrWhiteSpace(apiKey) && !IsLocalEndpoint(baseUrl))
        {
            return new AgentExecutionResult
            {
                Success = false,
                ExitCode = -1,
                SessionId = context.SessionId,
                ErrorText = $"Agent 配置 ({Path.GetFileName(configPath)}) 缺少 API Key，请在配置文件或「全局 API 设置」中填写。"
            };
        }

        var agentName = profile.Name ?? Path.GetFileNameWithoutExtension(configPath);
        var effectiveSystemPrompt = BuildEffectiveSystemPrompt(baseSystemPrompt, context);
        var transcript = new StringBuilder();
        var writtenFiles = new List<string>();

        void EmitLive(string line, PipelineLogLevel level = PipelineLogLevel.AgentOutput)
        {
            transcript.AppendLine(line);
            onSessionLiveEvent?.Invoke(context.SessionId, line);
            log(new PipelineLogEntry
            {
                Stage = context.Stage,
                Level = level,
                Message = line
            });
        }

        EmitLive($"=== 启动内置真 Agent 新会话 [{context.SessionId[..8]}] ===", PipelineLogLevel.Info);
        EmitLive($"Agent：{agentName} | 模型：{provider} / {model}", PipelineLogLevel.Info);
        EmitLive($"生效权限：{context.Permissions.PresetDisplayName()}（{context.Permissions.ToDisplaySummary()}） | 超时限制：{effectiveTimeoutDisplay}", PipelineLogLevel.Info);

        using var timeoutCts = effectiveTimeout == Timeout.InfiniteTimeSpan
            ? new CancellationTokenSource()
            : new CancellationTokenSource(effectiveTimeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

        string finalAssistantText = string.Empty;
        string? finishVerdict = null;
        string? finishSummary = null;
        var allowWebSearch = context.Permissions.AllowNetworkAccess &&
                             (context.Stage != PipelineStage.RequirementAnalysis || context.SearchFrontierArchitecture);
        var toolDefs = BuildToolDefinitions(context.Stage, allowWebSearch);

        try
        {
            var resultTuple = provider switch
            {
                ApiProvider.Anthropic => await RunAnthropicAgentLoopAsync(
                    baseUrl, apiKey, model, temperature, profile.MaxTokens ?? 8192,
                    effectiveSystemPrompt, context, toolDefs, profile.ExtraHeaders,
                    writtenFiles, EmitLive, linkedCts.Token),
                ApiProvider.Gemini => await RunGeminiAgentLoopAsync(
                    baseUrl, apiKey, model, temperature,
                    effectiveSystemPrompt, context, toolDefs,
                    writtenFiles, EmitLive, linkedCts.Token),
                _ => await RunOpenAiAgentLoopAsync(
                    baseUrl, apiKey, model, temperature, profile.MaxTokens,
                    effectiveSystemPrompt, context, toolDefs, profile.ExtraHeaders,
                    writtenFiles, EmitLive, linkedCts.Token)
            };

            finalAssistantText = resultTuple.FinalText;
            finishSummary = resultTuple.FinishSummary;
            finishVerdict = resultTuple.FinishVerdict;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            var errMsg = (ex is OperationCanceledException && timeoutCts.IsCancellationRequested)
                ? $"Agent 运行超时（已达 {effectiveTimeoutDisplay}）。可在高级设置或全局 API 设置中调大超时时间或设为 0（不限时）。"
                : $"Agent 运行失败：{ex.Message}";
            EmitLive(errMsg, PipelineLogLevel.Error);
            await SaveTranscriptAsync(context.SessionLogPath, transcript.ToString(), CancellationToken.None);
            return new AgentExecutionResult
            {
                Success = false,
                ExitCode = -1,
                SessionId = context.SessionId,
                OutputText = transcript.ToString(),
                ErrorText = errMsg,
                WrittenFiles = writtenFiles
            };
        }

        // Fallback: if model output <<<FILE:...>>> blocks in final text instead of calling write_file
        var fallbackBlocks = FileProtocolParser.ParseFileBlocks(finalAssistantText);
        if (fallbackBlocks.Count > 0)
        {
            if (!context.Permissions.AllowFileWrite && context.Stage != PipelineStage.RequirementAnalysis)
            {
                var errMsg = $"权限拦截：当前新会话 [{context.SessionId[..8]}] 已禁用「写文件」权限，已阻止写入 {fallbackBlocks.Count} 个代码文件。";
                EmitLive(errMsg, PipelineLogLevel.Error);
                await SaveTranscriptAsync(context.SessionLogPath, transcript.ToString(), CancellationToken.None);
                return new AgentExecutionResult
                {
                    Success = false,
                    ExitCode = -1,
                    SessionId = context.SessionId,
                    OutputText = finalAssistantText,
                    ErrorText = errMsg,
                    WrittenFiles = writtenFiles
                };
            }

            var applied = await FileProtocolParser.ApplyFileBlocksAsync(context.WorkspacePath, fallbackBlocks, cancellationToken);
            foreach (var f in applied)
            {
                if (!writtenFiles.Contains(f, StringComparer.OrdinalIgnoreCase))
                {
                    writtenFiles.Add(f);
                }

                EmitLive($"[解析落盘] {f}");
            }
        }
        else if (context.Stage == PipelineStage.RequirementAnalysis &&
                 (!File.Exists(context.SpecFilePath) || new FileInfo(context.SpecFilePath).Length == 0) &&
                 !string.IsNullOrWhiteSpace(finalAssistantText))
        {
            var specDir = Path.GetDirectoryName(context.SpecFilePath);
            if (!string.IsNullOrEmpty(specDir)) Directory.CreateDirectory(specDir);
            await File.WriteAllTextAsync(context.SpecFilePath, finalAssistantText, new UTF8Encoding(false), cancellationToken);
            writtenFiles.Add("docs/PROJECT_SPEC.md");
            EmitLive("[自动落盘] docs/PROJECT_SPEC.md");
        }

        await SaveTranscriptAsync(context.SessionLogPath, transcript.ToString(), cancellationToken);

        var combinedOutput = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(finishSummary))
        {
            combinedOutput.AppendLine(finishSummary);
        }

        if (!string.IsNullOrWhiteSpace(finalAssistantText))
        {
            combinedOutput.AppendLine(finalAssistantText);
        }

        if (!string.IsNullOrWhiteSpace(finishVerdict))
        {
            combinedOutput.AppendLine($"<<<VERDICT:{finishVerdict.Trim().ToUpperInvariant()}>>>");
        }

        return new AgentExecutionResult
        {
            Success = true,
            ExitCode = 0,
            SessionId = context.SessionId,
            OutputText = combinedOutput.ToString().Trim(),
            WrittenFiles = writtenFiles
        };
    }

    private async Task<(string FinalText, string? FinishSummary, string? FinishVerdict)> RunOpenAiAgentLoopAsync(
        string baseUrl,
        string apiKey,
        string model,
        double temperature,
        int? maxTokens,
        string systemPrompt,
        AgentExecutionContext context,
        IReadOnlyList<ToolDefinition> toolDefs,
        Dictionary<string, string>? extraHeaders,
        List<string> writtenFiles,
        Action<string, PipelineLogLevel> emitLive,
        CancellationToken cancellationToken)
    {
        var endpoint = baseUrl.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)
            ? baseUrl
            : $"{(string.IsNullOrEmpty(baseUrl) ? "https://api.openai.com/v1" : baseUrl)}/chat/completions";

        var messages = new List<object>
        {
            new { role = "system", content = systemPrompt },
            new { role = "user", content = context.PromptText }
        };

        var openAiTools = toolDefs.Select(t => new
        {
            type = "function",
            function = new
            {
                name = t.Name,
                description = t.Description,
                parameters = t.ParametersSchema
            }
        }).ToArray();

        var useTools = true;
        var omitTemperature = IsReasoningModelWithoutTemperature(model);
        var useMaxCompletionTokens = omitTemperature;
        var lastText = string.Empty;

        for (var turn = 1; turn <= MaxToolTurns; turn++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            emitLive($"[思考轮次 {turn}/{MaxToolTurns}] 正在调用 {model}...", PipelineLogLevel.Info);

            var payload = new Dictionary<string, object?>
            {
                ["model"] = model,
                ["messages"] = messages
            };
            if (!omitTemperature) payload["temperature"] = temperature;
            if (maxTokens.HasValue && maxTokens.Value > 0)
            {
                payload[useMaxCompletionTokens ? "max_completion_tokens" : "max_tokens"] = maxTokens.Value;
            }
            if (useTools)
            {
                payload["tools"] = openAiTools;
                payload["tool_choice"] = "auto";
            }

            using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
            };
            if (!string.IsNullOrWhiteSpace(apiKey))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            }

            ApplyExtraHeaders(req, extraHeaders);

            using var resp = await _httpClient.SendAsync(req, cancellationToken);
            var body = await resp.Content.ReadAsStringAsync(cancellationToken);

            // Graceful fallback if reasoning model rejects temperature or max_tokens
            if (!resp.IsSuccessStatusCode && !omitTemperature && (int)resp.StatusCode is 400 or 422 &&
                (body.Contains("temperature", StringComparison.OrdinalIgnoreCase) ||
                 body.Contains("max_completion_tokens", StringComparison.OrdinalIgnoreCase)))
            {
                emitLive("[提示] 当前推理模型不支持自定义 temperature / max_tokens，已自动适配参数重试。", PipelineLogLevel.Warning);
                omitTemperature = true;
                useMaxCompletionTokens = true;
                turn--;
                continue;
            }

            // Graceful fallback if endpoint/model does not support native tools (e.g., some reasoning models)
            if (!resp.IsSuccessStatusCode && useTools && (int)resp.StatusCode is 400 or 422 &&
                (body.Contains("tool", StringComparison.OrdinalIgnoreCase) ||
                 body.Contains("function", StringComparison.OrdinalIgnoreCase)))
            {
                emitLive("[提示] 当前模型暂不支持原生 Function Calling，已自动降级为文本协议模式继续执行。", PipelineLogLevel.Warning);
                useTools = false;
                turn--;
                continue;
            }

            if (!resp.IsSuccessStatusCode)
            {
                throw new HttpRequestException($"HTTP {(int)resp.StatusCode}: {Truncate(body, 600)}");
            }

            var parsed = ParseOpenAiResponse(body);
            if (!string.IsNullOrWhiteSpace(parsed.AssistantText))
            {
                lastText = parsed.AssistantText;
                emitLive($"[Agent 回复] {Truncate(parsed.AssistantText, 500)}", PipelineLogLevel.AgentOutput);
            }

            if (parsed.ToolCalls.Count == 0)
            {
                return (lastText, null, null);
            }

            // Append assistant message with tool_calls back into conversation history
            if (parsed.RawAssistantMessage.HasValue)
            {
                messages.Add(JsonSerializer.Deserialize<JsonElement>(parsed.RawAssistantMessage.Value.GetRawText()));
            }

            foreach (var call in parsed.ToolCalls)
            {
                emitLive($"[工具调用] {call.Name}({Truncate(call.Arguments.GetRawText(), 200)})", PipelineLogLevel.Info);
                var toolRes = await _sandbox.ExecuteToolAsync(
                    call.Name,
                    call.Arguments,
                    context,
                    live => emitLive(live, PipelineLogLevel.AgentOutput),
                    cancellationToken);

                if (!string.IsNullOrWhiteSpace(toolRes.ModifiedRelativePath) &&
                    !writtenFiles.Contains(toolRes.ModifiedRelativePath, StringComparer.OrdinalIgnoreCase))
                {
                    writtenFiles.Add(toolRes.ModifiedRelativePath);
                }

                emitLive($"[工具结果] {(toolRes.Allowed ? (toolRes.Success ? "✅" : "⚠️") : "🚫")} {Truncate(toolRes.Output, 300)}",
                    toolRes.Allowed ? PipelineLogLevel.AgentOutput : PipelineLogLevel.Warning);

                messages.Add(new
                {
                    role = "tool",
                    tool_call_id = call.Id,
                    content = toolRes.Output
                });

                if (toolRes.IsStepFinished)
                {
                    return (lastText, toolRes.FinishSummary, toolRes.FinishVerdict);
                }
            }
        }

        return (lastText, $"已达到最大工具轮次 ({MaxToolTurns})。", null);
    }

    private async Task<(string FinalText, string? FinishSummary, string? FinishVerdict)> RunAnthropicAgentLoopAsync(
        string baseUrl,
        string apiKey,
        string model,
        double temperature,
        int maxTokens,
        string systemPrompt,
        AgentExecutionContext context,
        IReadOnlyList<ToolDefinition> toolDefs,
        Dictionary<string, string>? extraHeaders,
        List<string> writtenFiles,
        Action<string, PipelineLogLevel> emitLive,
        CancellationToken cancellationToken)
    {
        var rootUrl = string.IsNullOrWhiteSpace(baseUrl) ? "https://api.anthropic.com" : baseUrl;
        var endpoint = rootUrl.EndsWith("/messages", StringComparison.OrdinalIgnoreCase)
            ? rootUrl
            : rootUrl.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)
                ? $"{rootUrl}/messages"
                : $"{rootUrl}/v1/messages";

        var messages = new List<object>
        {
            new { role = "user", content = context.PromptText }
        };

        var anthropicTools = toolDefs.Select(t => new
        {
            name = t.Name,
            description = t.Description,
            input_schema = t.ParametersSchema
        }).ToArray();

        var lastText = string.Empty;

        for (var turn = 1; turn <= MaxToolTurns; turn++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            emitLive($"[思考轮次 {turn}/{MaxToolTurns}] 正在调用 Anthropic {model}...", PipelineLogLevel.Info);

            var payload = new
            {
                model,
                max_tokens = maxTokens,
                temperature,
                system = systemPrompt,
                tools = anthropicTools,
                messages
            };

            using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
            };
            req.Headers.Add("x-api-key", apiKey);
            req.Headers.Add("anthropic-version", "2023-06-01");
            ApplyExtraHeaders(req, extraHeaders);

            using var resp = await _httpClient.SendAsync(req, cancellationToken);
            var body = await resp.Content.ReadAsStringAsync(cancellationToken);
            if (!resp.IsSuccessStatusCode)
            {
                throw new HttpRequestException($"HTTP {(int)resp.StatusCode}: {Truncate(body, 600)}");
            }

            using var doc = JsonDocument.Parse(body);
            var contentArr = doc.RootElement.GetProperty("content");
            var textSb = new StringBuilder();
            var toolCalls = new List<NormalizedToolCall>();

            foreach (var item in contentArr.EnumerateArray())
            {
                var type = item.TryGetProperty("type", out var tp) ? tp.GetString() : string.Empty;
                if (type == "text" && item.TryGetProperty("text", out var txt))
                {
                    textSb.AppendLine(txt.GetString());
                }
                else if (type == "tool_use")
                {
                    var id = item.GetProperty("id").GetString() ?? Guid.NewGuid().ToString("N");
                    var name = item.GetProperty("name").GetString() ?? string.Empty;
                    var input = item.TryGetProperty("input", out var inp) ? inp.Clone() : JsonDocument.Parse("{}").RootElement;
                    toolCalls.Add(new NormalizedToolCall(id, name, input));
                }
            }

            var turnText = textSb.ToString().Trim();
            if (!string.IsNullOrWhiteSpace(turnText))
            {
                lastText = turnText;
                emitLive($"[Agent 回复] {Truncate(turnText, 500)}", PipelineLogLevel.AgentOutput);
            }

            if (toolCalls.Count == 0)
            {
                return (lastText, null, null);
            }

            messages.Add(new
            {
                role = "assistant",
                content = JsonSerializer.Deserialize<JsonElement>(contentArr.GetRawText())
            });

            var toolResults = new List<object>();
            string? finishSummary = null;
            string? finishVerdict = null;
            var finished = false;

            foreach (var call in toolCalls)
            {
                emitLive($"[工具调用] {call.Name}({Truncate(call.Arguments.GetRawText(), 200)})", PipelineLogLevel.Info);
                var toolRes = await _sandbox.ExecuteToolAsync(
                    call.Name,
                    call.Arguments,
                    context,
                    live => emitLive(live, PipelineLogLevel.AgentOutput),
                    cancellationToken);

                if (!string.IsNullOrWhiteSpace(toolRes.ModifiedRelativePath) &&
                    !writtenFiles.Contains(toolRes.ModifiedRelativePath, StringComparer.OrdinalIgnoreCase))
                {
                    writtenFiles.Add(toolRes.ModifiedRelativePath);
                }

                emitLive($"[工具结果] {(toolRes.Allowed ? (toolRes.Success ? "✅" : "⚠️") : "🚫")} {Truncate(toolRes.Output, 300)}",
                    toolRes.Allowed ? PipelineLogLevel.AgentOutput : PipelineLogLevel.Warning);

                toolResults.Add(new
                {
                    type = "tool_result",
                    tool_use_id = call.Id,
                    content = toolRes.Output
                });

                if (toolRes.IsStepFinished)
                {
                    finished = true;
                    finishSummary = toolRes.FinishSummary;
                    finishVerdict = toolRes.FinishVerdict;
                }
            }

            if (finished)
            {
                return (lastText, finishSummary, finishVerdict);
            }

            messages.Add(new { role = "user", content = toolResults });
        }

        return (lastText, $"已达到最大工具轮次 ({MaxToolTurns})。", null);
    }

    private async Task<(string FinalText, string? FinishSummary, string? FinishVerdict)> RunGeminiAgentLoopAsync(
        string baseUrl,
        string apiKey,
        string model,
        double temperature,
        string systemPrompt,
        AgentExecutionContext context,
        IReadOnlyList<ToolDefinition> toolDefs,
        List<string> writtenFiles,
        Action<string, PipelineLogLevel> emitLive,
        CancellationToken cancellationToken)
    {
        var rootUrl = string.IsNullOrWhiteSpace(baseUrl)
            ? "https://generativelanguage.googleapis.com"
            : baseUrl;
        var endpoint = rootUrl.Contains(":generateContent", StringComparison.OrdinalIgnoreCase)
            ? rootUrl
            : $"{rootUrl}/v1beta/models/{Uri.EscapeDataString(model)}:generateContent?key={Uri.EscapeDataString(apiKey)}";

        var contents = new List<object>
        {
            new { role = "user", parts = new object[] { new { text = context.PromptText } } }
        };

        var geminiTools = new[]
        {
            new
            {
                functionDeclarations = toolDefs.Select(t => new
                {
                    name = t.Name,
                    description = t.Description,
                    parameters = t.ParametersSchema
                }).ToArray()
            }
        };

        var lastText = string.Empty;

        for (var turn = 1; turn <= MaxToolTurns; turn++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            emitLive($"[思考轮次 {turn}/{MaxToolTurns}] 正在调用 Gemini {model}...", PipelineLogLevel.Info);

            var payload = new
            {
                systemInstruction = new { parts = new[] { new { text = systemPrompt } } },
                contents,
                tools = geminiTools,
                generationConfig = new { temperature }
            };

            using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
            };

            using var resp = await _httpClient.SendAsync(req, cancellationToken);
            var body = await resp.Content.ReadAsStringAsync(cancellationToken);
            if (!resp.IsSuccessStatusCode)
            {
                throw new HttpRequestException($"HTTP {(int)resp.StatusCode}: {Truncate(body, 600)}");
            }

            using var doc = JsonDocument.Parse(body);
            var candidateContent = doc.RootElement.GetProperty("candidates")[0].GetProperty("content");
            var parts = candidateContent.GetProperty("parts");
            var textSb = new StringBuilder();
            var toolCalls = new List<NormalizedToolCall>();

            foreach (var part in parts.EnumerateArray())
            {
                if (part.TryGetProperty("text", out var txt))
                {
                    textSb.AppendLine(txt.GetString());
                }

                if (part.TryGetProperty("functionCall", out var fc))
                {
                    var name = fc.GetProperty("name").GetString() ?? string.Empty;
                    var args = fc.TryGetProperty("args", out var a) ? a.Clone() : JsonDocument.Parse("{}").RootElement;
                    toolCalls.Add(new NormalizedToolCall(Guid.NewGuid().ToString("N"), name, args));
                }
            }

            var turnText = textSb.ToString().Trim();
            if (!string.IsNullOrWhiteSpace(turnText))
            {
                lastText = turnText;
                emitLive($"[Agent 回复] {Truncate(turnText, 500)}", PipelineLogLevel.AgentOutput);
            }

            if (toolCalls.Count == 0)
            {
                return (lastText, null, null);
            }

            contents.Add(JsonSerializer.Deserialize<JsonElement>(candidateContent.GetRawText()));

            var responseParts = new List<object>();
            string? finishSummary = null;
            string? finishVerdict = null;
            var finished = false;

            foreach (var call in toolCalls)
            {
                emitLive($"[工具调用] {call.Name}({Truncate(call.Arguments.GetRawText(), 200)})", PipelineLogLevel.Info);
                var toolRes = await _sandbox.ExecuteToolAsync(
                    call.Name,
                    call.Arguments,
                    context,
                    live => emitLive(live, PipelineLogLevel.AgentOutput),
                    cancellationToken);

                if (!string.IsNullOrWhiteSpace(toolRes.ModifiedRelativePath) &&
                    !writtenFiles.Contains(toolRes.ModifiedRelativePath, StringComparer.OrdinalIgnoreCase))
                {
                    writtenFiles.Add(toolRes.ModifiedRelativePath);
                }

                emitLive($"[工具结果] {(toolRes.Allowed ? (toolRes.Success ? "✅" : "⚠️") : "🚫")} {Truncate(toolRes.Output, 300)}",
                    toolRes.Allowed ? PipelineLogLevel.AgentOutput : PipelineLogLevel.Warning);

                responseParts.Add(new
                {
                    functionResponse = new
                    {
                        name = call.Name,
                        response = new { result = toolRes.Output }
                    }
                });

                if (toolRes.IsStepFinished)
                {
                    finished = true;
                    finishSummary = toolRes.FinishSummary;
                    finishVerdict = toolRes.FinishVerdict;
                }
            }

            if (finished)
            {
                return (lastText, finishSummary, finishVerdict);
            }

            contents.Add(new { role = "user", parts = responseParts });
        }

        return (lastText, $"已达到最大工具轮次 ({MaxToolTurns})。", null);
    }

    private static NormalizedTurnResponse ParseOpenAiResponse(string body)
    {
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        if (!root.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
        {
            throw new InvalidOperationException("模型返回格式不包含 choices[0]。");
        }

        var message = choices[0].GetProperty("message");
        var text = message.TryGetProperty("content", out var contentProp) && contentProp.ValueKind == JsonValueKind.String
            ? contentProp.GetString() ?? string.Empty
            : string.Empty;

        var calls = new List<NormalizedToolCall>();
        if (message.TryGetProperty("tool_calls", out var toolCallsProp) && toolCallsProp.ValueKind == JsonValueKind.Array)
        {
            foreach (var tc in toolCallsProp.EnumerateArray())
            {
                var id = tc.TryGetProperty("id", out var idP) ? idP.GetString() ?? Guid.NewGuid().ToString("N") : Guid.NewGuid().ToString("N");
                var fn = tc.GetProperty("function");
                var name = fn.GetProperty("name").GetString() ?? string.Empty;
                var rawArgs = fn.TryGetProperty("arguments", out var argP) ? argP.GetString() ?? "{}" : "{}";
                JsonElement parsedArgs;
                try
                {
                    parsedArgs = JsonDocument.Parse(string.IsNullOrWhiteSpace(rawArgs) ? "{}" : rawArgs).RootElement.Clone();
                }
                catch
                {
                    parsedArgs = JsonDocument.Parse("{}").RootElement.Clone();
                }

                calls.Add(new NormalizedToolCall(id, name, parsedArgs));
            }
        }

        return new NormalizedTurnResponse(text, calls, message.Clone());
    }

    public sealed record ToolDefinition(string Name, string Description, object ParametersSchema);

    public static List<ToolDefinition> BuildToolDefinitions(PipelineStage stage, bool includeWebSearch = true)
    {
        var list = new List<ToolDefinition>
        {
            new("list_files", "列出项目目录中的所有文件路径。", new
            {
                type = "object",
                properties = new { path = new { type = "string", description = "相对子目录路径，留空列出整个项目" } }
            }),
            new("read_file", "读取项目中的文件内容（按行号范围）。", new
            {
                type = "object",
                properties = new
                {
                    path = new { type = "string", description = "相对文件路径" },
                    startLine = new { type = "integer", description = "起始行号（从 1 开始）" },
                    endLine = new { type = "integer", description = "结束行号" }
                },
                required = new[] { "path" }
            }),
            new("write_file", "在项目目录中创建或覆写完整文件。", new
            {
                type = "object",
                properties = new
                {
                    path = new { type = "string", description = "相对文件路径，例如 docs/PROJECT_SPEC.md 或 src/game.js" },
                    content = new { type = "string", description = "完整文件内容" }
                },
                required = new[] { "path", "content" }
            }),
            new("edit_file", "对已有代码文件执行精准局部替换修改。", new
            {
                type = "object",
                properties = new
                {
                    path = new { type = "string", description = "相对文件路径" },
                    target = new { type = "string", description = "需要替换的原代码精确片段" },
                    replacement = new { type = "string", description = "替换后的新代码片段" }
                },
                required = new[] { "path", "target", "replacement" }
            }),
            new("run_command", "在项目根目录执行终端构建或自动化测试命令并返回退出码与输出。", new
            {
                type = "object",
                properties = new
                {
                    command = new { type = "string", description = "要执行的命令，例如 node --check src/app.js 或 npm test" }
                },
                required = new[] { "command" }
            }),
            new("finish_step", stage == PipelineStage.TestingAndBugFix
                ? "完成本轮测试与修复后调用此工具汇报结论并结束当前会话。"
                : "完成本步骤全部文件写入与检查后调用此工具结束当前会话并自动流转到下一步。", new
            {
                type = "object",
                properties = new
                {
                    summary = new { type = "string", description = "本步骤完成情况总结" },
                    verdict = new { type = "string", description = "仅测试修复步骤填写：PASS（确认无Bug通过）、FIXED_RETEST（刚修复需复测）或 FAIL（仍有阻塞问题）" }
                },
                required = new[] { "summary" }
            })
        };

        if (includeWebSearch)
        {
            list.Insert(list.Count - 1, new("web_search", "联网检索业界最新前沿架构、框架对比与最佳实践资料。", new
            {
                type = "object",
                properties = new
                {
                    query = new { type = "string", description = "搜索关键词" }
                },
                required = new[] { "query" }
            }));
        }

        return list;
    }

    private static string BuildEffectiveSystemPrompt(string baseSystemPrompt, AgentExecutionContext context)
    {
        var allowWebSearch = context.Permissions.AllowNetworkAccess &&
                             (context.Stage != PipelineStage.RequirementAnalysis || context.SearchFrontierArchitecture);
        var toolNames = allowWebSearch
            ? "`web_search`、`list_files`、`read_file`、`write_file`、`edit_file`、`run_command`、`finish_step`"
            : "`list_files`、`read_file`、`write_file`、`edit_file`、`run_command`、`finish_step`（本次已关闭联网搜索前沿架构，严禁搜索）";
        return $"""
            {baseSystemPrompt}

            ## AgentFlow Studio 内置工具执行引擎说明
            - 当前为全新独立会话（Session ID: {context.SessionId}），工作目录为 `{context.WorkspacePath}`。
            - 你可以多轮连续调用工具（{toolNames}）完成整个任务，所有操作严格受以下新会话权限策略控制：
              - 生效权限：{context.Permissions.PresetDisplayName()}（{context.Permissions.ToDisplaySummary()}）
            - 严禁只口头描述代码而不写入文件：请务必通过 `write_file` / `edit_file` 将完整可运行的文档与源码写入磁盘！
            - 所有工作完成并确认无误后，请调用 `finish_step` 工具结束当前会话，流水线将自动启动下一步 Agent！
            """;
    }

    private static async Task SaveTranscriptAsync(string logPath, string text, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(logPath)) return;
        var dir = Path.GetDirectoryName(logPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(logPath, text, new UTF8Encoding(false), cancellationToken);
    }

    private static async Task<AgentProfileJson> LoadProfileAsync(
        string configPath,
        GlobalApiSettings fallback,
        CancellationToken cancellationToken)
    {
        var ext = Path.GetExtension(configPath).ToLowerInvariant();
        var raw = await File.ReadAllTextAsync(configPath, cancellationToken);

        if (ext == ".json")
        {
            var parsed = JsonSerializer.Deserialize<AgentProfileJson>(raw, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                ReadCommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            });
            return parsed ?? new AgentProfileJson { Name = Path.GetFileNameWithoutExtension(configPath) };
        }

        return new AgentProfileJson
        {
            Name = Path.GetFileNameWithoutExtension(configPath),
            Provider = fallback.Provider.ToString(),
            BaseUrl = fallback.BaseUrl,
            ApiKey = fallback.ApiKey,
            Model = fallback.Model,
            Temperature = fallback.Temperature,
            SystemPrompt = raw
        };
    }

    private static void ApplyExtraHeaders(HttpRequestMessage request, Dictionary<string, string>? headers)
    {
        if (headers is null) return;
        foreach (var kv in headers)
        {
            request.Headers.TryAddWithoutValidation(kv.Key, ResolveEnvVars(kv.Value));
        }
    }

    public static string ResolveEnvVars(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        return EnvVarRegex().Replace(value, m =>
            Environment.GetEnvironmentVariable(m.Groups["var"].Value) ?? string.Empty);
    }

    private static bool IsReasoningModelWithoutTemperature(string model)
    {
        var m = (model ?? string.Empty).Trim().ToLowerInvariant();
        return m.StartsWith("o1") || m.StartsWith("o3") || m.StartsWith("o4") ||
               m.Contains("deepseek-reasoner");
    }

    private static ApiProvider ParseProvider(string? raw, ApiProvider fallback)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        var norm = raw.Trim().ToLowerInvariant();
        return norm switch
        {
            "anthropic" or "claude" => ApiProvider.Anthropic,
            "gemini" or "google" or "vertex" => ApiProvider.Gemini,
            "openai" or "openaicompatible" or "openai_compatible" or "deepseek" or "ollama" or
            "qwen" or "dashscope" or "tongyi" or "moonshot" or "kimi" or "zhipu" or "glm" or
            "siliconflow" or "openrouter" or "doubao" or "volcengine" or "ark" or
            "groq" or "xai" or "grok" or "mistral" or "minimax" or "lmstudio" or "vllm" or
            "oneapi" or "newapi" or "azure" => ApiProvider.OpenAiCompatible,
            _ => fallback
        };
    }

    private static bool IsLocalEndpoint(string url) =>
        url.Contains("localhost", StringComparison.OrdinalIgnoreCase) ||
        url.Contains("127.0.0.1", StringComparison.OrdinalIgnoreCase);

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..max] + "...";

    private static string GetDefaultSystemPrompt(PipelineStage stage, bool searchFrontierArchitecture = true) => stage switch
    {
        PipelineStage.RequirementAnalysis => searchFrontierArchitecture
            ? "你是一名拥有国际视野的首席软件架构师。请先使用 web_search 调研业界最新前沿架构（若具备联网权限），对比至少 2~3 套现代架构方案后，使用 write_file 将完整可落地的技术方案写入 `docs/PROJECT_SPEC.md`，最后调用 `finish_step`。"
            : "你是一名资深软件架构师。本次任务已关闭前沿架构联网搜索，请勿调用任何搜索工具，直接基于自身技术知识设计清晰稳健的架构，使用 write_file 将完整可落地的技术方案写入 `docs/PROJECT_SPEC.md`，最后调用 `finish_step`。",
        PipelineStage.CodeImplementation =>
            "你是一名顶级全栈/游戏/应用开发工程师。请先调用 read_file 阅读 `docs/PROJECT_SPEC.md`，然后使用 write_file 编写完整、精致、可直接运行的所有项目源代码与测试文件，完成后调用 `finish_step`。",
        PipelineStage.TestingAndBugFix =>
            "你是一名严谨的 QA 测试与 Bug 修复专家。请先调用 list_files 和 read_file 检查所有源码，使用 run_command 执行真实语法检查与自动化测试（若具备执行命令权限）；若发现任何 Bug，直接调用 edit_file/write_file 修复并重测，确认 0 Bug 通过后调用 `finish_step(summary, verdict='PASS')`。",
        _ => "你是一个专业的自主软件工程 Agent。"
    };
}
