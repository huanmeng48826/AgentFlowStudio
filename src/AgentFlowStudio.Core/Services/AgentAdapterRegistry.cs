using AgentFlowStudio.Core.Models;

namespace AgentFlowStudio.Core.Services;

public sealed record CliAdapterPreset(
    string Id,
    string DisplayName,
    string ArgumentsTemplate,
    bool UseStdin);

public sealed record DesktopAppAdapterProfile(
    string Id,
    string DisplayName,
    bool IsIdeApp,
    string FallbackNewSessionShortcut,
    string FallbackFocusChatShortcut,
    string[] ExtraNewSessionKeywords,
    string[] ExtraChatInputKeywords);

/// <summary>
/// Centralized registry adapting mainstream CLI agents, Desktop GUI AI apps / IDEs,
/// and OpenAI-compatible / Anthropic / Gemini API providers.
/// </summary>
public static class AgentAdapterRegistry
{
    public static CliAdapterPreset ResolveCliAdapter(string agentPath, SessionPermissionSettings? permissions = null)
    {
        var perm = permissions ?? SessionPermissionSettings.FromPreset(SessionPermissionPreset.DevAndTest);
        var rawName = Path.GetFileNameWithoutExtension(agentPath ?? string.Empty).Trim().ToLowerInvariant();
        var token = NormalizeToken(rawName);

        // 1. Claude Code CLI (claude / claude-code)
        if (token is "claude" or "claudecode" || rawName.StartsWith("claude-", StringComparison.OrdinalIgnoreCase))
        {
            var flags = StepAgentConfig.BuildClaudePermissionFlags(perm);
            return new("claude", "Claude Code CLI (新会话)", $"-p --session-id {{session_id}} {flags}".Trim(), true);
        }

        // 2. OpenAI Codex CLI (codex / codex-cli)
        if (token is "codex" or "codexcli" || rawName.StartsWith("codex-", StringComparison.OrdinalIgnoreCase))
        {
            var flags = StepAgentConfig.BuildCodexPermissionFlags(perm);
            return new("codex", "Codex CLI (新会话)", $"exec {flags} -".Trim(), true);
        }

        // 3. Google Gemini CLI (gemini / gemini-cli)
        if (token is "gemini" or "geminicli" || rawName.StartsWith("gemini-", StringComparison.OrdinalIgnoreCase))
        {
            var flags = StepAgentConfig.BuildGeminiPermissionFlags(perm);
            return new("gemini", "Gemini CLI (新会话)", $"{flags} -p \"{{prompt}}\"".Trim(), false);
        }

        // 4. Antigravity CLI (agy)
        if (token is "agy" or "antigravitycli")
        {
            return new("agy", "Antigravity CLI (agy)", "-p \"{prompt}\"", false);
        }

        // 5. OpenCode CLI (opencode)
        if (token is "opencode" || rawName.Contains("opencode"))
        {
            return new("opencode", "OpenCode CLI", "run \"{prompt}\"", false);
        }

        // 6. Aider CLI (aider)
        if (token is "aider" || rawName.StartsWith("aider", StringComparison.OrdinalIgnoreCase))
        {
            var yesFlag = perm.AutoApproveActions ? "--yes-always " : string.Empty;
            return new("aider", "Aider CLI", $"{yesFlag}--no-auto-commits --message-file \"{{task_file}}\"".Trim(), false);
        }

        // 7. Qwen Code CLI (qwen / qwen-code)
        if (token is "qwen" or "qwencode")
        {
            var yolo = perm.AutoApproveActions && perm.AllowFileWrite ? "--yolo " : string.Empty;
            return new("qwen", "Qwen Code CLI", $"{yolo}-p \"{{prompt}}\"".Trim(), false);
        }

        // 8. Kimi CLI (kimi / kimi-cli)
        if (token is "kimi" or "kimicli")
        {
            var yolo = perm.AutoApproveActions && perm.AllowFileWrite ? "--yolo " : string.Empty;
            return new("kimi", "Kimi CLI", $"--print {yolo}-p \"{{prompt}}\"".Trim(), false);
        }

        // 9. Cursor Agent CLI (cursor-agent / agent)
        if (token is "cursoragent")
        {
            var force = perm.AutoApproveActions && perm.AllowFileWrite ? "--force " : string.Empty;
            return new("cursor-agent", "Cursor Agent CLI", $"{force}-p \"{{prompt}}\"".Trim(), false);
        }

        // 10. Kiro CLI (kiro-cli)
        if (token is "kirocli")
        {
            var trust = perm.AutoApproveActions && perm.AllowFileWrite ? "--trust-all-tools " : string.Empty;
            return new("kiro-cli", "Kiro CLI", $"chat --no-interactive {trust}\"{{prompt}}\"".Trim(), false);
        }

        // 11. GitHub Copilot CLI (copilot)
        if (token is "copilot" or "githubcopilot")
        {
            var allow = perm.AutoApproveActions && perm.AllowFileWrite ? "--allow-all-tools " : string.Empty;
            return new("copilot", "GitHub Copilot CLI", $"{allow}-p \"{{prompt}}\"".Trim(), false);
        }

        // 12. Goose CLI (goose)
        if (token is "goose")
        {
            return new("goose", "Goose CLI", "run -i \"{task_file}\"", false);
        }

        // 13. Amp CLI (amp)
        if (token is "amp")
        {
            return new("amp", "Amp CLI", "-x \"{prompt}\"", false);
        }

        // 14. iFlow CLI (iflow / 心流)
        if (token is "iflow")
        {
            var yolo = perm.AutoApproveActions && perm.AllowFileWrite ? "--yolo " : string.Empty;
            return new("iflow", "iFlow CLI", $"{yolo}-p \"{{prompt}}\"".Trim(), false);
        }

        // 15. Factory Droid CLI (droid)
        if (token is "droid")
        {
            var auto = perm.AutoApproveActions && perm.AllowFileWrite ? "--auto high " : string.Empty;
            return new("droid", "Factory Droid CLI", $"exec {auto}\"{{prompt}}\"".Trim(), false);
        }

        // 16. Augment Auggie CLI (auggie)
        if (token is "auggie")
        {
            return new("auggie", "Augment Auggie CLI", "--print \"{prompt}\"", false);
        }

        // Fallback: generic script / custom executable
        return new(
            "generic",
            "通用程序/脚本 (新会话)",
            "--session-id \"{session_id}\" --task-file \"{task_file}\" --workspace \"{workspace}\" --step \"{step}\"",
            false);
    }

    public static DesktopAppAdapterProfile ResolveDesktopProfile(string exePath)
    {
        var token = NormalizeToken(Path.GetFileNameWithoutExtension(exePath ?? string.Empty));

        if (token.Contains("antigravity"))
        {
            return new("antigravity", "Antigravity", true, "Ctrl+Shift+L", "Ctrl+L",
                ["new conversation", "new chat", "新建对话", "新对话"],
                ["ask anything", "ask", "plan", "agent", "composer"]);
        }

        if (token.Contains("cursor"))
        {
            return new("cursor", "Cursor", true, "Ctrl+L", "Ctrl+L",
                ["new chat", "new agent", "new composer", "新建对话"],
                ["ask", "plan", "agent", "composer", "add context"]);
        }

        if (token.Contains("trae"))
        {
            return new("trae", "Trae", true, "Ctrl+U", "Ctrl+U",
                ["new chat", "new session", "新建对话", "新对话"],
                ["builder", "chat", "ask", "输入问题", "输入指令"]);
        }

        if (token.Contains("windsurf"))
        {
            return new("windsurf", "Windsurf", true, "Ctrl+L", "Ctrl+L",
                ["new conversation", "new cascade", "new chat"],
                ["cascade", "ask anything", "write", "chat"]);
        }

        if (token.Contains("kiro") || token.Contains("qoder") || token.Contains("codebuddy") ||
            token.Contains("void") || token.Contains("pearai") || token.Contains("zed"))
        {
            return new(token, Path.GetFileNameWithoutExtension(exePath ?? "IDE"), true, "Ctrl+L", "Ctrl+L",
                ["new chat", "new session", "new conversation", "新建对话", "新对话"],
                ["chat", "ask", "agent", "prompt", "输入"]);
        }

        if (token is "code" or "codeinsiders" or "vscodium")
        {
            return new("vscode", "VS Code", true, "Ctrl+Shift+I", "Ctrl+Shift+I",
                ["new chat", "new session", "新建聊天", "新对话"],
                ["chat", "copilot", "cline", "roo", "ask", "输入"]);
        }

        if (token is "idea64" or "pycharm64" or "webstorm64" or "rider64" or "goland64" or "clion64" or "phpstorm64")
        {
            return new("jetbrains", "JetBrains IDE", true, "Alt+Shift+A", "Alt+Shift+A",
                ["new chat", "new conversation", "新建对话"],
                ["ai assistant", "ask", "chat", "prompt"]);
        }

        if (token.Contains("chatgpt"))
        {
            return new("chatgpt", "ChatGPT Desktop", false, "Ctrl+Shift+O", "",
                ["new chat", "新聊天", "新建对话"],
                ["ask anything", "message chatgpt", "发消息", "询问任何问题"]);
        }

        if (token.Contains("cherrystudio") || token.Contains("chatbox") || token.Contains("lobechat") ||
            token.Contains("lmstudio") || token.Contains("anythingllm") || token.Contains("jan") || token.Contains("msty"))
        {
            return new(token, Path.GetFileNameWithoutExtension(exePath ?? "AI Client"), false, "Ctrl+N", "",
                ["new topic", "new chat", "新话题", "新建话题", "新建对话", "新对话"],
                ["type a message", "输入消息", "在此输入", "发消息", "prompt"]);
        }

        if (token.Contains("doubao") || token.Contains("yuanbao") || token.Contains("tongyi") ||
            token.Contains("kimi") || token.Contains("chatglm") || token.Contains("zhipu"))
        {
            return new(token, Path.GetFileNameWithoutExtension(exePath ?? "AI Desktop"), false, "Ctrl+N", "",
                ["新对话", "新建对话", "发起新对话", "开启新对话", "new chat"],
                ["发消息", "输入消息", "有问题", "尽管问", "向", "输入你的问题", "聊点什么"]);
        }

        // Default desktop AI client (WorkBuddy, DeepSeek Harness, Claude Desktop, etc.)
        return new("desktop-generic", Path.GetFileNameWithoutExtension(exePath ?? "Desktop Agent"), false, "Ctrl+N", "",
            ["new conversation", "new chat", "新建对话", "新对话", "新建会话", "新会话"],
            ["ask", "message", "prompt", "chat", "输入", "发送", "提问", "对话", "消息"]);
    }

    public static string NormalizeToken(string input)
    {
        if (string.IsNullOrEmpty(input)) return string.Empty;
        var chars = new char[input.Length];
        var len = 0;
        foreach (var ch in input)
        {
            if (char.IsLetterOrDigit(ch))
            {
                chars[len++] = char.ToLowerInvariant(ch);
            }
        }

        return new string(chars, 0, len);
    }
}
