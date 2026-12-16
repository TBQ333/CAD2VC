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
