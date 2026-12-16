namespace AgentFlowStudio.Core.Services;

public static class ExecutableInspector
{
    private const ushort ImageSubsystemWindowsGui = 2;
    private const ushort ImageSubsystemWindowsCui = 3;

    // Known desktop GUI AI agent apps (unambiguously desktop GUI apps — never pure CLI names like claude/codex/gemini/qwen/kimi)
    private static readonly HashSet<string> KnownDesktopGuiAgentNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "antigravity",
        "workbuddy",
        "deepseek harness",
        "deepseekharness",
        "cursor",
        "trae",
        "trae cn",
        "traecn",
        "windsurf",
        "kiro",
        "qoder",
        "codebuddy",
        "zed",
        "void",
        "pearai",
        "cherrystudio",
        "cherry studio",
        "chatbox",
        "jan",
        "lm studio",
        "lmstudio",
        "anythingllm",
        "lobechat",
        "msty",
        "chatgpt",
        "doubao",
        "yuanbao",
        "tongyi",
        "chatglm",
        "poe",
        "perplexity",
        "code",
        "code - insiders",
        "vscodium",
        "idea64",
        "pycharm64",
        "webstorm64",
        "rider64",
        "goland64",
        "clion64"
    };

    public static bool IsDesktopGuiApp(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var trimmed = path.Trim();
        var ext = Path.GetExtension(trimmed);
        if (!ext.Equals(".exe", StringComparison.OrdinalIgnoreCase) &&
            !ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            var resolvedTarget = TryResolveShortcutTarget(trimmed);
            if (!string.IsNullOrEmpty(resolvedTarget))
            {
                return IsDesktopGuiApp(resolvedTarget);
            }

            return true;
        }

        var fileNameNoExt = Path.GetFileNameWithoutExtension(trimmed).Trim();
        var compactName = AgentAdapterRegistry.NormalizeToken(fileNameNoExt);
        if (KnownDesktopGuiAgentNames.Contains(fileNameNoExt) || KnownDesktopGuiAgentNames.Contains(compactName))
        {
            return true;
        }

        // Inspect Windows PE Optional Header Subsystem when file exists locally
        // Automatically distinguishes GUI apps (e.g. Claude Desktop, Doubao, Kimi Desktop, JetBrains)
        // from CUI CLI tools (e.g. claude.exe, codex.exe, gemini.exe, opencode.exe, aider.exe, agy.exe).
        if (File.Exists(trimmed) && TryReadPeSubsystem(trimmed, out var subsystem))
        {
            return subsystem == ImageSubsystemWindowsGui;
        }

        return false;
    }

    /// <summary>
    /// Resolves a Windows .lnk shortcut file to its target executable path when available.
    /// </summary>
    public static string? TryResolveShortcutTarget(string shortcutPath)
    {
        if (!OperatingSystem.IsWindows() ||
            string.IsNullOrWhiteSpace(shortcutPath) ||
            !shortcutPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(shortcutPath))
        {
            return null;
        }

        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null) return null;
            dynamic? shell = Activator.CreateInstance(shellType);
            if (shell is null) return null;
            dynamic shortcut = shell.CreateShortcut(shortcutPath);
            string target = shortcut.TargetPath;
            return string.IsNullOrWhiteSpace(target) ? null : target.Trim();
        }
        catch
        {
            return null;
        }
    }

    public static bool TryReadPeSubsystem(string exePath, out ushort subsystem)
    {
        subsystem = 0;
        try
        {
            using var fs = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var br = new BinaryReader(fs);

            if (fs.Length < 0x40) return false;
            // DOS header "MZ"
            if (br.ReadUInt16() != 0x5A4D) return false;

            fs.Seek(0x3C, SeekOrigin.Begin);
            var peOffset = br.ReadInt32();
            if (peOffset <= 0 || peOffset + 0x60 > fs.Length) return false;

            fs.Seek(peOffset, SeekOrigin.Begin);
            // PE signature "PE\0\0"
            if (br.ReadUInt32() != 0x00004550) return false;

            // Skip COFF File Header (20 bytes) to Optional Header
            fs.Seek(peOffset + 24, SeekOrigin.Begin);
            var magic = br.ReadUInt16();
            // PE32 (0x10B) or PE32+ (0x20B) both store Subsystem at offset +68 from Optional Header start
            if (magic != 0x010B && magic != 0x020B) return false;

            fs.Seek(peOffset + 24 + 68, SeekOrigin.Begin);
            subsystem = br.ReadUInt16();
            return subsystem is ImageSubsystemWindowsGui or ImageSubsystemWindowsCui;
        }
        catch
        {
            return false;
        }
    }

    public static bool LooksLikeLauncherStubOutput(string? stdout)
    {
        if (string.IsNullOrWhiteSpace(stdout)) return false;
        var s = stdout.Trim();
        return s.Contains("activation-log launch", StringComparison.OrdinalIgnoreCase) ||
               s.Contains("child-started pid=", StringComparison.OrdinalIgnoreCase) ||
               s.Contains("pendingRevision=", StringComparison.OrdinalIgnoreCase);
    }
}
