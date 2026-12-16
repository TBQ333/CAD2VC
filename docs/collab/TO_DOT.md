# TO_DOT — `CAD2VC-006`（P0 紧急修复：真实 300 万图元超大厂房 DWG 破冰 + 摆放正确度实机打通）

- **Project**: `CAD2VC`（`J:\CAD2VC`；老仓库 `J:\VC` 仅供只读借鉴，**严禁改动 `J:\VC` 任何文件**）
- **Task**: `CAD2VC-006`（P0 实机破冰修复单）
- **Status**: `ASSIGNED`
- **First Priority**: **真实工厂大 DWG 在 VC 5.2 中能跑通并产出高「三维摆放正确度」的真实建筑与设备成品！**

---

## 一、老板真机 VC 5.2 首测暴露的 3 个致命实锤缺陷（来自真实 300 万图元厂房图运行诊断）

老板安装 `CAD2VC-VC5.2-Full-Portable.zip` 后，对一张**真实超大厂房 DWG（`entityCount = 3,000,000`、约 `850m × 163m`，C# 引擎仅 39.3s 读完）**实测直接被拒绝执行：`拒绝或失败 · CAD2VC 暂未执行：INCOMPLETE_SOURCE`，全图输出 **0 墙 / 0 柱 / 0 围栏 / 0 可落位设备**。

根因已定位到具体源码：
1. **致命缺陷 1（一刀切熔断直接罢工）—— `engine/Spatial.cs:54`**：
   - `if (plan.Edges.Count > 600_000) { plan.Miss("ARRANGEMENT_CAP"); return r; }`
   - 未先剥离机械碎线与重复块内部几何，就直接把 300 万图元里的全部边扔进 `Arrangement.Build`，一超 60 万边直接 `return r`，导致柱网、密度聚类、围栏、墙体一行都没跑！
2. **致命缺陷 2（洁癖式全局一票否决连坐整图）—— `engine/Assembly3d.cs:53`、`engine/EquipmentRecognition.cs:27`、`vc_plugin/blueprint.py:412`**：
   - 真实 AutoCAD 工厂图 100% 必然包含常规无害杂项（本次真图实测：`HIDDEN=28`、`DEGENERATE=10622`、`OTHER_ARC=147650`、`BULGE=547`、`FILL_NOT_RECTANGLE=734`、`FILL_NOT_STRIP=115`、`FILL_OPEN=118`、`FILL_LOOP_COUNT=13`、`FILL_PLANE=147`、`FILL_NONLINEAR_PATH=4`、`VARIABLE_WIDTH=10`、`UNSUPPORTED_ENTITY_OR_PLANE=289074`、`UNSUPPORTED_INSERT=522`、`READER_NOTIFICATION=626`）。
   - 当前代码把**任何非空 `lossCounts`** 全判为致命 `INCOMPLETE_SOURCE`，直接全局连坐禁止一切三维装配，并把已经检出的 **291 个设备岛、33 个重复设备块族** 全部强行扼杀为 `RED_UNRESOLVED`！
3. **致命缺陷 3（墙体配对过严 + 未自动接通本机 VC 资产索引）**：
   - `engine/Walls.cs:10-25` 中 `Ridge()` 的 `Math.Abs(u.Cross(b.U)) > 0.002`（约 `0.11°`）与 `hi - lo < 3 * width` 在真实厂房图里极易漏掉短墙垛与微倾墙段；
   - 安装包尚未提供自动发现/加载本机 VC eCatalog 资产映射（如用户配置或只读兼容本机 `asset_index.json` 索引），导致识别出设备型号后无法直接实例化原生三维件。

---

## 二、本单必须落地的 5 项硬改造（严禁继续只在干净合成小 DXF 上自嗨！）

1. **彻底重构诊断分级：区分「常规无害统计（`infoCounts`）」vs「真正致命缺损（`fatalLossCounts`）」**：
   - 将 `HIDDEN`、`DEGENERATE`、`OTHER_ARC`、`BULGE`、非墙体普通 `FILL_*`、`VARIABLE_WIDTH`、`UNSUPPORTED_ENTITY_OR_PLANE`、`UNSUPPORTED_INSERT`（非关键参照）、常规 `READER_NOTIFICATION` 从阻断级 `lossCounts` 迁入非阻断信息统计，**绝不允许这些真实 DWG 常规项触发 `INCOMPLETE_SOURCE` 掐死整图**！
   - 只有真正导致文件不可读/缺单位/关键外部参照缺失时才标阻断；且局部问题（如局部 `EXPANSION_LIMIT` 或单组歧义）只隔离受影响局部区域/组，**严禁连坐整张厂房图的其余有效墙、柱、围栏与设备！**
2. **先做「惰性块去重 + 机械碎线/密度前置剥离」，再进空间拓扑（彻底打穿 300 万图元大厂房！）**：
   - 在进入 `Arrangement.Build` 之前，先按重复叶子设备块（每类块只分析 1 份模板几何，不暴力把几百份相同设备的几万根碎线全摊进平面求交！）+ 最小建筑结构尺度滤波剥离高频机械碎线与填充碎线，只将真正干净的大尺度建筑骨架边送入平面分割与空间拓扑；
   - 即使面对 **300 万图元 / 850m×163m 超大厂房图**，也必须稳定完成**全图柱网拟合 + 墙体中轴/单线提取 + 设备岛外缘围栏拓扑**，绝不能直接 `ARRANGEMENT_CAP` 弃权！
   - 若局部极密区域确实超预算，采用**按空间网格分区/分块处理（Tile/Zone Partitioning）**而非整图直接 `return r` 交白卷！
3. **放宽并加固 `Walls.cs` 真实厂房适配能力**：
   - 合理放宽平行容差（如 `≤ 0.5°`~`1°` 并结合端距偏差校验）与被门洞/嵌墙柱切出的短墙垛下限（不再一刀切要求 `长度 ≥ 3×墙厚` 且 `≥ 600mm` 导致 400~800mm 柱间短墙全漏）；
   - 继续守死**三维摆放正确度第一优先级**：种类摆对、朝向摆对、墙角/柱墙/围栏零穿模、5S 地标线与输送线外框绝不误摆成假墙/假围栏。
4. **解除设备识别全局连坐 + 打通本机 VC 资产发现**：
   - 移除 `EquipmentRecognition.cs` 对无害杂项的一票否决，让重复设备块族与 `prebuilt_topview.sqlite`（4,311 件）真正产出高置信可落位设备（低置信/板条箱仍绝不乱认成 AGV）；
   - 在 `vc_plugin/` 支持安全自动发现本机 VC eCatalog / My Models 资产索引（并允许在面板指定或平滑兼容本机已有只读索引），让真机点「一键安全布置」能真正摆出三维墙、柱、围栏与设备！
5. **真图级压力回归 + 重打 4 份便携成品包**：
   - 新增「含真实 DWG 常见噪音（`HIDDEN`/`DEGENERATE`/`OTHER_ARC`/`FILL_*`/`READER_NOTIFICATION`）+ 百万级重复设备块压力 + 柱间短墙垛」的自动化回归用例；
   - 全量通过后重新生成 `J:\CAD2VC\dist\` 下 4 份最新离线便携安装包（含更新后的 `PACKAGES_MANIFEST.json`），将 `docs/collab/TO_GEMINI.md` 更新为 `Status: READY_FOR_GEMINI` 提交至 `dot/work` 触发主控终审！

---

## 三、主控架构评审补充红线与源码级雷区清单（确保 1 轮根治、零返工）

总控已完成 `engine/`、`vc_plugin/`、`tools/` 与 `benchmarks/` 全量源码核查，除上述 3 处显性根因外，发现 **6 处必然在真实 300 万图元大厂房图上再次引爆的隐蔽联动雷区**，本单必须一并根治：

1. **`engine/Decode.cs:14, 73, 81, 137-138` 与 `engine/EquipmentOccurrence.cs:17, 27`（块模板缓存 + 嵌套设备块剥离 + 设备轮廓容错）**：
   - `Decode.cs:14` 的 `budget = 3_000_000` 在 300 万图元真图上会直接打满（`entityCount = 3,000,000`），根因是对重复 `Insert` 每次都暴力递归展开；且 `Decode.cs:81` 一旦块内出现任意子 `Insert`（螺栓/电机/标准件/铭牌）就把 `leaf = false`，导致真实厂房里绝大多数**多层嵌套设备块**完全剥不掉，几百万条机械碎线全部冲入 `data.Edges`！
   - **必须改造**：按 `BlockRecord.Handle` 做**局部模板缓存与复用**（同类块仅在局部坐标系解码分析 1 次；合理尺度内的嵌套设备块也按设备岛剥离，不把几百份重复设备的碎线摊进 `data.Edges` 与 `budget`；仍保留 `Devices`/`DeviceFootprints`/`EquipmentOccurrence` 与碰撞/净宽所需轻量代理）。
   - `Decode.cs:137-138` 切勿因块内存在常规无害 `infoCounts`（如 `HIDDEN`/`DEGENERATE`/`OTHER_ARC`/`FILL_*`）就把 `Exact` 判为 `false`；同时修复 `EquipmentOccurrence.cs:27` 遇到块内任意圆形（轴承/螺栓孔/机器人底座）就 `return null` 静默丢弃整台设备的缺陷（需保留外形或安全离散圆形边界参与匹配，不得无故丢弃）。
2. **`infoCounts` 与 `lossCounts` 跨端契约对齐（零破坏 `blueprint.v1` 与既有负例闸门）**：
   - `engine/Geometry.cs`（`Plan`）与 `engine/Program.cs:41-45, 93-95`：将常规无害杂项（`HIDDEN`/`DEGENERATE`/`OTHER_ARC`/`BULGE`/`VARIABLE_WIDTH`/`EMPTY_POLYLINE`/非墙体 `FILL_*`/`UNSUPPORTED_ENTITY_OR_PLANE`/`UNSUPPORTED_INSERT`/ACadSharp 非 `Error` 级 `READER_NOTIFICATION`）迁入 `Plan.Info` 并输出为 `source.infoCounts`（可选字段，兼容 `schemas/blueprint.v1.schema.json`），**绝不写入 `source.lossCounts`，绝不生成全局 `RED` issue，绝不阻塞 `Promote()` / `EquipmentRecognition` / `Assembly3d`**。
   - `source.lossCounts` 严格保留真正致命缺损（`UNKNOWN_UNITS`、`UNRESOLVED_XREF`、`BLOCK_CYCLE`、`DEPTH_LIMIT`、真正读取失败 `NotificationType.Error` 记 `READER_ERROR`、不可恢复的全局截断），确保无单位与缺失外部参照仍 100% 强制 `PARTIAL` 阻断。
   - 同步更新 `benchmarks/wave3_source_fixtures.py`、`benchmarks/wave3_source_score.py` 与 `benchmarks/w4_tests.py` 中原把 `READER_NOTIFICATION` / `UNSUPPORTED_ENTITY_OR_PLANE` 当致命全局阻断的旧探针：将阻断探针指向真正的致命缺损（如 `READER_ERROR` / `UNKNOWN_UNITS` / `UNRESOLVED_XREF`），并新增「含全套真实 DWG 无害杂项仍稳定产出 `COMPLETE` + `VERIFIED` + `automatic3dPlacementAllowed = true`」的正向回归！
3. **清剿 `Spatial.cs` / `Walls.cs` / `Assembly3d.cs` / `Assembly3dWalls.cs` 中的其余全局熔断与连坐**：
   - **执行顺序反转（`Spatial.cs:52-80`）**：先用轻量 O(N) 局部闭环提取 4 边矩形柱/立柱截面并**先运行 `Density()` 剥离机械高密度碎线**，再将干净的大尺度建筑骨架边送入 `Arrangement.Build`；若单个超大厂房的建筑边或局部极密区仍超单块预算，采用**空间网格分区/分块（Tile/Zone Partitioning）**，超预算瓦片仅在局部生成带 `groupId` 的 `RED_UNRESOLVED` 组与局部问题（如 `LOCAL_DENSITY_CAP`），严禁整图 `return r` 交白卷！
   - **`Walls.cs:65`**：`MEDIAL_BUDGET` 触发时严禁直接 `return;` 跳过 `89-124` 行导致已匹配墙体与单线房间全部归零；必须局部降级并照常输出已识别的有效墙体与房间。
   - **`Walls.cs:10-25`（`Ridge`）**：放宽平行容差至约 `0.5°~1.0°`（如 `Math.Abs(u.Cross(b.U)) <= 0.0175` 并校验两端厚度差 `Math.Abs(h0 - h1) <= Math.Max(6.0, 0.04 * width)`）与柱间/门洞短墙垛下限（如 `hi - lo >= Math.Max(300, 1.2 * width)`），同时保证 5S 地标线、输送线外框拒认与 3D 零穿模无退化。
   - **`Assembly3d.cs:65` 与 `Assembly3dWalls.cs:75-79`**：`ApplyConfidenceHolds()` 已将跨置信度冲突组就地降级为 `ASSUMED_PREVIEW` 并挂局部 `RED` issue，移除 `Assembly3d.cs:65` 的全局 `heldOwners.Count == 0` 连坐（只要 `bodies.Any(b => b.Status == "VERIFIED") && committed == 0` 且无全局致命 `RED` issue 即允许自动布置；`draft_room_corner` / `draft_embedded_column` 因降级后剩 0 个 `VERIFIED` 体，依然严格保持 `automatic3dPlacementAllowed == false`）；`Assembly3dWalls.cs:75-79` 单段短墙完全被遮挡时仅局部降级该墙/组，严禁 `return;` 中断全厂墙体生成！
4. **`vc_plugin/` 契约兼容、本地 VC 资产自动发现与混装防全盘回滚**：
   - `vc_plugin/blueprint.py`：校验可选 `source.infoCounts`（向后兼容无此字段的旧蓝图），`_LOCAL_RED` 兼容新增的局部瓦片降级码，适当放宽大厂房蓝图单文件上限 `_LIMIT`（如 128 MB，仍严格有界）。
   - `vc_plugin/cmd_CAD2VC.py` / `vc_plugin/vc_host.py`：在保留 `config/asset_index.json` 与面板指定路径的同时，自动只读扫描并缓存本机 VC 5.1/5.2 标准目录（仅通过环境变量 `PUBLIC` / `LOCALAPPDATA` / `USERPROFILE` 与 Win32 `SHGetFolderPathW` 拼出 `Models/Components`、`eCatalog/Cache`、`My Models`，**代码中严禁出现任何盘符硬编码如 `C:\`、`J:\`，以免触发 `tools/audit_packages.py` `SENSITIVE_TEXT` 脱敏失败！**），加载前继续执行 `VcHost._validate_model` 强校验 `VCID` 与 `ModelType`。
   - `vc_plugin/session.py` / `vc_plugin/placement.py`：若「一键安全布置」同时含 `VERIFIED` 墙/柱/围栏与设备，某台设备 `vcCatalogHint` 在本机资产索引缺失时，**绝不静默替代几何体**，但也**绝不连坐回滚整座厂房的墙/柱/围栏与其余已命中设备**（跳过缺失资产设备并报告 `COMPLETED_WITH_ISSUES`；若整批 0 件可落位，则仍维持 0 创建、0 替代、报错返回，确保 `w4_tests.py` 的缺失资产测试 100% 通过）。
5. **便携包重打、升级友好性与零退化门禁**：
   - `tools/build_portable_packages.py:267-271` 保护旧 `dist/*.zip` 不被误覆盖；更新成品前先移走/清理旧 Wave 5 包（或增加显式 `--replace` 开关），重新生成 4 份最新 `CAD2VC-VC{5.1,5.2}-{Full,Lite}-Portable.zip` 与 `dist/PACKAGES_MANIFEST.json`，跑满 `tools/audit_packages.py` + `benchmarks/w5_audit_tests.py` + 双 Python（3.11.6 / 3.14.7）端到端解包冷启与引擎全量自测/门禁。
   - 若同时为 `tools/portable/Install-CAD2VC.ps1` 增加显式 `-Upgrade` 开关（仅允许覆盖已有 `# CAD2VC managed launcher` 启动器，严禁覆盖非托管第三方命令），须保证默认无参调用仍保持原安全防覆盖行为，不破坏 W5 安装器安全回归。
   - 若新增或调整 `vc_plugin/` 模块文件名，务必同步 `tools/build_portable_packages.py`、`tools/audit_packages.py`、`tools/portable/Install-CAD2VC.ps1` 三处白名单（建议直接复用现有 10 个运行时模块文件，不无谓拆新文件）。
   - 严守脱敏红线：零私有 DWG/DXF、零私密绝对路径、零 `.zip/.exe/.dll/.sqlite/.pdb` 入仓；严禁修改老仓库 `J:\VC`；交付前更新 `docs/collab/TO_GEMINI.md`（`Status: READY_FOR_GEMINI`、附 `TestedCommit`/`TestedTree` 与 4 包 + 报告 SHA-256）并提交至 `dot/work`。
