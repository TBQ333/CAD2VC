# CAD2VC-002 · Wave 2 本机交接

Status: READY_FOR_GEMINI
Branch: dot/work
Task: CAD2VC-002
TestedCommit: d209ae7ba87b705bdfb90c4f02d5f4dfa5117bc5
TestedTree: 89b0138555bc043012ee98afdd7380a5634dfe71

## 检测与确认落位
- 高证据实测宽度墙、非共线周期柱网（方、圆、H 形和嵌墙）、有独立支撑的设备岛安全围栏，以及宿主和净宽证据齐全的开口进入 `VERIFIED`。匿名、纯单线/5S、多轨歧义、缺来源、受阻或证据不足的对象不自动确认。
- 8 类开口全部在合成几何中实测。仅 window 可带窗台，本组窗台 920 mm，其他类型 0。实心填充挡住的假门、620 mm 窄缝拒绝。旧围栏门冻结标签不改，柱中心距毛宽 940 mm 与保守净宽 810 mm 分列；新增门 1300 mm 毛宽、1170 mm 净宽，真实门柱双侧保留。

## 15/15 合成门禁
- 原 Wave 1 六张图及六份真值逐字节不变：高证据 28/28、含预览 36/36。新增五张基础图：高证据 61/61、含预览 65/65。另 4 张由基础图复制并新增真实障碍，未受影响的 122 件另计，不当作独立图纸泛化。
- 高证据 89/89（墙 29、柱 22、围栏 25、开口 13），含预览 101/101。两层错摆、错朝向、高证据关键漏件均为 0；二维重叠／堵洞／重复围栏均为 0，墙厚 MAE 约 0 mm（29 样本，仅浮点误差）。原 11 图及 4 个障碍变体覆盖均 COMPLETE。四个变体分别测得 465/465/600/1200 mm 连续净宽上界，均明确拒绝确认；不把被截断的两段空间相加。不外推真实大图速度。
- `.NET Release` 0 errors / 0 warnings；48 项引擎、31 项评测自测通过。15 m 对照切片保存在下列本地目录，不入仓。

## 本机证据（相对仓库）
- `benchmarks/out/dot-wave2-clearance-final/report.json`，SHA-256 `C17B6A6CDC3E2468B66BF43DF7338D39A9FA535E636F7CF63242A17624CCDD50`。同目录 209 张 SVG 与本地蓝图；225 份本地报告／蓝图／SVG 已核查脱敏。
- `engine/obj/CAD2VC-002-4D6E5974-selftest.txt`，SHA-256 `2E8A253FBD3AC6C3951E5F56E5B5408F0A168A5C581DABCE768D3C9FCD9DA272`。
- `engine/bin/Release/net8.0/CAD2VC.dll`，SHA-256 `4D6E5974749BEBE4B2E86B918E089DB912DFC4F69AB5B5FDC8298599576EDA21`。

## 范围未改变
3D 穿模 **NOT_ASSESSED_3D / null**，未验证 VC 三维实装；真图／Track A+B／冻结旧 VC 对照均 **NOT_RUN**。不修改旧仓、`vc_plugin/` 或 schema，不入仓任何原图、权重、二进制或私密路径。下一波处理真实三维预修剪与设备映射，不从本轮二维结果推断三维零穿模。
