# 从老项目 `J:\VC` 的精准借鉴与舍弃清单

为了避免重复造轮子、同时彻底甩掉历史技术债，新项目 `CAD2VC` 对 `J:\VC` 采取**「严格挑选核心资产复用 + 坚决重写识图内核」**策略：

## 一、必须借鉴/直接复用的 6 项核心精华

| 序号 | 来源模块（`J:\VC`） | 价值与复用方式 |
|---|---|---|
| 1 | 自包含 `.NET 8` ACadSharp DWG 桥接器 | **直接升级为 `engine/` 主程序底座**：保留免装 .NET Runtime、中文路径兼容与无损读 DWG 能力，从“纯转 JSON 搬运工”升格为真正的高速空间拓扑识别引擎。 |
| 2 | `plugin/cad_auto_layout/async_job.py` + `build_animation.py`（VC-016） | **直接复用到 `vc_plugin/`**：纯 `WM_TIMER`（30ms）时间片微批调度、防 `app.OnRender` 黑屏闪烁、`PLACEMENT_BARRIER` 成员校验与相机回读安全护栏。 |
| 3 | `plugin/cad_auto_layout/progress_hud.py`（VC-013/VC-016） | **直接复用到 `vc_plugin/`**：纯标准库 Win32 `ctypes` 右下角非阻塞鼠标穿透 HUD，DPI 适配并避让面板底部页签，完美绕开 VC 5.2 无 `tkinter` 限制。 |
| 4 | `plugin/cad_auto_layout/source_ownership.py`（VC-014） | **核心思想迁入 C# `engine/`**：叶子设备块级图元唯一归属账本，严防误吞大容器父块，隔离设备内部几何对围栏/墙体的污染。 |
| 5 | `plugin/cache/prebuilt_topview.sqlite`（4,311 件）+ `asset_resolver.py` | **资产与选型层复用**：直接复用已脱敏的 4,311 件 VC 官方顶视特征库与 eCatalog 资产解析逻辑，但 L1/L2 搜索计算从纯 Python 迁移到 C# 提速 20~50 倍。 |
| 6 | `tools/build_installer_package.py` + 托管回滚属性规范 | **分发与安全防线复用**：保留 VC 5.1/5.2 完整+轻量 4 份便携包构建、ZIP CRC 校验、0 私密路径脱敏审计与 `AutoLayout_Managed` 幂等清空机制。 |

---

## 二、必须坚决舍弃的 4 项旧包袱（负提升根源）

1. **❌ 舍弃纯 Python 几何解析与启发式规则堆叠**（`cad_parser.py` / `guard_grid.py` / `interior_rooms.py` 中大量耦合的毫米容差与线对线规则）：单张真图耗时 285 秒且改 A 伤 B，由 C# `engine/` 的「中轴距离场 + 空间密度减法 + 周期柱网」全面替代。
2. **❌ 舍弃 Python 层全量 JSON 展开百万图元**：C# 引擎只向 VC 插件输出极度精简的 `blueprint.v1.json`（数千条三维施工指令，体积仅几百 KB，解析 < 50ms）。
3. **❌ 舍弃整图 2D 交互查看器与强依赖云端 VLM API**：超大图纸渲染慢且涉密/漂移；改用本地按需 15m 离线 SVG 局部切片 + 结构组级一键确认，以及可选离线开源 CAD 预训练模型增强。
4. **❌ 舍弃针对单一厂区图纸的补丁式调参**：所有新算法在 Phase 0 必须通过跨图纸结构盲测（含不等长不等厚双线墙、纯单线墙、斜向厂房、大容器块、同层同色反例）方可晋级。
