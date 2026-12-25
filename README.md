# Tekla AI 助手（Tekla AI Assistant）

给 **Tekla Structures 2025** 接入任意 OpenAI 兼容大模型（DeepSeek / 智谱 GLM / 阿里云百炼 / Ollama …）的**便携式 AI 建模助手**：
一个 WPF 聊天窗口 + 一个 MIT 开源的 MCP 工具后端，用自然语言完成「问答统计 → 自然语言建模 → 改属性 → 生成/运行 C# 宏脚本 → 保存模型」。

整个目录拷到 U 盘、换一台 Win10 x64 电脑（已装 Tekla 2025）即可运行，无需安装、无需管理员权限（除首次补装 .NET Framework 4.8）。

![整体三维模型](docs/images/06_overview-3d.png)

> 上图是助手在真实作业模型里按自然语言指令建出的 18 m × 18 m 门式刚架（柱、刚架梁、柱脚底板、梁柱/屋脊端板、牛腿、吊车梁、柱间支撑、水平支撑、刚性系杆、屋面檩条，约 86 个零件 / 17.9 t）。

---

## 1. 它能做什么

| 能力 | 做法 |
| --- | --- |
| 模型问答与统计 | 读模型概况、构件列表、重量/材料/class 统计、轴网、目录库（截面/材料） |
| 自然语言建模 | 批量建梁/柱/板（`tekla_create_beams` / `tekla_create_plate`）、生成框架、改属性、删对象 |
| C# 宏 / 脚本 | 先生成 C# → `tekla_check_csharp` 编译校验 → `tekla_run_csharp` 在 Tekla 里执行（可只读可写入） |
| 模型文件操作 | `tekla_save_model`、`tekla_open_model`、图纸列表 / 导出 PDF |
| 多模型故障转移 | 配置多个接口按顺序调用，前一个 401/402/429/5xx/超时自动切下一个，界面提示切换说明 |
| 写操作安全闸门 | 修改类工具强制先 `apply=false` 预览，再由用户点「确认」才提交（可在设置里关闭） |
| 便携 | 一切路径相对 exe 目录；日志写 `data\`（只读 U 盘自动退回 `%LocalAppData%`）；附 3 个中文 bat 与 .NET 4.8 离线安装包 |

## 2. 架构

```
┌──────────────────────────── TeklaAI.exe (WPF, .NET Framework 4.8, x64) ───────────────────────────┐
│  MainWindow.xaml(.cs)   聊天界面 / 工具卡片 / 确认闸门 / Agent 循环（最多 MaxToolRounds 轮）          │
│    ├─ LlmClient.cs      OpenAI 兼容 Chat Completions（SSE 流式 + tool_calls + 多端点故障转移）       │
│    ├─ McpClient.cs      MCP stdio 客户端：拉起 TeklaMcp.Server.exe，JSON-RPC 2.0 换行帧           │
│    ├─ ToolGate.cs       工具分类（是否改模型）/ JSON Schema 清洗 / 中文工具名                         │
│    ├─ ToolFormatter.cs  MCP JSON → 人话摘要（卡片副标题、预览摘要、结果截断）                        │
│    └─ Config.cs         多端点配置、预设、config.json 读写                                          │
└──────────────────────────────────────────────────────────────────────────────────────────────────┘
                │ stdio (JSON-RPC 2.0)                                     ▲ HTTP(S) SSE
                ▼                                                          │
┌── TeklaMcp.Server.exe (上游 MIT 项目 tempalg1n/tekla-mcp-server v0.9.1) ──┴── 任意 OpenAI 兼容接口 ──┐
│  工具集 core,model,analytics,scripting（约 61 个工具）→ Tekla Open API (.NET) → Tekla Structures 2025 │
└──────────────────────────────────────────────────────────────────────────────────────────────────────┘
```

- **前端**只做三件事：把模型回复流式渲染、把 `tool_calls` 交给 MCP 执行、在写操作前插一道确认。
- **后端**用 MIT 许可的开源项目 [`tempalg1n/tekla-mcp-server`](https://github.com/tempalg1n/tekla-mcp-server)（release `v0.9.1` 的 `tekla2025` 包），本仓库不重复造轮子，只做前端与集成。
- 想深入了解每个文件/每个坑，直接看 **[AI_GUIDE.md](AI_GUIDE.md)**（给 AI 的交接说明）与 **[docs/](docs/)**。

## 3. 仓库结构

```
tekla-ai-assistant/
├─ README.md                 本文件：总览 / 快速开始 / 打包便携版
├─ AI_GUIDE.md               ★ 给 AI 的说明书：思路、约定、踩过的坑、如何继续开发
├─ config.example.json       配置模板（密钥用占位符，复制为 config.json 后填写）
├─ LICENSE                   MIT
├─ src/TeklaAI/              WPF 前端全部源码（.NET Framework 4.8 / x64 / WPF）
│  ├─ MainWindow.xaml(.cs)   聊天界面 + Agent 主循环 + 确认闸门（约 1250 行，核心）
│  ├─ SettingsWindow.xaml(.cs) 设置窗口：多接口管理、测试连接、工具集、确认开关、只读模式
│  ├─ App.xaml(.cs)          单实例 Mutex、未处理异常兜底、--prompt 无头指令
│  ├─ Services/              Config / LlmClient / McpClient / ToolGate / ToolFormatter / AppPaths / Logger
│  ├─ UI/MarkdownBuilder.cs  轻量 Markdown 渲染
│  └─ Assets/app.ico|png
├─ tools/                    Python 辅助与自动化（均可用环境变量覆盖路径）
│  ├─ mcpp.py                长连接 MCP 客户端（一个进程连续调多个工具）
│  ├─ mcp_call.py            命令行单次调用任意 MCP 工具
│  ├─ query_model_state.py   查询连接信息 + 模型摘要 + 构件按名称统计
│  ├─ pyui.py / shot.py      ctypes 键鼠（不改窗口大小）/ DPI-aware 全屏截图
│  ├─ auto_dialogs.py        自动点 Tekla 启动弹框（确认/忽略/是/完成…）
│  ├─ stage_shot.py / snap_stage.py  阶段截图：最大化 → 缩放 → 裁剪保存
│  ├─ UiAuto/                窗口树/点击/按键的 C# 小工具（auto_dialogs 依赖）
│  └─ examples/b1..b5        门式刚架实战的建模脚本（重命名、板件、轴网、视图快照）
└─ docs/
   ├─ ARCHITECTURE.md        模块级设计、时序、配置字段、状态机
   ├─ TEKLA_NOTES.md         Tekla 2025 实战避坑：弹框序列、模型保存失败根因、几何/目录/视图
   ├─ MODELING_COOKBOOK.md   门式刚架建模命令范式与坐标表
   └─ images/                成果截图（01…06）
```

## 4. 快速开始

### 4.1 前置要求

- Windows 10/11 x64，**已安装 Tekla Structures 2025**（教学版也可用；需自带 Tekla Open API）
- **.NET Framework 4.8**（Win10 1903+ 自带；便携包 `redist\` 里有离线安装包）
- 可选：.NET SDK 8+ 用于编译前端；Python 3.x 用于 `tools/` 脚本
- 一个支持 **function calling / tool calls** 的 OpenAI 兼容接口与密钥

### 4.2 获取 MCP 后端（本仓库不含，需从上游下载）

1. 打开 <https://github.com/tempalg1n/tekla-mcp-server/releases>，下载 **v0.9.1** 的 `tekla2025` 发布包（zip）。
2. 解压后把整个 mcp 目录放到 `dist\TeklaAI-Portable\mcp\`，确认 `dist\TeklaAI-Portable\mcp\TeklaMcp.Server.exe` 存在。
   （脚本 `tools/*.py` 默认按此路径找后端，也可用环境变量 `TEKLA_MCP_SERVER` 指向 exe。）

### 4.3 编译前端

```powershell
dotnet build src\TeklaAI\TeklaAI.csproj -c Release -p:Platform=x64
# 产物：src\TeklaAI\bin\x64\Release\net48\TeklaAI.exe
```

### 4.4 配置

把 `config.example.json` 复制为 `TeklaAI.exe` 同目录的 `config.json`，填入你自己的 API Key；或者启动后点右上角「⚙ 设置」在界面里添加/测试接口（界面保存时会写回 `config.json`）。

常用字段：

| 字段 | 含义 |
| --- | --- |
| `Endpoints[]` | 接口列表，**按顺序故障转移**；每项 `Name/BaseUrl/ApiKey/Model/Enabled` |
| `MaxToolRounds` | 单轮对话最多工具调用轮数（默认 12，实战调到 30） |
| `Toolsets` | 启用的 MCP 工具集（`model,analytics,scripting`；core 始终启用） |
| `ConfirmWrites` | 写操作是否要用户点确认（默认 `true`；批量建模时可设 `false`） |
| `ReadOnly` | 只读模式，拦截一切修改类工具 |
| `Temperature` / `SystemPromptExtra` | 采样温度 / 追加到系统提示词的要求 |

> ⚠️ **密钥不入库**：`.gitignore` 已排除 `config.json`。仓库里所有 `ApiKey` 都是空串或占位符，请勿把自己的密钥提交上来。

### 4.5 运行

1. 先用 Tekla 打开一个模型（模型放在**英文路径**下更稳，例如 `C:\TeklaStructuresModels\MyModel`）。
2. 双击 `TeklaAI.exe`；状态灯变绿（已连接）后即可对话。
3. 无头模式（调试/自动化）：`TeklaAI.exe --prompt "读取模型概况并汇报"`（单实例，运行前先结束旧的 TeklaAI 进程）。

## 5. 制作便携包（拷 U 盘 → 另一台 Win10）

```
dist\TeklaAI-Portable\
├─ TeklaAI.exe + Newtonsoft.Json.dll + TeklaAI.exe.config
├─ config.json                  （含你的接口配置，注意保密）
├─ mcp\                         （上游 MCP 后端整包）
├─ redist\ndp48-x86-x64-allos-enu.exe   （.NET Framework 4.8 离线安装包，约 110 MB）
├─ 启动 Tekla AI 助手.bat        检测 .NET → 缺则自动装 → 检查 mcp → 启动
├─ 安装.NET Framework 4.8.bat
├─ 检测环境.bat
├─ 使用说明.html
└─ data\                        （运行后生成：app.log / mcp.log）
```

把 `TeklaAI-Portable` 文件夹整个压缩成 zip 即可分发。拷到目标机后解压到任意英文路径直接双击 `启动 Tekla AI 助手.bat`。三个 bat 源模板见 `tools/bat_src/`（GBK 编码，勿改编码）。

## 6. 实战成果（门式刚架）

按一份课程作业的建模顺序，助手在一次真实会话中把 41 根主体构件 + 45 件节点/次构件全部建出：

| 代号 | 名称 | 数量 | 截面 | 说明 |
| --- | --- | --- | --- | --- |
| GZ | 门刚柱 | 8 | HEB300 | X=0 / 18000，Y=0/6000/12000/18000，Z 0→6000 |
| GL | 门刚梁 | 8 | IPE400 | 每榀 (0,y,6000)→(9000,y,6900)→(18000,y,6000)，坡度 1:10 |
| ZJ | 柱脚底板 | 8 | PL30 600×600 | 顶面 Z=0 |
| LZ | 梁柱节点端板 | 8 | PL20 460×800 | 柱顶外侧 |
| LL | 梁梁节点（屋脊） | 4 | PL20 460×460 | X=9000 |
| NT | 牛腿 | 8 | HEB200 | 柱内侧伸出 800，顶面 Z=4500 |
| DCL | 吊车梁 | 6 | IPE450 | X=700 / 17300，沿 Y 三段，底 Z=4500 |
| ZC | 柱间支撑 | 8 | L90*8 | X=0 / 18000，Y 两段交叉 |
| SC | 水平支撑 | 8 | L75*6 | 屋面两段两坡交叉 |
| XG | 刚性系杆 | 9 | CHS88.9X3.2 | X=0 / 18000 Z=6000，X=9000 Z=6900 |
| LT | 屋面檩条 | 11 | Z200/2.5 | 沿 Y 全长，压在梁上翼缘 |

材料 S440J2H（底板 S355JR），合计 **86 个零件 / 约 17 859 kg**，带轴网 `AXIS`。截图见 `docs/images/`：

| | |
| --- | --- |
| ![](docs/images/01_base-column-rafter-joint.png) (1)-(4) 柱脚/柱/梁/梁柱节点 | ![](docs/images/02_corbel.png) (5) 牛腿 |
| ![](docs/images/03_rafter-splice.png) (6) 梁梁节点 | ![](docs/images/04_crane-beam-bracing.png) (7)-(9) 吊车梁/柱间支撑/水平支撑 |
| ![](docs/images/05_roof-purlins.png) (10) 屋面檩条 | ![](docs/images/06_overview-3d.png) 整体三维 |

## 7. 文档索引

| 文档 | 读者 | 内容 |
| --- | --- | --- |
| **[AI_GUIDE.md](AI_GUIDE.md)** | **AI（下一任开发者/助手）** | 项目思路、代码地图、运行约定、全部踩坑记录、如何继续开发、待办 |
| [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) | 开发者 | 类/方法级设计、对话时序、确认闸门状态机、配置字段、日志 |
| [docs/TEKLA_NOTES.md](docs/TEKLA_NOTES.md) | 开发者/操作者 | Tekla 2025 弹框处理、模型无法保存的根因与修复、几何/目录/视图/截图经验 |
| [docs/MODELING_COOKBOOK.md](docs/MODELING_COOKBOOK.md) | 给 AI 的建模手册 | 工具调用范式、门式刚架坐标表、C# 脚本模板、常见报错 |

## 8. 已知限制

- 仅支持 Tekla Structures **2025**（后端绑定 2025 Open API 与 2025.0 的 API 参考）；其他版本需换对应上游发布包，未验证。
- 未内置自动布置螺栓/加劲肋/焊缝；需要时由助手用 C# 脚本或 `tekla_create_connection` 另行完成。
- 视图相机方向通过 Open API 设置可能不生效（表现为始终俯视），实际用「Ctrl+P 切 3D + 滚轮缩放」调整。
- 上游后端生成的模型若 `db1` 已损坏（`runtime id flag does not match` / `missing 'projattr'`），保存会失败；只能用新建的健康模型。详见 TEKLA_NOTES。
- 尚未实现：会话持久化、历史模型对话导出、自动更新。

## 9. 致谢与许可

- MCP 后端：[tempalg1n/tekla-mcp-server](https://github.com/tempalg1n/tekla-mcp-server)（MIT，v0.9.1）
- 本仓库前端与文档：[MIT License](LICENSE)
- 本项目与 Trimble / Tekla 官方无关；Tekla 与 Tekla Structures 是 Trimble Solutions Corporation 的商标。仅供学习与自用，请遵守你所用 Tekla 许可（含教学版）的条款。
