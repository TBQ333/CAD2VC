# TO_DOT — `CAD2VC` 全链路成品交付总工单（摆放正确度第一优先级）

- **Project**: `CAD2VC`（`J:\CAD2VC`；老仓库 `J:\VC` 仅供只读借鉴，**严禁改动 `J:\VC` 任何文件**）
- **First Priority**: **摆放正确度（Placement Correctness）为绝对第一优先级！**
  - **老板明确澄清**：这里说的“精度”**不是**只盯着坐标小数点后几毫米的数字游戏，而是 **在 Visual Components 三维场景里最终“摆得对不对”**——核心由 3 条硬标准衡量：
    1. **种类摆对（Right Object）**：墙是墙、柱是柱、围栏是围栏、料架/板条箱绝不摆成 AGV、地面 5S 划线与输送线外框绝不乱摆假墙/假围栏；
    2. **位置与朝向摆对（Right Pose & Continuity）**：落位对准图纸、长宽厚与门洞开口对得上、设备/门扇/输送线朝向不反 90°/180°、墙角与柱墙严丝合缝零穿模；
    3. **少错摆、少漏摆（极低误摆率 + 高真件覆盖）**：绝不为了刷数量往场景里乱塞需要人工事后逐个删的错件，宁缺毋滥（灰区明确标 `ASSUMED_PREVIEW` / `RED_UNRESOLVED` 交由整组确认），但核心墙体、柱网、围栏与主力设备不能大片漏摆！
- **Final Deliverable**: 直接可在 **Visual Components 5.1 / 5.2** 安装运行的一键布厂成品（`J:\CAD2VC\dist\` 四份离线便携安装包 + 实测高精度对比报告），让老板直接装包看成品。
- **Current Wave**: `CAD2VC-002`（Wave 2 / 5）
- **Status**: `ASSIGNED`

---

## 全链路 5 波连续交付路线（每波闭环终验合入 `main` 后自动签发下一波，直达成品！）

### ✅ Wave 1 · `CAD2VC-001`（Phase 0：精度优先双核对决与主引擎定型）— `PASS_MERGED @ fcc6638`
- 已定型 **Track A（纯离线 C# `.NET 8` + ACadSharp 空间拓扑主核，`spatial_offline`）** 为必选主核；6/6 确定性合成图在 `ASSUMED_PREVIEW` 层达到 **36/36 摆对、0 错摆、0 朝向错、0 关键漏件、墙厚 MAE 0 mm**；Track A+B / 老 `J:\VC` 对照 / 真图盲测如实记 `NOT_RUN`，无降低后续门禁。

---

### ▶ Wave 2 · `CAD2VC-002`（当前执行：四大核心结构件高精度攻坚与 `VERIFIED` 自动落位闸门）

#### 核心交付目标（严守摆放正确度第一优先级）
1. **开放高证据 `VERIFIED` 自动落位层（分层精准晋级，绝不盲目放宽）**：
   - **晋级 `VERIFIED` 的硬门槛**：仅当成员具备充分独立几何证据且无冲突时，才将其所属 `group` 与成员状态置为 `VERIFIED`：
     - **实测宽度墙体**：`medial_axis_double` / `wide_polyline` / `hatch_solid`，无多轨歧义冲突、不落入设备岛或输送/5S 标线禁区；
     - **周期柱网与嵌墙柱**：通过非共线 2D 周期柱网（支持非正交旋转厂房）或墙体双面贯穿验证的方柱（`rect`）/ 圆柱（`circle`）/ H 型钢（`h_steel`），且通过 `< 3000mm` 密集货架支脚排斥；
     - **确证安全围栏**：完成叶子设备块剥离后，位于设备作业岛外缘 `[400, 2800]mm` 区间、具备独立支撑证据（立柱节拍 / 安全门洞 / 安全锚点）且未触发输送线外框反证；
     - **确证门窗开口**：关联到有效宿主墙/围栏，具备明确几何/符号见证（门弧、门柱、卷帘/推拉/光幕/穿墙口/窗台证据）且通过净宽下界硬闸门；
   - **严格留在 `ASSUMED_PREVIEW` / `RED_UNRESOLVED` 的灰区**：纯单线推断外墙或中文房间隔断（无实测厚度）、无标签闭合面、多轨歧义区、无独立支撑的围栏候选边——绝不强行自动摆放。
2. **四大核心结构件形态与极端工况补全**：
   - **墙体**：完善不等长/不等厚双线与多线分段、宽多段线（`LwPolyline`/`Polyline2D` 恒宽及分段宽）、`SOLID` / `HATCH` 实体墙边界提取；完善单线外墙与中文房间内隔断（精准排除 5S 地面划线/通道/暂存区/叉车区）；
   - **柱子**：支持非正交旋转厂房的全局 2D 周期柱网拟合与精确 `yawDeg` 朝向，完整覆盖 `rect` / `circle` / `h_steel` 及 `embeddedInWall: true` 嵌墙柱，精准排斥货架支脚阵列与设备小支腿；
   - **安全围栏**：深化叶子设备块归属剥离（含嵌套大容器父块、块内输送线文字干扰）+ 设备作业岛外缘屏障拓扑 + 等距立柱节拍与同锚拐角去重（**保留安全门双侧门柱**），确保 **输送线外框 0 误判 & 紧贴产线真围栏 0 误杀**；
   - **全类型门窗开口与净宽下界硬闸门**：完整覆盖 `blueprint.v1.schema.json` 定义的 8 类开口（`swing_door` / `rolling_door` / `sliding_door` / `open_passage` / `window` / `safety_gate` / `light_curtain` / `conveyor_pass_through`），严控开口中心/净宽下界/宿主归属，强制 **所有门/常开口/安全门/穿墙口 `sillHeightMm == 0`，仅 `window` 允许 `sillHeightMm > 0`**。
3. **跨图与极端硬反例自动化门禁（扩展 `benchmarks/`）**：
   - 保持 Wave 1 原 6 套确定性合成真值零回归（且其中高证据件升级为 `VERIFIED` 通过 committed 层门禁，纯单线房/匿名反例保持 `ASSUMED_PREVIEW` / 拒绝自动落位）；
   - 新增 Wave 2 跨图硬反例确定性基准，至少覆盖：
     1. `wide_polyline` + `SOLID`/`HATCH` 混合墙与多轨歧义墙反例；
     2. 旋转厂房 `rect` + `circle` + `h_steel` 混合柱网 + 密集货架支脚反例；
     3. 全类型门窗开口（含 `window` 窗台 vs `rolling_door`/`sliding_door`/`open_passage`/`light_curtain`/`conveyor_pass_through` 零窗台 + 窄缝非门洞负例）；
     4. 多设备岛嵌套大容器父块 + 紧贴产线斜向真围栏 + 输送线外框反例 + 安全门双门柱保留校验；
     5. 全图 `0` 层 `ByLayer` 同层同色综合极限图。
   - 若期间获得老板授权的本机 `benchmarks/private_dwg/REAL-*.dwg` 与独立人工真值 `REAL-*.labels.json`，同步只读补跑真图盲测；若仍无授权素材，真图 / Track A+B / 老 `J:\VC` 对比继续如实标 `NOT_RUN`。

#### Wave 2 准出硬标准（摆放正确度五维计分）
- **Committed（`VERIFIED`）层**：全部高证据墙/柱/围栏/开口进入 `VERIFIED`，达到 **0 错摆、0 朝向错误、0 高证据关键漏件、0 2D 平面重叠/堵洞/重复围栏**，墙厚 MAE ≤ 20 mm；
- **Including Preview（`VERIFIED + ASSUMED_PREVIEW`）层**：单线外墙/房间等灰区完整召回，**0 错摆**（5S 划线 / 货架支脚 / 输送线外框 / 匿名无证据闭合环一律 0 误摆进 `VERIFIED`）；
- **诚实口径**：3D 穿模继续如实记 `NOT_ASSESSED_3D / null`（留待 Wave 3 实测）；
- **工程与红线**：`.NET Release` 0 errors / 0 warnings；引擎自测与基准评分单测 100% 通过；严格符合 `schemas/blueprint.v1.schema.json`；`vc_plugin/` 与 `J:\VC` 零污染；无私密路径/图纸/大权重入仓；交付时更新 `docs/collab/TO_GEMINI.md` 为 `Status: READY_FOR_GEMINI`（附 `TestedCommit`、`TestedTree`、报告/自测日志/DLL SHA-256 与 15m SVG 路径）。

---

### Wave 3 · `CAD2VC-003`（高精度设备映射 + C# 顶视复用 + VC 三维拓扑预修剪）
- 高频重复块定义一次映射批量克隆；将 `J:\VC` 已脱敏的 **4,311 件官方顶视库（`prebuilt_topview.sqlite`）** 接入 C# 端高速检索，严格高置信度把关（宁缺毋滥，严防板条箱误判 AGV 等低级错认）；
- 在 C# 端完成全部 **VC 5.1/5.2 三维几何预修剪**：墙角 L/T/十字/有界斜角支墙止于主墙面零穿模、门洞绝不填窗台仅窗带窗台、参数围栏非整模数（如 `3370mm`）精确分段且同锚去重柱不删门柱，引入 3D 包围盒/几何穿模实测门禁。

### Wave 4 · `CAD2VC-004`（极薄 VC 5.1 / 5.2 原生插件壳 + 丝滑一键成品）
- 精准借鉴移植 `J:\VC` 精华：纯 `WM_TIMER`（30ms）时间片微批装配防黑屏、相机回读安全校验、纯标准库 Win32 `ctypes` 右下角非阻塞 HUD（零 `tkinter`/第三方库）、`AutoLayout_Managed` 幂等清场与原子回滚；
- 实现零卡顿**整组级确认/纠偏**（外墙环 / 主柱网 / 产线围栏环 / 问题号导航 + 本地 15m SVG 切片，绝不弹重型整图 2D 看图器），打通 VC 一键读 DWG → 精确三维工厂成品全流程。

### Wave 5 · `CAD2VC-005`（全链路端到端精度总检 + 四份离线便携安装包交付）
- 构建并审计 **VC 5.1 / 5.2 完整版与轻量版共 4 份离线便携安装包**（落盘 `J:\CAD2VC\dist\`，内置自包含 C# 引擎，0 私密路径、0 私有图纸、0 权重入仓、中文路径离线冷启校验）；
- 输出《CAD2VC 成品交付与精度对比总览报告》（量化对比老 `J:\VC` 的墙/柱/围栏/设备摆放正确度与耗时提升，标注任何需真机视口确认项），直接交由老板装包验收成品！
