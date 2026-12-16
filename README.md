# AgentFlow Studio

[![.NET 9](https://img.shields.io/badge/.NET-9.0-512BD4?logo=dotnet)](https://dotnet.microsoft.com/)
[![Platform](https://img.shields.io/badge/Platform-Windows%20x64-0078D6?logo=windows)](https://github.com/)
[![License: MIT](https://img.shields.io/badge/License-MIT-10B981.svg)](LICENSE)
[![Version](https://img.shields.io/badge/Release-v1.4.0-6366F1.svg)](#下载与快速开始)

**AgentFlow Studio** 是一款免安装绿色便携的 Windows 桌面软件（WPF / .NET 9），将软件工程研发拆分为清晰的四阶段自动化流水线：**手动输入需求 → 前沿架构分析与方案编写 → 代码编程 → 测试与 Bug 循环修复 → 0 Bug 交付归档**。

每个自动化步骤均支持**按路径自由指定不同的 Agent**（支持桌面 AI 软件、本地 CLI / 脚本以及内置多轮 Tool-Calling 配置文件模式混搭），提供独立新会话创建、可视化权限管控、超长/不限时超时调节以及全生命周期目录归档。

---

## 核心特性

### 1. 四阶段流水线与前沿架构优先策略
- **步骤 1 · 手动输入项目需求**：填写项目名称、详细需求描述、最大测试修复轮次与可选外部测试命令。支持独立开关 **「优先采用业界前沿架构」** 与 **「联网搜索前沿架构资料」**（打开时强制联网检索最新方案；关闭时禁止搜索，直接基于现有知识设计并自动禁用内置 `web_search` 工具），可选填写关注方向（如 `AI Native` / `Local-First` / `微内核` / `ECS`）。
- **步骤 2 · 需求分析与方案编写**：自动生成并归档 `docs/PROJECT_SPEC.md`（支持自动发现桌面 Agent 保存的非标准 `.md/.txt` 文件名，也支持从剪贴板一键保存并推进）。
- **步骤 3 · 代码编程**：按方案文档在指定项目目录内完整编写源代码与测试文件。
- **步骤 4 · 测试与 Bug 修复循环**：结合外部测试命令与测试 Agent 进行多轮定位修复，**仅当全部测试通过确认无 Bug 时才执行最终交付**，阻止带 Bug 代码进入目标目录。

### 2. 三种 Agent 调用模式自由混搭（按路径指定）
| 模式 | 支持目标 | 核心能力 |
| :--- | :--- | :--- |
| **桌面软件 Agent** | `Antigravity` / `WorkBuddy` / `DeepSeek Harness` / `Cursor` / `Trae` / `Windsurf` / `Kiro` / `Qoder` / `CodeBuddy` / `VS Code` / `JetBrains` / `Claude Desktop` / `ChatGPT` / `Cherry Studio` / `Chatbox` / `LM Studio` / `豆包` / `元宝` / `Kimi` 等任意 `.exe` 与 `.lnk` 快捷方式 | 自动解析 `.lnk` 快捷方式目标、按软件差异化匹配新会话快捷键与 UIA 按钮、支持 `contenteditable` 富文本输入框定位与真实点击、硬件扫描码分步 `SendInput` 粘贴发送 |
| **本地命令行 CLI / 脚本** | `claude` / `codex` / `gemini` / `agy` / `opencode` / `aider` / `qwen` / `kimi` / `cursor-agent` / `kiro-cli` / `copilot` / `goose` / `amp` / `iflow` / `droid` / `auggie` 及 `.ps1`/`.py`/`.bat`/`.cmd`/`.js`/`.exe` | 自动适配 16+ 主流 CLI 参数与权限映射、自动跳过 Windows npm 无后缀 Unix shim 防崩溃、实时流式输出独立新会话控制台窗口 |
| **配置文件 / 内置真 Agent** | `.json` / `.md` / `.txt`（内置 OpenAI / DeepSeek / Claude / Gemini / 通义千问 / Kimi / 智谱 GLM / 硅基流动 / OpenRouter / Ollama / LM Studio 等 15+ 厂商适配） | 内置最高 60 轮多轮 Tool-Calling 工具沙箱、自动兼容推理模型（`o1`/`o3`/`o4-mini`/`deepseek-reasoner`）参数降级，严格按权限与前沿搜索开关实时拦截 |

### 3. 灵活超时控制与可视化权限管理
- **超时时间充分适配长耗时 Agent**：单步默认超时 **120 分钟（7200 秒）**，上限支持 **24 小时（86400 秒）**，并支持设为 **`0`（不限时等待）**；界面顶部提供一键统一预设（`60分钟` / `120分钟` / `4小时` / `不限时`），各步骤亦可独立调节。
- **新会话权限管控**：提供 `只读规划` / `工作区读写` / `开发与测试` / `完全自主` 四档预设及 6 项细粒度开关（读文件、写文件、执行命令、联网调研、自动审批、限定项目目录），支持全局默认与单步独立覆写。

### 4. 全生命周期目录存放与无 Bug 最终提交
- **项目全流程存放目录**：从需求 `requirement.md`、方案 `docs/PROJECT_SPEC.md`、源代码到各轮新会话日志与权限清单（`agent_sessions/`）全程按路径落盘。
- **最终提交目标目录**：测试确认 0 Bug 后自动交付并生成 `DELIVERY_REPORT.md` 验收报告，支持与存放目录合一或独立输出。

---

## 下载与快速开始

### 方式一：直接下载便携版 `.exe`（推荐）
1. 前往本仓库右侧的 **[Releases](../../releases)** 页面，下载最新版：
   - `AgentFlowStudio-v1.4.0-win-x64-portable.zip`（解压后双击 `AgentFlowStudio.exe` 即可运行，内置 .NET 9 运行时，免安装）
   - 或直接下载单文件 `AgentFlowStudio-v1.4.0-win-x64.exe`
2. 在 **步骤 1** 填写项目名称与详细需求。
3. 为步骤 2 / 3 / 4 按路径选择各自的 Agent（或点击 **「⚡ 填入演示脚本」** 零配置一键体验全流程）。
4. 选择 **项目全流程存放目录** 与 **最终提交目录**，点击 **「▶ 启动全自动流水线（自动开新会话）」**。

> 参考脱敏示例模板请查看 [`examples/`](examples/) 目录。

### 方式二：从源码编译与打包

环境要求：Windows 10/11 x64 + [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0)

```powershell
# 1. 编译整个解决方案
dotnet build AgentFlowStudio.sln

# 2. 运行全部 14 项自动化测试
dotnet run --project tests/AgentFlowStudio.Tests/AgentFlowStudio.Tests.csproj

# 3. 打包自包含单文件便携版 .exe（输出至 release\AgentFlowStudio.exe）
.\build_exe.ps1

# （可选）打包依赖系统 .NET 9 运行时的轻量版 .exe
.\build_exe.ps1 -FrameworkDependent
```

---

## 目录结构

```text
AgentFlowStudio/
├── .github/workflows/          # GitHub Actions CI 自动测试 & Tag 自动发布 Releases
├── examples/                   # 脱敏示例配置与 Agent 配置文件模板
├── src/
│   ├── AgentFlowStudio.Core/   # 核心流水线编排、双/三模式执行器、权限与工具沙箱、交付服务
│   └── AgentFlowStudio.App/    # WPF 桌面端界面、ViewModel、UIA 桌面协同助手
├── tests/
│   └── AgentFlowStudio.Tests/  # 14 项端到端自动化测试
├── AgentFlowStudio.sln
├── build_exe.ps1               # 一键单文件便携 .exe 打包脚本
├── CHANGELOG.md
└── LICENSE
```

## 开源协议

本项目基于 [MIT License](LICENSE) 开源。
