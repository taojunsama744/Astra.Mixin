# Astra Mixin 1.0.0-preview.3 · 四个插件一起接入时，怎样定位冲突

2026-12-14 · C# 15 · .NET 11 · RC1 前的本地验证版

[快速开始](../README.md) · [配置问题](Audit-v1.0.0-preview.3-MarketGraph.html) · [织入冲突](Audit-v1.0.0-preview.3-MarketConflict.html) · [恢复结果](Audit-v1.0.0-preview.3-MarketReady.html) · [验证数据](Compatibility-v1.0.0-preview.3.json)

## 在 Windows x64 开始

已有稳定版 .NET 11 SDK 11.0.101 或更新的 11.0.x 时，完整解压发行 ZIP，双击根目录的 `Check-Windows.cmd`。它只使用随包依赖，在临时目录编译一个新插件、保存计划、审计并检查运行结果。看到 `PASSED` 后可在窗口显示的目录中找到项目和报告。该流程无需 Python、Visual Studio 或管理员权限。

另有 Windows x64 完整验证包，已包含相同的发行 ZIP 和便携 Python。解压后双击 `Astra-Win/Start.cmd`。它使用已安装的 .NET SDK，执行十项同包检查、原生启动器核验和 Release 回归。结果写入 `Astra-Result-*.json`，不会自动上传。`local-logs` 可能包含本机路径，请留在本机。

## 从配置错误走到可运行的商店

商店分成结账、定价、目录三个项目。四个插件共用这套宿主，促销插件另带一份折扣库。可以直接查看页首的三份实测报告，也可以从解压后的发行包根目录复现。请在新目录名下保存输出，已有文件或目录会受到保护。

| 插件 | 作用 | 排错时应保留的行为 |
|---|---|---|
| `store.rates` | 接管单价和结账调用 | 单价为 6，结账时加 3 |
| `sale.weekend` | 带两条限时定价规则和一条满量优惠 | 购买至少 10 件时减 1 |
| `store.fees` | 用 `WrapOperation` 包装结账调用 | 服务费加 1，依赖 `store.rates` |
| `store.promo` | 修改定价返回值并加入运费 | 乘 4 再除以 5，按整数截断，另加 2，依赖 `store.fees` |

### 先保存已验证的版本

`ready.json` 是演示中已通过业务验证的配置。先用 10 件商品检查满量优惠，再保存基线。预期输出 `units=10 total=53`。实际项目请从自己的已验证版本建立基线。

```sh
dotnet cli/Astra.Mixin.Cli.dll run demo/market/Market.App.dll --lib demo/market/lib --profile demo/market/profiles/ready.json -- 10
dotnet cli/Astra.Mixin.Cli.dll plan demo/market/Market.App.dll --lib demo/market/lib --profile demo/market/profiles/ready.json --out market-plan.json
```

### 第一次检查会同时找到三项配置问题

```sh
dotnet cli/Astra.Mixin.Cli.dll audit demo/market/Market.App.dll --lib demo/market/lib --profile demo/market/profiles/graph.json --baseline market-plan.json --html market-graph.html
```

此处预期退出码为 2。打开 [配置报告](Audit-v1.0.0-preview.3-MarketGraph.html)，再对照 [fee-broken.json](../samples/Market/Profiles/fee-broken.json)。

- `AM243` 指出服务费插件要求 `store.rates` 至少为 1.3.0，实际为 1.2.0。
- `AM242` 指出必需的 `store.vat` 没有列入配置。
- `AM244` 给出 `sale.weekend → store.fees → sale.weekend`。已启用的可选依赖要求先加载周末插件，`before` 却又要求服务费插件先加载。报告列出两条约束的清单和字段。

在这个演练中，错误来自误用了另一份清单。切换到 `conflict.json` 后，服务费插件恢复使用与其 DLL 对应的 [fee.json](../samples/Market/Profiles/fee.json)。实际升级时请核实依赖版本和用途，避免为了消除错误而随意放宽版本限制。

审计只合并能够独立判断的问题。文件损坏、标识重复、非法版本等会先中止处理。每个存在循环的强连通分量给出一条真实闭合路径。修复后需要再查一次。依赖图无效时尚未打开宿主或插件 DLL，也没有与基线比较。

### 第二次检查定位两处互斥声明

```sh
dotnet cli/Astra.Mixin.Cli.dll audit demo/market/Market.App.dll --lib demo/market/lib --profile demo/market/profiles/conflict.json --baseline market-plan.json --html market-conflict.html
```

此处同样预期退出码为 2。[冲突报告](Audit-v1.0.0-preview.3-MarketConflict.html)里有两条 `AM134`。`Market.App` 和 `Market.Pricing` 各有两条 `Redirect` 争用一处调用。改变优先级不能让两个独占处理器同时接管它。

在“冲突涉及的插件”中可以看到 `store.rates` 有两个直接或间接依赖方。`sale.weekend` 的两条冲突规则共用 `flash`，第三条规则 `flash.bulk` 可单独保留。`fee.service` 出现在执行链里，可以与单个重定向共存。依赖汇总只沿当前启用的必需依赖追踪，实际开关调整仍需重跑审计。

复制同目录的 `conflict.json`，把副本命名为 `fixed.json`。用文本编辑器打开副本，只把 `features` 数组改为 `[]` 并保存。两条冲突规则会一起关闭，周末插件仍能提供满量优惠。如果只想看恢复效果，也可以在下面的命令中直接使用随包的 `ready.json`。专项测试会确认两份配置恰好只差这一个功能开关。

### 最后用原基线确认恢复

```sh
dotnet cli/Astra.Mixin.Cli.dll audit demo/market/Market.App.dll --lib demo/market/lib --profile demo/market/profiles/fixed.json --baseline market-plan.json --html market-ready.html
dotnet cli/Astra.Mixin.Cli.dll weave demo/market/Market.App.dll --lib demo/market/lib --profile demo/market/profiles/fixed.json --baseline market-plan.json --out market-fixed
dotnet market-fixed/Market.App.dll
dotnet market-fixed/Market.App.dll 10
```

[恢复报告](Audit-v1.0.0-preview.3-MarketReady.html)为 `Ready`，已对照原基线，四个插件仍在。4 件商品的总价为 25。10 件商品按 `60 × 4 ÷ 5 + 3 + 1 + 2 − 1` 算得 53。若整包移除周末插件就会丢失最后一元优惠。

## 核心 API 复核

[公开清单](PublicAPI.md)覆盖契约库的 54 个类型、织入器的 57 个类型和运行时的 1 个类型。相对 preview.2，签名、属性适用范围、参数名和默认值的清单无差异。契约程序集版本仍为 `1.0.0.0`，计划格式仍为 17。未增加 JSON 字段。自动化请使用错误码、`Status` 和 `ComparedToBaseline`，不要假设一次审计只会返回一个错误。

[隔离使用方测试](../eng/Commands/CheckPublicApi.cs)仅引用 `Astra.Mixin.Runtime`。它会检查 NuGet 依赖解析、核对三个库和工具包里的 DLL，再在外部项目中运行与源码测试相同的签名检查。另有五份历史发行包参与比较，覆盖 0.19.0、0.20.0、0.20.1、preview.1 和 preview.2。每版检查三个库，回放 Workshop、Generic、Twin 的原始插件与计划。15 组 SDK ApiCompat 和 15 组回放已通过。覆盖范围见[兼容性约定](Compatibility.md)。

## RC1 验证进度

- Linux x64 在 SDK 11.0.100 配运行时 11.0.0、SDK 11.0.101 配运行时 11.0.1 上各通过 1,433 项回归。后者另验证了 `dotnet format` 的自动修复。项目 `global.json` 仍从 11.0.101 开始选择 SDK。
- 4,096 份模拟清单测试涵盖两组循环、缺依赖、版本不符、输入逆序和修复。真实程序集的规模测试另有 256 个插件、1,024 个处理器和 8,192 个生成方法。宿主与插件合计 257 个程序集经 ILVerify 验证。
- 商店冲突发生时，`run` 没有启动宿主，`plan` 和 `weave` 没留下输出。修复后的导出包含 9 个通过 ILVerify 的程序集。移走原始输入后仍能运行，原始文件与基线哈希未变。
- 2026-12-14 补记。Windows x64 已通过 10 项同包检查、原生启动器和 1,433 项 Release 回归。见[双平台核验](Native-x64-v1.0.0-preview.3.md)。[后续的 RC1 试验](RC1-Rehearsal.md)使用独立构建，结果单独记录。macOS arm64 原生验证暂缓，三平台同包汇总条件保持不变。
- 还需收集外部插件作者的接入反馈，确认自有代码许可和包名归属。暂未冻结 1.0 API，未向 NuGet.org 发布。

解压发行包后，可用 Python 和本机 .NET SDK 运行以下专项。需要严格验证导出时，在第一条命令后追加 `--verifier` 和可信的 ILVerify 可执行文件路径。

```sh
python eng/check_conflicts.py --bundle --scale
python eng/check_public_api.py --bundle
```
