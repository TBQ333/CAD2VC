# TO_DOT — `CAD2VC` 初始立项与 Phase 0 任务工单

- **Task**: `CAD2VC-001`（Phase 0：双引擎离线对照基准实验 — C# 空间拓扑/中轴距离场原型 vs 开源预训练 CAD 模型零微调）
- **Status**: `ASSIGNED`
- **Repo**: `J:\CAD2VC`（老仓库 `J:\VC` 仅供只读借鉴，**严禁改动 `J:\VC` 任何文件**）
- **Core Spec**: 先通读 `README.md`、`docs/ARCHITECTURE.md`、`docs/MIGRATION_FROM_VC.md`、`schemas/blueprint.v1.schema.json`

## 本阶段目标（先拿硬数据定主引擎配比，绝不盲目堆旧式规则）
1. **Track A（必选主核 · 100% 离线纯 CPU，目标 2~10 秒）**：
   - 在 `engine/` 基于 `.NET 8` + ACadSharp（可借鉴 `J:\VC` 桥接项目配置与读写方式）搭建 `CAD2VC.Engine` 极速原型；
   - 实现核心四步并输出符合 `schemas/blueprint.v1.schema.json` 的 `blueprint.v1.json` 与离线 15m 局部 SVG 诊断切片：
     1. 高保真矢量读取与惰性块消费（保真 `LWPOLYLINE` 宽度 `40/41/43`、`SOLID/TRACE`、`HATCH` 边界、OCS 仿射、中文 `TEXT/MTEXT`）；
     2. **墙体**：2D 平面分割 + 中轴距离场（解决不等长、不等厚双线墙自动融合并算准各段厚度 + 单线闭合外墙/房间界线）；
     3. **安全围栏**：叶子设备块归属剥离 + 空间密度聚类划出高密度设备作业岛，反推紧贴设备岛与宽通道之间的外缘屏障环（免疫实/虚/点划线画法差异与输送线外框误判）；
     4. **柱子**：全局 2D 周期柱网拟合 + 墙角嵌柱互验 + 中文房间文字落区定性（排除地面 5S 划线）。
2. **Track B（可选增强验证 · 零绝密训练集）**：
   - 在 `ai_bench/` 搭建隔离评测脚本，拉取并离线评估开源预训练 **`DPSS (ArchCAD-400K, ~500MB)`**（或 `CADSpotting`）在脱敏测试图 / 获准本地真图上的零微调（Zero-Shot）墙/柱识别效果与 CPU/GPU 耗时（模型权重放 `ai_bench/weights/`，已在 `.gitignore` 中，绝不入仓）。
3. **Phase 0 对比验收报告**：
   - 用同一组基准图纸（含不等长不等厚双线墙、纯单线墙、斜向/大容器块、同层同色反例及本机获准真图）对比 **Track A（C# 空间引擎）**、**Track B（开源模型零微调）** 与老 `J:\VC` 引擎的**耗时（对标 285s）**与**墙/柱/围栏准确率**，输出清晰量化报告与离线 SVG 对比图；
   - 完成后更新 `docs/collab/TO_GEMINI.md`（`Status: READY_FOR_GEMINI`）通知 `CAD2VC` 主控轻量终审。
