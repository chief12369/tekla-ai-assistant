# 架构说明（docs/ARCHITECTURE.md）

> 面向开发者：模块级设计、一次对话的完整时序、确认闸门状态机、配置字段、日志与故障处理。
> 给 AI 的速览与踩坑见仓库根目录 [AI_GUIDE.md](../AI_GUIDE.md)。

## 1. 组件与职责

| 组件 | 语言 / 运行时 | 职责 | 不负责 |
| --- | --- | --- | --- |
| `TeklaAI.exe` | C# 7.3 / WPF / .NET Framework 4.8 / x64 | 聊天 UI、Agent 循环、LLM 通信与故障转移、MCP 客户端、确认闸门、配置界面 | 任何 Tekla API 调用 |
| `TeklaMcp.Server.exe`（上游，MIT） | .NET（自包含发布包） | 暴露 MCP 工具（core/model/analytics/scripting…），内部调用 Tekla Open API，管理 C# 脚本编译校验与执行 | 与大模型通信 |
| `TeklaStructures.exe` | Trimble 商业软件 | 打开模型、提供 Open API、弹框确认 | — |
| 任意 OpenAI 兼容服务 | HTTPS | Chat Completions（SSE + tool_calls） | — |

三者通过两条通道通信：前端 ↔ 后端 = 子进程 stdio 上的换行分隔 JSON-RPC 2.0（MCP 2025-06-18）；前端 ↔ 模型 = HTTPS POST `/chat/completions`（`stream: true`）。

## 2. 一次对话的时序

```mermaid
sequenceDiagram
    participant U as 用户
    participant W as MainWindow
    participant L as LlmClient
    participant M as McpClient
    participant S as TeklaMcp.Server
    participant T as Tekla

    U->>W: 输入文字 / 点击快捷芯片
    W->>W: RunUserTurnAsync → _history += user
    loop round = 0 .. MaxToolRounds
        W->>L: StreamChatAsync(cfg, BuildApiMessages(), _toolDefs)
        L->>L: 依次尝试 cfg.UsableEndpoints（SSE）
        L-->>W: onText(delta) 流式刷新 TurnCard；累积 tool_calls[index]
        alt 无 tool_calls
            W->>W: card.FinishFinal(content)；_history += assistant；结束
        else 有 tool_calls
            W->>W: card.CollapseStreamAsReasoning()；_history += assistant(tool_calls)
            loop 每个 call
                alt 写操作 且 ConfirmWrites 且 有 apply
                    W->>M: CallAsync(tool, args{apply=false})
                    M->>S: tools/call
                    S->>T: 预览（不提交）
                    W->>U: 确认卡片（确认 / 取消）
                    U-->>W: 确认 → CallAsync(tool, args{apply=true})；取消 → {"cancelled":true}
                else 只读 或 ConfirmWrites=false
                    W->>M: CallAsync(tool, args)
                end
                M->>S: stdio JSON-RPC tools/call（_callLock 串行）
                S->>T: Open API
                S-->>M: result.content[].text
                M-->>W: McpToolResult
                W->>W: _history += tool(CapForModel(text, 12000))
            end
        end
    end
```

## 3. 模块细节

### 3.1 `App.xaml.cs`
- `Mutex("Global\\TeklaAI_Assistant_SingleInstance_v1")`：已存在实例 → `ShowWindow(9)+SetForegroundWindow` 把旧窗口提到前台 → `Shutdown(0)`。
- 解析 `--prompt <text>` 传给 `MainWindow`；`Loaded` 后延时 600 ms 自动 `RunUserTurnAsync`。
- `DispatcherUnhandledException` 弹框并写日志；`AppDomain.UnhandledException` 只写日志。

### 3.2 `MainWindow.xaml(.cs)`
- 窗口默认 488×min(848, 工作区高-48)，贴屏幕右侧（`WorkArea.Right - Width - 16`）；无边框、自绘标题栏（`Header_MouseLeftButtonDown` 拖动）。样式与资源在 `App.xaml`（颜色、输入框、按钮等），`MainWindow.xaml` 仅结构。
- 状态：

| 字段 | 含义 |
| --- | --- |
| `_config` | `AppConfig`（设置窗口保存后热更新并写盘） |
| `_llm` | 无状态 `LlmClient` |
| `_mcp` / `_mcpReady` / `_mcpLock` | 后端子进程与启动/重启互斥 |
| `_mcpTools` / `_toolDefs` | 原始 MCP 工具 / 清洗后的 OpenAI 工具定义 |
| `_history` | 完整对话（含 tool_calls 与 tool 结果），仅内存 |
| `_busy` / `_cts` / `_pendingConfirm` | 运行态、取消令牌、挂起的确认 |
| `_toolsUnsupported` | 触发过「模型不支持工具」后的降级标记 |
| `_healthTimer` | 5 s 定时器：`CheckHealthAsync` |

- 健康检查 `CheckHealthAsync`：调 `tekla_get_connection_info`（8 s 超时）。连续 2 次失败 → 重启 MCP；返回 `connected=false` → 置 `_mcpRestartPending=true`，状态「等待 Tekla 打开模型…」，等检测到 `connected=true` 后**重启一次 MCP**（重建与 Tekla 的传输）。因此「先开助手、后开 Tekla」也能自动接上。
- 状态灯 `SetStatus(Connected/Waiting/Error, text)`；`StatusPill` 点击可手动重连。
- 快捷芯片 `BuildChips`：预置几条常用指令，`UpdateChipAvailability` 根据是否连接/是否忙启用。
- 卡片件 `TurnCard`（内部类）：流式文本区 + 折叠「思考过程」+ `ToolCardUi` 列表 + `AskConfirmAsync` 确认按钮；`ToolState = Running/Ok/Error/WaitingConfirm/Cancelled`。

### 3.3 `Services/LlmClient.cs`
- 共享静态 `HttpClient`：`Timeout = Infinite`（超时由代码控制），`AutomaticDecompression = GZip|Deflate`，使用系统默认代理，启用 TLS1.0/1.1/1.2（老网关兼容）。
- `SerializeMessages`：assistant 带 `tool_calls`（`type=function`，`arguments` 为字符串）；tool 带 `tool_call_id`；system/user 仅 content。
- `BuildRequest`：`stream=true`、`temperature`、`tools`（描述截 1600 字符）、`tool_choice=auto`；`TestAsync` 时 `stream=false, max_tokens=32`。
- SSE 解析：忽略空行/注释/`event:`；`data:[DONE]` 结束；`choices[0].delta`（或 `message`）取 `content`、`reasoning_content`/`reasoning`、`tool_calls`（按 `index` 累积 `id/name/arguments`；`name` 也可能分片，故用 `+=`）。
- 失败原因中文化：`Friendly(status, body)` → 400/401/402/403/404/408/413/429/5xx 各一句 + 服务端错误片段（`ExtractErrorSnippet`）。
- `TestAsync`：设置页「测试连接」使用，返回 `Ok/ElapsedMs/Message`。

### 3.4 `Services/McpClient.cs`
- `StartAsync(toolsetsEnv, readOnly)`：写环境变量 → 起进程 → 两个后台线程（stdout 行→JSON 解析→按 id 完成 pending TCS；stderr 行→`Logger.Mcp` 并缓存最后 25 行 `_errTail`）→ `initialize`（30 s）→ `notifications/initialized` → `tools/list` 分页。
- `SendRequestAsync`：`id` 自增、pending 字典、`Task.WhenAny(tcs, Task.Delay(timeout, ct))`；超时返回 null 并记日志。
- `Stop()`：关 stdin → 等 400 ms → Kill → Dispose → 让所有挂起请求返回 null。
- 注意：`WriteLine` 锁 `_writeLock` 写 UTF-8 + `\n`；`StandardOutputEncoding = UTF8` 必须在 `ProcessStartInfo` 上设。

### 3.5 `Services/ToolGate.cs` / `ToolFormatter.cs`
- `IsMutating`：正则匹配工具名前缀（`create|delete|modify|set_|save|update|issue|unissue|straighten|swap_handles|fix_column_handles|copy_|merge_|split_|place_|open_model|export_drawings_pdf`）；`tekla_run_csharp` 看 `allowMutations`。
- `SanitizeSchema`：递归清洗 MCP 的 JSON Schema（见 AI_GUIDE 4.2）。
- `Labels`：约 60 个工具的中文显示名；未登记的 `tekla_xxx` 去前缀并把 `_` 换空格。
- `BriefResult`：识别 `connected/modelName`、`outcome/applied/createdCount/modifiedCount/deletedCount`、`totalObjects/totalWeightKg`、`success/compiled/executed`、`[数组]` → 「共 N 条」；否则取首行截 110 字符。
- `BuildPreview`：优先解析预览 JSON（`operation/outcome/plannedCount/matchedCount/preview[]/message`），`tekla_run_csharp` 特判显示代码与「允许修改模型：是/否」，无预览结果时回退为参数 JSON（去掉 `apply/expectedModelPath`）。
- `CapForModel`：首 72% + `\n...[结果过长已截断，共 N 字符]...\n` + 尾。

### 3.6 `Services/Config.cs`
- `AppConfig`：`Endpoints`、`Temperature(0.2)`、`MaxToolRounds(12)`、`Toolsets("model,analytics,scripting")`、`ConfirmWrites(true)`、`ReadOnly(false)`、`SystemPromptExtra("")`；只读派生属性 `UsableEndpoints/HasApiKey/Model/Primary/EndpointsSummary/EnabledToolsets/ToolsetsEnv`（`[JsonIgnore]` 不写盘）。
- `Normalize`：`MaxToolRounds` 不在 1..40 → 12；`Temperature` 不在 0..2 → 0.2；空 `Toolsets` → 默认；端点字段去空白。
- `ConfigStore.Load` 兼容旧版单接口配置（无 `Endpoints` 但有 `BaseUrl`）：迁移成列表并把内置接口补为后备；`Save` 用无 BOM UTF-8 缩进写盘。
- `Presets.All`：OPC 网关 / DeepSeek / 阿里云百炼 / OpenAI / 通义千问 / 硅基流动 / 智谱 GLM / 本地 Ollama / 自定义。设置窗口里按 Base URL 匹配预设（`FindByUrl`）。

### 3.7 `SettingsWindow`
多接口列表（`EndpointList`：上移/下移/添加/删除/启用勾选）与详情编辑（名称、Base URL、预设下拉 `PresetBox` + 说明、API Key `EpKeyBox`、模型 `EpModelBox` 可编辑下拉）、「测试当前接口 / 全部测试」按钮（调 `LlmClient.TestAsync`，结果写 `TestResultText`）、工具集复选框（model/analytics/scripting/drawings/files/visual）、只读模式 `ReadOnlyCheck`、确认开关 `ConfirmCheck`、温度 `TempBox`、最大轮数 `RoundsBox`、附加提示词 `PromptBox`。保存即 `ConfigStore.Save` 并回主窗口热更新（工具集/只读变更会重启 MCP 后端）。

## 4. `config.json` 字段

| 字段 | 类型 | 默认 | 说明 |
| --- | --- | --- | --- |
| `Endpoints` | array | 4 个示例接口（Key 为空） | 顺序即故障转移顺序 |
| `Endpoints[].Name` | string | — | 显示名 |
| `Endpoints[].BaseUrl` | string | — | 以 `/v1` 或完整 `/chat/completions` 结尾；空则兜底 OPC 网关 |
| `Endpoints[].ApiKey` | string | `""` | `Bearer` 认证；本地地址可空 |
| `Endpoints[].Model` | string | — | 传给 `model` 字段 |
| `Endpoints[].Enabled` | bool | `true` | 是否参与调用与切换 |
| `Temperature` | number | 0.2 | 0..2 |
| `MaxToolRounds` | int | 12 | Agent 工具轮上限，1..40 |
| `Toolsets` | string | `model,analytics,scripting` | 逗号分隔；`core` 由程序自动补 |
| `ConfirmWrites` | bool | `true` | 写操作是否要用户确认 |
| `ReadOnly` | bool | `false` | 禁止修改类工具（MCP 层也会收到 `TEKLA_MCP_READ_ONLY=1`） |
| `SystemPromptExtra` | string | `""` | 追加到系统提示词末尾 |

## 5. 错误处理与降级矩阵

| 场景 | 行为 |
| --- | --- |
| 无可用接口 / 无模型 | 提示卡引导去设置 |
| 单端点可重试错误（网络、401/402/403/404/408/429/5xx、流内 error）且尚未输出文字 | 切下一个端点，成功时显示一次 `⚠ 已自动切换到…` |
| 所有端点失败 | 卡片红色错误：「AI 接口全部调用失败：A 失败：…；B 失败：…」 |
| 模型不支持工具（400 且提到 tool/function） | 降级纯对话并重试 |
| 工具参数非法 JSON | 返回结构化错误让模型修正，不执行 |
| 工具名不在当前工具集 | 返回 `{"error":"unknown_tool"}` |
| MCP 进程退出 | 下次调用前 `EnsureMcpAsync`；调用后检测 `!IsRunning` → `RestartMcpAsync`；健康检查兜底 |
| 缺少 `mcp\TeklaMcp.Server.exe` | 状态灯「缺少 mcp 组件」，仍可纯对话 |
| Tekla 未打开 / 未打开模型 | 健康检查显示「等待 Tekla 打开模型…」，连接后自动重启 MCP 传输 |
| 用户点取消 / 停止 | 当前请求取消，后续 tool_call 返回 `cancelled`，界面显示「— 已停止 —」 |

## 6. 日志

| 文件 | 内容 |
| --- | --- |
| `data\app.log` | 启动信息与 base dir、配置迁移、MCP start/ready/timeout、每次工具调用名与参数摘要（截 220 字）、failover note、LLM 轮异常、非法参数原文（截 600 字） |
| `data\mcp.log` | 后端 stderr 逐行（含 Tekla/MCP 内部错误） |

日志目录：优先 `<exe目录>\data`（启动时做一次写测试），失败退回 `%LocalAppData%\TeklaAI\data`（U 盘只读/权限不足场景）。

## 7. 便携包目录约定

```
TeklaAI-Portable\
├─ TeklaAI.exe / Newtonsoft.Json.dll / TeklaAI.exe.config
├─ config.json
├─ mcp\TeklaMcp.Server.exe (+依赖 DLL、运行库)
├─ redist\ndp48-x86-x64-allos-enu.exe
├─ 启动 Tekla AI 助手.bat / 安装.NET Framework 4.8.bat / 检测环境.bat
├─ 使用说明.html
└─ data\        （首次运行生成）
```

bat 均为 GBK（`chcp 936`），由 `tools/bat_src/*.txt` + `tools/make_bats.py` 生成；`启动 Tekla AI 助手.bat` 逻辑：检查 `.NET 4.8`（读注册表 Release ≥ 528040，否则自动运行 redist 安装包）→ 检查 `mcp\TeklaMcp.Server.exe` → 提示 Tekla 是否在运行 → `start "" TeklaAI.exe`。
