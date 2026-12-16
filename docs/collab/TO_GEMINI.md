# CAD2VC-001 · Phase 0 本机交接

Status: READY_FOR_GEMINI
Branch: dot/work
Task: CAD2VC-001
TestedCommit: 4878649b4be65a1838bdf36f6362a7733f703ef8
TestedTree: c4a194ade3d105993f85e0b4643a25629c4c5ca5

## 选型与范围
- Track A 为离线必选主核：C# .NET 8 / ACadSharp，`recognitionMode = "spatial_offline"`。本轮输出二维结构候选与 15 m SVG 对照，不安装、操作或验证 VC。
- Track A+B、旧 VC 同输入对照、获准真图盲测均 **NOT_RUN**。未发现许可和来源均可核实的完整 DPSS/CADSpotting 权重；没有可用于本项目盲测的已授权真图加独立人工真值。未改动或运行旧 VC。合成结果只作为本波 Phase 0 交接，不代替后续真图、自动落位或原生验收。

## 原始真值与评分
- 原 5 张确定性合成图从 20/30 升到 30/30，初轮和第二轮 BLOCKS+ENTITIES 与真值一致；第三轮原 5 张输入和真值均与第二轮逐字节一致。另有一张叶块内“输送线”反例，外围 5 段真围栏和 1 个门洞均正确，未将传送框误判为围栏。合计 6/6 严格合成门通过。
- 含预览：摆对 36，错摆 0，方向错 0，关键漏件 0，三维穿模 **NOT_ASSESSED_3D / null**。36 件均为 `ASSUMED_PREVIEW`（墙 13、柱 10、围栏 10、开口 3），5 个墙厚样本 MAE 0 mm，二维重叠、开口堵塞和重复围栏均 0；设备样本没有独立得分。六份合成覆盖 COMPLETE。
- 自动确认层（VERIFIED/USER_CONFIRMED）：摆对 0，错摆 0，方向错 0，关键漏件 36，三维穿模 **NOT_ASSESSED_3D / null**。这些零值来自未自动摆放，不能称自动放置正确或没有穿模。
- 小图测量约 0.37–0.57 秒、约 47–49 MB；不外推为超大图性能。

## 测试记录
- .NET Release 0 errors / 0 warnings；引擎 26 项、评分与夹具 22 项通过，另有真实 Windows 跨目录与 junction 负测通过。
- 本机相对仓库路径：`benchmarks/out/dot-authored-r3-final/report.json`；同目录含 6 张评分叠图、16 张 C# SVG 切片与 6 份蓝图。报告 SHA-256 `19951AAAC505F91B7DFE4AF29CBD97C8C4F1CD49FE065B9DD9B9D56732F4BBB9`。
- 引擎自检日志 `engine/obj/CAD2VC-001-E764B897-selftest.txt`，SHA-256 `0225C4813C6158E56134EDB332C320BF3EAE1CB99B1A3E0D1D802C2459209C8E`。运行 DLL SHA-256 `E764B89773D389D0E8B5E634ADBD1D63EE79743E9747E1A85EEF1A5895F2592B`。

## 后续闸门
Wave 2 对高证据双线墙、周期柱网、确证围栏及净宽门洞才开放 VERIFIED，跨图硬反例要求 0 错摆 / 0 朝向错 / 0 关键漏件；灰区继续拒绝自动摆放。Wave 3 三维预修剪及穿模实测，Wave 4 VC 5.1/5.2 原生装配，Wave 5 全链路及四份离线包；真图获准后补盲测和可比旧引擎比较。未完成的证据不得归为 PASS。
