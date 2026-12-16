# CAD2VC 成品交付与精度对比总览报告

**CAD2VC-005｜验收范围：Windows x64 离线引擎、合成图纸、模拟宿主与便携包。**

**四包已生成，离线审计通过，尚未在 VC 真机开箱。** 19 张合成主图中，达到自动确认条件的 239 件全部匹配；另有 12 件只作预览。7 个独立列账的异常场景均阻止了不安全的自动装配。**这是受控样本结果，不是客户图识别率，也不是 VC 真机装配通过。** Wave 5 的包级复核见下表。

## 1. 摆放正确度：先看摆了什么，再看摆在哪里

| 证据阶段 | 摆对（确认 / 含预览） | 错摆 | 朝向错 | 高证据漏件 | 三维穿模 |
| --- | --- | ---: | ---: | ---: | --- |
| 001 · 6 图，候选检出 | 自动 0；预览 36/36 | 预览 0 | 预览 0 | 预览 0；未开放自动确认 | 未评估 |
| 002 · 11 张基础图 | 89/89；101/101 | 0 | 0 | 0 | 未评估 |
| 003 · 19 张主图，含 4 张复制对照 | 239/239；251/251 | 0 | 0 | 0 | 559 个蓝图参数体，正体积相交 0 对 |
| 004 · 两套 Python 各回放 19+7 | 复用上述蓝图，模拟宿主各摆 547 体（含 6 台设备） | 未另计 | 未另计 | 未另计 | 非原生网格，不重计 |
| 005 · 包级回归 | 4 包 × 2 个解释器 × 10 项，80/80；设备正例使用合成库 | 不叠加 | 不叠加 | 不叠加 | 不替代原生验收 |

**分母怎么读。** Committed 只算通过来源、组、宿主及阻断检查的确认对象；含预览一列已包含确认对象，不能相加。001 时若只看自动层，36 件均未落位。002 的 89 件为墙 29、柱 22、围栏 25、开口 13。另 4 张图由基础图加障碍复制而来，122 件未受影响对象用于回归，不算独立泛化。003 新增 4 图 28 件；累计确认 **89 + 122 + 28 = 239**，含预览 **101 + 122 + 28 = 251**。239 件按类别分为墙 116、柱 23、围栏 50、开口 44、设备 6。前序图纸跨波复用，并非每波新增一套盲测。

**为什么是 559 体、只放 547 体？** 一件结构可能拆成多段。按 003 原始评分与 004 两份回放逐图核账，`rooms-vs-5s` 从 8 体到 0，`w2-zero-layer-boundaries` 从 5 体到 1，恰好少了 12 个预览体。19 图中 17 图允许自动布置，另 2 图没有自动放置；547 已包含 6 台设备。跨解释器、跨包重复运行不增加样本量。

- **种类与朝向。** 板条箱/托盘疑似 AGV、镜像、平票及近矩形歧义不强放；本组板条箱误放 AGV 为 0，不证明真实 AGV 全部召回。6 台同族设备覆盖 0°、90°、180°、270°、27°、337°，含非零基点与 1.04 倍缩放。模拟宿主加载一次、克隆五次。4,311 条官方顶视特征中抽取的 12 个同源样本均找回原型号与方向；另 13 个无对应项的合成实例未误认。**同源检索不是 4,311 件盲测**，也不是实体模型库。
- **几何与连续性。** 墙体 L/T/十字/有界斜角修剪，嵌柱让位，8 类开口按宿主、净宽及高度校核，仅窗带窗台。围栏 3,370 mm 分为 2,000 + 1,370 mm，保留门柱。门柱中心距 940 mm 不是净宽 810 mm；四个障碍变体的连续净宽上界为 465、465、600、1,200 mm，均未冒充原通宽。002 基础图墙厚 29 样本平均绝对误差约 0 mm，仅限合成样本。合格还需通过位置、方向、尺寸和负例门槛，详见 [评分口径](../benchmarks/README.md)，不承诺任意实图毫米级无误。
- **7 个阻断样本。** 故意互穿 1 图实测 1 对相交，不计入主集零穿模；缺单位、缺块、读取告警、未支持高程 4 图标为 PARTIAL，全局碰撞数为 null 而非零；混合置信交界 2 图中，预览墙和柱不得修改已确认体积。这些拒绝自动装配才算通过。

## 2. 架构变化与证据

原方案由桥接器解码、嵌入式 Python 承担大量几何处理与选型。现在由外部 .NET 8 / ACadSharp 引擎（`spatial_offline`）从 DWG/DXF 生成 `blueprint.v1.json` 与 15 m 局部 SVG，处理结构证据、设备检索、三维预修剪与参数包络检查。VC 侧只用 Python 标准库、Windows 与 VC 原生接口，负责作业、核验和分批装配。30 ms 是 WM_TIMER 调度间隔，不是帧率；HUD 烟测使用独立 Windows 测试窗。未运行冻结旧仓，不能声称同比提速或真图精度提升。

- 001～004 的交接索引：分别用 `git show <提交>:docs/collab/TO_GEMINI.md` 查询 `fcc6638`、`9169d25`、`3a22678`、`2d5f1c9`；各含本地相对证据路径与 SHA-256。
- 004 基线：.NET Release 零错误、零警告，引擎 63/63；Python 3.11.6 与 VC 5.2 随附的 3.14.7 各 27/27 单测、26/26 回放；中文路径 EXE 与 DLL 实际读图。运行解释器不等于启动 VC。
- 005 继承复验：四包所含同一版 EXE 各通过 63/63 自测，宿主跟踪确认使用内部运行时而非系统共享 .NET。用同版 EXE 回归 19 + 7，真实 CLI 输出与第 1 节确认、预览、559 体和零误摆结果一致。Python 3.11.6 和 3.14.7 各复跑 19 项插件测试及 8 项面板测试，均通过。单文件引擎自测含合成 DWG/DXF 往返；包内插件端到端试跑使用合成 **DXF**，不是实际厂房 DWG。
- **包审计。** 四包逐一核查清单、成员摘要、CRC、可执行文件架构、文本脱敏及 10 个 Python 模块的导入。Full 各 19 项、Lite 各 18 项，未带私人图纸、调试符号或第三方 Python 运行库。安装器在仓库外的中文空格临时目录中实装，篡改包拒装、仅检查不落盘、同名外部命令受保护、重复安装字节不变。没有改写真实 VC 命令目录。
- **解包冷启。** 四包分别跑两套 Python；每种组合 9 张合成图、10 次真实 EXE 调用（同一设备图分别走默认库和显式合成库），检查蓝图与 15 m 切片。Full 自动发现 4,311 条特征，Lite 无库继续；两者都没有把合成设备硬套成官方型号。另用合成测试库验证 6 台设备的模拟装配，不算官方库命中。每个组合的 10 项累计创建并清理 117 个托管对象，使用同一会话再次清理返回 0；每项的用户原件与带其他会话标记的原件都保留。无需下载；未强制阻断系统网络，不宣称通过物理断网测试。
- **本地复核索引。** 解包总报告 `benchmarks/out/dot-w5-portable-final/report.json`（SHA-256 `B6D2144EF1449E0ABD04884472612E7F0065EE5FDD9CEA621F23968AFA86ADB6`）；同版 EXE 回归 `benchmarks/out/dot-w5-inherited-standalone/report.json`（SHA-256 `BB8CD8B9645225CBAF0D8EA97ED656035352FFF493211A00AA3D6EFB7AA9C180`）。

## 3. 选包与三分钟试跑清单

| 本机 `dist/` 中的文件 | 适配版本 | 顶视特征 |
| --- | --- | --- |
| `CAD2VC-VC5.1-Full-Portable.zip` | VC 5.1 | 4,311 条 |
| `CAD2VC-VC5.1-Lite-Portable.zip` | VC 5.1 | 不含库 |
| `CAD2VC-VC5.2-Full-Portable.zip` | VC 5.2 | 4,311 条 |
| `CAD2VC-VC5.2-Lite-Portable.zip` | VC 5.2 | 不含库 |

每包面向已获许可的对应 VC 版本，包含 `notices/`、`README_INSTALL.md`、`manifest.json`、`Install-CAD2VC.ps1`、`vc_plugin/` 及其中的 `bin/CAD2VC.exe`（自包含，不需另装 .NET Runtime）。优先选对应版本 Full，内含 `vc_plugin/cache/prebuilt_topview.sqlite`；Lite 可分析结构，缺库时不强行确认依赖顶视匹配的设备。两版都不附带获许可的原生设备网格；设备需要另配可信的本机 `vc_plugin/config/asset_index.json` 型号与资产映射。无对应资产时不放替代件。

1. **选包、核对、安装。** 保存工作并退出目标 VC。核对第 4 节 SHA-256，完整解压一份匹配版本的包，在解压根目录运行 `powershell -NoProfile -File .\Install-CAD2VC.ps1`。可先追加 `-PlanOnly` 检查包内容和目录配置，不写入安装目录；这不排除安装时发现文件冲突。若系统阻止运行，按本机可信脚本流程处理，不绕过执行策略。
2. **先看图。** 重启对应 VC，新建隔离空白场景，在 Home → Python 3 打开“CAD2VC 一键布厂”。填入经授权、已保存的本机 DWG/DXF 路径，顶视库路径留空，点“分析图纸（只读）”。检查问题号和 15 m 切片，核对墙角、门洞、柱网、围栏与设备方向。诊断留在 `%LOCALAPPDATA%/CAD2VC/runs`，不上传。
3. **再布置。** 点“一键安全布置”，核查实物和数量。预览组按 ID 复核后才确认；红色阻断不强行放行。试撤销一组，确认非托管原件未变。几何检查不覆盖既有用户场景或开门扫掠安全，不把清理等同于原子回滚。三分钟仅指快速检查步骤，安装和识图不限时。

**安装位置与冲突处理。** 默认入口在系统“文档”下的 `Visual Components/<版本>/My Commands/Python 3/cmd_CAD2VC.py`。本体在 `%LOCALAPPDATA%/CAD2VC/<版本>/<清单哈希前16位>/vc_plugin`。5.1 和 5.2 使用不同目录；同版 Full 与 Lite 共用一个入口，不并装。不同内容的同名入口或无法核对的现有安装会阻止安装，不应覆盖用户文件。切换同版套件时，退出 VC 后仅由使用者将已确认属于旧套件的入口另存到命令目录外，保留其余文件；来源不明就停止。

## 4. 如何独立复核

在仓库根目录用 PowerShell 核对 `dist/PACKAGES_MANIFEST.json` 的 `packages[]`：`name` 是 ZIP 文件名，`vcVersion` / `edition` 是目标版本和 Full/Lite，`bytes` 是压缩包字节数，`sha256` 是整包摘要。须与同批 `docs/collab/TO_GEMINI.md` 逐项一致。包内 `manifest.json` 的 `files[]` 按 `path`、`bytes`、`sha256` 列出除清单自身外的成员，不是 ZIP 摘要。

```powershell
$ErrorActionPreference = 'Stop'
$rows = (Get-Content -Raw -Encoding UTF8 dist/PACKAGES_MANIFEST.json | ConvertFrom-Json).packages
if ($rows.Count -ne 4 -or @($rows.name | Sort-Object -Unique).Count -ne 4) { throw '包数不符' }
foreach ($row in $rows) {
    if ($row.name -cnotmatch '^CAD2VC-VC5\.[12]-(Full|Lite)-Portable\.zip$') { throw '包名不符' }
    $file = Get-Item -LiteralPath (Join-Path dist $row.name)
    $sha = (Get-FileHash -Algorithm SHA256 -LiteralPath $file.FullName).Hash
    if ($file.Length -ne $row.bytes -or $sha -ne $row.sha256) { throw $row.name }
    $row.name, $file.Length, $sha
}
```

**维护者复验，最终用户无需重新打包。** 使用已经独立核定的自包含 win-x64 发布文件、只读脱敏特征库和对应运行时许可目录；下列三个环境变量分别指向该 EXE、SQLite 及许可目录。构建命令只在独立干净的发布工作区运行，已有成品不覆盖。仅检查现有包时执行第二条，摘要不可从待查 ZIP 自取。

```powershell
py -3.11 -B -I tools/build_portable_packages.py --engine-exe "$env:CAD2VC_EXE" --topview-db "$env:CAD2VC_DB" --runtime-notice-dir "$env:CAD2VC_NOTICES"
py -3.11 -B -I tools/audit_packages.py --dist dist --engine-sha (Get-FileHash -LiteralPath $env:CAD2VC_EXE -Algorithm SHA256).Hash --catalog-sha (Get-FileHash -LiteralPath $env:CAD2VC_DB -Algorithm SHA256).Hash
```

**解包复跑。** 在保留 003 封存的合成图、评分报告和测试库的授权 QA 机上运行。取本机 Python 3.11.6 和 3.14.7 的解释器文件分别设为 `CAD2VC_PY311` 和 `CAD2VC_PY314`，保证系统临时目录在仓库以外。每次使用未占用的运行名，复查 `benchmarks/out/<运行名>/report.json` 和逐包、逐解释器记录。

```powershell
py -3.11 -B benchmarks/w5_eval.py --dist dist --run delivery-check-01 --python311 "$env:CAD2VC_PY311" --python314 "$env:CAD2VC_PY314" --engine-sha (Get-FileHash -LiteralPath $env:CAD2VC_EXE -Algorithm SHA256).Hash --catalog-sha (Get-FileHash -LiteralPath $env:CAD2VC_DB -Algorithm SHA256).Hash
```

## 5. 真机和实图仍需验证

| 项目 | 结果 | 应如何补证 |
| --- | --- | --- |
| VC 5.1 / 5.2 安装、GUI、原生 .vcmx 网格和视口 FPS | NOT_RUN | 两版本分别走上面的空白场景流程；实测装配、网格碰撞、焦点、撤销和帧率，保留本机日志与截图。 |
| 获授权真实厂房图 + 独立人工真值盲测 | NOT_RUN | 按原图几何与工艺语义独立标注，不能拿旧布局或本次输出当真值。 |
| 冻结旧版同输入对比 | NOT_RUN | 仅使用已核准、同源摘要且保留原置信度的历史蓝图投影；没有该证据就不报告提升倍数。 |
| 可选 DPSS / CADSpotting | NOT_RUN | 未取得可核实许可与完整权重；本次识别仅用离线 CPU，不依赖云推理或显卡。 |

**后续真图复测（非本次实测）。** 取得授权后，在本机忽略目录 `benchmarks/private_dwg/` 放入 `REAL-A.dwg` 与 `REAL-A.labels.json`。依照 [基准说明](../benchmarks/README.md) 绑定输入 SHA-256，填写 `datasetKind=REAL_APPROVED_INDEPENDENT`、授权引用、标注版本并完整标注受评类别。每次使用新运行名：

```powershell
dotnet build engine/CAD2VC.csproj -c Release
py -3.11 benchmarks/run_phase0.py --run-name compare-a --engine engine/bin/Release/net8.0/CAD2VC.dll --real REAL-A
```

只有已具备同输入旧版证据 `benchmarks/out/legacy-frozen-readback/REAL-A/blueprint.v1.json` 时，才换新运行名并追加 `--compare LEGACY=legacy-frozen-readback`。此命令用于离线同输入评分，不代替完整设备库、三维及 VC 验收。按各图报告读取真实结果，进程退出码不是精度证明；原图、资产、原始记录、安装包均不入 Git。
