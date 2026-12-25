# 建模手册：门式刚架（docs/MODELING_COOKBOOK.md）

> 给 AI 看的具体操作手册：怎么用这套助手的工具，把「18 m × 18 m 门式刚架 + 支撑 + 节点零件」从零建出来。
> 几何约定与避坑原理见 [TEKLA_NOTES.md](TEKLA_NOTES.md)；坐标单位全部 mm。

## 1. 通用流程（照做即可）

1. **确认连接与目标模型**
   `tekla_get_connection_info` → `connected=true`，`modelPath` 等于预期（防建错模型）；必要时 `tekla_get_model_summary` 看现有对象数。
2. **查目录**（新环境第一次）：`tekla_list_catalog {kind:"profiles", limit:1000}`、`{kind:"materials"}` —— 确认 `HEB300 / IPE400 / L90*8 / L75*6 / CHS88.9X3.2 / HEB200 / IPE450 / Z200/2.5 / PL20 / PL30` 与 `S440J2H / S355JR` 存在。
3. **分批建模**：一次 `tekla_create_beams` 不超过 200 根，且**实际对话时建议一批只发 8–15 根**（长 prompt 容易让模型输出被截断）。板件一律用 `tekla_create_plate` 逐块建。
4. **校验**：`tekla_get_model_summary`（对象数、总重、按 class/name 统计）+ `tekla_list_objects {limit:500}`（逐件 bbox 核对）。
5. **保存**：`tekla_save_model {apply:true, comment:"英文说明", expectedModelPath:"<模型目录>"}`；确认返回 `outcome=committed` 且目录里 `<Name>.db1` 修改时间更新。
6. **出图/截图**：见 §7。

> 助手设置建议：批量建模时 `ConfirmWrites=false`、`MaxToolRounds=30`；平时保持 `true`。

## 2. 建筑尺寸与轴线

| 项 | 值 |
| --- | --- |
| 总长（X） | 18000：柱列 X=0、18000；屋脊 X=9000（两坡各 9000） |
| 总宽（Y） | 18000：4 榀刚架 Y=0、6000、12000、18000（柱距 6000 ×3） |
| 柱顶标高 | 6000 |
| 屋脊标高 | 6900（坡度 1:10 = 900/9000） |
| 轴网名 | `AXIS`：X 轴 1=0 / 2=9000 / 3=18000；Y 轴 A=0 / B=6000 / C=12000 / D=18000；标高 0 / 6000 / 6900 |
| 材料 | 统一 `S440J2H`；柱脚底板 `S355JR` |

## 3. 五组主体构件（41 根，助手对话里实际用过的 prompt）

### 3.1 门刚柱 GZ（8 根，class 1）

截面 `HEB300`，轴线在柱顶/截面外侧。X=0 与 X=18000 两列，Y=0/6000/12000/18000 四行，Z 0→6000。

| 组 | start → end | 说明 |
| --- | --- | --- |
| 1 | `(x, y, 0)` → `(x, y, 6000)`，x∈{0,18000} | 柱 HEB300 实际占 X `0..300` / `18000..18300` |

> 助手 prompt 原文（节选）：「用 tekla_create_beams（apply=true）创建 8 根钢柱：kind=column，截面 HEB300，材料 S440J2H，class=1，名称 COLUMN。X=0 与 X=18000 两列，Y=0、6000、12000、18000 四行；每根 start=(x,y,0)，end=(x,y,6000)。」

### 3.2 门刚梁 GL（8 根，class 2）

截面 `IPE400`，每榀两根斜梁，轴线走坡顶：(0,y,6000)→(9000,y,6900)→(18000,y,6000)，y∈{0,6000,12000,18000}。

> prompt 原文：「在 Y=0、6000、12000、18000 四个轴线，每轴两根：第一根 start=(0,y,6000) end=(9000,y,6900)，第二根 start=(9000,y,6900) end=(18000,y,6000)。」

### 3.3 柱间支撑 ZC（8 根，class 3）

截面 `L90*8`。X=0 和 X=18000 两个柱列；在 Y 段 0–6000 与 12000–18000 两段，每段交叉（X 形）：

```
对 x ∈ {0, 18000}：
  (x, 0, 0)     → (x, 6000, 6000)
  (x, 6000, 0)  → (x, 0, 6000)
  (x, 12000, 0) → (x, 18000, 6000)
  (x, 18000, 0) → (x, 12000, 6000)
```

### 3.4 屋面水平支撑 SC（8 根，class 4）

截面 `L75*6`。在 Y 段 (0,6000) 与 (12000,18000) 内，两坡各交叉：

```
对 (ya, yb) ∈ {(0, 6000), (12000, 18000)}：
  (0, ya, 6000)   → (9000, yb, 6900)
  (0, yb, 6000)   → (9000, ya, 6900)
  (9000, ya, 6900)→ (18000, yb, 6000)
  (9000, yb, 6900)→ (18000, ya, 6000)
```

### 3.5 刚性系杆 XG（9 根，class 5）

截面 `CHS88.9X3.2`。三排，每排沿 Y 分 3 段（0–6000 / 6000–12000 / 12000–18000）：

| 排 | 位置 |
| --- | --- |
| 柱顶 A（X=0） | `(0, y, 6000)` 沿 Y 三段 |
| 柱顶 B（X=18000） | `(18000, y, 6000)` 沿 Y 三段 |
| 屋脊（X=9000） | `(9000, y, 6900)` 沿 Y 三段 |

## 4. 扩展零件（45 件，class 11–16）

| 代号 | 名称 | 数量 | 类型 / 截面 | 位置（关键尺寸） | 建议脚本 |
| --- | --- | --- | --- | --- | --- |
| ZJ | 柱脚底板 | 8 | 轮廓板 `PL30`，600×600 | 顶面 Z=0 → **轮廓平面取 Z=-15**；中心 (x,y)，x∈{0,18000} | `tools/examples/b3_fix_parts.py` |
| LZ | 梁柱节点端板 | 8 | `PL20`，460(Y)×800(Z) | 外翼缘外侧：左柱 X=0 → 中面 X=-10；右柱 X=18300 → 中面 X=18310；Z 5700..6500 | 同上 |
| LL | 梁梁节点端板 | 4 | `PL20`，460(Y)×460(Z) | X=9000（中面即 X=9000），Z 6480..6940，Y=y±230 | `tools/examples/b4_ll_grid.py` |
| NT | 牛腿 | 8 | 梁 `HEB200`，长 800 | 轴线 = 顶面 Z=4500：左柱 `(0,y,4500)→(800,y,4500)`，右柱 `(18000,y,4500)→(17200,y,4500)` | `b3_fix_parts.py` |
| DCL | 吊车梁 | 6 | 梁 `IPE450`（高 450） | 轴线 Z=4950 → 底 Z=4500 坐在牛腿上；X=700 与 17300，沿 Y 分 3 段 | 同上 |
| LT | 屋面檩条 | 11 | 梁 `Z200/2.5`，`position.rotation="TOP"` | X=1500,3000,…,16500（步长 1500）；z = 屋面标高 +200，屋面标高 = 6000+0.1·x（x≤9000）或 6000+0.1·(18000−x)；沿 Y 0→18000 | 同上 |
| — | 轴网 | 1 | C# `Grid` | 见 §5 | `b4_ll_grid.py` |

> 未做（按作业要求省略）：加劲肋、垫板、螺栓孔、万能垫、牛腿底座垫板、焊缝。

**批量建梁的调用样例**（JSON 对应 `tekla_create_beams` 的 `beams` 数组）：

```json
{"beams": [
  {"kind": "beam", "name": "NT", "class": "13", "profile": "HEB200", "material": "S440J2H",
   "start": {"x": 0, "y": 0, "z": 4500}, "end": {"x": 800, "y": 0, "z": 4500}},
  {"kind": "beam", "name": "DCL", "class": "15", "profile": "IPE450", "material": "S440J2H",
   "start": {"x": 700, "y": 0, "z": 4950}, "end": {"x": 700, "y": 6000, "z": 4950}},
  {"kind": "beam", "name": "LT", "class": "16", "profile": "Z200/2.5", "material": "S440J2H",
   "start": {"x": 1500, "y": 0, "z": 6350}, "end": {"x": 1500, "y": 18000, "z": 6350},
   "position": {"rotation": "TOP"}}
], "apply": true, "expectedModelPath": "C:\\TeklaStructuresModels\\MyModel"}
```

**建板的调用样例**（每块一次 `tekla_create_plate`）：

```json
{"contour": "-300,-300,-15; 300,-300,-15; 300,300,-15; -300,300,-15",
 "profile": "PL30", "material": "S355JR", "name": "ZJ", "class": "11",
 "apply": true, "expectedModelPath": "C:\\TeklaStructuresModels\\MyModel"}
```

## 5. 轴网（C# 脚本）

`Grid.CoordinateX/Y` 是**轴间距语法**（间隔数组），`CoordinateZ` 是绝对标高。先删旧 Grid 再插新的：

```csharp
using System;
using Tekla.Structures.Model;
var m = new Model();
var sel = m.GetModelObjectSelector();
var it = sel.GetAllObjectsWithType(ModelObject.ModelObjectEnum.GRID);
int removed = 0;
while (it.MoveNext()) { var gg = it.Current as Grid; if (gg != null && gg.Delete()) removed++; }
var g = new Grid();
g.Name = "AXIS";
g.CoordinateX = "0 9000 9000";      // → 0, 9000, 18000
g.CoordinateY = "0 6000 6000 6000"; // → 0, 6000, 12000, 18000
g.CoordinateZ = "0 6000 6900";
g.LabelX = "1 2 3";
g.LabelY = "A B C D";
g.LabelZ = "0 6000 6900";
bool ok = g.Insert();
m.CommitChanges();
return "removed=" + removed + "; inserted=" + ok + "; id=" + g.Identifier.ID;
```

流程：`tekla_check_csharp {code}` → 取 `checkId` 与 `codeSha256` → `tekla_run_csharp {checkId, expectedSha256, allowMutations:true, expectedModelPath, timeoutSeconds}`。

## 6. 结果核对基准

`tekla_get_model_summary`（完整版参考值）：

| 项 | 值 |
| --- | --- |
| totalObjects | ≈ 168（含轴网/辅助对象） |
| totalWeightKg | **17859.3**（仅 41 根主构件时为 12123.8） |
| 按 name | GZ 8 / GL 8 / ZC 8 / SC 8 / XG 9 / ZJ 8 / LZ 8 / LL 4 / NT 8 / DCL 6 / LT 11 = **86 个实体零件** |
| 按 class | 1:8 2:8 3:8 4:8 5:9 11:8 12:8 13:8 14:4 15:6 16:11 |
| 按 profile | HEB300 8 / IPE400 8 / L90*8 8 / L75*6 8 / CHS88.9X3.2 9 / PL30 8 / PL20 12 / HEB200 8 / IPE450 6 / Z200/2.5 11 |

核对命令：`python tools\query_model_state.py`（连接信息 + 摘要 + 按 name/profile/class 分组）。

## 7. 视图与阶段截图

**调整视角（人工/自动化）**：点击视图区 → `Ctrl+P`（切 3D）→ 滚轮缩放（`tools/pyui.py` 或 ctypes `mouse_event(0x0800, ±120)`）→ 方向键或 `Ctrl+R` 旋转 → 保存模型。

**阶段截图（6 张，对应作业 (1)-(4)/(5)/(6)/(7)-(9)/(10)/整体）**：

1. 复制完整模型到 `Stages\PF_S1..S4`（同时改 `<Name>.db*` 文件名与 XML `<Name>`）；
2. `tekla_open_model {modelFolder, apply:true}` 逐个打开；
3. 按 class 删后续阶段：S1 删 `3,4,5,13,14,15,16`；S2 再保留到 NT（删 `3,4,5,14,15,16`）；S3 删 `3,4,5,15,16`；S4 删 `16`；完整模型拍整体与屋面局部；
4. `tekla_delete_objects` 之后 `python tools\stage_shot.py <输出png> <滚轮档数> <锚点x> <锚点y>` 或手写滚轮+`tools/shot.py` 裁剪。

本次成果图见 `docs/images/01…06`。

## 8. 常见报错与处理

| 报错 / 现象 | 处理 |
| --- | --- |
| `tekla_create_beams` 里 `kind:"plate"` 返回 `createdCount: 0`、`errors` 一堆 | 板改用 `tekla_create_plate` 逐块建 |
| 板位置整体偏了半个板厚 | 轮廓平面是中面；顶面 Z=0 的 30 厚板轮廓应取 Z=-15 |
| 梁"飘"在屋面上方 / 埋进柱里 | 梁轴线在截面顶：轴线 Z 应等于期望的顶面标高；柱占轴线 +X 侧 |
| 端板贴着柱但差 150 mm | 柱 HEB300 占 X 0..300（右列 18000..18300），端板要贴在外翼缘 X=0 / 18300 之外 |
| 檩条方向躺平 | `position.rotation = "TOP"` |
| 轴网挤在一起 | `CoordinateX/Y` 写成了绝对坐标，改成间距语法 |
| 助手回答写到一半停了 | 拆分指令（一次一批构件），`MaxToolRounds` 调大到 30 |
| 保存返回 `Tekla refused ModelHandler.Save()` | 模型 db1 损坏，见 TEKLA_NOTES §3（新建模型重建） |
| 切换模型后工具报错 | `tekla_open_model` 会换模型；切回后用 `tekla_get_connection_info` 确认 `modelPath` |

## 9. 改成别的尺寸

所有坐标都由 6 个参数决定：`LX=18000`（总长）、`LY=6000`（柱距，榀数 = 4）、`XT=9000`（屋脊 X）、`H=6000`（柱顶）、`R=900`（脊高差）、以及零件尺寸表。把 §3/§4 的公式用这几个量改写即可；`tools/examples/` 里的脚本目前是**硬编码 18×18 m**，复用前先参数化。
