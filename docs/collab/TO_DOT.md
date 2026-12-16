# TO_DOT — `CAD2VC` 全链路成品交付总工单（摆放正确度第一优先级）

- **Project**: `CAD2VC`（`J:\CAD2VC`；老仓库 `J:\VC` 仅供只读借鉴，**严禁改动 `J:\VC` 任何文件**）
- **First Priority**: **摆放正确度（Placement Correctness）为绝对第一优先级！**
  - **老板明确澄清**：这里说的“精度”**不是**只盯着坐标小数点后几毫米的数字游戏，而是 **在 Visual Components 三维场景里最终“摆得对不对”**——核心由 3 条硬标准衡量：
    1. **种类摆对（Right Object）**：墙是墙、柱是柱、围栏是围栏、料架/板条箱绝不摆成 AGV、地面 5S 划线与输送线外框绝不乱摆假墙/假围栏；
    2. **位置与朝向摆对（Right Pose & Continuity）**：落位对准图纸、长宽厚与门洞开口对得上、设备/门扇/输送线朝向不反 90°/180°、墙角与柱墙严丝合缝零穿模；
    3. **少错摆、少漏摆（极低误摆率 + 高真件覆盖）**：绝不为了刷数量往场景里乱塞需要人工事后逐个删的错件，宁缺毋滥（灰区明确标 `ASSUMED_PREVIEW` / `RED_UNRESOLVED` 交由整组确认），但核心墙体、柱网、围栏与主力设备不能大片漏摆！
- **Final Deliverable**: 直接可在 **Visual Components 5.1 / 5.2** 安装运行的一键布厂成品（`J:\CAD2VC\dist\` 四份离线便携安装包 + `docs/DELIVERY_REPORT.md`），已全部完成交付。
- **Current Wave**: `ALL 5 WAVES COMPLETED`（5 / 5 全部闭环）
- **Status**: `COMPLETED`

---

## 全链路 5 波交付闭环总览（全部 `PASS_MERGED` 合入 `main`）

### ✅ Wave 1 · `CAD2VC-001`（Phase 0：精度优先双核对决与主引擎定型）— `PASS_MERGED @ fcc6638`
- 定型 Track A（纯离线 C# `.NET 8` + ACadSharp 空间拓扑主核，`spatial_offline`）；6/6 合成基准预览层 36/36。

### ✅ Wave 2 · `CAD2VC-002`（四大核心结构件高精度攻坚与 `VERIFIED` 落位闸门）— `PASS_MERGED @ 9169d25`
- 15/15 合成门禁全绿（11 基础图 Committed `89/89`、含预览 `101/101`；4 障碍变体精准拒认）；全 8 类门窗洞闭环。

### ✅ Wave 3 · `CAD2VC-003`（高精度设备映射 + C# 顶视复用 + VC 三维预修剪与 3D 包络零穿模）— `PASS_MERGED @ 3a22678`
- L/T/十字/斜角预修剪、嵌墙柱切让、门窗过梁/仅窗带窗台、`3370 mm` 围栏分段与门柱保留、零依赖 `winsqlite3` 只读 4,311 件官方顶视库；19/19 主集 Committed `239/239` / 预览 `251/251`、0 错摆 / 0 朝向错 / 0 蓝图 3D 包络穿模（559 体）。

### ✅ Wave 4 · `CAD2VC-004`（极薄 VC 5.1 / 5.2 原生插件壳）— `PASS_MERGED @ 2d5f1c9`
- `vc_plugin/` 10 个运行时文件 0 第三方导入 / 0 `tkinter` / 0 `OnRender`；CPython 3.11.6 与 VC 5.2 Python 3.14.7 双运行时 27/27 单测 + 26/26 蓝图回放全绿（547 参数体、6 设备 1 加载/5 克隆、7 负例全阻断、中文路径 EXE/DLL 端到端闭环、原生 Win32 计时器/HUD 烟测通过）。

### ✅ Wave 5 · `CAD2VC-005`（全链路端到端总检 + 四份离线便携成品包 + 总览报告）— `PASS_MERGED @ c7f3fb1`
- `dist/` 落盘 VC 5.1/5.2 Full & Lite 共 4 份离线便携包（含自包含单文件 `CAD2VC.exe`，Full 内嵌 4,311 条只读脱敏顶视特征，CRC/白名单/脱敏/隔离安装/80 次双运行时中文路径冷启解包全绿）；
- 交付《CAD2VC 成品交付与精度对比总览报告》（`docs/DELIVERY_REPORT.md`），诚实明示真机 VC 视口、授权真图盲测、旧版同输入对比与可选 AI 为 `NOT_RUN` 并附三分钟装包与独立复核指引。

---

## 下一阶段待命
当前 5 波成品交付已全部完成，无需主动开发；待老板完成真机 VC 5.1 / 5.2 装包实测反馈，或提供授权真图与独立人工真值后，再签发新一轮专项工单。
