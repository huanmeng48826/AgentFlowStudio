# AgentFlow Studio v1.4.0

免安装绿色便携版 Windows 桌面多 Agent 研发流水线软件（.NET 9 / WPF，Windows x64 自包含单文件）。

## 下载说明

| 文件 | 大小 | 说明 |
| :--- | :--- | :--- |
| `AgentFlowStudio-v1.4.0-win-x64-portable.zip` | 54.69 MB | **推荐下载**：解压即用，含便携版 `AgentFlowStudio.exe`、使用文档、协议及脱敏示例配置 |
| `AgentFlowStudio-v1.4.0-win-x64.exe` | 60.02 MB | 单文件直下版（内置 .NET 9 运行时，双击直接运行） |
| `SHA256SUMS.txt` | - | 发布资产 SHA-256 完整性校验文件 |

## 核心亮点

- **全主流 Agent 统一适配（30+ 常用 Agent 开箱即用）**：
  - **16+ CLI Agent**：Claude Code / Codex / Gemini / Agy / OpenCode / Aider / Qwen / Kimi / Cursor Agent / Kiro CLI / Copilot / Goose / Amp / iFlow / Droid / Auggie + 任意自定义脚本；修复 Windows npm 无后缀 Unix shim 崩溃并支持实时流式日志。
  - **25+ 桌面软件 Agent 与 .lnk 快捷方式**：Antigravity / Cursor / Trae / Windsurf / Kiro / Qoder / CodeBuddy / VS Code / JetBrains / WorkBuddy / DeepSeek Harness / Claude Desktop / ChatGPT / Cherry Studio / Chatbox / LM Studio / 豆包 / 元宝 / Kimi 等；支持 .lnk 自动解析、分软件精准快捷键与 UIA contenteditable 聊天框定位点击。
  - **15+ 国内外大模型 API 厂商 + 推理模型自动降级**：内置 OpenAI / DeepSeek / Claude / Gemini / 通义千问 / Kimi / 智谱 GLM / 硅基流动 / OpenRouter / Ollama / LM Studio 预设，自动兼容 o1/o3/o4-mini/deepseek-reasoner。
- **独立「前沿架构」与「联网搜索前沿架构」双开关**：打开时强制联网检索最新方案；关闭时禁止搜索并硬禁用内置 `web_search` 工具。
- **超长与不限时超时控制**：单步默认 120 分钟（7200 秒），最高支持 24 小时或 `0`（不限时等待）。

## SHA-256 校验值

```text
69cf7d3a25d1e0fb4536e9accd42a0bd7b47d68e63d7c187226bdb2b6508879d  AgentFlowStudio-v1.4.0-win-x64.exe
93d0fa47a774e9b94efad0186a036a48f2d536801974a3e814cd2842c3ce10bf  AgentFlowStudio-v1.4.0-win-x64-portable.zip
```