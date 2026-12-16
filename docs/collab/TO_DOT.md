# TO_DOT — `CAD2VC` 全链路成品交付总工单（摆放正确度第一优先级）

- **Project**: `CAD2VC`（`J:\CAD2VC`；老仓库 `J:\VC` 仅供只读借鉴，**严禁改动 `J:\VC` 任何文件**）
- **First Priority**: **摆放正确度（Placement Correctness）为绝对第一优先级！**
  - **老板明确澄清**：这里说的“精度”**不是**只盯着坐标小数点后几毫米的数字游戏，而是 **在 Visual Components 三维场景里最终“摆得对不对”**——核心由 3 条硬标准衡量：
    1. **种类摆对（Right Object）**：墙是墙、柱是柱、围栏是围栏、料架/板条箱绝不摆成 AGV、地面 5S 划线与输送线外框绝不乱摆假墙/假围栏；
    2. **位置与朝向摆对（Right Pose & Continuity）**：落位对准图纸、长宽厚与门洞开口对得上、设备/门扇/输送线朝向不反 90°/180°、墙角与柱墙严丝合缝零穿模；
    3. **少错摆、少漏摆（极低误摆率 + 高真件覆盖）**：绝不为了刷数量往场景里乱塞需要人工事后逐个删的错件，宁缺毋滥（灰区明确标 `ASSUMED_PREVIEW` / `RED_UNRESOLVED` 交由整组确认），但核心墙体、柱网、围栏与主力设备不能大片漏摆！
- **Final Deliverable**: 直接可在 **Visual Components 5.1 / 5.2** 安装运行的一键布厂成品（`J:\CAD2VC\dist\` 四份离线便携安装包 + 实测高精度对比报告），让老板直接装包看成品。
- **Current Wave**: `CAD2VC-004`（Wave 4 / 5）
- **Status**: `ASSIGNED`

---

## 全链路 5 波连续交付路线（每波闭环终验合入 `main` 后自动签发下一波，直达成品！）

### ✅ Wave 1 · `CAD2VC-001`（Phase 0：精度优先双核对决与主引擎定型）— `PASS_MERGED @ fcc6638`
- 定型 Track A（纯离线 C# `.NET 8` + ACadSharp 空间拓扑主核，`spatial_offline`）；6/6 合成基准预览层 36/36（0 错摆 / 0 朝向错 / 0 关键漏件）。

### ✅ Wave 2 · `CAD2VC-002`（四大核心结构件高精度攻坚与 `VERIFIED` 落位闸门）— `PASS_MERGED @ 9169d25`
- 15/15 合成门禁全绿（11 基础图 Committed `89/89`、含预览 `101/101`；4 障碍变体精准拒认）；全 8 类门窗洞与净宽下界闸门闭环。

### ✅ Wave 3 · `CAD2VC-003`（高精度设备映射 + C# 顶视复用 + VC 三维预修剪与 3D 包络零穿模）— `PASS_MERGED @ 3a22678`
- L/T/十字/有界斜角墙体与门窗过梁/仅窗带窗台三维预修剪、嵌墙柱切让、`3370 mm` 围栏 `2000+1370 mm` 分段与门柱保留、零第三方依赖 `winsqlite3` 只读 4,311 件官方顶视检索与高置信防错摆闭环；19/19 主集 Committed `239/239` / 预览 `251/251`、0 错摆 / 0 朝向错 / 0 高证据漏件 / 0 蓝图 3D 包络穿模（559 体）。

---

### ▶ Wave 4 · `CAD2VC-004`（当前执行：极薄 VC 5.1 / 5.2 原生插件壳 + 丝滑一键成品）

#### 核心交付目标（严守极薄纯净度、宿主安全与摆放正确度第一优先级）
1. **纯标准库、零第三方依赖、零几何重算（`vc_plugin/`）**：
   - `vc_plugin/` 全部运行时代码**严禁导入任何第三方 Python 包**（绝不允许 `tkinter`、`numpy`、`PyTorch`、`PIL`、`requests`、`jsonschema` 等），仅允许 Python 标准库 + Visual Components 原生 API（`vcCommand` / `vcApplication` / `vcMatrix` / `vcVector` 等）+ Windows 标准 `ctypes`；
   - 兼容 **Visual Components 5.1 与 VC 5.2（嵌入式 Python 3.14 无 tkinter）** 命令注册与插件加载目录结构（可只读参考 `J:\VC\plugin\` 的命令注册规范，**严禁修改 `J:\VC`**）；
   - **彻底解耦**：绝不把 CAD 解析或顶视搜索塞回 Python！插件通过安全子进程调用外部 C# 引擎（支持单文件 `CAD2VC.exe` 与 `dotnet CAD2VC.dll` 两种发现模式，兼容中文路径与可选只读 `--topview-db`），严格消费 `blueprint.v1.json`（含 `assembly3d.v1`、`fenceSegments`、`equipment`、`groups`、`issues`），并做本地轻量契约与安全路径校验。
2. **精准借鉴移植 `J:\VC` 四大宿主安全护栏（只读借鉴、精简重写）**：
   - **纯 `WM_TIMER`（30ms）时间片微批装配**：参考 `J:\VC` `async_job.py` + `build_animation.py`，严禁在 `app.OnRender` 中重操作导致黑屏闪烁，严禁同步阻塞主线程；实现 `PLACEMENT_BARRIER` 落位成员核验、同型号资产一次加载高效 `clone` 批量摆件、以及安全相机回读校验（防止镜头飞出或黑屏）；
   - **纯标准库 Win32 `ctypes` 右下角非阻塞 HUD**：参考 `J:\VC` `progress_hud.py`，鼠标穿透（`WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_NOACTIVATE`）、高 DPI 适配、避让 VC 面板底部页签，展示当前阶段/进度/已落位件数，零 `tkinter` 依赖；
   - **高精度 VC 资产解析与摆位矩阵（摆放正确度第一优先级）**：参考 `J:\VC` `asset_resolver.py` 精简实现，直接消费 `assembly3d.v1` 预修剪体（墙段/过梁/仅窗带窗台/方·圆·H 型柱/`fenceSegments` 非整模数长度与 `keepStartPost`/`keepEndPost` 门柱保留）及 `equipment`（`vcCatalogHint` + `centerMm` + `yawDeg` + `sizeMm` + `localOffsetMm`）；**资产缺失或置信度未过闸门时严禁胡乱替代摆放（宁缺毋滥，记入清晰诊断/问题项）**；
   - **托管属性幂等清场与原子回滚（只读原件保护）**：插件生成的全部 VC 组件统一写入 `AutoLayout_Managed = True`、`AutoLayout_RunId`、`AutoLayout_GroupId`、`AutoLayout_EntityId` 托管属性；支持一键清场、失败原子回滚与按组撤销，**严禁改动或删除用户场景中任何非托管既有组件**。
3. **零卡顿「整组确认 / 问题号导航 + 本地 15m SVG 切片」闭环**：
   - **严格自动落位闸门**：自动装配**仅落位 `VERIFIED` 成员且必须满足 `assembly3d.automatic3dPlacementAllowed == true`、`inputCoverage == "COMPLETE"`、`committedClashes == 0`**；一旦 `PARTIAL` / 存在未决 3D 穿模 / 阻断性 `RED` 问题，插件必须**拒绝自动全量落位**并明确提示原因；
   - **整组确认/撤销**：提供面向 `groups` 的整组级控制（如“外墙环 / 主柱网 / 产线围栏环 / 设备块族”），允许用户显式将 `ASSUMED_PREVIEW` 组转为 `USER_CONFIRMED` 增量装配或按组回滚；
   - **问题号导航 + 15m 本地 SVG 切片**：`RED_UNRESOLVED` 问题绝不混入绿色/黄色批量确认；支持按问题号快速定位相机至 `positionMm` 并安全打开 C# 生成的 15m 本地离线 SVG 局部切片（严格防路径逃逸/符号链接，绝不引入重型整图 2D 查看器）。
4. **全面离线自动化校验 + 诚实边界**：
   - 编写完整的离线自动化测试套件（纯标准库，不依赖真机 VC GUI）：
     1. **AST 静态依赖纯净度审计**：扫描 `vc_plugin/` 全部 `.py` 文件，强制 0 第三方导入、0 `tkinter` 导入；
     2. **端到端消费 Wave 3 真实 `blueprint.v1.json` 的 Mock VC 宿主验证**：覆盖 19/19 合成蓝图与故意穿模/`PARTIAL`/混合置信阻断负例，实测验证：自动落位门禁放行与阻断、预修剪墙/过梁/窗台/柱/非整模数围栏与安全门柱保留的坐标与 `yawDeg` 变换矩阵精度、同型号资产 `clone` 复用率、整组 `ASSUMED_PREVIEW -> USER_CONFIRMED` 增量装配、`RED_UNRESOLVED` 隔离、`AutoLayout_Managed` 幂等清场/按组撤销/异常原子回滚与**非托管原件 0 误删**、中文路径子进程调用 C# 引擎端到端闭环；
     3. **Windows `WM_TIMER` 与 `ctypes` HUD 真实原生烟测**（可控无阻塞创建/更新/销毁，安全降级不崩溃）；
   - **诚实标注真机边界**：若未在真实 VC 5.1/5.2 GUI 进程中运行，必须如实标注 **VC 5.1/5.2 真机视口实装与原生 `.vcmx` mesh 渲染为 `NOT_RUN（待老板真机 VC 5.1/5.2 实测）`**，绝不冒充真机截图或虚报真机通过；
   - 保持 Wave 1~3 全部 C# 引擎（`.NET Release` 0 errors / 0 warnings）与合成评分门禁零回归；严守脱敏红线（不改 `J:\VC`、不入仓 `.sqlite/.dwg/.dxf/.vcmx/权重/二进制/私密路径`）；交付时更新 `docs/collab/TO_GEMINI.md` 为 `Status: READY_FOR_GEMINI`（附 `TestedCommit`、`TestedTree`、报告与测试日志 SHA-256）。

---

### Wave 5 · `CAD2VC-005`（全链路端到端精度总检 + 四份离线便携安装包交付）
- 构建并审计 **VC 5.1 / 5.2 完整版与轻量版共 4 份离线便携安装包**（落盘 `J:\CAD2VC\dist\`，内置自包含 C# 引擎，0 私密路径、0 私有图纸、0 权重入仓、中文路径离线冷启校验）；
- 输出《CAD2VC 成品交付与精度对比总览报告》（量化对比老 `J:\VC` 的墙/柱/围栏/设备摆放正确度与耗时提升，标注任何需真机视口确认项），直接交由老板装包验收成品！
