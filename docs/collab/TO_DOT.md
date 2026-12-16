# TO_DOT — `CAD2VC-008`（真图摆放正确度深度攻坚：清零 577 假红灯 + 释放 181 柱网 + 打通 93 处围栏、多线墙与镜像设备）

- **Project**: `CAD2VC`（`J:\CAD2VC`；老仓库 `J:\VC` 仅供只读借鉴，**严禁改动 `J:\VC` 任何文件**）
- **Task**: `CAD2VC-008`（真实 321 万图元大厂房摆放正确度攻坚 + 面板体验净化）
- **Status**: `ASSIGNED`
- **First Priority**: **真实工厂 DWG 的三维摆放正确度（墙 + 柱 + 围栏 + 门洞 + 设备齐整准确落位，告别满屏 577 假红灯）**

---

## 一、`CAD2VC-007` 真机复测好消息 & 暴露的 5 个真实精准度痛点

老板刚在真实 VC 5.2 跑完 `CAD2VC-007`（日志 `%LOCALAPPDATA%\CAD2VC\runs\last_run.log` + `cad2vc-g0ymc7kn\blueprint.v1.json`，仅本机只读参考绝不入仓）：
- **✅ 已解决**：卡加载彻底根治！`index_ms=0`，321 万图元大厂房总耗时仅 **41.8 秒**（引擎 22.9s + 装配 3.8s），**成功在 VC 5.2 摆出 160 面三维墙体**！
- **❌ 但实测结果离“高质量成品”还有 5 个直接痛点（导致老板以为报错了）**：
  1. **555 个 `RED_UNRESOLVED` / 577 条 `AMBIGUOUS_GEOMETRY` 假红灯把面板刷爆**：
     - 实测红灯构成：`AMBIGUOUS_MULTI_RAIL (199)`、`UNLABELED_CLOSED_FACE (152)`、`AMBIGUOUS_ISLAND_EDGE (93)`、`LOCAL_DENSITY_CAP (30)`、`LOCAL_UNSUPPORTED_INSERT (22)`；
     - 面板摘要把 `G1..G10 RED_UNRESOLVED` 堆在最前，完全没先汇报“已成功布置 160 墙、另有 181 根柱网待布置”，看着像严重报错！
  2. **181 根已识别的周期柱网柱子被卡死在 `ASSUMED_PREVIEW` 一根没摆**：
     - 引擎已经精准抓出 1 整组 `column_grid / 周期截面柱网（181 根柱）`，却因 `CONFIDENCE_INTERFACE_UNRESOLVED`（与相邻墙体交界置信度差异）被拦在自动布置之外！
  3. **93 处设备外围屏障全被误杀，导致 `fences = 0`**：
     - 引擎的设备密度岛已经找到了 **93 处**外缘屏障候选，却因 `FENCE_HULL_OR_CLEARANCE (44)`（硬卡死 `400~2800mm` 边距，真实产线围栏常紧贴 150~400mm 或宽至 3500~5000mm 含操作空间！）和 `FENCE_NO_WITNESS (49)`（硬要求必须同时存在 ≥3 个独立小方柱或摆门弧，而大量厂房围栏画法是虚线/点划线/连续框不画独立立柱！）被全数拒杀成红灯！
  4. **199 处三线/多线墙（`AMBIGUOUS_MULTI_RAIL: 199`）全被抛弃 + `openings = 0`**：
     - 真实工厂图大量存在“双墙皮 + 中心轴线”或“保温三线墙/贴墙线”，`Walls.cs` 遇到同一源边参与 2 条以上平行配对就直接整组判 `AMBIGUOUS_MULTI_RAIL` 丢弃，白白漏掉大批真墙！同时需检查真实图中门洞/卷帘门/通道开口为何 `openings = 0`。
  5. **设备 `equipment = 0`（含镜像块直接一刀拒认 `REFLECTION_UNSUPPORTED`）**：
     - 真实工厂产线存在大量镜像翻转块（左右对称工位/输送线/机器人单元），不能遇到镜像变换直接 `REFLECTION_UNSUPPORTED` 一刀切拒认；需支持 2D 镜像归一化顶视匹配与高频重复块族识别（依然守住严禁板条箱误认 AGV 的底线！）。

---

## 二、本单 5 项精准攻关要求

1. **攻克 `AMBIGUOUS_MULTI_RAIL (199)` 多线/带轴线墙体消歧**：
   - 当某段出现 3~4 条平行线时，不再直接丢弃报红！通过**最外双墙皮包络识别（夹在建筑墙厚 100~500mm 内的外包络，剔除中间辅助轴线/保温线）+ 相邻墙段连通延续性**自动解析出准确墙体中心线与真实厚度，显著提升真墙覆盖率并压低假红灯。
2. **打通 181 根周期柱网的正确落位（处理柱墙交界而不连坐整组！）**：
   - 181 根周期柱网中，即使个别几根柱子与预览墙存在交界，**绝不能因为个别交界把整组 181 根周期柱全部卡死不摆**！实现单柱级嵌墙扣减/让位与按柱隔离，让确证的周期柱网主体直接高精确落位，且与墙体零穿模。
3. **救活 93 处被误杀的真实安全围栏（按摆放正确度优先调优 `Spaces.cs`）**：
   - 结合 `cad2vc-g0ymc7kn` 诊断，科学放宽围栏边距范围（兼顾紧贴设备 150~400mm 与含操作区 2800~4500mm，同时严防把输送线内部框线或远距厂房外墙误当围栏）；
   - 扩展真实围栏佐证通道（除独立小立柱与摆门弧外，纳入**虚线/点划线线型、等距短横节拍、设备岛外缘闭合/半闭合环且位于通道内侧**等真实画法证据），把真围栏准确救活，同时保持对输送线外框 0 误摆！
4. **支持镜像块（Reflection）与高置信设备匹配 + 净化 577 假红灯与面板摘要**：
   - 顶视检索与块族匹配支持 2D 镜像归一化，不再一见镜像块就 `REFLECTION_UNSUPPORTED`；
   - 将普通无文字闭合小框（`UNLABELED_CLOSED_FACE`）、非阻断局部噪音从刺眼的 `RED_UNRESOLVED` 降级为静默/INFO，只把真正影响安全或需要人工拍板的高价值冲突留在红灯队列；
   - 优化 `vc_plugin` 面板 `组与问题摘要` 显示顺序：**置顶清晰汇报「已摆放：墙 X / 柱 Y / 围栏 Z / 设备 W；待确认预览组 N；需关注红灯 M」**，不再用 `G1..G10 RED_UNRESOLVED` 刷屏吓人！
5. **重打 4 份便携包 + 真实 VC 5.2 实机复测**：
   - 全量回归通过后重打 `J:\CAD2VC\dist\` 四份便携包，在真实 VC 5.2 中实测确认**无卡顿、同时摆出墙体 + 柱网 + 围栏（及可用设备）、面板摘要清晰无假红灯刷屏、可一键清场**，附本机实测日志与对比数据（私有图与截屏不入 Git），更新 `docs/collab/TO_GEMINI.md` 交主控终审！

---

## 三、主控架构评审补充红线与源码级雷区清单（确保 1 轮打透、零回退）

> **基线保全说明**：主控已将 `CAD2VC-007` 实机已验证的全部 34 文件代码基线（`614efd6` + `102d6d0`，含真机 41.8s 零卡加载、0ms 资产跳过与 160 面实落三维墙）合入 `main` 并对齐 `dot/work`；本单务必在此基线上增量推进，严禁回退 `CAD2VC-007` 已有成果！

主控已完成 `102d6d0` 源码、`benchmarks/out/cad2vc-007-real-diag/report.json` 与 `cad2vc-g0ymc7kn/blueprint.v1.json` 的逐行核查，将全部 5 项痛点的精确代码根因与不可突破的正确度红线锁定如下：

1. **精准释放 181 根周期柱网（`G23`）—— 实锤 21 处冲突 100% 来源（`engine/Cad007Structure.cs:11`、`Assembly3dWalls.cs:75-84`、`Commitment.cs:25-26`、`Assembly3dConfidence.cs:19`）**：
   - **15 处 `G23` 内部柱-柱自冲突的精确根因**：`cad2vc-g0ymc7kn` 实测全部 15 处柱-柱冲突均为**中心微偏 `1.5mm ~ 43.0mm` 的同一物理柱双轮廓**（如 `1480×1430` 外框包着 `1390×1040` 内框偏 `1.5~17.4mm`、`Ø1200` 与 `1000×1000` 偏 `4.0~28.3mm`、`Ø1250` 与 `Ø1200` 偏 `21.8mm`、`1500×1500` 与 `1500×1377` 偏 `37.1mm`），因 `Cad007Structure.cs:11` 写死 `if (d.Length > .01) return false;`（0.01 mm）导致漏合并！
     - **改造**：在 `ColumnEnvelopes()` 放宽同柱包络合并判据（如物理重迭面积占较小截面 `>= 70%` 且中心距 `<= 0.35 × 较小柱宽` 或 `<= 100mm` 时保留外包络主柱并合并 `sourceIds`），直接清零这 15 处自冲突。
   - **6 处柱-墙冲突的精确根因（其中 5 处竟是「幽灵短墙」反咬柱网！）**：
     - 实测 `W89/W108/W109/W122/W145`（`G586/G605/G606/G619/G641`）被周期柱完全扣减为 `parts.Count == 0` 后，`Assembly3dWalls.cs:79-82` 又强行把未裁剪原轮廓 `outlines[i]` 作为 `Result.Preview` 塞回 `bodies`，结果这 5 个本已被柱吃光的短墙反过来与柱发生 5 处 3D 冲突！第 6 处 `C108` vs `W178 (G674)` 则是 `G23` 被降级后触发的 `CONFIDENCE_INTERFACE_UNRESOLVED`。
     - **改造**：① 当短墙被柱完全覆盖扣减（`parts.Count == 0`）时，绝不再把重叠未裁剪轮廓回填为会与该柱碰撞的实体冲突体（保留安全诊断记录但不连坐柱网）；② **单柱级隔离防连坐**（`Commitment.cs:26` 与 `Assembly3dConfidence.cs:19`）：严禁因 `G23` 181 根柱中有个别几根碰到局部障碍或低置信墙，就把整组 181 根全部降级！将存在局部冲突的个别柱从 `column_grid` 拆出为独立局部复核/预览组，让其余 **170+ 根无冲突周期柱主体直接晋级 `VERIFIED` 一键精确落位**！

2. **救活 93 处设备外围围栏（`Spaces.cs` + `LeafTemplates.cs` + `Decode.cs`，结合 `cad2vc-007-real-diag/report.json` 实锤数据）**：
   - `cad2vc-007-real-diag/report.json` 实证了两条核心堵塞：
     - **`fence_posts.cached_template_not_materialized: 422`**：422 处被 `LeafTemplates` 缓存复用的立柱/小块根本未物化回填进 `posts`（`postIx`），直接造成 `49` 处 `FENCE_NO_WITNESS` 误杀！必须把立柱（30~200mm 闭合小方/小圆或含立柱端子的重复块）在缓存复用时同步物化进 `posts` 索引。
     - **`faces_with_multiple_centers: 42`、`clearance_under_400: 56`、`hull_not_wholly_inside: 90`**：直接造成 `44` 处 `FENCE_HULL_OR_CLEARANCE` 误杀！改造 `Spaces.cs:88-167`：对多设备工位岛按联合包络计算有效边距，将合理净距扩展至 **`150mm ~ 4500mm`**（并允许输送线局部穿过围栏边而不一刀切拒杀整环），同时在 `Decode.cs` 为 `Seg` 传递**虚线/点划线线型证据（解析 `Entity.LineType` 与图层 `Layer.LineType`，排除 `Continuous`）**，放宽 `ModularBoundary` 过严限制（允许带门缺口的模数化围栏段）。
   - **不可突破的防误摆红线**：继续保持对**输送线外框（`Transport` / 贴近设备 `< 150mm` 的机械机身框）**与 **5S 地面划线（`Mark`）**的一票否决，`island-vs-conveyor`、`leaf-text-vs-fence` 与 `TopologyChecks` 输送线反例门禁必须 100% 保持 0 误摆！有立柱/门/虚线/安全标注实证的真围栏晋级 `VERIFIED`，仅围合干净但缺显式立柱/线型佐证的候选降为可一键确认的 `ASSUMED_PREVIEW`（不再打成 93 个 `RED_UNRESOLVED` 刷屏）。

3. **消歧 199 处三线/多线墙（`Walls.cs:119-145`）+ 排查 `openings = 0`（`Spaces.cs:202-215`、`Apertures.cs`）**：
   - **三线/四线墙消歧**：对存在平行重迭的 `pairs` 聚为共轴线束（方向差 `<1°`、总跨度 `<= 550mm`）。若线束为 **3~4 条共支撑平行线**、最外两条墙皮间距在 **`100~500mm`** 且满足 `Ridge` 几何要求、中间仅 1~2 条轴线/保温线（排除 `>=5` 条密集等距平行轨如楼梯踏步/输送滚筒/电缆桥架！），则提取**最外双墙皮包络**作为该段实测墙（支持按相邻已确证墙体延续性优先消歧）；仍无法消歧的多轨聚集（如桥架/楼梯）按瓦片记入 `infoCounts` 或低噪音诊断，不再刷爆 199 条 `RED_UNRESOLVED`。
   - **门洞 `openings = 0` 实锤定位**：`cad2vc-007-real-diag/report.json` 显示图中有 **`7,943` 条 90° 门弧**、`31` 对共轴墙端、`12` 处 **`hinge_radius_mismatch`**！根因是 `Spaces.cs:210` 写死单扇无框门 `Math.Abs(gap - sweep.Radius) <= 30`。扩展 `Hinge()` 支持**对称双开门（双 90° 弧分别铰接于门洞两端、单弧半径 `≈ gap/2` 且扇尖在门中线会合）**及**合理门框扣减余量（如单门 `40~120mm` 门框）**，同时严格保留 `Physical.Blocked` 物理净宽校验与无门弧不虚构门的负例闸门。

4. **2D 镜像块（Reflection）安全支持 + 假红灯净化 + 面板摘要置顶真实落位（严守三维正确度与契约红线！）**：
   - **镜像块支持的三维右手系红线（`EquipmentRecognition.cs` + `EquipmentOccurrence.cs` + `vc_plugin/placement.py`）**：
     - Visual Components 5.1/5.2 原生 `vcMatrix` 必须是**右手正交矩阵（`det = +1`）**，严禁向 VC 注入左手镜像矩阵！
     - 在 `EquipmentRecognition.cs` 中对 `o.Mirrored == true` 增加 2D 镜像归一化比对；**仅当匹配到的官方顶视模型本身在 2D 平面具备对称性**（即镜像后的块轮廓与未镜像官方模型经合法旋转 `q` 对齐后，双向覆盖率与间隔仍满足高置信门禁且无左右手定向歧义）时，以合法右手 `mirrored = false` + 精确 `yawDeg` 产出 `VERIFIED` 设备；对严格左右手非对称零件（镜像后无法用原右手模型准确表达）诚实留空并记清晰诊断，**严禁把非对称设备摆反，严禁放松 `Compatible()` 把托盘/料箱误放为 AGV**！
   - **净化 577 假红灯（注意保住 `ambiguous-anonymous` 封存样图与 W4 回归！）**：
     - `UNLABELED_CLOSED_FACE`（152 条）：真实大厂房里遍地无文字小闭合框，当整图已检出明确建筑主体结构（或面积偏小属于普通工艺/区域框）时，迁入 `INFO` / `infoCounts` 不再生成 152 个 `RED_UNRESOLVED` 假组；**但务必保住 `ambiguous-anonymous` 这类纯匿名大房间无任何其他已确证结构时的 `RED_UNRESOLVED` 门禁（`w4_tests.py:195-202` 与 9/9 封存样图必须全绿！）**。
   - **面板摘要改版（`vc_plugin/cmd_CAD2VC.py` `_overview()`）**：
     - 将 `组与问题摘要` 改为**结果置顶**：先清晰汇报「`已布置：墙 X / 柱 Y / 围栏 Z / 门洞 O / 设备 W`（或当前待落位统计）｜`可确认预览：P 组（M 件）`｜`待关注红灯：R 项`」，随后才附少量高价值异常摘要；**注意把 `tuple(sorted(self.session.placement.managed_counts().items()))` 纳入 `_overview_key` 缓存键**，确保装配完成后摘要立即刷新出真实已摆件数，不再用 `G1..G10 RED_UNRESOLVED` 刷屏！

5. **全量回归门禁 + 重打 4 份便携包 + 真实 VC 5.2 实机验收标准**：
   - 保持 9/9 封存样图回归全绿、引擎 `selftest` 全绿（新增 `CAD2VC-008` 定向回归覆盖：三线/四线墙消歧+≥5 轨拒误建墙、偏心 1.5~50mm 同柱归并、被柱吃光短墙不反咬柱网、单柱隔离不连坐整组柱网、缓存立柱物化+多设备岛/虚线围栏召回+输送线 0 误摆、双开门/带框门识别、对称镜像块右手归一化+非对称镜像块安全留空、面板摘要置顶统计）；
   - `benchmarks/w4_tests.py`、`test_007_session.py`、`test_cad007_ui.py`、`w5_audit_tests.py`、`tools/audit_packages.py` + 4 包 × 双 Python（3.11.6 / 3.14.7）隔离冷安装全绿；严守零盘符硬编码、零 `file://` 字面量、零私有文件/截屏入仓、`J:\VC` 严禁修改；
   - 重打并更新 `J:\CAD2VC\dist\` 下 4 份最新便携包（旧包备份至 `benchmarks/out/cad2vc-008-backup/`，同步更新 `dist/PACKAGES_MANIFEST.json`）；
   - **在真实 Visual Components 5.2 空白场景实机跑通**：安装新版 `CAD2VC-VC5.2-Full-Portable.zip`，只读实测合规合成图 + `b1.dwg`（`sha256: 5e34c46fbea4...`），实证给出 **`CAD2VC-007` vs `CAD2VC-008` 量化对比**（墙/柱/围栏/门洞/设备实落件数、红灯数下降幅度、耗时与 0ms 索引、一键清场复原），本地私有目录留存日志与视口截屏（绝不入 Git），更新 `docs/collab/TO_GEMINI.md`（`Status: READY_FOR_GEMINI`、`TestedCommit`、`TestedTree`、4 包 SHA-256）提交至 `dot/work` 交主控终审！
