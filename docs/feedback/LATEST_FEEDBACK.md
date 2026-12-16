# LATEST_FEEDBACK — `CAD2VC` 主控终审反馈

- **Status**: `PASS_MERGED`
- **Task**: `CAD2VC-006`（P0 紧急修复：真实 300 万图元超大厂房 DWG 破冰 + 本机资产发现 + 混装防连坐）
- **TestedCommit**: `cb7dda3f9991230f589496159de58279b4f1ce8a`（代码基线 `6b4bfeccfe46c4ea0eed2f91bf4fcb023acd1736`，Tree `6e9c4fcaa5e01041f1000f06adc3a3305b556d8e`）
- **MergedInto**: `main`（fast-forward）
- **Milestone**: **`CAD2VC-006` 一次轻量终审通过并合入 `main`，四份新版离线便携成品包已落盘 `dist/`，旧 Wave 5 四包原字节保留于 `benchmarks/out/cad2vc-006-backup-r4/` 作为回退，现已就绪待老板在 VC 5.2 真机装包复测真实厂房 DWG！**

## `CAD2VC-006` 轻量终审结论

1. **源码级 `git diff` 核查 100% 达标**：
   - **诊断分级与零连坐闭环**：`engine/Geometry.cs`、`engine/Program.cs` 与 `vc_plugin/blueprint.py` 将 15 类常规无害 CAD 杂项（`HIDDEN`/`DEGENERATE`/`OTHER_ARC`/`BULGE`/`EMPTY_POLYLINE`/`VARIABLE_WIDTH`/`FILL_*`/`UNSUPPORTED_ENTITY_OR_PLANE`/`UNSUPPORTED_INSERT`/`READER_NOTIFICATION`）与局部超限迁入非阻断 `source.infoCounts`，保留 `UNKNOWN_UNITS`、`UNRESOLVED_XREF`、`BLOCK_CYCLE`、`DEPTH_LIMIT`、`READER_ERROR` 等真正致命缺损至 `source.lossCounts`/`fatalLossCounts`；跨端契约强校验禁止致命码混入 `infoCounts`。
   - **块模板复用 + 嵌套设备剥离 + 局部障碍隔离**：`engine/LeafTemplates.cs`、`engine/Decode.cs`、`engine/EquipmentOccurrence.cs` 与 `engine/LostInsertBounds.cs` 按 `(BlockHandle, X, Y, Depth)` 复用重复设备块、剥离合理尺度嵌套设备块（`NESTED_DEVICE`）、安全离散圆形硬件不丢弃设备，且 `Clearance.cs` 通过精确逆平移查询维持净宽校验零退化；不支持的数组/裁剪 `Insert` 与超支根分支计算保守包络仅作局部 `Obstructions` 隔离，不连坐远端结构。
   - **先剥离后拓扑 + 4m 瓦片分区**：`engine/PreTopology.cs`、`engine/Spatial.cs`、`engine/Arrangement.cs`、`engine/Spaces.cs`、`engine/Walls.cs`、`engine/Apertures.cs`、`engine/Joints.cs` 移除整图 `600,000` 边 `ARRANGEMENT_CAP` 熔断，反转为「去重剥离微线 → O(N) 独立矩形截面 → 柱网 → 密度剥离 → 4m 瓦片局部拓扑」，热点超载仅隔离对应瓦片为 `RED_UNRESOLVED` 组；`Walls.cs` 放宽平行容差至 `1°` 与短墙垛至 `300mm / 1.2×墙厚` 并保留旧精确平行坐标运算顺序确保 9/9 封存样图逐字节零漂移；`Assembly3d.cs`/`Assembly3dWalls.cs` 解除全局 `heldOwners` 与单段全遮挡短墙连坐。
   - **本机 VC 资产发现与混装跳过**：`vc_plugin/vc_host.py`、`vc_plugin/cmd_CAD2VC.py`、`vc_plugin/session.py` 新增可选本机索引 JSON 面板项并在留空时后台自动扫描本机 VC 标准目录（仅用环境变量与 Win32 `SHGetFolderPathW`，零盘符硬编码），支持 schema 3 索引与无扩展名 `eCatalog/Cache` 暂存校验，强化内置只读 `vcComponent.VCID` 核验；一键布置前预检仅跳过缺失/歧义设备组并报 `COMPLETED_WITH_ISSUES`，绝不替代几何体亦不连坐回滚墙/柱/围栏。
2. **四份新版离线便携成品包与 QA 证据链独立核验 100% 一致**：
   - `CAD2VC-VC5.1-Full-Portable.zip`（58,951,146 B，19 项）：CRC OK，SHA-256 `71e23b579fdeffc30475e25ff8812ed5f72f5a88cc43ca2e142ec1eb8fbc4972`；
   - `CAD2VC-VC5.1-Lite-Portable.zip`（30,227,872 B，18 项）：CRC OK，SHA-256 `fe76ad4fd519d75706ce35300718f28b62f633d3f757d0378cfe513864ae829a`；
   - `CAD2VC-VC5.2-Full-Portable.zip`（58,951,145 B，19 项）：CRC OK，SHA-256 `b28d725148b7f597d8c4b1fa7ad5515262a4b825e3c2c4f7de917522eb768bd4`；
   - `CAD2VC-VC5.2-Lite-Portable.zip`（30,227,873 B，18 项）：CRC OK，SHA-256 `a0eba1f9f6c18e58828ad4b534375c666100645c9d8f4b6b097a07dd06257c8f`；
   - `dist/PACKAGES_MANIFEST.json` SHA-256 `e3ee5e962f3cfb6911853a02a639dde9b53bf69c2eb9122fee46ea67ad23cfaa`；同版自包含 `CAD2VC.exe` SHA-256 `127700421227278d9b965ee9486c388cc4f97e87280b0c00c8a6278ed1bb83ac`；
   - `sourceCohortSha256` (`e78855785191e1c8d3cbe45e883363268ad0384abfccad4ed5d9110b7fe84cf6`) 与当前检出源码、`dist/PACKAGES_MANIFEST.json`、`benchmarks/out/cad2vc-006-qa-r4/report.json`（SHA-256 `aa995d547824aaa854fe891d47c08ac62c00180a6c46282b69bc4e1a8f25fb63`）三方精确吻合；
   - 独立复核 `audit_dist` 与 `static.json`（SHA-256 `8827816c1089dbe0f236a52a1441ed27c81aa4178608fe0bc144362089cd2f06`）完全一致，`verify_sources`、`verify_exercise`、8 份运行时 JSON 哈希全部通过；
   - 回归门禁全绿：9/9 封存样图 `EXACT_GOLDEN`，引擎自测 68 + 21 拓扑/压力（合成 3,089,350 逻辑图元 + 600,001 独立高密度边 5.830s / 324.6 MB），80/80 隔离冷安装（4 包 × Python 3.11.6 / 3.14.7），本机复跑 `benchmarks/w4_tests.py` 23/23 与 `benchmarks/w5_audit_tests.py` 10/10 全过。
3. **红线与诚实边界全绿**：
   - `vc_plugin/` 独立 AST 复扫 0 第三方导入 / 0 `tkinter` / 0 `OnRender`；
   - Git 仓 0 二进制/客户图纸/模型权重入仓，0 代码私密绝对路径泄露，0 AI 署名 trailer，老仓库 `J:\VC` 零修改；
   - 明确记录：真实用户 300 万图元厂房 DWG 与 VC 5.2 原生 GUI 均为 `NOT_RUN`，仅证明离线回归与隔离冷安装通过，等待老板在 VC 5.2 实机复测。

## 下一阶段安排
- **实机复测结果（`CAD2VC-006`）**：C# 引擎已 28.1s 跑通 321 万图元真实大厂房图（`COMPLETE`，193 柱 / 202 墙 / 404 设备岛），但真机 VC 5.2 暴露 4 项阻塞缺陷（按钮点击后全盘单线程解压 24,775 个 ZIP 烧 380s CPU、`SetTimer(None, ...)` 调度与面板刷新假死、巨型 `UNSUPPORTED_INSERT` 包络与 66 处柱/墙自冲突导致 0 `VERIFIED` 且无一键布置安全预览结构入口、`fences=0 / equipment=0` 及 1,205 红灯）。

## `CAD2VC-007` 真机验证与基线保全
- **基线保全**：`CAD2VC-007` 代码（`614efd6` + `102d6d0`，34 文件，离线 R3 QA 8 组合全绿、68+21+20 引擎自测全绿）已在真实 VC 5.2 跑通 321 万图元大厂房图——**彻底根治卡加载与 2.4 万 ZIP 扫盘**（`index_ms=0`，引擎 22.9s + 装配 3.8s，总耗时 41.8s，成功实落 **160 面三维墙体**）；主控已将其完整并入 `main`（`66f2b72`）作为 `CAD2VC-008` 基线，严防回退。
- **待攻坚痛点**：577 条假红灯刷屏面板（`AMBIGUOUS_MULTI_RAIL 199` / `UNLABELED_CLOSED_FACE 152` / `AMBIGUOUS_ISLAND_EDGE 93`）、181 根周期柱网 `G23` 因 15 处 1.5~43mm 偏心复合柱 + 5 处被柱吃光短墙回填冲突被整组卡死、`fences = 0`（含 422 处缓存立柱未物化与多设备岛边距过严）、`openings = 0`（含 12 处双开门/带框门弧半径不匹配）、`equipment = 0`（含 25 处镜像块拒认）。

## 新攻关派单：`CAD2VC-008`（真图摆放正确度深度攻坚 + 面板净化）
- **Status**: `ASSIGNED`（已在 `docs/collab/TO_DOT.md`、`STATE.json`、`TO_GEMINI.md` 完成同步签发并对齐 `main` 与 `dot/work`）
- **核心目标**：
  1. 消歧 199 处三线/四线墙外包络并支持双开门/带框门弧识别；
  2. 合并 1.5~50mm 偏心复合柱、消除被柱吃光短墙反咬柱网，并改单柱隔离防整组连坐，释放 181 根周期柱网精准落位；
  3. 回填 422 处缓存立柱、放宽多设备工位围栏边距（150~4500mm）并纳入虚线/点划线与模数段证据，救活 93 处真围栏且保持输送线外框 0 误摆；
  4. 对称镜像块右手系安全归一化匹配（严禁注入左手矩阵、严禁非对称摆反与托盘变 AGV）、降噪 `UNLABELED_CLOSED_FACE` 等假红灯（保住 `ambiguous-anonymous` 与 9/9 封存样图）、面板摘要置顶汇报真实已摆墙/柱/围栏/门洞/设备件数；
  5. 重打 `dist/` 四份便携包并完成真实 VC 5.2 实机复测与 `007 vs 008` 对比汇报，提交 `dot/work`（`Status: READY_FOR_GEMINI`）进入主控终审。
