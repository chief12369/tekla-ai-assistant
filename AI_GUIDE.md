# AI_GUIDE.md — 给 AI 的交接说明

> 这份文档写给**下一个接手本项目的 AI**（也适合人类开发者快速上手）。
> 目标：读完你能在 10 分钟内知道「这套东西怎么跑起来的、哪些约定不能破、哪些坑已经踩过、下一步可以改哪里」。
> 更偏人的介绍看 [README.md](README.md)；更深的模块细节看 [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)；Tekla 侧操作经验看 [docs/TEKLA_NOTES.md](docs/TEKLA_NOTES.md)；建模命令范式看 [docs/MODELING_COOKBOOK.md](docs/MODELING_COOKBOOK.md)。

---

## 0. 一句话与设计哲学

**把「LLM 的 function calling」和「Tekla Open API」用最少的胶水接起来，并且能塞进 U 盘换电脑跑。**

三条贯穿全项目的原则：

1. **不重复造轮子**：Tekla 侧 61 个工具全部来自上游 MIT 项目 `tempalg1n/tekla-mcp-server`（v0.9.1）；本项目只写「WPF 聊天前端 + 多模型故障转移 + 安全确认闸门 + 便携打包」。
2. **所有状态都在磁盘上的明文 JSON**：`config.json`（接口/开关）、`data\app.log`、`data\mcp.log`。没有数据库、没有注册表、没有安装程序。
3. **AI 可以大胆改代码，但不要动「协议层」**：`LlmClient` 的流式解析 / 故障转移、`McpClient` 的 stdio 帧、`ToolGate` 的写操作判定是踩坑换来的，改动前先看第 6 节。

---

## 1. 仓库地图（先看哪几个文件）

| 路径 | 行数 | 职责 | 关键点 |
| --- | --- | --- | --- |
| `src/TeklaAI/MainWindow.xaml.cs` | ~1250 | **核心**：聊天界面构建、Agent 主循环、确认闸门、工具卡片 UI | `RunAgentAsync`（478）、`ExecuteToolCallAsync`（597）、`BuildSystemPrompt`（431）、`BuildApiMessages`（417） |
| `src/TeklaAI/Services/LlmClient.cs` | ~555 | OpenAI 兼容 Chat Completions：SSE 流式解析、tool_calls 累积、**多端点故障转移**、`TestAsync` 连接测试 | `StreamChatAsync`（235，故障转移）→ `StreamChatSingleAsync`（341，单端点）；`NormalizeToolArguments`（298）修网关脏参数；`IsFailoverStatus`（103） |
| `src/TeklaAI/Services/McpClient.cs` | ~366 | MCP stdio 客户端：拉起 `TeklaMcp.Server.exe`，`initialize` → `tools/list`（分页）→ `tools/call`；读线程/错误线程/超时/重启 | 环境变量 `TEKLA_MCP_TOOLSETS`、`TEKLA_MCP_READ_ONLY=1`；`_callLock` 串行化调用 |
| `src/TeklaAI/Services/Config.cs` | ~371 | `AppConfig` / `EndpointConfig` / `Presets` / `ConfigStore.Load|Save|Normalize` | 仓库里的 `ApiKey` 全是空串；`ObjectCreationHandling.Replace` 必须保留（3） |
| `src/TeklaAI/Services/ToolGate.cs` | ~167 | 写操作判定 `IsMutating`、`HasApplyParam`、Schema 清洗 `SanitizeSchema`、中文工具名 `Labels` | 正则 `^tekla_(create|delete|modify|set_|save|update|...)`；`tekla_run_csharp` 仅当 `allowMutations=true` 才算写 |
| `src/TeklaAI/Services/ToolFormatter.cs` | ~205 | MCP 结果 → 人话摘要（`BriefResult`）、确认卡预览（`BuildPreview`）、历史截断（`CapForModel`，首 72% + 尾 + 省略提示） | 卡片副标题和「新建 8 个 / 删除 3 个」都出自这里 |
| `src/TeklaAI/Services/AppPaths.cs` | ~47 | 便携路径约定：`config.json`、`mcp\`、`data\`（不可写时退回 `%LocalAppData%\TeklaAI\data`） | 一切相对 `AppDomain.CurrentDomain.BaseDirectory` |
| `src/TeklaAI/Services/Logger.cs` | ~48 | 写 `data\app.log` / `data\mcp.log`（带时间戳，线程安全） | 排查问题第一现场 |
| `src/TeklaAI/SettingsWindow.xaml(.cs)` | ~418 | 设置窗口：多接口增删改顺序、预设、测试连接、工具集勾选、确认开关、只读模式、附加系统提示 | 保存 → `ConfigStore.Save` |
| `src/TeklaAI/App.xaml(.cs)` | ~91 | 单实例 Mutex（`Global\TeklaAI_Assistant_SingleInstance_v1`）、全局异常兜底、解析 `--prompt` | 已有实例时把旧窗口提到前台并退出 |
| `tools/mcpp.py` | ~70 | Python 长连接 MCP 客户端（自己写脚本驱动 Tekla 时用） | `Mcp().call('tekla_xxx', {...})` |
| `tools/mcp_call.py` | ~70 | 命令行单次调用：`python mcp_call.py <tool> <json>` | 调试单个工具最快的方式 |
| `tools/query_model_state.py` | ~70 | 连接信息 + 模型摘要 + 按名称统计对象 | 判定「模型现在长什么样」 |
| `tools/auto_dialogs.py` | ~60 | 轮询窗口树，自动点 Tekla 启动弹框（确认(O)/忽略(I)/是(Y)/确认/完成(F)） | 用法 `python auto_dialogs.py <pid> <秒>` |
| `tools/UiAuto/` | — | C# Win32 小工具：`list / tree / focus / click / clickxy / keys / invoke / capture / top / max` | `clickxy` 会 `ShowWindow(9)` 还原窗口，纯键鼠请用 `pyui.py` |
| `tools/pyui.py` / `shot.py` | — | ctypes 键鼠（不改窗口大小）/ DPI-aware 全屏截图（可裁剪） | 截图方案的基础 |
| `tools/stage_shot.py` / `snap_stage.py` | — | 最大化 Tekla → 滚轮缩放 → 截图并裁剪到窗口区域 | 阶段截图用 |
| `tools/examples/b1..b5*.py` | — | 门式刚架实战脚本：重命名、板件/牛腿/吊车梁/檩条、轴网 C#、视图快照 | **含具体坐标**，当范例读而不是直接复用 |
| `tools/bat_src/*.bat.txt` | — | 便携包 3 个中文 bat 的源模板（GBK） | `make_bats.py` 生成 |
| `docs/*` | — | 架构 / Tekla 避坑 / 建模手册 / 截图 | — |

**外部依赖（不在仓库里）**：`dist\TeklaAI-Portable\mcp\TeklaMcp.Server.exe` 及同目录 DLL ← 上游 `tempalg1n/tekla-mcp-server` v0.9.1 的 `tekla2025` 发布包；`redist\ndp48-x86-x64-allos-enu.exe` ← 微软 .NET 4.8 离线包。

---

## 2. 运行全景

```
用户输入
  → RunUserTurnAsync(text)            [MainWindow]
  → RunAgentAsync()                   循环 round = 0..MaxToolRounds
      ├─ BuildApiMessages()           system prompt + 最近 44 条（从 user 开始切）
      ├─ LlmClient.StreamChatAsync()  按 Endpoints 顺序尝试；失败且未输出任何文字→下一个
      │      └─ SSE: content/reasoning_content/tool_calls(index 累积) → onText 回调刷新 UI
      ├─ 无 tool_calls → FinishFinal(res.Content) → 结束本轮
      └─ 有 tool_calls → 写入 history(assistant) → 逐个 ExecuteToolCallAsync(call)
             ├─ JSON 解析失败 → 返回 {"error":"invalid_arguments",...} 让模型重来
             ├─ 非写操作 / ReadOnly 关闭 / ConfirmWrites 关闭 → 直接 mcp.CallAsync
             ├─ 写操作且 ConfirmWrites 开启：
             │     has apply → 先 apply=false 预览 → BuildPreview → AskConfirmAsync(用户点确认)
             │                    → 确认才 apply=true 提交；取消返回 {"cancelled":true}
             │     无 apply   → BuildPreview（run_csharp 展示代码与 allowMutations）→ 确认 → 执行
             └─ 结果写入 history(tool)，超过 12000 字符按首尾截断
  → 下一轮 LLM（最多 MaxToolRounds 轮；默认 12，实战调到 30）
```

**进程拓扑**：`TeklaStructures.exe`（用户手动打开模型）←→ `TeklaAI.exe`（WPF，单实例）←→ 子进程 `TeklaMcp.Server.exe`（stdio，退出后 `CheckHealthAsync` 自动重启）；`TeklaAI.exe` 另与 LLM 接口走 HTTPS。

**关键文件/环境变量**：

| 名称 | 说明 |
| --- | --- |
| `config.json` | 与 exe 同目录；首次运行自动生成默认 4 接口（无 Key） |
| `data\app.log` / `data\mcp.log` | 运行日志（`McpClient` 把后端 stderr 逐行写进 mcp.log） |
| `TEKLA_MCP_SERVER` | `tools/*.py` 找后端的覆盖路径（默认 `../dist/TeklaAI-Portable/mcp/TeklaMcp.Server.exe`） |
| `TEKLA_MCP_TOOLSETS` | 工具集，如 `core,model,analytics,scripting` |
| `TEKLA_MCP_READ_ONLY=1` | MCP 层只读 |
| `TEKLA_MODEL_PATH` | `tools/examples/*.py` 的目标模型目录 |
| `UIAUTO_EXE` | `auto_dialogs/stage_shot` 找 UiAuto.exe 的覆盖路径 |
| `TeklaAI.exe --prompt "…"` | 无头：启动后自动把这句话当作第一条用户消息发出（单实例，先杀旧进程） |

---

## 3. 不可破坏的约定（DO / DON'T）

1. **不提交任何密钥**。`config.json` 在 `.gitignore` 里；`Config.cs` 的 `DefaultEndpoints` 里 `ApiKey` 必须保持空串；预设 `Note` 里不能出现真实 key。发布前自查：`grep -rn -E "opc_sk_|sk-[A-Za-z0-9]{10,}" .`。
2. **`LlmClient` 的 `await` 不要加 `ConfigureAwait(false)`**。`onText` 回调直接操作 WPF 控件；`McpClient` 里用 `ConfigureAwait(false)` 是安全的（它只和后台线程打交道）。这是历史 bug：加了会导致跨线程异常。
3. **`LlmClient` 必须在「还没向 UI 输出任何字符」时才允许故障转移**（`Retryable = !emitted`）。已经吐出半段回答再切换会让用户看到两段拼接。改动流式解析时保持该语义。
4. **`McpClient.CallAsync` 必须串行**（`_callLock`），MCP 后端不是并发安全的；不要为了「并行调工具」去掉它。
5. **写操作判定集中在 `ToolGate.IsMutating`**。新增写工具时先更新那条正则（或特判），否则会绕过确认闸门 / 只读模式。
6. **确认闸门被关闭时（`ConfirmWrites=false`）直接执行原参数**，不要再偷偷先跑 `apply=false`——用户明确要求「免去确认，所有任务都是」时，每轮多一次预览调用会白白浪费时间与额度。
7. **JSON 反序列化集合字段**用 `ObjectCreationHandling.Replace`（`Config.cs` 的 `Endpoints`、任何以后加的 `List<>` 字段）。否则 `config.json` 里的数组会和默认值**合并**成 8 个接口。
8. **工具结果进 history 前必须截断**（`CapForModel(text, 12000)`）；`BuildApiMessages` 只带最近 44 条且从 `user` 消息开始切。改上下文策略前先想想 128k 上下文的模型被一个 `list_objects` 撑爆的场景。
9. **不用「改模型文件夹里的 db 文件 / 杀 Tekla 进程」来解决问题**（见第 5.4 节，这是模型库损坏的头号原因）。
10. **不要改 `Toolsets` 的默认值**为超过 `model,analytics,scripting` 的工具集：`drawings/files/visual` 会再拉进一堆工具，工具定义本身就占很多 token。

---

## 4. 核心机制细节

### 4.1 多端点配置与故障转移（`EndpointConfig` / `LlmClient`）

- 每个端点：`Name / BaseUrl / ApiKey / Model / Enabled`。`IsUsable = Enabled && (HasKey || IsLocal) && Model != "" && BaseUrl != ""`。
- `ChatEndpoint`：`BaseUrl` 末尾若是 `/chat/completions` 直接用；否则补 `/chat/completions`；空 BaseUrl 兜底 `https://opc.fiime.cn/api/model-service/v1`（按需改）。
- `IsLocal`：`127.0.0.1` / `localhost` 视为本地端点，不要求 Key（Ollama）。
- **顺序 = 优先级**：`StreamChatAsync` 依次尝试 `cfg.UsableEndpoints`。`IsFailoverStatus` 为 true 的状态（0 网络/超时，401/402/403/404/408/429，>=500，以及流内 `error` 对象）且 `Retryable` 且不是最后一个 → 记录失败原因、切下一个；全部失败抛 `LlmException`，消息里列出每个端点的失败原因。
- 成功切换时 `res.FailoverNote = "xxx 失败：… → 已自动切换到「…」继续完成"`，`RunAgentAsync` 只在每轮对话显示一次（`failoverNoted`）。
- 超时：连接 30 s；读取空闲 120 s（用 `Task.WhenAny(readTask, Task.Delay)` 实现，不能靠 `HttpClient.Timeout`，因为流式总时长可能很长）。
- 连接测试 `TestAsync`：非流式、`max_tokens=32`、提示词「请只回复两个字：你好」、30 s 超时，设置页按钮调用。

### 4.2 工具定义（MCP → OpenAI function schema）

- `McpClient.FetchToolsAsync` 分页拉 `tools/list`，每页 `cursor`，最多 20 页。
- `MainWindow.RebuildToolDefs()` 用 `ToolGate.SanitizeSchema` 清洗：删 `$schema/$defs/definitions/default/title/examples/...`，`type: ["string","null"]` → `"string"`，`enum` 去 null，空的 `required` 删掉。原因：部分网关/模型对 JSON Schema 的方言支持差，不清洗会 400。
- 工具描述截到 1600 字符（`BuildRequest`）；系统提示词里只列工具**名字**（`BuildSystemPrompt`），不塞完整 schema。
- 模型/接口不支持工具（HTTP 400 且 body 含 `tool/function/unsupported/不支持`）：`_toolsUnsupported = true`，丢弃当前卡片、发通知「已切换为纯对话模式」并 `continue` 重试。

### 4.3 Agent 循环（`RunAgentAsync`）

- 轮数上限 `_config.MaxToolRounds`（`Normalize` 限定 1..40，超界回 12）。到顶给提示卡：「已达到最大工具调用轮数（N 轮）…可以回复“继续”」。
- 每轮一个 `TurnCard`：流式文本先显示；若最终是 tool_calls，`CollapseStreamAsReasoning()` 把这段文字收成「思考过程」折叠区，再逐个加工具卡片。
- 工具参数非法 JSON → 不调用，返回 `{"error":"invalid_arguments","message":"…请修正为合法 JSON 后重新调用"}`（同时把原文截 300 字回给模型），这是让模型自愈的关键。
- 取消：`CancelCurrent` 取消 `_cts` 并让挂起的确认返回 `Cancelled`；已取消的后续 tool_call 统一回 `{"cancelled":true,…}` 保持 tool_call_id 对齐。

### 4.4 确认闸门（仅当 `ConfirmWrites=true` 且不是 `ReadOnly`）

| 情况 | 流程 |
| --- | --- |
| 写工具带 `apply`，模型传 `apply=true` | 先克隆参数改 `apply=false` 调一次拿预览 → `BuildPreview` 生成摘要（操作类型、涉及数量、前 8 条预览、说明）→ 卡片上出现「确认 / 取消」→ 确认后才用原参数执行 |
| 写工具带 `apply`，模型传 `apply=false` | 认为模型只是想预览，直接执行并返回，不弹确认 |
| 写工具无 `apply`（`tekla_run_csharp`+`allowMutations=true`、`tekla_open_model`…） | `BuildPreview` 展示 C# 代码（截 1400 字）与「允许修改模型：是/否」→ 确认后执行 |
| `ConfirmWrites=false` | 全部直接执行（实战批量建模时这样配） |

取消时返回给模型 `{"cancelled":true,"message":"用户取消了该操作，未做任何修改。请询问用户是否需要调整方案。"}`，因此系统提示词里也写明「收到取消不要重试」。

### 4.5 MCP 客户端与健康检查

- 启动：`ProcessStartInfo` 重定向 stdin/stdout/stderr，UTF-8 编码（不设 `StandardOutputEncoding` 会用系统 ANSI 导致中文乱码）；`initialize`（protocolVersion `2025-06-18`）→ `notifications/initialized` → `tools/list`。
- 进程退出/工具调用后发现 `!IsRunning` → `RestartMcpAsync` 重新拉起。
- `McpClient.CallAsync` 永不抛业务异常：错误统一以 `McpToolResult{IsError=true, Text=...}` 返回，所以 UI 不会崩。

### 4.6 系统提示词（`BuildSystemPrompt`，改行为先改这里）

写死的规则要点：简体中文；**任何模型事实必须先调工具**；单位 mm/kg；带 `apply` 的写工具直接传 `apply=true`（确认由界面负责）；仅当用户说「先看看/预览」才 `apply=false`；大面积删除要说明影响；C# 脚本必须「先 `tekla_search_api`/`get_api_doc` 查签名 → `check_csharp` 编译校验 → `run_csharp` 带 checkId+expectedSha256」；宏文件模板 `namespace Tekla.Technology.Akit.UserScript { public static class Script { public static void Run(IScript akit) {...} } }`。末尾拼接 `config.SystemPromptExtra`。

---

## 5. 踩过的坑（现象 → 根因 → 处理）

### 5.1 LLM 协议侧

| 现象 | 根因 | 处理 |
| --- | --- | --- |
| 工具参数 JSON 解析失败，报 `invalid_arguments`，原文形如 `{}{"type":"Beam"...}` | 某些网关/模型在 tool_calls 参数前多流一个空 `{}` 占位 | `LlmClient.NormalizeToolArguments`：剥首部/尾部 `{}`、截首 `{` 到末 `}`、多个对象取最后一个合法对象；仍失败才返回原文并写日志 |
| `config.json` 里写 4 个接口，程序却认为有 8 个 | `Json.NET` 反序列化 `List<>` 默认**追加**到字段初值 | 字段加 `[JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]` |
| 流式回答偶发卡死或已输出一半又重试 | 读取超时判断 / 已输出仍切换端点 | `Task.WhenAny(readTask, Task.Delay(ReadTimeoutMs, ct))`；`emitted` 后 `Retryable=false` |
| 某个接口 200 但流里带 `{"error":{...}}` | 网关把业务错误包成 200 | 解析 `jo["error"]` → 抛 `LlmException(200, …)`，同样参与故障转移 |
| 回答写一半就停（“达到长度上限”） | 单条 prompt 太长 / 工具轮太多导致输出预算耗尽或被截断 | 这是**模型/网关行为**不是程序 bug；实操时把大任务拆成多条短指令（每批 ≤ 几十个构件） |

### 5.2 WPF / 运行时侧

| 现象 | 根因 | 处理 |
| --- | --- | --- |
| 偶发跨线程 InvalidOperationException | `LlmClient` 加了 `ConfigureAwait(false)` 后回调在后台线程更新 UI | 去掉 `ConfigureAwait(false)`（保持捕获 SynchronizationContext） |
| 运行中再启动 `TeklaAI.exe --prompt`，没反应 | 单实例 Mutex 直接退出并把旧窗口提权到前台 | 调试前先 `Stop-Process TeklaAI` |
| WPF 窗口关闭但 `TeklaMcp.Server.exe` 残留 | 未正确 `Dispose` | `MainWindow_Closing` 里 `_mcp.Dispose()`；外部可用 `Get-Process TeklaMcp.Server` 清理 |
| 任务栏/屏幕缩放导致点击偏移 | 截图是物理像素、有些 API 是逻辑坐标 | 截图统一 `tools/shot.py`（DPI aware，3440×1440 物理像素）；`UiAuto.clickxy` 走窗口坐标 |

### 5.3 MCP / 自动化脚本侧

| 现象 | 根因 | 处理 |
| --- | --- | --- |
| `UiAuto tree/list` 输出中文乱码 | 子进程 stdout 被按 GBK 误解 UTF-8 | Python 读 `stdout` 后先 `decode('utf-8')`，失败再 `decode('gbk','replace')` |
| `UiAuto clickxy` 之后窗口被还原（非最大化） | `clickxy` 内部先 `ShowWindow(9)` | 纯键鼠/滚轮/截图用 `tools/pyui.py`（ctypes），不要用 UiAuto |
| `UiAuto capture` 截不到弹框 | 只截主窗口 | 弹框用 `shot.py` 全屏或按区域截 |
| 自己写的 C# 被 `check_csharp` 拒：`policy violation`（`System.IO` 等） | 后端对可执行脚本有命名空间/类型白名单 | 不在脚本里用 `File`/`Process` 等；文件操作留给 Python 侧 |
| `ViewHandler` 报「静态类不能实例化」 | 该 API 是静态方法 | 用 `ViewHandler.GetActiveView()`、`ViewHandler.ZoomToBoundingBox(...)`；`View.Insert()`/`Modify()`/`CreateSnapshot()` 是实例方法 |
| 工具集不生效 | `Toolsets` 只写自己想要的 | `ToolsetsEnv` 会自动补 `core`；后端读 `TEKLA_MCP_TOOLSETS` |

### 5.4 Tekla 侧（实战血泪，详见 TEKLA_NOTES.md）

| 现象 | 根因 | 处理 |
| --- | --- | --- |
| 「模型内存被破坏，不能保存」，`ModelHandler.Save()` 返回 false；日志 `write_dbase: Runtime ids should always be enabled`、`Library database (xslib.db1) runtime id flag does not match…`、`Missing 'projattr' record` | **模型库 db1 本身已损坏**（常见于非正常关闭 / 强杀 Tekla / 手工改 db 文件），与是否装 China 环境包无关 | 用 `/create:"<新目录>"` 新建健康模型（本机生成 Common / 2025.0.36），把构件重建进去；不要再尝试修旧 db1 |
| 启动后标题没有模型名、界面空白 | 模型放在含中文/乱码/空格的路径，命令行打开失败 | 模型放英文路径（如 `C:\TeklaStructuresModels\MyModel`） |
| 加载卡在 `(Loading)` 60–90 s 甚至更久 | 被弹框挡住：启动设置「确认(O)」→ 断言失败「忽略(I)」→ 教育许可「确认(O)」 | `python tools/auto_dialogs.py <pid> 120`；加载耗时按 60–90 s 预算 |
| 教学版保存弹「是(Y)/否(N)」 | 教学版保存确认 | 点「是(Y)」；保存失败后还会弹警告「确认」 |
| 启动页提示「此模型无效或已损坏…是否删除」 | 上次保存失败/锁文件残留 | 点「否」保留；删除 `.locked` 后可重开 |
| `tekla_save_model` 带中文 `comment` 报 COM 异常 `call failed after writing began` | 后端 COM 层对非 ASCII 注释处理有 bug | `comment` 用英文；模型本身保存成功 |
| 梁截面位置和直觉不符 | Tekla 约定：梁轴线在**截面顶部**（截面在轴线下方向下长）；柱 HEB300 实际占轴线 +X 侧 0..300；轮廓板以轮廓平面为**中面**居中挤出（厚 t → ±t/2） | 坐标一律按「轴线=顶面」和「中面居中」换算，建完用 `tekla_get_solid_bbox` / `list_objects` 的 min/max 校验 |
| `tekla_create_beams` 里混 `kind:"plate"` 批量创建 0/20 全部失败 | 该工具批处理路径不处理板 | 板件改用 `tekla_create_plate` 逐块创建（`contour: "x,y,z; x,y,z; …"`） |
| 目录库里找不到 HW/HN/HM、Q235/Q355 | 本机 catalog 只有欧标型钢（HEA/HEB/HEM/IPE/CHS/CFRHS/L*、Z200/2.5、PL*）与 S 系列材料（S440J2H/S355JR/S235JR/S355J2H…） | 先用 `tekla_list_catalog` 查真实存在的名字；不要凭经验写中国型钢牌号 |
| `Grid.CoordinateX/Y` 写成绝对坐标 0/9000/18000 后轴网错乱 | `CoordinateX/Y` 是**轴间距**语法（`"0 9000 9000"` = 0,9000,18000），`CoordinateZ` 才是绝对标高 | 间距字符串按 `0 d1 d2 …` 写；`Grid.Name="AXIS"`，先删默认 grid 再 `Insert` |
| 新建视图后仍是俯视 | `View.Insert` 时 `ViewCoordinateSystem` 不生效 | 用 `Ctrl+P` 切 3D + 滚轮缩放 + 方向键/`Ctrl+R` 旋转调好视角，再 `tekla_save_model` 落盘 |
| 阶段截图里后续阶段构件还在 | 模型是完整版 | 复制模型到临时目录（改 db 文件名 + XML `<Name>`），`tekla_open_model` 打开后按 `class` 调 `tekla_delete_objects` 删后续构件，再滚轮缩放截图 |

---

## 6. 如何继续开发（recipe）

**A. 加/改一个配置项**
`Services/Config.cs`：`AppConfig` 加字段 → `Normalize()` 里加校验 → `SettingsWindow.xaml(.cs)` 加控件与保存逻辑 → 同步 `config.example.json` 与 README 字段表。

**B. 调 AI 的行为/口吻/规则**
只改 `MainWindow.BuildSystemPrompt()`（431 行起）。临时性要求优先用设置里的「附加系统提示」（`SystemPromptExtra`），不要改代码。

**C. 新增写工具或改变写操作范围**
`ToolGate.IsMutating` 正则/特判 + `ToolGate.Labels` 中文名 + `ToolFormatter.BriefResult/BuildPreview` 摘要（不认识的工具会走通用分支，能跑但卡片不好看）。

**D. 增加工具集 / 换后端版本**
设置里勾选 → `Toolsets` 字段；换后端：下载上游新 release 覆盖 `mcp\`，注意 API 文档缓存（`%LocalAppData%\TeklaMcp\api-reference\tekla-<版本>-r*`）。

**E. 重新打包便携版**
```powershell
dotnet build src\TeklaAI\TeklaAI.csproj -c Release -p:Platform=x64
# 拷贝 bin\x64\Release\net48\TeklaAI.exe、Newtonsoft.Json.dll、TeklaAI.exe.config 到 dist\TeklaAI-Portable\
# 确保 dist\TeklaAI-Portable\ 下有 config.json、mcp\、redist\、三个 bat、使用说明.html
Compress-Archive dist\TeklaAI-Portable dist\TeklaAI-Portable.zip
```
验收：解压到含**中文和空格**的新路径冷启动一次（验证 `AppPaths` 与 `mcp\` 相对路径）；断网/失效密钥验证故障转移；`ConfirmWrites` 开/关各验证一次。

**F. 改 UiAuto**
`tools/UiAuto/UiAuto.csproj`（net48，`csc` 或 `dotnet build`）。命令解析在 `Program.cs` 的 `switch`，工具栏函数 `Focus/Top/ClickXy/Keys/Invoke/Capture` 都在同一文件；`tree` 输出按钮名与 AutomationId。

---

## 7. 常用命令

```bat
:: 编译
dotnet build src\TeklaAI\TeklaAI.csproj -c Release -p:Platform=x64

:: 打开模型（英文路径）
"C:\Program Files\Tekla Structures\2025.0\bin\TeklaStructures.exe" "C:\TeklaStructuresModels\MyModel"
:: 新建健康模型
"C:\Program Files\Tekla Structures\2025.0\bin\TeklaStructures.exe" /create:"C:\TeklaStructuresModels\NewModel"

:: 自动点弹框（Tekla PID, 持续秒数）
python tools\auto_dialogs.py 12345 120

:: 直接调 MCP 工具 / 长期会话
python tools\mcp_call.py tekla_get_connection_info "{}"
python tools\mcp_call.py tekla_get_model_summary "{}"
python tools\query_model_state.py

:: 助手无头发一条指令（先结束旧 TeklaAI 进程）
dist\TeklaAI-Portable\TeklaAI.exe --prompt "读取模型概况并汇报"

:: 日志
type dist\TeklaAI-Portable\data\app.log
type dist\TeklaAI-Portable\data\mcp.log
```

Python 里驱动 Tekla：

```python
import sys; sys.path.insert(0, r'tools')
from mcpp import Mcp
m = Mcp()
print(m.call('tekla_get_model_summary', {}))
print(m.call('tekla_create_plate', {
    'contour': '0,0,-15; 600,0,-15; 600,600,-15; 0,600,-15',
    'profile': 'PL30', 'material': 'S355JR', 'name': 'ZJ', 'class': '11',
    'apply': True, 'expectedModelPath': r'C:\TeklaStructuresModels\MyModel'}))
print(m.call('tekla_save_model', {'apply': True, 'comment': 'Add base plate',
    'expectedModelPath': r'C:\TeklaStructuresModels\MyModel'}))
m.close()
```

---

## 8. 待办 / 已知限制

- [ ] **会话持久化**：目前历史只在内存，关闭即失；可把 `_history` 序列化到 `data\sessions\*.json`。
- [ ] **视图相机**：`View.ViewCoordinateSystem` 不生效，需研究 2025 正确写法或改用 `ViewHandler` 其他接口（当前用 `Ctrl+P` 人工切）。
- [ ] **螺栓 / 加劲肋 / 焊缝**：未自动化；可基于 `tekla_create_connection` 或 C# 脚本 `BoltGroup` 扩展。
- [ ] **`tools/examples` 通用化**：把硬编码的 18 m×18 m 门式刚架参数抽成 JSON 输入。
- [ ] **发布流水线**：GitHub Actions 自动 build + 打包（需要把上游 MCP zip 放进 release 资产，避免仓库体积过大）。
- [ ] **多语言**：界面写死简体中文。
- [ ] **对其他 Tekla 版本的支持**：需验证上游是否提供并兼容。

---

## 9. 接手前验收清单

- [ ] `dotnet build src\TeklaAI\TeklaAI.csproj -c Release -p:Platform=x64` 0 error。
- [ ] 仓库里 `grep -rn -E "opc_sk_|sk-[A-Za-z0-9]{10,}" .` 无命中。
- [ ] `dist\TeklaAI-Portable\mcp\TeklaMcp.Server.exe` 存在；`python tools\mcp_call.py tekla_get_connection_info "{}"` 在 Tekla 打开模型时返回 `connected:true`。
- [ ] 助手发「读取当前模型概况」能返回对象数/重量且与 `tekla_get_model_summary` 一致。
- [ ] 写操作在 `ConfirmWrites=true` 时出现确认卡片；点取消后模型无变化；`ConfirmWrites=false` 时直接生效。
- [ ] 把主接口 Key 改错，仍能自动切到第二个接口并在界面看到「已自动切换到…」。
- [ ] 冷启动解压到 `D:\测试 目录\TeklaAI-Portable\` 能正常打开、连接、保存。
