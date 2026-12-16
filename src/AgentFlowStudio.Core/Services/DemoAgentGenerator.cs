using System.Text;

namespace AgentFlowStudio.Core.Services;

public sealed record DemoAgentBundle(
    string RootFolder,
    string AnalystScriptPath,
    string CoderScriptPath,
    string TesterScriptPath,
    string AnalystJsonPath,
    string CoderJsonPath,
    string TesterJsonPath);

public static class DemoAgentGenerator
{
    public static DemoAgentBundle EnsureTemplatesExist(string baseDirectory)
    {
        var root = Path.Combine(baseDirectory, "AgentTemplates");
        var cliDir = Path.Combine(root, "cli_demo");
        var cfgDir = Path.Combine(root, "api_configs");
        Directory.CreateDirectory(cliDir);
        Directory.CreateDirectory(cfgDir);

        var analystPs1 = Path.Combine(cliDir, "demo_analyst_agent.ps1");
        var coderPs1 = Path.Combine(cliDir, "demo_coder_agent.ps1");
        var testerPs1 = Path.Combine(cliDir, "demo_tester_agent.ps1");

        var analystJson = Path.Combine(cfgDir, "analyst_agent.json");
        var coderJson = Path.Combine(cfgDir, "coder_agent.json");
        var testerJson = Path.Combine(cfgDir, "tester_agent.json");
        var readmePath = Path.Combine(root, "README.txt");

        var utf8Bom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        File.WriteAllText(analystPs1, AnalystDemoScript, utf8Bom);
        File.WriteAllText(coderPs1, CoderDemoScript, utf8Bom);
        File.WriteAllText(testerPs1, TesterDemoScript, utf8Bom);

        if (!File.Exists(analystJson))
        {
            File.WriteAllText(analystJson, AnalystConfigTemplate, utf8NoBom);
        }

        if (!File.Exists(coderJson))
        {
            File.WriteAllText(coderJson, CoderConfigTemplate, utf8NoBom);
        }

        if (!File.Exists(testerJson))
        {
            File.WriteAllText(testerJson, TesterConfigTemplate, utf8NoBom);
        }

        File.WriteAllText(readmePath, TemplatesReadme, utf8NoBom);

        return new DemoAgentBundle(root, analystPs1, coderPs1, testerPs1, analystJson, coderJson, testerJson);
    }

    private const string AnalystDemoScript = """
        [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
        $project = $env:AGENTFLOW_PROJECT_NAME
        $workspace = $env:AGENTFLOW_WORKSPACE
        $specFile = $env:AGENTFLOW_SPEC_FILE
        $sessionId = $env:AGENTFLOW_SESSION_ID
        $permPreset = $env:AGENTFLOW_PERMISSION_PRESET
        $allowNet = $env:AGENTFLOW_PERM_NETWORK
        $searchFrontier = $env:AGENTFLOW_SEARCH_FRONTIER_ARCH
        $reqFile = Join-Path $workspace "requirement.md"
        $reqText = if (Test-Path $reqFile) { Get-Content $reqFile -Raw -Encoding UTF8 } else { "未提供详细需求" }

        Write-Output "[需求分析 Agent | 新会话 $sessionId] 权限档位: $permPreset (联网调研=$allowNet, 搜索前沿架构=$searchFrontier)"
        if ($searchFrontier -eq "0") {
            Write-Output "[需求分析 Agent] 已关闭联网搜索前沿架构，直接基于现有知识编写方案..."
        } else {
            Write-Output "[需求分析 Agent] 正在联网搜索与对比业界前沿架构方案..."
        }
        Start-Sleep -Milliseconds 350

        $spec = @"
        # 项目需求分析与前沿架构技术方案：$project

        > 生成会话 ID：`$sessionId` | 生效权限：`$permPreset`

        ## 1. 用户需求概述
        $reqText

        ## 2. 前沿架构调研与多方案对比
        为确保项目具备现代可维护性、零依赖高移植性与未来扩展空间，已优先调研并对比以下前沿架构方案：

        | 候选架构方案 | 核心特点 | 适用性与权衡 |
        | :--- | :--- | :--- |
        | **方案 A（采用）：Local-First 模块化领域核心 + 响应式信号状态架构** | 核心领域引擎与 UI 解耦、纯函数可单测、零运行时负担、开箱即跑 | 最契合轻量级高可靠交付与快速演进 |
        | 方案 B：微前端 + 后端 BFF 分层架构 | 多团队独立部署、网关聚合 | 适合大型分布式系统，本项目引入运维复杂度过高 |
        | 方案 C：Serverless Edge + WASM 计算内核 | 边缘低延迟、近原生算力 | 需绑定云平台构建链，本地离线场景受限 |

        **最终前沿架构选型**：采用 **方案 A（Local-First 领域驱动分层 + 声明式响应式前端架构）**，将纯业务逻辑封装在独立模块中，保障 100% 单元测试可验证。

        ## 3. 项目目录结构
        - `index.html`：现代简洁界面入口
        - `styles.css`：深色现代设计令牌样式
        - `src/app.js`：独立领域计算核心与响应式交互控制
        - `README.md`：项目说明与运行方式

        ## 4. 验收标准
        1. 核心领域函数满足加减乘除与边界条件校验
        2. 自动化测试全部通过，Bug 数量为 0
        "@

        $specDir = Split-Path -Parent $specFile
        if (-not (Test-Path $specDir)) { New-Item -ItemType Directory -Path $specDir -Force | Out-Null }
        [System.IO.File]::WriteAllText($specFile, $spec, (New-Object System.Text.UTF8Encoding($false)))

        Write-Output "[需求分析 Agent] 已完成前沿架构调研与方案文档输出：$specFile"
        """;

    private const string CoderDemoScript = """
        [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
        $project = $env:AGENTFLOW_PROJECT_NAME
        $workspace = $env:AGENTFLOW_WORKSPACE
        $sessionId = $env:AGENTFLOW_SESSION_ID
        $permPreset = $env:AGENTFLOW_PERMISSION_PRESET
        $allowWrite = $env:AGENTFLOW_PERM_FILE_WRITE

        Write-Output "[代码编程 Agent | 新会话 $sessionId] 权限档位: $permPreset (写文件=$allowWrite)"
        if ($allowWrite -eq "0") {
            Write-Output "[权限拦截] 当前会话禁止写入文件，无法生成代码。"
            exit 1
        }

        Write-Output "[代码编程 Agent] 正在读取 docs/PROJECT_SPEC.md 并按前沿架构编写源码..."
        Start-Sleep -Milliseconds 400

        $srcDir = Join-Path $workspace "src"
        New-Item -ItemType Directory -Path $srcDir -Force | Out-Null

        $utf8 = New-Object System.Text.UTF8Encoding($false)

        $html = @"
        <!DOCTYPE html>
        <html lang="zh-CN">
        <head>
          <meta charset="UTF-8" />
          <meta name="viewport" content="width=device-width, initial-scale=1.0" />
          <title>$project</title>
          <link rel="stylesheet" href="styles.css" />
        </head>
        <body>
          <main class="card">
            <h1>$project</h1>
            <p class="subtitle">基于前沿 Local-First 分层架构 · 由 AgentFlow Studio 全自动落地</p>
            <div class="row">
              <input id="a" type="number" value="12" />
              <select id="op">
                <option value="+">+</option>
                <option value="-">-</option>
                <option value="*">*</option>
                <option value="/">/</option>
              </select>
              <input id="b" type="number" value="8" />
              <button id="calcBtn">计算</button>
            </div>
            <div id="result" class="result">结果：20</div>
          </main>
          <script src="src/app.js"></script>
        </body>
        </html>
        "@

        $css = @"
        body { font-family: "Microsoft YaHei UI", sans-serif; background: #0f172a; color: #e2e8f0; display: flex; justify-content: center; align-items: center; min-height: 100vh; margin: 0; }
        .card { background: #1e293b; border: 1px solid #334155; border-radius: 14px; padding: 28px; width: 420px; box-shadow: 0 20px 40px rgba(0,0,0,.35); }
        h1 { margin: 0 0 8px; font-size: 22px; }
        .subtitle { color: #94a3b8; font-size: 13px; margin-bottom: 20px; }
        .row { display: flex; gap: 8px; }
        input, select, button { padding: 10px; border-radius: 8px; border: 1px solid #475569; background: #0f172a; color: #f8fafc; font-size: 14px; }
        button { background: #6366f1; border: none; cursor: pointer; font-weight: 600; }
        .result { margin-top: 18px; padding: 12px; border-radius: 8px; background: #0f172a; font-size: 16px; }
        "@

        # Intentional demo bug in Round 1 so Testing Agent catches and fixes it
        $js = @"
        function calculate(a, b, op) {
          switch (op) {
            case '+': return a + b;
            case '-': return a - b;
            case '*': return a + b; // DEMO_BUG: should be a * b
            case '/':
              if (b === 0) throw new Error('Division by zero');
              return a / b;
            default:
              throw new Error('Unsupported operator');
          }
        }

        if (typeof document !== 'undefined') {
          const btn = document.getElementById('calcBtn');
          if (btn) {
            btn.addEventListener('click', () => {
              const a = Number(document.getElementById('a').value);
              const b = Number(document.getElementById('b').value);
              const op = document.getElementById('op').value;
              try {
                document.getElementById('result').textContent = '结果：' + calculate(a, b, op);
              } catch (err) {
                document.getElementById('result').textContent = '错误：' + err.message;
              }
            });
          }
        }
        "@

        $readme = @"
        # $project

        本项目由 **AgentFlow Studio** 全自动多 Agent 流水线落地生成，包含前沿架构方案文档、各 Agent 会话与权限记录、完整代码及自动化验证测试。
        直接双击 `index.html` 即可在浏览器中预览。
        "@

        [System.IO.File]::WriteAllText((Join-Path $workspace "index.html"), $html, $utf8)
        [System.IO.File]::WriteAllText((Join-Path $workspace "styles.css"), $css, $utf8)
        [System.IO.File]::WriteAllText((Join-Path $srcDir "app.js"), $js, $utf8)
        [System.IO.File]::WriteAllText((Join-Path $workspace "README.md"), $readme, $utf8)

        Write-Output "[代码编程 Agent] 已生成 index.html, styles.css, src/app.js, README.md"
        """;

    private const string TesterDemoScript = """
        [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
        $workspace = $env:AGENTFLOW_WORKSPACE
        $round = $env:AGENTFLOW_ROUND
        $sessionId = $env:AGENTFLOW_SESSION_ID
        $permPreset = $env:AGENTFLOW_PERMISSION_PRESET
        $appJsPath = Join-Path $workspace "src\app.js"

        Write-Output "[测试与修复 Agent | 新会话 $sessionId] 第 $round 轮验证 | 权限档位: $permPreset"
        Start-Sleep -Milliseconds 350

        if (-not (Test-Path $appJsPath)) {
          Write-Output "[测试失败] 找不到核心文件 src/app.js"
          Write-Output "<<<VERDICT:FAIL>>>"
          exit 1
        }

        $code = [System.IO.File]::ReadAllText($appJsPath)
        $hasBug = $code -match "case '\*':\s*return a \+ b;"

        if ($hasBug) {
          Write-Output "[发现 Bug #1] src/app.js 中乘法分支 '*' 错误使用了加法 (a + b)"
          if ($env:AGENTFLOW_PERM_FILE_WRITE -eq "0") {
            Write-Output "[权限拦截] 当前会话禁止写文件，无法自动修复 Bug。"
            Write-Output "<<<VERDICT:FAIL>>>"
            exit 1
          }
          Write-Output "[自动修复] 正在将乘法分支修正为 return a * b..."
          $fixed = $code -replace "case '\*':\s*return a \+ b;.*", "case '*': return a * b;"
          [System.IO.File]::WriteAllText($appJsPath, $fixed, (New-Object System.Text.UTF8Encoding($false)))
          Write-Output "[修复完成] 已更新 src/app.js，等待下一轮新会话复测确认。"
          Write-Output "<<<VERDICT:FIXED_RETEST>>>"
          exit 0
        }

        $hasCorrectMultiply = $code -match "case '\*':\s*return a \* b;"
        $hasZeroGuard = $code -match "b === 0"
        if ($hasCorrectMultiply -and $hasZeroGuard) {
          Write-Output "[测试通过] 用例 1/4: 加法校验 PASS"
          Write-Output "[测试通过] 用例 2/4: 减法校验 PASS"
          Write-Output "[测试通过] 用例 3/4: 乘法校验 PASS (Bug #1 已验证修复)"
          Write-Output "[测试通过] 用例 4/4: 除零保护校验 PASS"
          Write-Output "[验收结论] 所有测试全部通过，当前无 Bug，允许提交至目标交付目录。"
          Write-Output "<<<VERDICT:PASS>>>"
          exit 0
        }

        Write-Output "[测试失败] 核心逻辑未满足验收标准。"
        Write-Output "<<<VERDICT:FAIL>>>"
        exit 1
        """;

    private const string AnalystConfigTemplate = """
        {
          "name": "前沿架构需求分析 Agent",
          "provider": "openai",
          "baseUrl": "https://api.openai.com/v1",
          "apiKey": "${OPENAI_API_KEY}",
          "model": "gpt-4o",
          "temperature": 0.2,
          "systemPrompt": "你是一名拥有国际视野的首席软件架构师。分析需求并编写技术方案时，必须优先调研、对比并选型业界最新前沿且可稳定落地的现代架构方案，在文档中给出多套前沿架构对比与选型理由，以及完整的目录结构、模块设计与验收标准。"
        }
        """;

    private const string CoderConfigTemplate = """
        {
          "name": "代码编程 Agent",
          "provider": "openai",
          "baseUrl": "https://api.openai.com/v1",
          "apiKey": "${OPENAI_API_KEY}",
          "model": "gpt-4o",
          "temperature": 0.1,
          "systemPrompt": "你是一名资深全栈工程师。请严格依据项目前沿架构文档编写高质量、可运行的完整代码，并使用 <<<FILE:相对路径>>> 与 <<<END_FILE>>> 包裹每一个要生成的文件。"
        }
        """;

    private const string TesterConfigTemplate = """
        {
          "name": "测试与 Bug 修复 Agent",
          "provider": "openai",
          "baseUrl": "https://api.openai.com/v1",
          "apiKey": "${OPENAI_API_KEY}",
          "model": "gpt-4o",
          "temperature": 0.1,
          "systemPrompt": "你是一名严谨的 QA 与调试专家。检查项目源码与测试输出：若发现 Bug，请用 <<<FILE:相对路径>>> ... <<<END_FILE>>> 输出修复后的完整文件并在末尾标记 <<<VERDICT:FIXED_RETEST>>>；若全部无 Bug 且测试通过，请在末尾标记 <<<VERDICT:PASS>>>。"
        }
        """;

    private const string TemplatesReadme = """
        AgentFlow Studio 示例 Agent 模板说明
        ====================================

        本目录包含两类可直接按路径指定的 Agent 示例：

        1. cli_demo/ （本地脚本 Agent，无需 API Key，开箱演练新会话 + 前沿架构 + 自动修复）
           - demo_analyst_agent.ps1 : 前沿架构需求分析与方案编写 Agent
           - demo_coder_agent.ps1   : 代码编程 Agent（尊重会话写文件权限，首轮含 1 个演示 Bug）
           - demo_tester_agent.ps1  : 测试与 Bug 修复 Agent（第 1 轮检出并修复，第 2 轮新会话复测通过）

        2. api_configs/ （配置文件型 Agent，支持 OpenAI 兼容 / Anthropic / Gemini API）
           - analyst_agent.json
           - coder_agent.json
           - tester_agent.json

        3. 每次流水线启动时，AgentFlow Studio 会自动为各步骤创建全新独立会话（唯一 Session ID），
           自动弹出独立会话窗口，并将软件中设置的新会话权限实时同步/注入给对应 Agent。
        """;
}
