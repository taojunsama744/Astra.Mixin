# Astra Mixin 0.15.0 · 名称映射与 Refmap

一份插件能否在宿主改名后继续工作？本版的车站示例把 `TicketDesk.Quote(int)` 先改为 `K.b(int)`，再改成 `K.q(int)`。插件始终用开发版的类型编译。两次发布都能保留同一个插件文件，第二次只需调整一条外部映射。

[快速开始](../README.md) · [格式和 API](API.md#名称映射与-refmap) · [诊断](Engineering.md#错误定位) · [Java Mixin 对照](MixinParity.md#名称映射与-refmap)

## 试跑同一份插件

解压完整开发包，进入包含 `README.md` 的目录。这里使用 .NET 11 运行时和随包生成的程序集。所有输出请选用新文件名和新目录。

```sh
dotnet demo/station/ship/Station.App.dll
dotnet cli/Astra.Mixin.Cli.dll run demo/station/dev/Station.App.dll --mod demo/station/mods/Station.Promo.dll
dotnet cli/Astra.Mixin.Cli.dll run demo/station/ship/Station.App.dll --mod demo/station/mods/Station.Promo.dll --environment ship
```

| 运行方式 | 输出 |
|---|---|
| 部署版，未加载插件 | `fare=12 code=102` |
| 开发版，使用原名 | `fare=16 code=102` |
| 部署版，选择 `ship` | `fare=16 code=102` |

[优惠插件](../samples/Station/Promo/Promo.cs) 在整数重载里把读到的单价加 2，再用真实实例调用静态方法计算折扣。三程的价格为 `(4 + 2) × 3 − 4 / 2 = 16`。这次修改只作用于那一次读取，字段仍为 4。字符串重载接受 `"XZ"`，结果保持 102。

| [开发版](../samples/Station/Dev/Program.cs) | [部署版](../samples/Station/Ship/Program.cs) | 升级版 |
|---|---|---|
| `Station.TicketDesk` | `Shipping.K` | `Shipping.K` |
| `Rate` | `a` | `a` |
| `Quote(int)` | `b(int)` | `q(int)` |
| `Quote(string)` | `c(string)` | `c(string)` |
| `Discount(TicketDesk)` | `d(K)` | `d(K)` |

[名称表](../samples/Station/Promo/ship.astra-map.json) 指定源名、部署名和重载参数。编译器用开发程序集补齐字段类型、静态性、参数和返回值，生成可导出的完整表。开发版无需提供映射参数。部署版需要明确选定环境。

## 建立基线

```sh
dotnet cli/Astra.Mixin.Cli.dll plan demo/station/ship/Station.App.dll --mod demo/station/mods/Station.Promo.dll --environment ship --json > station-plan.json
dotnet cli/Astra.Mixin.Cli.dll audit demo/station/ship/Station.App.dll --mod demo/station/mods/Station.Promo.dll --environment ship --baseline station-plan.json --html station.html
dotnet cli/Astra.Mixin.Cli.dll refmap demo/station/mods/Station.Promo.dll --environment ship --out ship.refmap.json
```

[正常报告](Audit-v0.15.0-Station.html) 列出五条映射。`Refmaps[0].OriginalSha256` 用于核对原始插件，`OutputSha256` 对应实际运行的副本，`MappingSha256` 用于识别环境和名称表变化。第三条命令导出完整表。请保留原插件和基线。

## 宿主升级后只更新映射

[升级版](../samples/Station/Upgrade/Station.Upgrade.csproj) 还保留了一个名为 `b` 的方法，但它现在收取并返回 `long`。运行下面的检查，预期返回 2。即使找得到同名方法，`AM293` 也会指出缺失的精确签名。见 [失效报告](Audit-v0.15.0-StationStale.html)。

```sh
dotnet cli/Astra.Mixin.Cli.dll audit demo/station/upgrade/Station.App.dll --mod demo/station/mods/Station.Promo.dll --environment ship
```

复制 `ship.refmap.json` 为 `upgrade.refmap.json`，只把 `Quote` 且参数为 `["System.Int32"]` 的那一条 `target` 从 `"b"` 改为 `"q"`。不要改字符串重载或插件文件。也可在该目录运行下面的 Python 3 代码生成新表。

```python
import json
from pathlib import Path

doc = json.loads(Path("ship.refmap.json").read_text(encoding="utf-8"))
entry, = (m for m in doc["types"][0]["methods"]
          if m["source"] == "Quote" and m["parameters"] == ["System.Int32"])
assert entry["target"] == "b"
entry["target"] = "q"
with open("upgrade.refmap.json", "x", encoding="utf-8") as output:
    json.dump(doc, output, indent=2)
```

使用新表对照旧基线。预期返回 3，报告含 `AM296`。带旧基线的 `run` 和 `weave` 同样会停在复核阶段。

```sh
dotnet cli/Astra.Mixin.Cli.dll audit demo/station/upgrade/Station.App.dll --mod demo/station/mods/Station.Promo.dll --refmap upgrade.refmap.json --baseline station-plan.json --html upgrade.html
```

打开 [升级报告](Audit-v0.15.0-StationUpgrade.html)，确认两个处理器都选中 `Shipping.K::q(System.Int32)`，折扣仍取自 `d(K)`，插件原始摘要不变。审核通过后，为这个版本单独保存新基线并导出。最后一条命令应输出 `fare=16 code=102`。

```sh
dotnet cli/Astra.Mixin.Cli.dll plan demo/station/upgrade/Station.App.dll --mod demo/station/mods/Station.Promo.dll --refmap upgrade.refmap.json --json > upgraded-plan.json
dotnet cli/Astra.Mixin.Cli.dll weave demo/station/upgrade/Station.App.dll --mod demo/station/mods/Station.Promo.dll --refmap upgrade.refmap.json --baseline upgraded-plan.json --out station-out
dotnet station-out/Station.App.dll
```

## 从 0.14.0 升级

1. 使用同版契约、织入器、运行时和 CLI，重新编译插件和注入点提供方。保持 C# 15 与 .NET 11。此后，同一框架版本内仅宿主名称变化时，可以尝试更新外部映射。
2. 计划格式从 12 升至 13。旧计划返回 `AM160`。保留历史计划，用 0.15.0 在已验证的原始输入上建立新基线。插件配置和清单仍为格式 1。
3. 当前映射范围是程序集简单名不变的顶层非泛型类、普通字段和方法。插件必须能作为无签名托管 IL 写出。请自行维护名称对，核对重载和行为。反射字符串、辅助库、Java refmap、PDB 和强名称重签名不在本次转换范围内。
4. 复测见 [车站集成脚本](../eng/Commands/CheckStation.cs)、[映射测试](../tests/Astra.Mixin.Tests/RefmapChecks.cs) 和 [本地包验证](../eng/Commands/CheckPackages.cs)。原生测试环境为 Linux x64。Windows x64 和 macOS ARM64 仅做交叉发布检查。
