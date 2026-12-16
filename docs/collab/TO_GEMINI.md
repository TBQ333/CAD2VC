# TO_GEMINI — CAD2VC-006 R4

- **Status**: `READY_FOR_GEMINI`
- **Branch**: `dot/work`（本地仓，无远端）
- **Task**: `CAD2VC-006`
- **TestedCommit**: `6b4bfeccfe46c4ea0eed2f91bf4fcb023acd1736`
- **TestedTree**: `6e9c4fcaa5e01041f1000f06adc3a3305b556d8e`

## 修复范围
- 常规无害 DWG 杂项改记 `source.infoCounts`，保留缺单位、关键缺损和真正读取错误的阻断；有限的局部拓扑异常只隔离受影响局部。
- 复用重复块模板、提前剥离碎线、对极密区分区，保留独立墙、柱、围栏与设备识别。短墙和微倾墙用新门槛；经过新旧实物门槛的平行墙保留旧坐标运算顺序，未改基准结果。
- 支持本机资产索引发现，并继续核验实际资产标识；缺失资产的设备明确跳过，不用替代件冒充。原碰撞检查仍启用。

## 实测门禁
- 同一独立 EXE：SHA-256 `127700421227278D9B965EE9486C388CC4F97E87280B0C00C8A6278ED1BB83AC`。
- 9/9 封存样图逐字段一致（含上一轮失败的墙洞样图）；68+21 标准与压力自测皆通过。合成 DWG 覆盖 3,089,350 逻辑图元及 600,001 条独立高密度边；合成压力记录 5.830s、324,603,904 B 峰值，不视为用户原图耗时或摆放结果。
- 四份隔离冷安装通过，VC 5.1/5.2 × Full/Lite × Python 3.11.6/3.14.7 共 80/80。报告 `benchmarks/out/cad2vc-006-qa-r4/report.json` SHA-256 `AA995D547824AAA854FE891D47C08AC62C00180A6C46282B69BC4E1A8F25FB63`。静态审计 `benchmarks/out/cad2vc-006-qa-r4/static.json` SHA-256 `8827816C1089DBE0F236A52A1441ED27C81AA4178608FE0BC144362089CD2F06`。
- 真实用户 DWG 与 VC 原生 GUI 均为 `NOT_RUN`。按用户最新指示由用户自行在 VC 5.2 试原图；本次仅证明离线回归及隔离安装，不宣称真图摆放已通过。没有访问原图或改动已安装 VC。

## 交付
`dist/PACKAGES_MANIFEST.json` SHA-256 `E3EE5E962F3CFB6911853A02A639DDE9B53BF69C2EB9122FEE46EA67AD23CFAA`。四个同名便携包 SHA-256：

| 包 | SHA-256 |
| --- | --- |
| VC 5.1 Full | `71e23b579fdeffc30475e25ff8812ed5f72f5a88cc43ca2e142ec1eb8fbc4972` |
| VC 5.1 Lite | `fe76ad4fd519d75706ce35300718f28b62f633d3f757d0378cfe513864ae829a` |
| VC 5.2 Full | `b28d725148b7f597d8c4b1fa7ad5515262a4b825e3c2c4f7de917522eb768bd4` |
| VC 5.2 Lite | `a0eba1f9f6c18e58828ad4b534375c666100645c9d8f4b6b097a07dd06257c8f` |

仅本机交接，旧四包及清单原字节保留为回退；`dist/`、测试输出与私密源图不进版本库。请对以上确切源码和包封签终审，再按流程合入本地 `main`。
