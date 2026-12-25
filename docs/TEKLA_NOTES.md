# Tekla Structures 2025 实战避坑（docs/TEKLA_NOTES.md）

> 全部来自一次真实建模实战（Tekla Structures 2025 教学版，2025.0.47749，Windows）。写下来是为了不让下一个人/AI 再踩一遍。

## 1. 环境事实

| 项 | 值 |
| --- | --- |
| 安装目录 | `C:\Program Files\Tekla Structures\2025.0`（`bin\TeklaStructures.exe`） |
| 环境目录 | `C:\ProgramData\Trimble\Tekla Structures\2025.0\Environments\`（默认只有 `blank_project` / `common` / `default`；装 China Env_60 后多出 `China`，含 `env_China.ini`、`role_*.ini`） |
| 日志 | 模型上级目录 `TeklaStructures_Administrator.log`（GBK）；许可日志 `%LocalAppData%\Trimble\Tekla Structures\2025.0\TeklaStructures_LicenseAndLoginEvents.log` |
| 模型目录 | 自定义位置，如 `C:\TeklaStructuresModels\<Name>` |
| 许可日志目录 | `%LocalAppData%\TeklaMcp\api-reference\tekla-<版本>-r*`（后端缓存 Open API 参考） |
| 许可 | 教学版（Educational）；启动/保存/退出会遇到特有的确认弹框，见 §2 |

**模型目录里的关键文件**

| 文件 | 说明 |
| --- | --- |
| `TeklaStructuresModel.xml` | `<Name>`、`<Environment>`、`<EnvironmentVersion>`、`<EnvironmentId>`、`<Guid>` |
| `<Name>.db1` / `<Name>.db2`（+ `.bak`） | 模型数据库（**易损，不要手工改**） |
| `xslib.db1` / `xslib.db2` | 库数据库（截面/材料/标记等） |
| `history.db`、`environment.db`、`options*.db`、`save_history.log` | 历史/环境/选项/保存历史 |
| `.locked` | 运行锁；异常退出会残留，删掉才能重开 |

## 2. 启动与弹框处理

**打开模型**：直接命令行带模型文件夹
`"...\TeklaStructures.exe" "C:\TeklaStructuresModels\MyModel"`，**不要放在中文/乱码/太长路径**（否则可能出现标题无模型名、界面空白）。
**新建模型**：`"...\TeklaStructures.exe" /create:"C:\TeklaStructuresModels\NewModel"`（会生成健康的新库，环境为 Common / 2025.0.x）。

**加载耗时** 约 60–90 s，期间按顺序可能弹出：

| 弹框 | 按钮 | 处理 |
| --- | --- | --- |
| `Tekla Structures - 设置`（Sign in / 启动设置） | `确认(O)`（AutomationId `AID_OKButton`） | 点确认 |
| `断言失败: Abort=Quit, Retry=Debug, Ignore=Continue` | `忽略(I)` | 点忽略（教学版常见，不影响建模） |
| 教育许可确认（窗口标题 `Tekla Structures - <模型路径>`） | `确认(O)` | 点确认，之后才开始真正加载 |
| 教学版保存确认（`是(Y)/否(N)`） | `是(Y)`（`Common.Yes`/id 1） | 保存时点「是」 |
| 警告「模型内存被破坏，不能保存」 | `确认` | 点确认；见 §3 根因 |
| 启动页「此模型无效或已损坏，无法打开。是否要从最近的模型列表中删除它?」 | `否` | 保留记录（模型磁盘文件未必坏） |
| 退出时「是否保存对模型的修改」 | `保存(S)` | 正常退出选保存 |

**自动化**：`python tools\auto_dialogs.py <TeklaPID> <持续秒数>`（每 1 s 拉一次窗口树，按 `确认(O) → 忽略(I) → 是(Y) → 确认` 顺序点击，同名按钮 1.5 s 防抖）。`UiAuto tree` 输出为 UTF-8，Python 端先 `decode('utf-8')` 再回退 `gbk`，否则中文乱码导致按钮名匹配不上。

> 不要用任务管理器强杀 `TeklaStructures.exe`。正常路径：文件 → 退出 → 退出框点「保存(S)」→ 若弹许可确认点「确认」。

## 3. 「模型内存被破坏，不能保存」——根因与修复

**症状**
- 保存时（无论是 UI 保存还是 `ModelHandler.Save()` / `tekla_save_model(apply=true)`）弹出「模型内存被破坏，不能保存」；
- `tekla_save_model` 返回：`apply=true failed: nothing was done (operation 'save model'). Tekla refused ModelHandler.Save().`
- 模型目录里 `<Name>.db1` 的修改时间不再更新。

**日志实锤**（`TeklaStructures_Administrator.log`）：

```
Library database (xslib.db1) runtime id flag does not match the one of the model database
Missing 'projattr' record
...
write_dbase: Runtime ids should always be enabled
Table is not connected to current domain: old_object_41 ...
```

健康模型的保存日志则能看到 `write model db: ok`。

**结论**
- 这是**模型数据库自身已处于损坏/不一致状态**（老版本或异常关闭写坏的 db1），不是缺 China 环境包、不是许可问题、也不是 MCP/前端问题。
- 对照实验：装好 `Env_China_2025_60.exe`（InstallShield 向导，静默 `-s` 参数在本机会卡住；正常运行点「完成(F)」即可，装完 `Environments\China` 出现），把模型 XML 还原为 China 环境后依然保存失败 → 排除环境因素。
- 同一台机器上用 `/create:` 新建的模型保存一切正常 → 排除许可/磁盘/程序因素。

**修复**
1. 用 `/create:"<新目录>"` 新建健康模型（Common 环境也没问题，**不需要** China 环境包）。
2. 用 AI 助手 / 脚本把构件重建进新模型（坐标系与原模型一致即可）。
3. 正常退出 Tekla（保存）后再改名目录与 `<Name>.db*`、`<Name>` XML；或退出后整目录复制为最终名（同时改 db 文件名与 XML `<Name>`，删 `.locked`）。
4. 重新打开核对对象数量与总重，再让助手保存一次确认可写。

**怎么避免**
- 永远正常退出 Tekla；不要强杀；不要在 Tekla 打开时手工改/替换模型目录里的 `*.db*`、`*.idrm` 文件；不要跨机器直接拷贝正在使用的模型目录（先退出再拷）。

**另一个小坑**：`tekla_save_model` 的 `comment` 传中文时后端可能抛 COM 异常 `call failed after writing began`（模型实际已保存成功），改用英文 comment 即可。

## 4. 目录库（截面 / 材料）

用 `tekla_list_catalog`（`kind=profiles|materials`，`limit≤1000`，分页 `cursor`）先查再建，不要凭经验写型号。本机实测：

- **没有** 中国国标命名（HW / HN / HM / Q235 / Q355）。
- 有：`HEA* / HEB* / HEM* / IPE* / IPE A* / IPE O* / CHS* / CFRHS* / SHS* / L*（如 L90*8、L75*6、L100*10）/ PL*（如 PL20、PL30）/ Z200/2.5 / U* / RHS*` 等约 1968 项。
- 材料（约 59 项）：`S440J2H`、`S355JR`、`S355J2H`、`S235JR`、`S235JRH`、`S355J0`、`S355J2`、`S420MH`…（实战统一用 `S440J2H`，柱脚底板用 `S355JR`）。

## 5. 几何约定（建模前必读）

| 约定 | 说明 | 实战例子 |
| --- | --- | --- |
| 梁/柱的轴线在**截面顶部** | 截面从轴线向局部 -Z 方向延伸（柱则向 +X 侧偏出翼缘/截面宽） | 柱 `HEB300` 在轴线 X=0 时实际占 `X 0..300`；右列轴线 18000 时占 `18000..18300` |
| 梁轴线 = 上翼缘顶 | `IPE400` 轴线在 Z=6000 → 截面在 6000 以下 | 屋面斜梁轴线走 (0,y,6000)→(9000,y,6900)→(18000,y,6000) 即坡度 1:10 |
| 轮廓板的轮廓平面是**中面** | 厚度 t 会向两侧各挤出 t/2 | 600×600×30 底板顶面 Z=0 → 轮廓点取 Z=-15；PL20 端板要贴在柱面 X=150 → 轮廓取 X=160（或 150±10 按意图换算） |
| 坐标与长度 | mm；重量 kg | 汇报时可换算 m / t |
| 方向与反序 | 轮廓点顺序决定板法向；反序可让偏置方向相反 | 见 `tools/examples/b2_parts.py` 的右列端板点序 |
| 建完必须校验 | `tekla_list_objects` 返回每根构件的 `minX/maxX/minY/maxY/minZ/maxZ/profile/class/name/weightKg` | 用 bbox 核对是否压线/悬空/错位 |

**轴网**：`Grid.CoordinateX/Y` 是**轴间距**语法（`"0 9000 9000"` → 0、9000、18000），`CoordinateZ` 是绝对标高字符串（`"0 6000 6900"`）；`LabelX/LabelY/LabelZ` 为轴号文本；先删除默认 Grid 再 `Insert`；`Grid.Name="AXIS"`。

## 6. 视图、缩放与截图

- **用 Open API 新建视图**：`new View(){ Name, DisplayType=DISPLAY_3D, WorkArea=new AABB(min,max), ViewDepthUp/Down }` → `v.Insert()` → `ViewHandler.ShowView(v)` → `ViewHandler.ZoomToBoundingBox(v, box)`；`ViewHandler` 是**静态类**（`ViewHandler.GetActiveView()`、`ZoomToBoundingBox`），`Insert/Modify/CreateSnapshot` 是实例方法。
- **已知限制**：`v.ViewCoordinateSystem = new CoordinateSystem(origin, xAxis, yAxis)` 在 `Insert`/`Modify` 后相机方向仍像是俯视；靠界面快捷键解决：视图内点击 → `Ctrl+P` 切 3D → 滚轮缩放 → 方向键/`Ctrl+R` 旋转 → 退出前保存模型（视图状态随模型落盘）。
- **C# 脚本策略**：后端 `tekla_check_csharp` 会拦截 `System.IO` 等命名空间（policy violation），脚本里不要做文件读写；用 `tekla_run_csharp` 时带 `checkId + expectedSha256 + allowMutations + expectedModelPath`。
- **截图链路**（本机 3440×1440 物理像素、150% 缩放）：
  1. `tools/shot.py <png> [x y w h]`：DPI-aware 全屏抓图（`SetProcessDpiAwareness(2)`），按物理像素裁剪。
  2. `tools/pyui.py`：ctypes `keybd_event` / `mouse_event`（滚轮 0x0800 ±120、中键拖拽拖动），**不会改变窗口大小**；`UiAuto.exe clickxy` 会先 `ShowWindow(9)` 还原窗口，别用它做键鼠。
  3. 最大化：点窗口右上角最大化按钮（坐标 `rect.right-55, top+20`）或 `pyui` 发送。
  4. 放大看局部：在目标位置滚轮正向 N 档；回到整体：反向滚轮并适当平移。
  5. 阶段截图：复制模型到临时目录 → `tekla_open_model` 打开 → `tekla_delete_objects` 按 `class` 删掉后面阶段的构件 → 缩放 → 截图裁剪。
- `UiAuto.exe` 命令：`list | tree <pid> | focus <pid> | top <pid> [normal] | max <pid> | click <pid> <子串> | clickxy <pid> <x> <y> | keys <pid> <文本> | invoke <pid> <按钮名子串> | capture <pid> <png>`。

## 7. MCP 工具使用要点（工具集 core,model,analytics,scripting）

| 工具 | 要点 |
| --- | --- |
| `tekla_get_connection_info` | 健康检查用：`connected / modelOpen / modelPath / modelName` |
| `tekla_get_model_summary` | `totalObjects / totalWeightKg / countByType / countByName / countByClass` |
| `tekla_list_objects` | `limit` 分页；返回含 `guid/type/name/profile/material/class/weightKg/minX..maxZ` |
| `tekla_list_catalog` | `kind=profiles\|materials`，`limit≤1000`，`cursor` 翻页 |
| `tekla_create_beams` | 批量 ≤200；`beams:[{kind:"beam\|column\|plate", start:{x,y,z}, end:{x,y,z}, profile, material, class, name, position}]`；`apply=true` 才提交。**`kind:"plate"` 在批处理里会全部失败** |
| `tekla_create_plate` | 单块板：`contour:"x,y,z; x,y,z; …"`（中面轮廓）、`profile:"PL20"`、`name/class/material`、`apply`、`expectedModelPath` |
| `tekla_modify_parts` | `modifications:[{guid, name/profile/class/…}]` 批量改属性 |
| `tekla_delete_objects` | 按 `class` / `nameContains` / `guid` 删；`limit`、`apply=true` |
| `tekla_list_grids` | 检查轴网坐标（返回 `axis/label/coordinate`） |
| `tekla_save_model` | `apply=true` + **英文** `comment` + `expectedModelPath` |
| `tekla_open_model` | `modelFolder` 必填、`discardUnsavedChanges`、`apply=true`；用于切换模型（会丢弃当前未保存修改，先保存） |
| `tekla_check_csharp` → `tekla_run_csharp` | 校验返回 `checkId/codeSha256`；运行需 `allowMutations`（改模型则 true）+ `timeoutSeconds`；**脚本里 `return "字符串"` 作为结果** |
| `tekla_search_api` / `tekla_get_api_doc` | 查本地缓存的 Open API 文档（类/成员说明），写 C# 前先查签名 |
| `tekla_get_solid_bbox` | 校验构件实际包围盒 |

统一返回结构：写工具多在 `outcome=committed|planned`、`applied`、`createdCount/modifiedCount/deletedCount`、`errors[]`；`expectedModelPath` 用于防止操作错模型（路径不符会拒绝）。

## 8. 一张检查清单（每次动模型前后）

- [ ] Tekla 已打开**正确**的模型（英文路径、标题含模型名）；`tekla_get_connection_info` 的 `modelPath` 与预期一致。
- [ ] 用 `tekla_list_catalog` 确认截面/材料存在。
- [ ] 坐标按「梁轴线=顶、板中面=轮廓面」换算。
- [ ] 批量写后 `tekla_get_model_summary` / `tekla_list_objects` 核对数量、class、bbox。
- [ ] 保存用英文 `comment`，确认 `outcome=committed` 且 db1 修改时间更新。
- [ ] 退出用「文件→退出→保存(S)」。
