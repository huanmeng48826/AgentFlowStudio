using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using AgentFlowStudio.Core.Services;

namespace AgentFlowStudio.App.Services;

public static class DesktopWindowHelper
{
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out Rect lpRect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint uCode, uint uMapType);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, Input[] pInputs, int cbSize);

    // Win32 Clipboard P/Invokes (thread-safe from any thread without WPF STA Dispatcher deadlock)
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalFree(IntPtr hMem);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
        public long Area => Math.Max(0, (long)(Right - Left)) * Math.Max(0, (long)(Bottom - Top));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion Data;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MouseInput Mi;
        [FieldOffset(0)] public KeyboardInput Ki;
        [FieldOffset(0)] public HardwareInput Hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int Dx, Dy;
        public uint MouseData, DwFlags, Time;
        public IntPtr DwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort WVk;
        public ushort WScan;
        public uint DwFlags;
        public uint Time;
        public IntPtr DwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HardwareInput
    {
        public uint UMsg;
        public ushort WParamL, WParamH;
    }

    private const uint InputMouse = 0;
    private const uint InputKeyboard = 1;
    private const uint KeyEventFKeyUp = 0x0002;
    private const uint MouseEventFLeftDown = 0x0002;
    private const uint MouseEventFLeftUp = 0x0004;
    private const uint MapVkToVsc = 0;
    private const uint CfUnicodeText = 13;
    private const uint GmemMoveable = 0x0002;
    private const int SwRestore = 9;
    private const int SwShow = 5;

    private const ushort VkControl = 0x11;
    private const ushort VkShift = 0x10;
    private const ushort VkAlt = 0x12;
    private const ushort VkReturn = 0x0D;
    private const ushort VkL = 0x4C;
    private const ushort VkN = 0x4E;
    private const ushort VkV = 0x56;

    private static readonly string[] NewSessionButtonKeywords =
    [
        "new conversation", "new chat", "start new", "new session", "new thread", "new agent", "new topic", "new cascade", "new composer",
        "新建对话", "新对话", "新建会话", "新会话", "开启新对话", "开始新对话", "发起新对话", "新话题", "新建话题", "新建聊天"
    ];

    private static readonly string[] ExcludedNewButtonKeywords =
    [
        "new file", "new window", "new folder", "new terminal", "new tab", "new project", "new workspace",
        "新建文件", "新建窗口", "新建文件夹", "新建终端", "新建项目", "新建工作区"
    ];

    private static readonly string[] ChatInputPositiveKeywords =
    [
        "ask", "anything", "message", "prompt", "chat", "composer", "instruction", "reply", "agent", "type a", "write", "describe", "cascade", "builder", "copilot", "cline", "roo",
        "发送", "发消息", "输入", "提问", "对话", "消息", "指令", "说点什么", "随便问", "聊点什么", "有问题", "尽管问", "输入你的问题"
    ];

    private static readonly string[] ChatInputNegativeKeywords =
    [
        "monaco", "editor content", "code editor", "terminal", "console", "find", "search", "filter", "replace",
        "address", "url", "quick open", "command palette", "搜索", "查找", "替换", "筛选", "终端", "地址栏"
    ];

    private static readonly string[] SendButtonKeywords =
    [
        "send", "submit", "发送", "提交"
    ];

    public static string ResolveEffectiveExePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        var trimmed = path.Trim();
        var target = ExecutableInspector.TryResolveShortcutTarget(trimmed);
        return !string.IsNullOrWhiteSpace(target) && File.Exists(target) ? target : trimmed;
    }

    public static bool IsTargetAppRunning(string exePath) => FindTargetMainWindow(exePath) != IntPtr.Zero;

    public static bool IsIdeAgentApp(string exePath) =>
        AgentAdapterRegistry.ResolveDesktopProfile(ResolveEffectiveExePath(exePath)).IsIdeApp;

    public static bool TryBringProcessToFront(string exePath)
    {
        var hWnd = FindTargetMainWindow(exePath);
        if (hWnd == IntPtr.Zero) return false;
        return ForceForegroundWindow(hWnd);
    }

    public static bool TrySetClipboardTextWithRetry(string text, int maxRetries = 12)
    {
        var payload = text ?? string.Empty;
        for (var attempt = 0; attempt < maxRetries; attempt++)
        {
            if (TrySetClipboardTextOnce(payload))
            {
                return true;
            }

            Thread.Sleep(80);
        }

        return false;
    }

    private static bool TrySetClipboardTextOnce(string text)
    {
        if (!OpenClipboard(IntPtr.Zero))
        {
            return false;
        }

        IntPtr hGlobal = IntPtr.Zero;
        try
        {
            if (!EmptyClipboard())
            {
                return false;
            }

            var chars = (text + "\0").ToCharArray();
            var byteCount = chars.Length * sizeof(char);
            hGlobal = GlobalAlloc(GmemMoveable, (UIntPtr)byteCount);
            if (hGlobal == IntPtr.Zero)
            {
                return false;
            }

            var locked = GlobalLock(hGlobal);
            if (locked == IntPtr.Zero)
            {
                GlobalFree(hGlobal);
                hGlobal = IntPtr.Zero;
                return false;
            }

            try
            {
                Marshal.Copy(chars, 0, locked, chars.Length);
            }
            finally
            {
                GlobalUnlock(hGlobal);
            }

            if (SetClipboardData(CfUnicodeText, hGlobal) == IntPtr.Zero)
            {
                GlobalFree(hGlobal);
                hGlobal = IntPtr.Zero;
                return false;
            }

            // Clipboard owns hGlobal once SetClipboardData succeeds
            hGlobal = IntPtr.Zero;
            return true;
        }
        finally
        {
            if (hGlobal != IntPtr.Zero)
            {
                GlobalFree(hGlobal);
            }

            CloseClipboard();
        }
    }

    public static async Task<(bool Sent, string Reason)> TryAutoNewSessionAndPasteAsync(
        string exePath,
        string promptText,
        string shortcut,
        bool wasAlreadyRunning,
        int coldStartupDelaySeconds,
        CancellationToken cancellationToken)
    {
        var notes = new List<string>();
        var effectiveExe = ResolveEffectiveExePath(exePath);
        var profile = AgentAdapterRegistry.ResolveDesktopProfile(effectiveExe);
        var isIdeApp = profile.IsIdeApp;

        // 1. Wait up to 45 seconds for a visible main window of the target app (or its spawned child in same folder)
        IntPtr targetHwnd = IntPtr.Zero;
        for (var i = 0; i < 90; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            targetHwnd = FindTargetMainWindow(effectiveExe);
            if (targetHwnd != IntPtr.Zero) break;
            await Task.Delay(500, cancellationToken);
        }

        if (targetHwnd == IntPtr.Zero)
        {
            return (false, $"未检测到 {Path.GetFileName(effectiveExe)} 的可见主窗口。");
        }

        // 2. Allow Electron/WebView DOM to finish rendering on cold launch
        var renderWaitMs = wasAlreadyRunning
            ? 900
            : Math.Clamp(coldStartupDelaySeconds, 1, 60) * 1000;
        await Task.Delay(renderWaitMs, cancellationToken);

        // Re-locate main window in case a splash screen was replaced by the real app window
        var refreshed = FindTargetMainWindow(effectiveExe);
        if (refreshed != IntPtr.Zero) targetHwnd = refreshed;

        // 3. Reliably bring target window to foreground using AttachThreadInput + Alt unlock fallback
        if (!ForceForegroundWindow(targetHwnd))
        {
            await Task.Delay(350, cancellationToken);
            ForceForegroundWindow(targetHwnd);
        }

        await Task.Delay(450, cancellationToken);

        if (!IsForegroundMatchingTarget(effectiveExe, targetHwnd))
        {
            return (false, $"未能将 {Path.GetFileName(effectiveExe)} 切换到前台窗口（已取消模拟按键以防误输入）。");
        }

        // 4. Smart New-Session Trigger (UIA button click first in Auto / IDE-protected mode)
        var trimmedShortcut = (shortcut ?? string.Empty).Trim();
        var skipShortcut = trimmedShortcut.Equals("none", StringComparison.OrdinalIgnoreCase) ||
                           trimmedShortcut.Contains('无');
        var useAutoMode = string.IsNullOrWhiteSpace(trimmedShortcut) ||
                          trimmedShortcut.Equals("auto", StringComparison.OrdinalIgnoreCase) ||
                          trimmedShortcut.Contains("自动") ||
                          (isIdeApp && trimmedShortcut.Equals("Ctrl+N", StringComparison.OrdinalIgnoreCase));

        if (!skipShortcut)
        {
            if (useAutoMode)
            {
                var clickedNewBtn = await TryClickNewSessionButtonViaUiaAsync(targetHwnd, profile, cancellationToken);
                if (clickedNewBtn is not null)
                {
                    notes.Add($"已自动点击「{clickedNewBtn}」");
                    await Task.Delay(950, cancellationToken);
                }
                else if (!string.IsNullOrWhiteSpace(profile.FallbackNewSessionShortcut))
                {
                    await SendShortcutAsync(profile.FallbackNewSessionShortcut, cancellationToken);
                    notes.Add($"已发送 {profile.DisplayName} 新会话快捷键 {profile.FallbackNewSessionShortcut}");
                    await Task.Delay(950, cancellationToken);
                }
            }
            else
            {
                await SendShortcutAsync(trimmedShortcut, cancellationToken);
                notes.Add($"已发送快捷键 {trimmedShortcut}");
                await Task.Delay(900, cancellationToken);
            }
        }

        if (!IsForegroundMatchingTarget(effectiveExe, targetHwnd))
        {
            ForceForegroundWindow(targetHwnd);
            await Task.Delay(300, cancellationToken);
            if (!IsForegroundMatchingTarget(effectiveExe, targetHwnd))
            {
                return (false, "前台焦点已离开目标软件，已停止粘贴操作。");
            }
        }

        // 5. Locate and click the real Chat Input Box via Windows UI Automation so focus is guaranteed in composer
        var chatInputEl = await TryFocusChatInputBoxViaUiaAsync(targetHwnd, profile, cancellationToken);
        if (chatInputEl is not null)
        {
            notes.Add("已定位并点击聊天输入框");
            await Task.Delay(260, cancellationToken);
        }
        else if (!string.IsNullOrWhiteSpace(profile.FallbackFocusChatShortcut))
        {
            // Fallback for IDEs if UIA accessibility tree wasn't exposed: focus chat sidebar via app's chat shortcut
            await SendShortcutAsync(profile.FallbackFocusChatShortcut, cancellationToken);
            notes.Add($"已触发 {profile.FallbackFocusChatShortcut} 聚焦对话栏");
            await Task.Delay(500, cancellationToken);
        }

        // 6. Write prompt into Windows Clipboard RIGHT BEFORE pasting (with retry)
        if (!TrySetClipboardTextWithRetry(promptText))
        {
            return (false, "写入系统剪贴板失败（可能被其他程序临时占用），请点击「📋 复制本步任务指令」后手动 Ctrl+V 粘贴。");
        }

        if (!IsForegroundMatchingTarget(effectiveExe, targetHwnd))
        {
            ForceForegroundWindow(targetHwnd);
            await Task.Delay(250, cancellationToken);
            if (!IsForegroundMatchingTarget(effectiveExe, targetHwnd))
            {
                return (false, "前台焦点已离开目标软件，已停止粘贴操作。");
            }
        }

        // 7. Paste prompt via hardware-scancode spaced SendInput (Ctrl+V)
        await SendComboAsync(ctrl: true, shift: false, alt: false, keyVk: VkV, cancellationToken);
        var pasteSettleMs = promptText.Length > 2000 ? 1300 : 900;
        await Task.Delay(pasteSettleMs, cancellationToken);

        if (!IsForegroundMatchingTarget(effectiveExe, targetHwnd))
        {
            return (false, "前台焦点已离开目标软件，已停止发送回车。");
        }

        // 8. Submit via Enter (hardware scancode)
        await PressKeyAsync(VkReturn, cancellationToken);
        await Task.Delay(450, cancellationToken);

        // 9. Safe no-double-send fallback: ONLY if UIA confirms the pasted text is still sitting unsent in the input box,
        // try clicking a visible Send button or sending Ctrl+Enter.
        if (chatInputEl is not null && IsChatInputStillFilled(chatInputEl))
        {
            if (await TryClickSendButtonViaUiaAsync(targetHwnd, cancellationToken))
            {
                notes.Add("已点击发送按钮");
            }
            else if (IsForegroundMatchingTarget(effectiveExe, targetHwnd))
            {
                await SendComboAsync(ctrl: true, shift: false, alt: false, keyVk: VkReturn, cancellationToken);
                notes.Add("已补发 Ctrl+Enter");
            }
        }

        var detail = notes.Count > 0 ? $"（{string.Join(" → ", notes)}）" : string.Empty;
        return (true, $"已自动聚焦窗口并粘贴发送任务指令{detail}。");
    }

    private static async Task<string?> TryClickNewSessionButtonViaUiaAsync(
        IntPtr targetHwnd,
        DesktopAppAdapterProfile profile,
        CancellationToken cancellationToken)
    {
        var mergedKeywords = profile.ExtraNewSessionKeywords.Concat(NewSessionButtonKeywords).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        for (var attempt = 0; attempt < 2; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var found = await RunUiaWithTimeoutAsync(() => FindAndInvokeNewSessionButton(targetHwnd, mergedKeywords), 2200);
            if (found is not null)
            {
                return found;
            }

            if (attempt == 0)
            {
                // First UIA query wakes Electron/Chromium's lazy accessibility tree; brief pause before 2nd scan.
                await Task.Delay(400, cancellationToken);
            }
        }

        return null;
    }

    private static string? FindAndInvokeNewSessionButton(IntPtr targetHwnd, string[] keywords)
    {
        try
        {
            var root = AutomationElement.FromHandle(targetHwnd);
            if (root is null) return null;

            var condition = new OrCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem));

            var candidates = root.FindAll(TreeScope.Descendants, condition);
            if (candidates is null || candidates.Count == 0) return null;

            AutomationElement? best = null;
            string? bestLabel = null;
            var bestScore = -1;

            foreach (AutomationElement el in candidates)
            {
                try
                {
                    if (!el.Current.IsEnabled || el.Current.IsOffscreen) continue;
                    var name = (el.Current.Name ?? string.Empty).Trim();
                    var help = (el.Current.HelpText ?? string.Empty).Trim();
                    var autoId = (el.Current.AutomationId ?? string.Empty).Trim();
                    var combined = $"{name} {help} {autoId}".ToLowerInvariant();
                    if (string.IsNullOrWhiteSpace(combined)) continue;

                    if (ExcludedNewButtonKeywords.Any(ex => combined.Contains(ex, StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    var matchedKeyword = keywords.FirstOrDefault(k =>
                        combined.Contains(k, StringComparison.OrdinalIgnoreCase));
                    if (matchedKeyword is null) continue;

                    var rect = el.Current.BoundingRectangle;
                    if (rect.IsEmpty || rect.Width < 12 || rect.Height < 12) continue;

                    var score = name.Equals(matchedKeyword, StringComparison.OrdinalIgnoreCase) ? 100 : 60;
                    if (el.Current.ControlType == ControlType.Button) score += 20;

                    if (score > bestScore)
                    {
                        bestScore = score;
                        best = el;
                        bestLabel = string.IsNullOrWhiteSpace(name) ? matchedKeyword : name;
                    }
                }
                catch
                {
                    // Skip stale UIA nodes.
                }
            }

            if (best is null) return null;

            if (best.TryGetCurrentPattern(InvokePattern.Pattern, out var patObj) && patObj is InvokePattern invoke)
            {
                invoke.Invoke();
                return bestLabel;
            }

            var clickRect = best.Current.BoundingRectangle;
            if (!clickRect.IsEmpty && clickRect.Width > 4 && clickRect.Height > 4)
            {
                ClickScreenPoint((int)(clickRect.Left + clickRect.Width / 2.0), (int)(clickRect.Top + clickRect.Height / 2.0));
                return bestLabel;
            }
        }
        catch
        {
            // UIA unavailable or target window busy.
        }

        return null;
    }

    private static async Task<AutomationElement?> TryFocusChatInputBoxViaUiaAsync(
        IntPtr targetHwnd,
        DesktopAppAdapterProfile profile,
        CancellationToken cancellationToken)
    {
        var mergedKeywords = profile.ExtraChatInputKeywords.Concat(ChatInputPositiveKeywords).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        for (var attempt = 0; attempt < 2; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var el = await RunUiaWithTimeoutAsync(() => FindAndClickChatInputBox(targetHwnd, mergedKeywords), 2400);
            if (el is not null)
            {
                return el;
            }

            if (attempt == 0)
            {
                await Task.Delay(400, cancellationToken);
            }
        }

        return null;
    }

    private static AutomationElement? FindAndClickChatInputBox(IntPtr targetHwnd, string[] positiveKeywords)
    {
        try
        {
            var root = AutomationElement.FromHandle(targetHwnd);
            if (root is null) return null;

            GetWindowRect(targetHwnd, out var winRect);
            var winHeight = Math.Max(1, winRect.Bottom - winRect.Top);

            // Include Edit, Document, and focusable ValuePattern/TextPattern controls (covers Electron/WebView2 contenteditable composers)
            var condition = new OrCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document),
                new PropertyCondition(AutomationElement.IsValuePatternAvailableProperty, true),
                new PropertyCondition(AutomationElement.IsTextPatternAvailableProperty, true));

            var candidates = root.FindAll(TreeScope.Descendants, condition);
            if (candidates is null || candidates.Count == 0) return null;

            AutomationElement? best = null;
            var bestScore = int.MinValue;

            foreach (AutomationElement el in candidates)
            {
                try
                {
                    if (!el.Current.IsEnabled || el.Current.IsOffscreen) continue;
                    var ct = el.Current.ControlType;
                    // Skip non-input elements like static Text labels, Buttons, Links, ScrollBars
                    if (ct != ControlType.Edit && ct != ControlType.Document &&
                        !(el.Current.IsKeyboardFocusable && (ct == ControlType.Group || ct == ControlType.Custom || ct == ControlType.Pane)))
                    {
                        continue;
                    }

                    var rect = el.Current.BoundingRectangle;
                    if (rect.IsEmpty || rect.Width < 100 || rect.Height < 18) continue;

                    // Ignore read-only text views
                    if (el.TryGetCurrentPattern(ValuePattern.Pattern, out var vpObj) &&
                        vpObj is ValuePattern vp &&
                        vp.Current.IsReadOnly)
                    {
                        continue;
                    }

                    // Ignore full-page root document containers covering almost the entire window
                    if (ct != ControlType.Edit && rect.Height > winHeight * 0.60)
                    {
                        continue;
                    }

                    var name = (el.Current.Name ?? string.Empty).Trim();
                    var help = (el.Current.HelpText ?? string.Empty).Trim();
                    var autoId = (el.Current.AutomationId ?? string.Empty).Trim();
                    var cls = (el.Current.ClassName ?? string.Empty).Trim();
                    var combined = $"{name} {help} {autoId} {cls}".ToLowerInvariant();

                    if (ChatInputNegativeKeywords.Any(neg => combined.Contains(neg, StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    var centerY = rect.Top + rect.Height / 2.0;
                    var relY = (centerY - winRect.Top) / winHeight;

                    // Top bar small inputs (e.g. search/title) without chat keywords are unlikely to be composers
                    var hasChatKeyword = positiveKeywords.Any(k =>
                        combined.Contains(k, StringComparison.OrdinalIgnoreCase));
                    if (!hasChatKeyword && relY < 0.22 && rect.Height < 42)
                    {
                        continue;
                    }

                    var score = 0;
                    if (hasChatKeyword) score += 1000;
                    if (relY >= 0.45) score += 350;
                    if (relY >= 0.65) score += 200;
                    if (rect.Width >= 220) score += 150;
                    if (ct == ControlType.Edit) score += 120;
                    if (el.Current.IsKeyboardFocusable) score += 100;
                    if (rect.Height is >= 24 and <= 260) score += 80;

                    if (score > bestScore)
                    {
                        bestScore = score;
                        best = el;
                    }
                }
                catch
                {
                    // Ignore transient UIA errors on individual nodes.
                }
            }

            if (best is null || bestScore < 200) return null;

            try { best.SetFocus(); } catch { }

            var targetRect = best.Current.BoundingRectangle;
            if (!targetRect.IsEmpty && targetRect.Width > 10 && targetRect.Height > 10)
            {
                var clickX = (int)(targetRect.Left + Math.Min(90, targetRect.Width * 0.35));
                var clickY = (int)(targetRect.Top + Math.Min(26, targetRect.Height * 0.5));
                ClickScreenPoint(clickX, clickY);
            }

            return best;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsChatInputStillFilled(AutomationElement chatInput)
    {
        try
        {
            if (chatInput.TryGetCurrentPattern(ValuePattern.Pattern, out var vpObj) && vpObj is ValuePattern vp)
            {
                var val = vp.Current.Value ?? string.Empty;
                return val.Trim().Length >= 20;
            }

            if (chatInput.TryGetCurrentPattern(TextPattern.Pattern, out var tpObj) && tpObj is TextPattern tp)
            {
                var text = tp.DocumentRange.GetText(120) ?? string.Empty;
                return text.Trim().Length >= 20;
            }
        }
        catch
        {
            // Cannot inspect value; assume Enter already worked so we never double-send.
        }

        return false;
    }

    private static async Task<bool> TryClickSendButtonViaUiaAsync(IntPtr targetHwnd, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return await RunUiaWithTimeoutAsync(() =>
        {
            try
            {
                var root = AutomationElement.FromHandle(targetHwnd);
                if (root is null) return false;
                GetWindowRect(targetHwnd, out var winRect);
                var winHeight = Math.Max(1, winRect.Bottom - winRect.Top);

                var buttons = root.FindAll(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
                if (buttons is null) return false;

                foreach (AutomationElement btn in buttons)
                {
                    try
                    {
                        if (!btn.Current.IsEnabled || btn.Current.IsOffscreen) continue;
                        var rect = btn.Current.BoundingRectangle;
                        if (rect.IsEmpty || rect.Width < 12 || rect.Height < 12) continue;

                        var centerY = rect.Top + rect.Height / 2.0;
                        if ((centerY - winRect.Top) / winHeight < 0.45) continue;

                        var text = $"{btn.Current.Name} {btn.Current.HelpText} {btn.Current.AutomationId}".ToLowerInvariant();
                        if (!SendButtonKeywords.Any(k => text.Contains(k, StringComparison.OrdinalIgnoreCase))) continue;

                        if (btn.TryGetCurrentPattern(InvokePattern.Pattern, out var pat) && pat is InvokePattern inv)
                        {
                            inv.Invoke();
                            return true;
                        }

                        ClickScreenPoint((int)(rect.Left + rect.Width / 2.0), (int)(rect.Top + rect.Height / 2.0));
                        return true;
                    }
                    catch { }
                }
            }
            catch { }

            return false;
        }, 1800);
    }

    private static async Task<T?> RunUiaWithTimeoutAsync<T>(Func<T?> action, int timeoutMs)
    {
        var task = Task.Run(action);
        var completed = await Task.WhenAny(task, Task.Delay(timeoutMs));
        if (completed == task)
        {
            try { return await task; }
            catch { return default; }
        }

        return default;
    }

    private static IntPtr FindTargetMainWindow(string exePath)
    {
        var effectiveExe = ResolveEffectiveExePath(exePath);
        if (string.IsNullOrWhiteSpace(effectiveExe)) return IntPtr.Zero;

        var targetName = Path.GetFileNameWithoutExtension(effectiveExe).Trim();
        var compactTarget = NormalizeToken(targetName);
        var targetDir = Path.GetDirectoryName(effectiveExe)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) ?? string.Empty;
        var parentDir = string.Empty;
        var leafDirName = Path.GetFileName(targetDir);
        if (!string.IsNullOrEmpty(targetDir) &&
            (leafDirName.StartsWith("app-", StringComparison.OrdinalIgnoreCase) ||
             leafDirName.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
             leafDirName.Equals("current", StringComparison.OrdinalIgnoreCase)))
        {
            parentDir = Path.GetDirectoryName(targetDir)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) ?? string.Empty;
        }

        // Collect candidate PIDs without touching protected Process.StartTime
        var matchingPids = new HashSet<uint>();
        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                var pName = proc.ProcessName;
                var compactProc = NormalizeToken(pName);
                var nameMatches =
                    pName.Equals(targetName, StringComparison.OrdinalIgnoreCase) ||
                    compactProc.Equals(compactTarget, StringComparison.OrdinalIgnoreCase) ||
                    (compactTarget.Length >= 4 && compactProc.Contains(compactTarget, StringComparison.OrdinalIgnoreCase));

                if (!nameMatches && !string.IsNullOrEmpty(targetDir))
                {
                    try
                    {
                        var modPath = proc.MainModule?.FileName;
                        if (!string.IsNullOrEmpty(modPath) &&
                            (modPath.StartsWith(targetDir, StringComparison.OrdinalIgnoreCase) ||
                             (!string.IsNullOrEmpty(parentDir) && modPath.StartsWith(parentDir, StringComparison.OrdinalIgnoreCase))))
                        {
                            nameMatches = true;
                        }
                    }
                    catch
                    {
                        // Access denied on MainModule for some system/elevated processes; ignore safely.
                    }
                }

                if (nameMatches)
                {
                    matchingPids.Add((uint)proc.Id);
                }
            }
            catch
            {
                // Ignore exited processes.
            }
            finally
            {
                proc.Dispose();
            }
        }

        if (matchingPids.Count == 0) return IntPtr.Zero;

        // Enumerate all visible top-level windows and pick the largest real app window
        IntPtr bestHwnd = IntPtr.Zero;
        long bestArea = -1;

        EnumWindows((hWnd, lParam) =>
        {
            if (!IsWindowVisible(hWnd)) return true;
            _ = GetWindowThreadProcessId(hWnd, out var pid);
            if (!matchingPids.Contains(pid)) return true;

            if (!GetWindowRect(hWnd, out var rect)) return true;
            var width = rect.Right - rect.Left;
            var height = rect.Bottom - rect.Top;
            // Ignore tiny hidden/tooltip/helper windows
            if (width < 260 || height < 180) return true;

            var sb = new StringBuilder(256);
            _ = GetWindowText(hWnd, sb, sb.Capacity);
            var titleBonus = sb.Length > 0 ? 10_000_000L : 0L;
            var nonMinimizedBonus = !IsIconic(hWnd) ? 2_000_000L : 0L;
            var score = rect.Area + titleBonus + nonMinimizedBonus;

            if (score > bestArea)
            {
                bestArea = score;
                bestHwnd = hWnd;
            }

            return true;
        }, IntPtr.Zero);

        return bestHwnd;
    }

    private static bool ForceForegroundWindow(IntPtr targetHwnd)
    {
        if (targetHwnd == IntPtr.Zero) return false;

        try
        {
            var fgHwnd = GetForegroundWindow();
            if (fgHwnd == targetHwnd) return true;

            uint fgThread = fgHwnd != IntPtr.Zero ? GetWindowThreadProcessId(fgHwnd, out _) : 0u;
            var targetThread = GetWindowThreadProcessId(targetHwnd, out _);
            var curThread = GetCurrentThreadId();

            var attachedFg = false;
            var attachedTarget = false;

            try
            {
                if (fgThread != 0 && fgThread != curThread)
                    attachedFg = AttachThreadInput(curThread, fgThread, true);
                if (targetThread != 0 && targetThread != curThread)
                    attachedTarget = AttachThreadInput(curThread, targetThread, true);

                ShowWindow(targetHwnd, IsIconic(targetHwnd) ? SwRestore : SwShow);
                BringWindowToTop(targetHwnd);
                if (!SetForegroundWindow(targetHwnd))
                {
                    // Standard Win32 unlock: brief Alt key press allows foreground transfer
                    SendSingleKeyEvent(VkAlt, keyUp: false);
                    SendSingleKeyEvent(VkAlt, keyUp: true);
                    BringWindowToTop(targetHwnd);
                    SetForegroundWindow(targetHwnd);
                }
            }
            finally
            {
                if (attachedTarget) AttachThreadInput(curThread, targetThread, false);
                if (attachedFg) AttachThreadInput(curThread, fgThread, false);
            }

            return GetForegroundWindow() == targetHwnd;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsForegroundMatchingTarget(string exePath, IntPtr knownTargetHwnd)
    {
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        if (fg == knownTargetHwnd) return true;

        try
        {
            _ = GetWindowThreadProcessId(fg, out var fgPid);
            if (fgPid == 0) return false;
            using var proc = Process.GetProcessById((int)fgPid);
            var targetName = NormalizeToken(Path.GetFileNameWithoutExtension(exePath));
            var fgName = NormalizeToken(proc.ProcessName);
            return fgName.Equals(targetName, StringComparison.OrdinalIgnoreCase) ||
                   (targetName.Length >= 4 && fgName.Contains(targetName, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }

    private static string NormalizeToken(string input)
    {
        var sb = new StringBuilder(input.Length);
        foreach (var ch in input)
        {
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
            }
        }

        return sb.ToString();
    }

    private static void ClickScreenPoint(int x, int y)
    {
        SetCursorPos(x, y);
        Thread.Sleep(35);
        var down = new[]
        {
            new Input { Type = InputMouse, Data = new InputUnion { Mi = new MouseInput { DwFlags = MouseEventFLeftDown } } }
        };
        var up = new[]
        {
            new Input { Type = InputMouse, Data = new InputUnion { Mi = new MouseInput { DwFlags = MouseEventFLeftUp } } }
        };
        _ = SendInput(1, down, Marshal.SizeOf<Input>());
        Thread.Sleep(35);
        _ = SendInput(1, up, Marshal.SizeOf<Input>());
    }

    private static async Task SendShortcutAsync(string shortcut, CancellationToken cancellationToken)
    {
        var parts = shortcut.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var ctrl = parts.Any(p => p.Equals("Ctrl", StringComparison.OrdinalIgnoreCase));
        var shift = parts.Any(p => p.Equals("Shift", StringComparison.OrdinalIgnoreCase));
        var alt = parts.Any(p => p.Equals("Alt", StringComparison.OrdinalIgnoreCase));
        var keyToken = parts.LastOrDefault(p =>
            !p.Equals("Ctrl", StringComparison.OrdinalIgnoreCase) &&
            !p.Equals("Shift", StringComparison.OrdinalIgnoreCase) &&
            !p.Equals("Alt", StringComparison.OrdinalIgnoreCase));

        if (string.IsNullOrWhiteSpace(keyToken) || keyToken.Length != 1) return;
        var ch = char.ToUpperInvariant(keyToken[0]);
        if (ch is >= 'A' and <= 'Z' or >= '0' and <= '9')
        {
            await SendComboAsync(ctrl, shift, alt, ch, cancellationToken);
        }
    }

    private static async Task SendComboAsync(bool ctrl, bool shift, bool alt, ushort keyVk, CancellationToken cancellationToken)
    {
        // Spaced modifier + hardware-scancode SendInput is far more reliable for Chromium/Electron apps than 0ms batches.
        if (ctrl) SendSingleKeyEvent(VkControl, keyUp: false);
        if (shift) SendSingleKeyEvent(VkShift, keyUp: false);
        if (alt) SendSingleKeyEvent(VkAlt, keyUp: false);
        if (ctrl || shift || alt) await Task.Delay(45, cancellationToken);

        SendSingleKeyEvent(keyVk, keyUp: false);
        await Task.Delay(35, cancellationToken);
        SendSingleKeyEvent(keyVk, keyUp: true);

        if (ctrl || shift || alt) await Task.Delay(45, cancellationToken);
        if (alt) SendSingleKeyEvent(VkAlt, keyUp: true);
        if (shift) SendSingleKeyEvent(VkShift, keyUp: true);
        if (ctrl) SendSingleKeyEvent(VkControl, keyUp: true);
    }

    private static async Task PressKeyAsync(ushort vk, CancellationToken cancellationToken)
    {
        SendSingleKeyEvent(vk, keyUp: false);
        await Task.Delay(40, cancellationToken);
        SendSingleKeyEvent(vk, keyUp: true);
    }

    private static void SendSingleKeyEvent(ushort vk, bool keyUp)
    {
        var scan = (ushort)MapVirtualKey(vk, MapVkToVsc);
        var arr = new[]
        {
            new Input
            {
                Type = InputKeyboard,
                Data = new InputUnion
                {
                    Ki = new KeyboardInput
                    {
                        WVk = vk,
                        WScan = scan,
                        DwFlags = keyUp ? KeyEventFKeyUp : 0u
                    }
                }
            }
        };
        _ = SendInput(1, arr, Marshal.SizeOf<Input>());
    }
}
