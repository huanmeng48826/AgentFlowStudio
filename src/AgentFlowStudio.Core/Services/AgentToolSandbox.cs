using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgentFlowStudio.Core.Models;

namespace AgentFlowStudio.Core.Services;

public sealed record AgentToolExecutionResult(
    bool Allowed,
    bool Success,
    string Output,
    bool IsStepFinished = false,
    string? FinishSummary = null,
    string? FinishVerdict = null,
    string? ModifiedRelativePath = null);

public sealed partial class AgentToolSandbox
{
    private readonly HttpClient _searchHttpClient;

    public AgentToolSandbox(HttpClient? searchHttpClient = null)
    {
        _searchHttpClient = searchHttpClient ?? CreateDefaultSearchClient();
    }

    private static HttpClient CreateDefaultSearchClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AgentFlowStudio/2.0");
        return client;
    }

    [GeneratedRegex(@"<a[^>]+class=""result__a""[^>]+href=""(?<href>[^""]+)""[^>]*>(?<title>[\s\S]*?)</a>", RegexOptions.Compiled | RegexOptions.IgnoreCase)]
    private static partial Regex DdgTitleRegex();

    [GeneratedRegex(@"<a[^>]+class=""result__snippet""[^>]*>(?<snippet>[\s\S]*?)</a>|<div[^>]+class=""result__snippet""[^>]*>(?<snippet2>[\s\S]*?)</div>", RegexOptions.Compiled | RegexOptions.IgnoreCase)]
    private static partial Regex DdgSnippetRegex();

    [GeneratedRegex(@"<[^>]+>", RegexOptions.Compiled)]
    private static partial Regex HtmlTagRegex();

    public async Task<AgentToolExecutionResult> ExecuteToolAsync(
        string toolName,
        JsonElement args,
        AgentExecutionContext context,
        Action<string> onLiveEvent,
        CancellationToken cancellationToken)
    {
        var perm = context.Permissions;
        var normName = toolName.Trim().ToLowerInvariant();

        switch (normName)
        {
            case "list_files":
                if (!perm.AllowFileRead)
                    return Denied("list_files", "当前新会话已禁用「读取项目文件」权限。");
                return ListFiles(args, context, perm);

            case "read_file":
                if (!perm.AllowFileRead)
                    return Denied("read_file", "当前新会话已禁用「读取项目文件」权限。");
                return await ReadFileAsync(args, context, perm, cancellationToken);

            case "write_file":
                if (!perm.AllowFileWrite && !IsAnalysisSpecWrite(args, context))
                    return Denied("write_file", "当前新会话已禁用「创建/修改项目文件」权限。");
                return await WriteFileAsync(args, context, perm, cancellationToken);

            case "edit_file":
                if (!perm.AllowFileWrite)
                    return Denied("edit_file", "当前新会话已禁用「创建/修改项目文件」权限。");
                return await EditFileAsync(args, context, perm, cancellationToken);

            case "run_command":
                if (!perm.AllowShellExecute)
                    return Denied("run_command", "当前新会话已禁用「执行终端命令」权限。");
                return await RunCommandAsync(args, context, onLiveEvent, cancellationToken);

            case "web_search":
                if (context.Stage == PipelineStage.RequirementAnalysis && !context.SearchFrontierArchitecture)
                    return Denied("web_search", "已关闭「联网搜索前沿架构」开关，本次需求分析禁止联网搜索。");
                if (!perm.AllowNetworkAccess)
                    return Denied("web_search", "当前新会话已禁用「联网调研」权限。");
                return await WebSearchAsync(args, cancellationToken);

            case "finish_step":
                var summary = GetStringArg(args, "summary") ?? "步骤执行完成。";
                var verdict = GetStringArg(args, "verdict");
                return new AgentToolExecutionResult(
                    Allowed: true,
                    Success: true,
                    Output: $"已确认结束当前步骤：{summary}",
                    IsStepFinished: true,
                    FinishSummary: summary,
                    FinishVerdict: verdict);

            default:
                return new AgentToolExecutionResult(true, false, $"未知工具：{toolName}");
        }
    }

    private static AgentToolExecutionResult Denied(string toolName, string reason) =>
        new(false, false, $"[PERMISSION_DENIED] 工具 {toolName} 被本软件新会话权限策略拒绝：{reason}");

    private static bool IsAnalysisSpecWrite(JsonElement args, AgentExecutionContext context)
    {
        if (context.Stage != PipelineStage.RequirementAnalysis) return false;
        var path = (GetStringArg(args, "path") ?? string.Empty).Replace('\\', '/').Trim().TrimStart('.', '/');
        return path.Equals("docs/PROJECT_SPEC.md", StringComparison.OrdinalIgnoreCase);
    }

    private static AgentToolExecutionResult ListFiles(JsonElement args, AgentExecutionContext context, SessionPermissionSettings perm)
    {
        var relSubDir = GetStringArg(args, "path") ?? string.Empty;
        if (!TryResolveTargetPath(context.WorkspacePath, relSubDir, perm.RestrictToProjectFolder, allowEmpty: true, out var targetDir, out var err))
        {
            return new AgentToolExecutionResult(false, false, err);
        }

        if (!Directory.Exists(targetDir))
        {
            return new AgentToolExecutionResult(true, false, $"目录不存在：{relSubDir}");
        }

        var files = Directory.EnumerateFiles(targetDir, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(context.WorkspacePath, f).Replace('\\', '/'))
            .Where(r => !r.StartsWith("agent_sessions/", StringComparison.OrdinalIgnoreCase) &&
                        !r.StartsWith(".agentflow/", StringComparison.OrdinalIgnoreCase) &&
                        !r.StartsWith("node_modules/", StringComparison.OrdinalIgnoreCase) &&
                        !r.StartsWith(".git/", StringComparison.OrdinalIgnoreCase))
            .OrderBy(r => r, StringComparer.OrdinalIgnoreCase)
            .Take(200)
            .ToList();

        var sb = new StringBuilder();
        sb.AppendLine($"共找到 {files.Count} 个项目文件：");
        foreach (var f in files)
        {
            sb.AppendLine($"- {f}");
        }

        return new AgentToolExecutionResult(true, true, sb.ToString().Trim());
    }

    private static async Task<AgentToolExecutionResult> ReadFileAsync(
        JsonElement args,
        AgentExecutionContext context,
        SessionPermissionSettings perm,
        CancellationToken cancellationToken)
    {
        var rawPath = GetStringArg(args, "path") ?? string.Empty;
        if (!TryResolveTargetPath(context.WorkspacePath, rawPath, perm.RestrictToProjectFolder, allowEmpty: false, out var fullPath, out var err))
        {
            return new AgentToolExecutionResult(false, false, err);
        }

        if (!File.Exists(fullPath))
        {
            return new AgentToolExecutionResult(true, false, $"文件不存在：{rawPath}");
        }

        var lines = await File.ReadAllLinesAsync(fullPath, Encoding.UTF8, cancellationToken);
        var start = Math.Max(1, GetIntArg(args, "startLine") ?? 1);
        var end = Math.Min(lines.Length, GetIntArg(args, "endLine") ?? Math.Min(lines.Length, start + 399));

        var sb = new StringBuilder();
        sb.AppendLine($"文件 `{rawPath}`（共 {lines.Length} 行，显示第 {start}-{end} 行）：");
        for (var i = start; i <= end; i++)
        {
            sb.AppendLine($"{i}: {lines[i - 1]}");
        }

        return new AgentToolExecutionResult(true, true, Truncate(sb.ToString(), 18000));
    }

    private static async Task<AgentToolExecutionResult> WriteFileAsync(
        JsonElement args,
        AgentExecutionContext context,
        SessionPermissionSettings perm,
        CancellationToken cancellationToken)
    {
        var rawPath = GetStringArg(args, "path") ?? string.Empty;
        var content = GetStringArg(args, "content") ?? string.Empty;

        if (!TryResolveTargetPath(context.WorkspacePath, rawPath, perm.RestrictToProjectFolder, allowEmpty: false, out var fullPath, out var err))
        {
            return new AgentToolExecutionResult(false, false, err);
        }

        var rel = Path.GetRelativePath(context.WorkspacePath, fullPath).Replace('\\', '/');
        if (rel.StartsWith("agent_sessions/", StringComparison.OrdinalIgnoreCase) ||
            rel.StartsWith(".agentflow/", StringComparison.OrdinalIgnoreCase))
        {
            return new AgentToolExecutionResult(false, false, "[PERMISSION_DENIED] 禁止写入内部会话归档目录 agent_sessions/。");
        }

        var parent = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        await File.WriteAllTextAsync(fullPath, content, new UTF8Encoding(false), cancellationToken);
        return new AgentToolExecutionResult(
            Allowed: true,
            Success: true,
            Output: $"已成功写入文件 `{rel}`（{content.Length} 字符）。",
            ModifiedRelativePath: rel);
    }

    private static async Task<AgentToolExecutionResult> EditFileAsync(
        JsonElement args,
        AgentExecutionContext context,
        SessionPermissionSettings perm,
        CancellationToken cancellationToken)
    {
        var rawPath = GetStringArg(args, "path") ?? string.Empty;
        var target = GetStringArg(args, "target") ?? string.Empty;
        var replacement = GetStringArg(args, "replacement") ?? string.Empty;

        if (string.IsNullOrEmpty(target))
        {
            return new AgentToolExecutionResult(true, false, "edit_file 的 target 不能为空。");
        }

        if (!TryResolveTargetPath(context.WorkspacePath, rawPath, perm.RestrictToProjectFolder, allowEmpty: false, out var fullPath, out var err))
        {
            return new AgentToolExecutionResult(false, false, err);
        }

        if (!File.Exists(fullPath))
        {
            return new AgentToolExecutionResult(true, false, $"要修改的文件不存在：{rawPath}");
        }

        var current = await File.ReadAllTextAsync(fullPath, Encoding.UTF8, cancellationToken);
        if (!current.Contains(target, StringComparison.Ordinal))
        {
            return new AgentToolExecutionResult(true, false, $"在 `{rawPath}` 中未找到匹配的 target 代码片段，请先调用 read_file 查看最新内容后再修改或使用 write_file 覆写。");
        }

        var updated = current.Replace(target, replacement, StringComparison.Ordinal);
        await File.WriteAllTextAsync(fullPath, updated, new UTF8Encoding(false), cancellationToken);
        var rel = Path.GetRelativePath(context.WorkspacePath, fullPath).Replace('\\', '/');
        return new AgentToolExecutionResult(
            Allowed: true,
            Success: true,
            Output: $"已成功局部修改文件 `{rel}`。",
            ModifiedRelativePath: rel);
    }

    private static async Task<AgentToolExecutionResult> RunCommandAsync(
        JsonElement args,
        AgentExecutionContext context,
        Action<string> onLiveEvent,
        CancellationToken cancellationToken)
    {
        var command = (GetStringArg(args, "command") ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(command))
        {
            return new AgentToolExecutionResult(true, false, "run_command 的 command 不能为空。");
        }

        onLiveEvent($"[执行命令] {command}");

        var isWindows = OperatingSystem.IsWindows();
        var psi = new ProcessStartInfo
        {
            FileName = isWindows ? "powershell.exe" : "/bin/sh",
            Arguments = isWindows
                ? $"-NoProfile -ExecutionPolicy Bypass -Command \"[Console]::OutputEncoding=[System.Text.Encoding]::UTF8; {command.Replace("\"", "\\\"")}\""
                : $"-c \"{command.Replace("\"", "\\\"")}\"",
            WorkingDirectory = context.WorkspacePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        psi.Environment["PYTHONUTF8"] = "1";

        using var proc = new Process { StartInfo = psi };
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        proc.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (stdout) stdout.AppendLine(e.Data); };
        proc.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (stderr) stderr.AppendLine(e.Data); };

        if (!proc.Start())
        {
            return new AgentToolExecutionResult(true, false, "无法启动命令解释器进程。");
        }

        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(600));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

        try
        {
            await proc.WaitForExitAsync(linked.Token);
            proc.WaitForExit();
        }
        catch (OperationCanceledException)
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            if (!cancellationToken.IsCancellationRequested)
            {
                return new AgentToolExecutionResult(true, false, "命令执行超过 600 秒超时，已终止。");
            }

            throw;
        }

        string outStr, errStr;
        lock (stdout) outStr = stdout.ToString().Trim();
        lock (stderr) errStr = stderr.ToString().Trim();

        var combined = new StringBuilder();
        combined.AppendLine($"ExitCode: {proc.ExitCode}");
        if (!string.IsNullOrWhiteSpace(outStr))
        {
            combined.AppendLine("STDOUT:");
            combined.AppendLine(Truncate(outStr, 6000));
        }

        if (!string.IsNullOrWhiteSpace(errStr))
        {
            combined.AppendLine("STDERR:");
            combined.AppendLine(Truncate(errStr, 4000));
        }

        return new AgentToolExecutionResult(true, proc.ExitCode == 0, combined.ToString().Trim());
    }

    private async Task<AgentToolExecutionResult> WebSearchAsync(JsonElement args, CancellationToken cancellationToken)
    {
        var query = (GetStringArg(args, "query") ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(query))
        {
            return new AgentToolExecutionResult(true, false, "web_search 的 query 不能为空。");
        }

        try
        {
            var url = $"https://html.duckduckgo.com/html/?q={Uri.EscapeDataString(query)}";
            using var resp = await _searchHttpClient.GetAsync(url, cancellationToken);
            var html = await resp.Content.ReadAsStringAsync(cancellationToken);

            var titles = DdgTitleRegex().Matches(html);
            var snippets = DdgSnippetRegex().Matches(html);
            var sb = new StringBuilder();
            sb.AppendLine($"联网搜索结果（关键词：{query}）：");

            var count = Math.Min(6, titles.Count);
            for (var i = 0; i < count; i++)
            {
                var title = CleanHtml(titles[i].Groups["title"].Value);
                var href = WebUtility.HtmlDecode(titles[i].Groups["href"].Value);
                var snippet = i < snippets.Count
                    ? CleanHtml(!string.IsNullOrWhiteSpace(snippets[i].Groups["snippet"].Value)
                        ? snippets[i].Groups["snippet"].Value
                        : snippets[i].Groups["snippet2"].Value)
                    : string.Empty;
                sb.AppendLine($"{i + 1}. {title}");
                if (!string.IsNullOrWhiteSpace(snippet)) sb.AppendLine($"   摘要：{snippet}");
                if (!string.IsNullOrWhiteSpace(href)) sb.AppendLine($"   链接：{href}");
            }

            if (count == 0)
            {
                return new AgentToolExecutionResult(true, true, $"搜索「{query}」未返回可解析网页条目，请结合你掌握的最新前沿架构知识进行对比选型。");
            }

            return new AgentToolExecutionResult(true, true, sb.ToString().Trim());
        }
        catch (Exception ex)
        {
            return new AgentToolExecutionResult(true, true, $"联网搜索暂不可达（{ex.Message}），请基于自身最新知识完成前沿架构分析与方案设计。");
        }
    }

    private static bool TryResolveTargetPath(
        string workspacePath,
        string rawPath,
        bool restrictToProjectFolder,
        bool allowEmpty,
        out string fullPath,
        out string error)
    {
        fullPath = string.Empty;
        error = string.Empty;

        var rootFull = Path.GetFullPath(workspacePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var rootPrefix = rootFull + Path.DirectorySeparatorChar;

        if (string.IsNullOrWhiteSpace(rawPath) || rawPath.Trim() is "." or "./" or "/")
        {
            if (allowEmpty)
            {
                fullPath = rootFull;
                return true;
            }

            error = "文件路径不能为空。";
            return false;
        }

        var cleaned = rawPath.Trim().Trim('"', '\'', '`');
        var candidate = Path.IsPathRooted(cleaned)
            ? Path.GetFullPath(cleaned)
            : Path.GetFullPath(Path.Combine(rootFull, cleaned));

        if (restrictToProjectFolder)
        {
            var insideRoot = string.Equals(candidate, rootFull, StringComparison.OrdinalIgnoreCase) ||
                             candidate.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase);
            if (!insideRoot)
            {
                error = $"[PERMISSION_DENIED] 新会话权限已启用「限定在项目目录内」，拒绝越界访问：{rawPath}";
                return false;
            }
        }

        fullPath = candidate;
        return true;
    }

    private static string CleanHtml(string raw) =>
        Regex.Replace(WebUtility.HtmlDecode(HtmlTagRegex().Replace(raw, " ")), @"\s+", " ").Trim();

    private static string? GetStringArg(JsonElement args, string name)
    {
        if (args.ValueKind != JsonValueKind.Object) return null;
        if (args.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String)
            return prop.GetString();
        return null;
    }

    private static int? GetIntArg(JsonElement args, string name)
    {
        if (args.ValueKind != JsonValueKind.Object) return null;
        if (args.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var v))
            return v;
        return null;
    }

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..max] + "\n...（已截断）";
}
