# 更新日志 (Changelog)

## v1.4.0 (2026-12-16)
### 新增与优化
- **桌面软件 Agent 自动化粘贴与会话创建全面重构（UI Automation）**：
  - 新增默认「自动」新会话模式：优先通过 Windows UI Automation 查找并点击目标软件的「New Conversation / New Chat / 新建对话 / 新对话」按钮（排除新建文件/窗口/终端）；对 Antigravity / Cursor / Trae 等 IDE 类软件自动回退 `Ctrl+Shift+L`，彻底解决误发 `Ctrl+N` 新建空白代码文件的问题。
  - 粘贴前自动通过 UIA 定位并真实鼠标点击聊天输入框（排除 Monaco 代码编辑器/搜索栏/终端），确保光标落在真实对话输入框内。
  - 升级为带硬件扫描码（`MapVirtualKey`）和真实按键间隔的 `SendInput`，并采用带 12 次重试的原生 Win32 剪贴板写入。
  - 步骤 3（代码编程）与步骤 4（测试修复）在完整任务书较长时自动下发精简直达指令（附带方案文档与任务书路径），避免超大文本粘贴阻塞 Electron 富文本输入框。
- **全面延长超时配置并支持「不限时 (`0`)」**：
  - 单步 Agent 默认超时由 10 分钟提升至 **120 分钟（7200 秒）**，上限提升至 **24 小时（86400 秒）**，设为 `0` 即不限时等待。
  - 界面顶部新增一键统一超时预设（`60分钟` / `120分钟` / `4小时` / `不限时`），各步骤高级设置与全局 API 设置窗口均可直接调整超时。
  - 桌面软件冷启动窗口检测等待由 15 秒延长至 45 秒；内置 Agent 工具沙箱最大轮次提升至 60 轮，命令执行超时提升至 600 秒。
- **新增独立的「联网搜索前沿架构」开关 (`SearchFrontierArchitecture`)**：
  - 在步骤 1 卡片中可独立开关是否联网搜索前沿架构资料：打开时要求分析 Agent 联网检索最新方案并开放 `web_search`；关闭时在 Prompt 中明确禁止搜索、导出 `AGENTFLOW_SEARCH_FRONTIER_ARCH=0`，并在内置工具沙箱与工具列表中硬禁用 `web_search`。
- **全主流 Agent 统一适配注册表 (`AgentAdapterRegistry`)**：
  - 支持 16+ 主流 CLI Agent（Claude / Codex / Gemini / Agy / OpenCode / Aider / Qwen / Kimi / Cursor Agent / Kiro CLI / Copilot / Goose / Amp / iFlow / Droid / Auggie），修复 Windows 下 npm 无后缀 Unix shim 导致的启动崩溃，并将可见新会话控制台升级为实时流式日志输出。
  - 支持 25+ 桌面 AI / IDE 软件及 `.lnk` 快捷方式自动解析，按软件差异化匹配新会话快捷键（Antigravity `Ctrl+Shift+L`、Trae `Ctrl+U`、Cursor/Windsurf `Ctrl+L`、VS Code `Ctrl+Shift+I`、ChatGPT `Ctrl+Shift+O`、Cherry Studio/豆包/元宝/WorkBuddy/DeepSeek `Ctrl+N`），并扩展 UIA 对 `contenteditable` 富文本输入框的识别。
  - 内置 API 模式新增推理模型（`o1`/`o3`/`o4-mini`/`deepseek-reasoner`）参数自动降级，并在全局 API 设置窗口内置 11 个主流国内外大模型厂商一键预设。
- **自动化测试与开源发布工程化**：
  - 端到端自动化测试扩充至 **17 项全部通过**。
  - 新增 GitHub Actions CI 测试工作流、Tag 自动构建发布 Release 工作流、MIT 协议与完整脱敏示例配置。

## v1.3.0
- 桌面图形软件 Agent 协同工作台升级，支持 WorkBuddy / Antigravity / DeepSeek Harness 等桌面 `.exe` 自动识别、方案文档非标准文件名自动归档、剪贴板一键保存方案与重新自动粘贴重试。

## v1.0.0 ~ v1.2.0
- 实现四阶段全自动项目流水线、前沿架构优先策略、双模式 CLI / 内置多轮 Tool-Calling Agent 引擎、全局与单步新会话权限控制以及全流程文件存放与无 Bug 交付。
