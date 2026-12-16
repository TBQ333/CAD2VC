# TO_DOT — `CAD2VC` 任务总控单（待命：等待老板 VC 5.2 真机复测）

- **Project**: `CAD2VC`（`J:\CAD2VC`；老仓库 `J:\VC` 仅供只读借鉴，**严禁改动 `J:\VC` 任何文件**）
- **Current Status**: `COMPLETED / STANDBY`
- **Last Merged Task**: `CAD2VC-006`（`PASS_MERGED @ cb7dda3`）

---

## 阶段闭环总览（全部 `PASS_MERGED` 合入 `main`）

- ✅ **Wave 1 · `CAD2VC-001` (`fcc6638`)**：纯离线 C# `.NET 8` + ACadSharp 空间拓扑主核定型。
- ✅ **Wave 2 · `CAD2VC-002` (`9169d25`)**：8 类门窗洞与 `VERIFIED` 闸门闭环。
- ✅ **Wave 3 · `CAD2VC-003` (`3a22678`)**：L/T/十字/斜角三维预修剪、`3370 mm` 围栏分段、`prebuilt_topview.sqlite`（4,311 件）离线设备映射与 3D 零穿模。
- ✅ **Wave 4 · `CAD2VC-004` (`2d5f1c9`)**：极薄 VC 5.1/5.2 原生插件壳（零第三方依赖、WM_TIMER 防黑屏、Win32 HUD）。
- ✅ **Wave 5 · `CAD2VC-005` (`c7f3fb1`)**：四份离线便携成品包与《CAD2VC 成品交付与精度对比总览报告》。
- ✅ **P0 · `CAD2VC-006` (`cb7dda3`)**：
  - 区分 `source.infoCounts`（常规无害 DWG 杂项与局部限流）与 `source.lossCounts`/`fatalLossCounts`（真正致命缺损）；
  - 重复/嵌套设备块模板复用、圆形硬件轮廓保留、不支持 `Insert` 局部包络障碍隔离；
  - 移除整图 `ARRANGEMENT_CAP` 熔断，反转为「先去重剥离与密度过滤 → 4m 瓦片局部拓扑」，放宽 `Walls.cs` 微倾与短墙垛阈值并保持 9/9 封存样图逐字节一致；
  - 打通 `vc_plugin/` 本机 VC 资产索引自动发现与混装缺件跳过不连坐回滚；
  - 四份新版便携包落盘 `dist/`（旧 Wave 5 四包原字节保留于 `benchmarks/out/cad2vc-006-backup-r4/`），68+21 引擎自测（含 3,089,350 逻辑图元 + 600,001 高密度边压力）、80/80 隔离冷安装、23/23 `w4_tests`、10/10 `w5_audit_tests` 全绿通过。

## 下一阶段待命

`CAD2VC-006` 已终审合入 `main`，当前无需主动开发。待老板在真实 VC 5.2 换装新版 `CAD2VC-VC5.2-Full-Portable.zip` 实测真实 300 万图元厂房 DWG 并回传结果后，按需签发 `CAD2VC-007` 专项精调或真机问题收口工单。
