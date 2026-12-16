# TO_DOT — `CAD2VC` 全链路成品交付总工单（摆放正确度第一优先级）

- **Project**: `CAD2VC`（`J:\CAD2VC`；老仓库 `J:\VC` 仅供只读借鉴，**严禁改动 `J:\VC` 任何文件**）
- **First Priority**: **摆放正确度（Placement Correctness）为绝对第一优先级！**
  - **老板明确澄清**：这里说的“精度”**不是**只盯着坐标小数点后几毫米的数字游戏，而是 **在 Visual Components 三维场景里最终“摆得对不对”**——核心由 3 条硬标准衡量：
    1. **种类摆对（Right Object）**：墙是墙、柱是柱、围栏是围栏、料架/板条箱绝不摆成 AGV、地面 5S 划线与输送线外框绝不乱摆假墙/假围栏；
    2. **位置与朝向摆对（Right Pose & Continuity）**：落位对准图纸、长宽厚与门洞开口对得上、设备/门扇/输送线朝向不反 90°/180°、墙角与柱墙严丝合缝零穿模；
    3. **少错摆、少漏摆（极低误摆率 + 高真件覆盖）**：绝不为了刷数量往场景里乱塞需要人工事后逐个删的错件，宁缺毋滥（灰区明确标 `ASSUMED_PREVIEW` / `RED_UNRESOLVED` 交由整组确认），但核心墙体、柱网、围栏与主力设备不能大片漏摆！
- **Final Deliverable**: 直接可在 **Visual Components 5.1 / 5.2** 安装运行的一键布厂成品（`J:\CAD2VC\dist\` 四份离线便携安装包 + 《CAD2VC 成品交付与精度对比总览报告》），让老板直接装包看成品。
- **Current Wave**: `CAD2VC-005`（Wave 5 / 5 · 收官交付）
- **Status**: `ASSIGNED`

---

## 全链路 5 波连续交付路线（收官之战，直达成品！）

### ✅ Wave 1 · `CAD2VC-001`（Phase 0：精度优先双核对决与主引擎定型）— `PASS_MERGED @ fcc6638`
- 定型 Track A（纯离线 C# `.NET 8` + ACadSharp 空间拓扑主核，`spatial_offline`）；6/6 合成基准预览层 36/36。

### ✅ Wave 2 · `CAD2VC-002`（四大核心结构件高精度攻坚与 `VERIFIED` 落位闸门）— `PASS_MERGED @ 9169d25`
- 15/15 合成门禁全绿（11 基础图 Committed `89/89`、含预览 `101/101`；4 障碍变体精准拒认）；全 8 类门窗洞闭环。

### ✅ Wave 3 · `CAD2VC-003`（高精度设备映射 + C# 顶视复用 + VC 三维预修剪与 3D 包络零穿模）— `PASS_MERGED @ 3a22678`
- L/T/十字/斜角预修剪、嵌墙柱切让、门窗过梁/窗台、`3370 mm` 围栏分段与门柱保留、零依赖 `winsqlite3` 只读 4,311 件官方顶视库；19/19 主集 Committed `239/239` / 预览 `251/251`、0 错摆 / 0 朝向错 / 0 蓝图 3D 包络穿模（559 体）。

### ✅ Wave 4 · `CAD2VC-004`（极薄 VC 5.1 / 5.2 原生插件壳）— `PASS_MERGED @ 2d5f1c9`
- `vc_plugin/` 10 个运行时文件 0 第三方导入 / 0 `tkinter` / 0 `OnRender`；CPython 3.11.6 与 VC 5.2 Python 3.14.7 双运行时 27/27 单测 + 26/26 蓝图回放全绿（547 参数体、6 设备 1 加载/5 克隆、7 负例全阻断、中文路径 EXE/DLL 端到端闭环、原生 Win32 计时器/HUD 烟测通过）。

---

### ▶ Wave 5 · `CAD2VC-005`（当前执行：全链路端到端总检 + 四份离线便携成品包 + 交付总览报告）

#### 核心交付目标（老板装包即用 · 零外泄 · 100% 诚实可溯源）
1. **自包含 `.NET 8` 单文件发布 + 四份离线便携安装包构建（`tools/build_portable_packages.py`，纯标准库）**：
   - 将 `engine/CAD2VC.csproj` 以 `win-x64` 自包含单文件（`SelfContained=true`、`PublishSingleFile=true`，免装 .NET Runtime）构建为独立 `CAD2VC.exe`；
   - 只读参考 `J:\VC\tools\build_installer_package.py` 与 `J:\VC\plugin\` 了解 VC 5.1 与 VC 5.2 的真实安装目录/命令加载差异（**严禁修改 `J:\VC` 任何文件**），如 VC 5.1 与 5.2 在命令发现/入口文件/Python 版本上存在差异，须在打包布局与插件入口处精准适配并在安装说明中明示；
   - 确保 `vc_plugin/` 开箱自动发现包内相对路径的 `CAD2VC.exe` 与（完整包内嵌的）`prebuilt_topview.sqlite`，用户无需手动填写绝对路径；缺库（轻量包）100% 优雅降级零报错；
   - 在本机被 `.gitignore` 忽略的 `dist/` 目录下生成 **4 份离线便携安装包**（严禁入 Git）及 `dist/PACKAGES_MANIFEST.json`：
     1. **`CAD2VC-VC5.1-Full-Portable.zip`**：VC 5.1 完整离线包（插件壳 + 自包含 `CAD2VC.exe` + 只读复制的已脱敏 4,311 件 `prebuilt_topview.sqlite` + `README_INSTALL.md` + `manifest.json`）；
     2. **`CAD2VC-VC5.1-Lite-Portable.zip`**：VC 5.1 轻量离线包（插件壳 + 自包含 `CAD2VC.exe` + `README_INSTALL.md` + `manifest.json`，无 `.sqlite`）；
     3. **`CAD2VC-VC5.2-Full-Portable.zip`**：VC 5.2 完整离线包（插件壳 + 自包含 `CAD2VC.exe` + 只读复制的已脱敏 4,311 件 `prebuilt_topview.sqlite` + `README_INSTALL.md` + `manifest.json`）；
     4. **`CAD2VC-VC5.2-Lite-Portable.zip`**：VC 5.2 轻量离线包（插件壳 + 自包含 `CAD2VC.exe` + `README_INSTALL.md` + `manifest.json`，无 `.sqlite`）。
   - **完整包复制只读顶视库红线**：`prebuilt_topview.sqlite` 须通过构建脚本显式命令行参数（如 `--topview-db <本机只读源>`）传入，**严禁在仓库代码/脚本/报告中硬编码任何私有绝对路径**，且校验源 `.sqlite` 前后 SHA-256 零变化、零生成 `-wal/-shm/-journal` 副产文件。
2. **四份成品包全量脱敏审计 + 离线中文路径冷启解包实测（`tools/audit_packages.py` + 测试套件）**：
   - **ZIP 完整性与零外泄审计**：
     - 4 份 ZIP 全部通过 `testzip() is None` CRC 校验；
     - 扫描包内全部文本/JSON/代码/文档/manifest：**0 私密绝对路径**（无盘符工作区路径、无 `C:\Users\`、无客户名）、**0 私有 `.dwg/.dxf/.vcmx`**、**0 第三方 Python 库 / `tkinter` / `OnRender`**、**0 `.pdb`/调试符号/`__pycache__`/`obj/` 残留**；
     - 校验 `Full` 包内置 `prebuilt_topview.sqlite` 完整只读可读（4,311 条脱敏记录校验通过），`Lite` 包明确不含 `.sqlite`。
   - **脱离仓库的离线中文路径冷启解包实测**：
     - 将 4 份 ZIP 分别解压至包含中文与空格的独立临时目录（完全脱离仓库源码树），在纯离线条件下端到端实测：
       1. 解包后的 `vc_plugin` 通过 AST 纯净度审计 + 自动发现同包 `CAD2VC.exe`（及 `Full` 包同包 `prebuilt_topview.sqlite`）；
       2. 经由 `vc_plugin` 后台调起解包 `CAD2VC.exe` 识别中文路径下的确定性合成图，产出合法 `blueprint.v1.json` + 15m SVG 切片，并完成 Mock VC 宿主装配（校验墙/柱/围栏/开口/设备正确落位、阻断负例拒认、Managed 清理与非托管原件 0 误删）；
       3. `Full` 包验证自动加载同包 4,311 件顶视库只读检索通过；`Lite` 包验证无库自动降级零报错；
       4. 分别在 Python 3.11.6 与 VC 5.2 随附 Python 3.14.7（以及若 VC 5.1 适配有特定校验则一并覆测）跑通解包验证；
       5. 继承的 Wave 1~4 全量单测与 19+7 门禁零回归，`.NET Release` 0 errors / 0 warnings。
3. **《CAD2VC 成品交付与精度对比总览报告》（`docs/DELIVERY_REPORT.md`）**：
   - 面向老板直接审阅的最终交付文档（严格脱敏、零私密绝对路径、零虚报）：
     - **新一代架构总览**：对比外部 `.NET 8` 单文件空间引擎 + 极薄纯标准库 VC 插件壳 vs 老 `J:\VC` 嵌入式 Python 架构的核心演进；
     - **五维「摆放正确度」全链路实测总表**：汇总 Wave 1 → Wave 5 确定性合成基准全集（19 主集 + 7 负例：Committed `239/239`、含预览 `251/251`、0 错摆 / 0 朝向错 / 0 高证据漏件 / 0 蓝图 3D 包络穿模 / 559 参数体、4,311 件官方顶视库同源检索与板条箱/AGV 零错认、双 Python 运行时 547 体 Mock 装配与 4 份便携包中文路径冷启全绿）；
     - **诚实透明的待老板真机确认边界清单**（绝不把离线模拟冒充真机！）：
       1. VC 5.1 / 5.2 真机 GUI 实装、原生 `.vcmx` 网格渲染与实机视口帧率（`NOT_RUN`，附 3 分钟极简装包与一键试跑操作清单）；
       2. 获老板授权的真实厂房 DWG + 独立人工真值盲测，以及与冻结老 `J:\VC` 的同输入对比（`NOT_RUN`，附后续投入 `benchmarks/private_dwg/` 补跑命令）；
       3. 可选开源 AI 模型（DPSS / CADSpotting）因无已核实许可/完整权重维持 `NOT_RUN`，当前成品 100% 纯离线 CPU 自包含运行；
     - **四份成品包清单与安装指引**：列出 4 份包名称、适用 VC 版本、包含内容（Full vs Lite）、构建校验方式与一键安装路径说明（具体落盘 SHA-256 与体积记入本地忽略的 `dist/PACKAGES_MANIFEST.json` 与 `docs/collab/TO_GEMINI.md`，文档正文给出对应字段说明与复核命令）。

#### Wave 5 收官准出硬标准
- `J:\CAD2VC\dist\` 4 份离线便携安装包全部生成并通过 CRC + 脱敏 + 中文路径离线解包冷启端到端全绿审计；
- `docs/DELIVERY_REPORT.md` 内容完整、准确、脱敏、口径 100% 诚实；
- 继承的 `.NET Release` 0 errors / 0 warnings、63/63 引擎自测、19+7 合成门禁、Wave 4 双运行时插件单测与原生 Win32 烟测全部零回归；
- **Git 仓库绝对洁净**：`git status` 与 `git ls-tree` 中 **0 `.zip` / 0 `.exe` / 0 `.dll` / 0 `.sqlite` / 0 `.dwg` / 0 `.dxf` / 0 `.vcmx` / 0 权重 / 0 私密绝对路径**，`J:\VC` 零修改；
- 交付时更新 `docs/collab/TO_GEMINI.md` 为 `Status: READY_FOR_GEMINI`（附 `TestedCommit`、`TestedTree`、4 份便携包体积与 SHA-256、总检报告与日志 SHA-256）。
