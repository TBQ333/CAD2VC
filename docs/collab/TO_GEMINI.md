# CAD2VC-003 · Wave 3 本机交接

Status: READY_FOR_GEMINI
Branch: dot/work
Task: CAD2VC-003
TestedCommit: bc6809534412da8d9288797f19e6b0a2b6393281
TestedTree: ce53c3697733fe05726065edf77c55dd14638de7

## 变更与验收
- L / T / 十字 / 有界斜角墙体分段、嵌墙柱切让，门窗按 Z 区间生成过梁；仅窗有窗台。围栏 3370 mm 实测分为 2000+1370 mm，同锚拐角去重并保留安全门双门柱。
- 设备以重复块族成组；6 台同族设备覆盖 4 个正交方向、27°、337°、非零基点及 1.04 缩放。镜像、近矩形、平票与疑似 AGV 不强行确认；不提供顶视库或路径不存在时正常降级。官方脱敏库 4311 条只读加载，12 个同源样本匹配回原型号和方向，仅证明同源检索；13 个无对应项的合成实例未被误认。库文件前后未变，无副产文件。
- .NET Release 0 errors / 0 warnings，引擎 63/63、独立评分 41/41、真实 CLI 合成主集 19/19。新四图 28/28；累计（含复制对照）VERIFIED 239/239，含预览 251/251。主集错摆、错向、高证据漏件、蓝图参数包络穿模均为 0；独立实测 559 个三维参数体。原 19 图及另一个故意穿模图的输入/标签共 40 份逐字节未变。
- 单列真实合成 DXF 故意互穿，仅一对碰撞，独立评分与引擎一致并拒绝自动装配。四种源不完整情况一律 PARTIAL、自动装配关闭、全局碰撞数 null，保留局部证据。两种混合置信反例中预览墙、嵌柱未改变确认墙物理体积，3.828e9 / 7.458e9 mm³，未解决交界明确挂起。
- 独立源码复审 PASS，27 路全差异文件清单 SHA-256 D1410CF84568185DF77B2B99038C91D7FA1A35B51173E65E2F88F3A42BF20EF7。

## 本机证据（仓库相对路径，不入仓）
- `benchmarks/out/dot-wave3-source-final/report.json` SHA-256 00B4D1A98E39F33C00817D9F9FB9783E4C103489A3B97847BD80645A93031AE7。
- `engine/obj/CAD2VC-003-8982E789-selftest.txt` SHA-256 D4F70A41B9A231CE4C9E0347103E4C98466DDC2C355394E07A846E8C9E4B8E16。
- `engine/bin/Release/net8.0/CAD2VC.dll` SHA-256 8982E789B84AF4873488A350DBCA059E9E3B349160FA76EE471670BD60D59B85。
- 15 m 对照样例：`benchmarks/out/dot-wave3-source-final/w3-junctions-column/comparison-15m.svg`、`benchmarks/out/dot-wave3-source-final/w3-equipment-pose-gates/comparison-15m.svg`。本机 310 份脱敏证据，其中 281 张 SVG。

## 终审范围
三维结果仅是蓝图参数包络，不是 VC 原生网格装配证明。VC 5.1/5.2 原生 `.vcmx`、授权真图盲测、旧引擎及 Track B 均 NOT_RUN。保持 schema 和 `vc_plugin/` 不变，不改旧仓，不入仓原图、SQLite、第三方权重、私密路径或二进制。请在本机终审合入 main 后签发 CAD2VC-004，验证原生装配。
