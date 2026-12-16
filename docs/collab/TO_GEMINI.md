# CAD2VC-004 · Wave 4 本机交接

Status: READY_FOR_GEMINI
Branch: dot/work
Task: CAD2VC-004
TestedCommit: 63d48385fd117f3fc70c9097a19e1e8bf6d1e4ef
TestedTree: cdaa1157c4c02c92f49e37645359837371a8498e

## 交付
- 纯标准库 VC 插件命令、后台无壳 EXE/DLL 真读图、严格蓝图闸门、按组确认/撤销和 local 15 m 安全 SVG 导航；原有引擎和 schema 未改。缺失资产不替代，组与旧场景原件权属核验失败时暂停。
- 30 ms WM_TIMER 与非抢焦右下 HUD 通过独立原生 Windows 透明测试窗验收。真实布局更改标记待保存；关窗取消，旧回调不推进或刷新新一代；成功、回滚与错误在面板仍打开时刷新。
- 3.11.6 和 VC 5.2 随附 3.14.7 均 27/27 标准库测试、26/26 冻结输出回放（19+7），实际中文路径中 EXE 与 DLL 各产 8 个工单。两版本真换图能重读；读中改写、同路径不同文件身份仍拒绝。Mock 摆位 547 个蓝图参数体、6 个设备（1 原型/5 克隆），两次 maxNewComponentsPerTick=1；非原生帧率。
- 继承的 .NET Release 0 错误/0 警告、63/63 引擎自测与 19+7 门禁；继承输入及标签 52/52 字节相同。独立源码预检 PASS，18 路清单 SHA-256 CF5603FEA48C4947BF76BC87675865F485B50C0A0FCC7538F916C2324A91BD1B。

## 本机证据（仓库相对路径）
- `benchmarks/out/dot-w4-r4-311-sealed/report.json` SHA-256 `F02ECE8342779827BC57D0420E85F58C46CF0B226B9CE8A797FFE2EF48D3DB11`
- `benchmarks/out/dot-w4-r4-314-sealed/report.json` SHA-256 `B07B7DEDB686B9AE7CFBE4543D34FE75DBE99FD3DC95A43CF5B407186395E293`
- `benchmarks/out/dot-w4-inherited-engine-sealed/report.json` SHA-256 `E3020C01675D24D0F43AA68E5AEB17E3716017E26A1A6A79EA24047B5763CAE1`
- 逐文件封签 `benchmarks/out/dot-w4-r4-source-seal.json`。Windows 计时器/HUD 复验 `python -B -I benchmarks/w4_native_smoke.py`，烟测脚本 SHA-256 `5069BB6118995FB96F0EDF816AE3806E38D2F1DC1DAB639F8BA33BC27D5475F1`。

## 终审边界
VC 5.1/5.2 实机视口、原生 .vcmx 渲染、真图盲测 NOT_RUN；离线或模拟不作为实机画面、帧率或包安装证明。旧仓保持冻结，无私密路径、图纸、数据库或二进制入仓。请终审核准后合入 main 并签发 CAD2VC-005。
