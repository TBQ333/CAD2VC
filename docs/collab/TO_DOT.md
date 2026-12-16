# TO_DOT — `CAD2VC-007`（P0 紧急修复：根治 VC 5.2 真机卡加载 + 真图一键出 3D 墙/柱/围栏/设备 + 强制真机自测）

- **Project**: `CAD2VC`（`J:\CAD2VC`；老仓库 `J:\VC` 仅供只读借鉴，**严禁改动 `J:\VC` 任何文件**）
- **Task**: `CAD2VC-007`（P0 真机卡加载根治 + 三维落位打通 + 真机实测闭环）
- **Status**: `ASSIGNED`
- **Boss Requirement**: **修完必须亲自在真实 Visual Components 5.2 里安装/跑通实机测试并附证据**（严禁再以 `NOT_RUN` 仅靠模拟窗交差！）；第一优先级仍是 **三维摆放正确度**！

---

## 一、老板 VC 5.2 实测 `CAD2VC-006` 的实锤发现

- **已验证突破**：`CAD2VC-006` 已彻底消灭 `INCOMPLETE_SOURCE`！真实 321 万图元大厂房 DWG（`entityCount = 3,216,897`）仅耗时 **28.1 秒**即输出 `coverage: COMPLETE` 蓝图（`walls: 202`、`columns: 193`、`deviceIslands: 404`、`volumes: 406`）。
- **但实机暴露 4 个必须彻底根治的阻塞问题**：
  1. **卡死元凶 1（全盘单线程暴力解压 24,775 个 `.vcmx` ZIP）—— `vc_plugin/vc_host.py:108-145` & `session.py:185-188`**：
     - 点“一键安全布置”时，`index_local()` 调用 `discover_assets()` 遍历本机 VC 5.2 目录（`Models\Components` 4,843 项 + `eCatalog\Cache` 19,932 项 = **24,775 个文件**），单线程逐个打开 ZIP 解析 `model.xml`，烧掉 **380 秒（6+ 分钟）CPU** 并把 `session.py` 卡死在「核验本机设备索引」——哪怕蓝图里 `equipment = 0`！
  2. **卡死元凶 2（VC 5.2 真机调度器与面板刷新卡死）—— `vc_plugin/scheduler.py:21-54` & `cmd_CAD2VC.py`**：
     - `blueprint.v1.json` 早在 20:42:13 写完，VC CPU 早已归零空闲，但界面仍停留在“加载中”未刷完。必须彻底排查并修复 `SetTimer(None, 0, 30, _dispatch)` 在真实 VC 5.2 WPF 宿主中的回调失效/线程不匹配/面板不刷新问题！
  3. **一键布置“0 件落位”痛点**：
     - 真实图已检出 **193 根周期柱（含 `G155` 一组 191 根）与 202 段墙体**，但因为 2D 图纸天然未标注墙高（`height_unconfirmed`）及局部冲突，全部停在 `ASSUMED_PREVIEW`（`VERIFIED = 0`），导致点“一键安全布置”一件都不摆，且面板缺乏**「一键确认并布置全部预览结构（墙/柱/围栏）」**入口（不可能让用户手工输入 188 次组 ID！）。
  4. **真图围栏与设备产出为 0（`fences: 0`、`openings: 0`、`equipment: 0`，`RED_UNRESOLVED: 1205`）**：
     - 404 个设备岛已检出却产出 `0 围栏 / 0 设备`，需结合最新本地只读诊断蓝图（`%LOCALAPPDATA%\CAD2VC\runs\cad2vc-07ut1r04\blueprint.v1.json`，脱敏不入仓）查清为何 `Spaces.cs` / `EquipmentRecognition.cs` 对真图围栏与设备全部拒认，按**摆放正确度第一优先级**合理放开真围栏、真门洞与高置信重复设备族识别（严禁误放板条箱成 AGV 或把输送线外框误放成假围栏）。

---

## 二、本单 5 项硬改造目标

1. **秒级本机资产索引（彻底禁止全盘暴力解压 24,775 个 ZIP！）**：
   - 当蓝图无待装配设备（`equipment == 0`）时，**完全跳过资产扫描（0ms）**；
   - 有待装配设备时，优先直接秒读持久化的轻量本地索引缓存（支持用户指定或自动只读兼容现有 `schema=3` `asset_index.json` 缓存，以及仅对本次蓝图实际命中的几十个 `vcid` 按需增量核验），绝不在按钮点击后同步/阻塞扫盘 2.4 万个 ZIP！
2. **根治 VC 5.2 真机定时器与面板状态实时刷新**：
   - 排查并修复 `scheduler.py` 在真实 VC 5.2 WPF 宿主中无法可靠触发/停止/刷新的问题（例如改用绑定真实隐藏消息窗口 `HWND` 的 `SetTimer(hwnd, ...)` 或 VC 5.2 真机实测验证可靠的宿主 UI 线程回调机制），并在每次状态变化时保证 `CAD2VC 状态`、摘要与右下角 HUD 实时同步，彻底告别假死卡加载！
3. **打通真图“看得见摸得着”的三维一键布置体验**：
   - 在合理保证安全的前提下：对高置信的双线/填充实测墙与周期柱网（仅缺默认层高且无致命硬冲突）明确允许默认高度布置或提供清晰的**「一键布置全部安全预览结构（墙+柱+围栏）」**按钮（带清晰默认层高提示与一键撤销/清场），不再逼用户输入 188 次组 ID！
4. **打通真实大厂房图的围栏、开口与高置信设备识别**：
   - 诊断 `cad2vc-07ut1r04` 为何 404 个设备岛下 `fences=0 / openings=0 / equipment=0` 及出现 1,205 个 `LOCAL_UNSUPPORTED_INSERT` 红灯（例如把无关普通注释/图框块也打成红灯组），在守住**摆放正确度第一优先级**的前提下，让真实大厂房图能够准确识别出外墙/内墙、柱网、安全围栏与高频高置信设备，且红灯问题聚焦真正高价值异常。
5. **【老板硬要求】重打 4 份便携包并亲自在真实 VC 5.2 上跑通端到端实机自测！**：
   - 修完重打 `J:\CAD2VC\dist\` 4 份便携包后，**在避开其他项目前台冲突的前提下，亲自在真实 VC 5.2 中验证**：
     1. 面板加载与「分析图纸」正常完成、**零卡加载**、状态与摘要实时更新；
     2. 「一键布置」真正在 VC 5.2 三维视口里摆出墙体、柱网、围栏/设备（无黑屏、无穿模失控、可一键清空恢复空白场景）；
     3. 附真实 VC 5.2 运行日志、落位统计与视口截屏证据（放本地私有日志目录，绝不把私有图纸或截屏提交入 Git！），更新 `docs/collab/TO_GEMINI.md` 为 `Status: READY_FOR_GEMINI` 交主控终审合入 `main`。

---

## 三、主控架构评审补充红线与源码级雷区清单（确保 1 轮根治、零返工）

主控已完成 `vc_plugin/`、`engine/`、`tools/`、`benchmarks/`、`J:\VC`（只读借鉴）以及本机只读诊断蓝图（`%LOCALAPPDATA%\CAD2VC\runs\cad2vc-07ut1r04\blueprint.v1.json`，脱敏不入仓）的深度核查，除上述显性根因外，已将 **0 `VERIFIED`、66 处 3D 冲突、0 围栏 / 0 设备、1,205 红灯与真机首跑风险** 全部定位到具体文件与行号，本单必须按以下红线一并根治：

1. **秒级按需本机资产索引（彻底告别按钮点击后扫 24,775 个 ZIP —— `vc_plugin/cmd_CAD2VC.py:168-170` / `session.py:185-188` / `vc_host.py:108-145, 282-309`）**：
   - **禁止按钮点击后无条件扫盘**：删除 `cmd_CAD2VC.py:168-170` 在引擎跑完前提前全盘 `discover_assets()` 的做法。
   - **0 设备 0ms 零阻塞**：蓝图落盘且通过校验后，仅当本次待落位批次实际包含 `role == "equipment"` 时才提取去重后的 `needed_vcids` 集合进行资产解析；若 `needed_vcids` 为空（`equipment == 0`），直接 **0ms 跳过**，`session.py:185` 不得再等待后台扫盘！
   - **有设备时秒级解析 + 保持零盲信校验**：
     - 显式面板 JSON 仍严格优先且失效时不静默回退（保住 W4 单测 `test_automatic_scanning_cached_per_host_and_override_does_not_fall_back`）；
     - 留空时按优先级秒读：① 持久化轻量本地索引缓存（如 `%LOCALAPPDATA%\CAD2VC\asset_index_cache.json`）与包内 `config/asset_index.json`（兼容 `schema=3` `asset_index.json`）；② VC 5.1/5.2 官方 `%PUBLIC%\Documents\Visual Components\<ver>\.eCat\catalog.xml`（仅 ~8.7 MB，实测含 4,478 条 `<VcId>`/`<File>`，解析 < 0.3s；注意仅用 `urllib.parse.urlsplit` 判断 `url.scheme == "file"` 并 `unquote`，**Python 源码中严禁出现盘符硬编码或 `file://` 字面量**，以免触发 `tools/audit_packages.py` `SENSITIVE_TEXT` 审计失败！）；③ 仅对本次蓝图真正命中的少量 `needed_vcids` 调用 `_validate_model` 验 `model.xml`（`VCID` + `ModelType`）并落盘增量缓存，严禁再逐个解压遍历 24,775 个无关 `.vcmx` / `eCatalog\Cache` 文件（`discover_assets(roots)` 保留签名兼容 W4 单测，但主流程不再全盘扫 2.4 万个文件）。

2. **根治 VC 5.2 真机调度器假死、面板状态刷新与首次实机验证 `VcHost` SDK（`vc_plugin/scheduler.py` / `cmd_CAD2VC.py` / `vc_host.py` / `session.py`）**：
   - **替换易在 WPF 宿主失效的无窗口定时器**：`scheduler.py:54` 将无窗口 `SetTimer(None, 0, interval_ms, _dispatch)` 升级为绑定**真实隐藏消息窗口 `HWND`**（如 `HWND_MESSAGE` 隐藏消息窗口 + 持久模块级 `WNDPROC` 派发 `WM_TIMER`），或在真实 VC 5.2 实测验证 100% 稳定触发、停止与防重入的 UI 线程调度机制。
   - **消灭异常静默吞没与状态黑盒**：
     - 修复 `scheduler.py:68-71` 捕获异常后只记 `self.error` 并静默 `stop()` 导致界面永远停在「后台分析中」的隐患——任何回调/刷新异常必须同步回写 `CAD2VC 状态` 与本地诊断日志并安全收尾；
     - 面板按钮回调显式 `return False`（对齐 `J:\VC\plugin\cmd_CADAutoLayout.py:517` 在 VC 5.2 的实机惯例）；
     - 在 `READING`、按需资产解析、`PLACING` 各阶段把明确中文阶段与进度实时更新到 `CAD2VC 状态`、右下角 `ProgressHud` 与本地脱敏运行日志（`%LOCALAPPDATA%\CAD2VC\runs\last_run.log`，仅记阶段/计数/耗时/错误码，不写任何私有图纸路径）。
   - **真机首次全链路校验 `VcHost` 原生 API 与流畅分批**：
     - 注意 `vc_host.py` 的 `world.createComponent`、`ref.IsValid`、`ref.Parent == world`、`ref.World == world`、`TRIANGLE_SET`（`addPoint`/`addTriangle`/`mesh.update()`/`g.setModified()`）、`WorldPositionMatrix` 回读、`Visible`、`LayoutModified`、`delete()` 此前**从未在真实 VC 5.2 上执行过一次**！本次真机实测必须逐项跑通并修平任何真实 VC 5.2 Python 3 API 细微差异；
     - 同时评估 `session.py:210` 的 `step(max_items=1)`：400 件 × 4 阶段在 `max_items=1` / 30ms 下需 ~48 秒，可在不破坏 W4 单测的前提下提升为有时间上限的微批（如 `step(max_items=8, budget_ms=8)`），兼顾秒级丝滑装配与零黑屏；为墙/柱/围栏附加轻量易辨识材质（安全降级，材质 API 不可用时不阻断装配），让三维成果一眼清晰可见。

3. **实锤解剖 `cad2vc-07ut1r04` 的 4 条「0 `VERIFIED` + 66 处 3D 自冲突」源码级根因（`engine/` + `vc_plugin/blueprint.py`）**：
   主控解剖 321 万图元真实蓝图证实：**全部 178 个零红灯干净墙/柱组之所以 0 `VERIFIED`，以及 66 处 3D 冲突（含 52 处涉及 `G155`）**，均由以下 4 处精准源码缺陷引起：
   - **缺陷 3a — 巨型 `UNSUPPORTED_INSERT` 包络吞噬整厂导致 178 个干净组全部拒晋 `VERIFIED`（`LostInsertBounds.cs:155-159` + `Commitment.cs:11-28`）**：
     - 实测真图含 `527` 个 `UNSUPPORTED_INSERT`（图框/大范围裁剪块/非零 Z 参考块），其保守 AABB 落入 `plan.Obstructions` 后覆盖整张 850m×163m 厂房，使 `Commitment.cs:12,24,26` 的 `obstacles.Query(b).Any()` 把全部 178 个干净墙/柱组一刀切打回 `ASSUMED_PREVIEW`（且同样会在 `EquipmentRecognition.cs:56` 封杀设备）！
     - **必须改造**：对 `SpatialFilter != null` 尽量读取真实裁剪边界（而非未裁剪全定义巨型包络）；对超出合理局部尺寸（例如图框/全厂级非实体容器）的 `UNSUPPORTED_INSERT`，不得生成吞噬整厂的实心 `Obstructions` 方盒连坐远端清晰墙/柱（改为精确局部子实体核验或仅对真正局部冲突区留局部红灯），同时 100% 保住 `TopologyChecks.cs` 的 `OpeningWithArray` / `nearClip` / `ExhaustedTail` 局部障碍阻断门禁！
   - **缺陷 3b — 同心复合柱重复产出导致 `G155` 内部 30 处 `dist = 0.0mm` 自冲突（`Spatial.cs:79-146`）**：
     - 66 处 3D 冲突中有 **30 处**是完全同心（`dist = 0.0mm`）的 `rect 1200×1200` 柱墩 + `circle Ø590` 内芯圆被同时输出到 `G155`！
     - **必须改造**：在 `Columns()` 聚类产出前对同心/内含重叠候选截面去重（保留外包络结构柱并合并溯源 ID，绝不在同一坐标重叠摆两根柱）。
   - **缺陷 3c — 周期柱贴墙未扣减（22 处柱-墙冲突）+ 同墙双产（14 处墙-墙冲突）+ 重合线误静音（119 处 `DUPLICATE_SOURCE`）**：
     - `Joints.cs:8-11` 跳过 `occupied.Contains(section.Center)` 导致所有周期柱网柱 `Embedded = false`，`Assembly3dWalls.cs:9-10` 不对其扣减墙体，造成 **22 处**柱-墙穿模；需把与墙体相交的周期柱也纳入 `Embedded` 扣减（严守高低置信度不混切规则）；
     - `Walls.cs:71-167` 对与已检出 `hatch_solid` 同轴重合的 `medial_axis_double` 与 `single_line_room` 边做同源去重，消除同墙双产引发的 **14 处**墙-墙穿模与 `PLANAR_WALL_OVERLAP` 红灯；
     - `PreTopology.cs:74-79`：完全同端点同线宽的重复线段（已计入 `infoCounts["EXACT_EDGE_DUPLICATE"]`）去重保留 1 条即可，**不得把保留的那 1 条也加入 `ambiguousIds` 静音并毁掉墙线产生 119 个 `DUPLICATE_SOURCE` 假红灯**（仅真正的 `Id` 碰撞才计入 `ambiguousIds`）。
   - **缺陷 3d — 解除 `authorize_group` 全局冲突连坐 + 面板新增「一键布置全部安全预览结构」（`vc_plugin/blueprint.py:439-446` / `session.py` / `cmd_CAD2VC.py`）**：
     - `blueprint.py:443` 当前写死 `self._assembly["threeDimensionalClashes"] == 0`，导致任意 1 处无关预览组冲突就封死其余全部 187 个干净预览组；应改为**精确校验目标组自身（及与已落位组之间）无 3D 冲突、无本组 RED 问题**（不破坏 W4 单测）；
     - 在 `session.py` 与 `cmd_CAD2VC.py` 提供**「一键布置全部安全预览结构（墙+柱+围栏）」**入口（仅批量确认无本组冲突、无本组红灯的 `ASSUMED_PREVIEW` 墙/柱/围栏组，面板明确提示采用默认高度且可一键撤销/清空），同时保证真实图经 3a~3c 修复后，高置信墙/柱/围栏本身即可正常晋级 `VERIFIED`，让**「一键安全布置」**直接出 3D 主体结构！

4. **真实大厂房图围栏/开口/设备识别与红灯降噪（守住摆放正确度第一优先级）**：
   - **围栏（`Spaces.cs:88-167`，当前 `fences = 0` / 90 个 `AMBIGUOUS_ISLAND_EDGE`）**：诊断 90 处候选被拒的真实几何条件（多设备合并工位岛包络、净距区间、非 4 边孤立多段线立柱如 `Solid`/小块立柱、模数化围栏段节律等），在不把输送线外框或 5S 地面划线误判为围栏（既有反例测试 100% 保持通过）的前提下召回真实安全围栏（有实测立柱/门证据者晋级 `VERIFIED`，其余排除输送线/划线的干净围合候选降为可一键确认的 `ASSUMED_PREVIEW`）。
   - **设备（`Decode.cs:172-173` / `EquipmentOccurrence.cs:22,34` / `EquipmentRecognition.cs:152`，当前 `equipment = 0`）**：修复 `EquipmentOccurrence.cs:34` 对小圆孔按 16~128 边暴力离散撑爆 `2048` 边上限误报 `LOW_INFORMATION` 的问题，并核查块内常规装饰弧/线宽误将 211 件大族一刀切为 `INCOMPLETE_SHAPE` 的问题；**严守精度红线**：严禁放水 `blueprint.py` 的 `matchScore >= 0.95` / `matchMargin >= 0.10` 或弱化 `Compatible()` 防托盘/料箱变 AGV 黑名单，对镜像块（`REFLECTION_UNSUPPORTED`）及无高置信官方型号匹配的非标定制设备坚决保持克制留空！
   - **红灯降噪**：消除 `DUPLICATE_SOURCE`（119）误报，并将密集非墙体平行线（输送线/桥架/楼梯等）刷爆的 `742` 条 `AMBIGUOUS_MULTI_RAIL` 合理按局部瓦片聚合或降级为诊断信息，让面板摘要一眼可读。

5. **强制门禁、重打 4 包与真实 Visual Components 5.2 真机自测闭环（零妥协！）**：
   - **离线门禁**：保持 9/9 封存样图回归全绿、`CAD2VC.exe selftest` + 新增回归覆盖上述全部缺陷（同心柱去重、周期柱嵌墙扣减、填充/双线同墙去重、重复线不误静音、巨型裁剪块不连坐整厂、0 设备 0ms 跳过扫盘、`catalog.xml` 秒级按需验证、预览组确认不连坐无关冲突）、`w4_tests.py` + `w5_audit_tests.py` + `audit_packages.py` + 双 Python（3.11.6 / 3.14.7）隔离冷安装全绿；建议沿用现有 10 个 `vc_plugin/*.py` 文件，若增删文件必须同步三处打包/审计/安装脚本白名单。
   - **重打 `J:\CAD2VC\dist\` 4 份便携包**（覆盖前保留旧包备份于 `benchmarks/out/cad2vc-007-backup/`，同步更新 `dist/PACKAGES_MANIFEST.json`）；
   - **真机实测 Visual Components 5.2（禁止再写 `NOT_RUN`！）**：
     - 错峰使用本机真实 VC 5.2（避免与收藏馆 Unity 等前台窗口冲突），使用刚打好的 `CAD2VC-VC5.2-Full-Portable.zip` 真实装包；
     - 端到端实测至少覆盖「合规合成测试 DWG + 本机真实大厂房 DWG（仅留本地私有目录 `%LOCALAPPDATA%\CAD2VC\native_vc52_qa\`，绝不入 Git！）」，实证记录：**分析零卡死、本机资产索引 0ms/秒级、状态与摘要实时刷新、VC 5.2 三维视口真实摆出墙体/柱网/围栏（无黑屏/无穿模失控）、一键清场 100% 恢复空白场景**；
     - 将脱敏后的真机实测数据（耗时、各角色实落件数、清场结果、本地视口截屏文件名核验说明）、`TestedCommit`、`TestedTree` 与 4 包/报告 SHA-256 写入 `docs/collab/TO_GEMINI.md`（`Status: READY_FOR_GEMINI`），提交至 `dot/work` 通知主控终审！
