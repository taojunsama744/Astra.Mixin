# Astra Mixin 0.7.0 · 注入组与多目标选择

[快速开始](../README.md) · [选择规则](API.md#注入组与多目标) · [实现与诊断](Engineering.md#注入组和多目标选择)

**方法改名后，同一份插件可以继续工作。** 本版用四个车票计价程序演示适配、拒绝歧义，以及在发布前发现目标切换。它们共用 [一份宿主源码](../samples/Transit/App/Program.cs) 和 [一个独立编译的插件](../samples/Transit/Pass/Pass.cs)。

## 选择一个计价入口

原方法是 `Quote(int)`，改名后叫 `Fare(int)`。所有版本另有一个与计价无关的 `Quote(string)`。插件按参数类型精确筛选，为每笔订单减 1 元。

```csharp
[Group("price", Min = 1, Max = 1)]
[ModifyReturnValue("Quote", ParameterTypes = new[] { typeof(int) }, Require = 0)]
[AlsoTarget("Fare", ParameterTypes = new[] { typeof(int) })]
public static int Discount(int subtotal) => subtotal - 1;
```

`Require = 0` 分别允许两个候选缺席。`Group` 要求最终恰好有一个成功绑定。两个方法都在时，Astra 会列出冲突并阻止启动。需要不同处理逻辑时，可把两个处理器放入同一个组，使用相同的上下限。

## 只修改第二笔订单

每人车费 5 元。插件还给第二笔订单减免一张车票。

```csharp
[ModifyArg(nameof(TicketDesk.Batch), typeof(TicketDesk), "Order", 0,
    Require = 2, Expect = 2, Allow = 3, Ordinal = 1)]
public static int OneFreeRide(int riders) => riders - 1;
```

候选数量先经过 `Require` 和 `Allow` 检查，再按从 0 开始的 `Ordinal` 选出第二笔。第三笔订单出现时，`Expect` 会给出 `AM197` 提示。若只有一笔或多于三笔，硬性范围不满足，插件不能加载。

| 随包目录 | 计价入口 | 原结果 | 启用插件后 | 对应报告 |
|---|---|---|---|---|
| `app` | `Quote(int)` | 25 | 18 | [通过](Audit-v0.7.0-TransitApp.html) |
| `renamed` | `Fare(int)` | 30 | 22，另有 `AM197` 提示 | [允许第三笔](Audit-v0.7.0-TransitRenamed.html) |
| `both` | 两个都有 | 25 | `AM196`，绑定数为 2 | [超过上限](Audit-v0.7.0-TransitBoth.html) |
| `missing` | 两个都缺席 | 25 | `AM196`，绑定数为 0 | [低于下限](Audit-v0.7.0-TransitMissing.html) |

原版两笔订单的人数是 2 和 3。第二笔减免一张后，两笔各付 `2 × 5 − 1 = 9` 元。改名版新增一位乘客的订单，多付 `5 − 1 = 4` 元，合计 22 元。

## 运行与复核

解压完整包，在根目录使用 .NET 11 运行时。最后两条审计命令预期返回 2。

```sh
dotnet demo/transit/app/Transit.App.dll
dotnet cli/Astra.Mixin.Cli.dll run demo/transit/app/Transit.App.dll --mods demo/transit/mods
dotnet cli/Astra.Mixin.Cli.dll run demo/transit/renamed/Transit.App.dll --mods demo/transit/mods
dotnet cli/Astra.Mixin.Cli.dll audit demo/transit/both/Transit.App.dll --mods demo/transit/mods
dotnet cli/Astra.Mixin.Cli.dll audit demo/transit/missing/Transit.App.dll --mods demo/transit/mods
```

用原版生成基线，再检查改名版。报告文件需使用新路径。

```sh
dotnet cli/Astra.Mixin.Cli.dll plan demo/transit/app/Transit.App.dll --mods demo/transit/mods --json > transit.json
dotnet cli/Astra.Mixin.Cli.dll audit demo/transit/renamed/Transit.App.dll --mods demo/transit/mods --baseline transit.json --html transit-review.html
```

[实际升级报告](Audit-v0.7.0-TransitChange.html) 会标出从 `Quote` 到 `Fare` 的切换和候选数量变化。两版的组绑定数都是 1。带原版基线的 `audit`、`run` 和 `weave` 返回 3，需要先复核。`run` 不执行宿主，`weave` 不创建导出目录。确认业务结果后可对改名版重新执行 `plan --json`，将计划另存为新的基线。

## 升级须知

- 本版维持 C# 15 和 .NET 11。契约程序集版本为 `0.7.0.0`。开发期请使用同版工具、契约包及重新编译的插件。
- 当前计划格式为 `SchemaVersion = 5`。新增 `Selections`、`Groups` 两组记录。旧格式返回 `AM160`。请对已验证的原始宿主和插件重新生成计划。
- 指令级补丁默认仍精确命中 1 处。只设置正数 `Require` 时仍精确匹配这个数量。需要浮动时显式设置 `Allow`。`Expect` 是非阻断提示。
- `AlsoTarget` 只选择同一个宿主类型直接声明的方法。每个附加目标需要独立指定重载参数。缺少目标类型、签名错误和不支持的方法体仍会被拦截。构造回调继续受不可取消的 `At.Return` 限制。
- 插件代码以当前进程权限运行。只处理有权扩展的程序并使用受信任的插件。所有包均在本地交付。

## 验证范围

```sh
dotnet restore Astra.Mixin.slnx --source ./packages
dotnet build Astra.Mixin.slnx -c Release --no-restore
dotnet test Astra.Mixin.slnx -c Release --no-restore
python3 eng/check_selections.py
dotnet run --project tests/Astra.Mixin.Tests -c Release --no-build -- --stress
```

[选择器测试](../tests/Astra.Mixin.Tests/SelectionChecks.cs) 覆盖组作用域、独立重载、多个返回点、候选与序号、跳过成员合并、签名错误、基线完整性、并发规划与编译期诊断。[集成测试](../eng/Commands/CheckSelections.cs) 使用同一个插件验证四个宿主、HTML 报告、阻断行为及独立导出。使用 `--bundle` 可直接运行解压包的二进制，`--verifier` 可指向本机 ILVerify。

### 本次实测

- Linux x64，.NET SDK 11.0.101 与运行时 11.0.1。Debug 和 Release 各通过 455 项常规测试，新增 66 项。两个配置均为零警告、零错误。
- 常规压力测试覆盖 100 个独立插件、100 层嵌套包装和 4 个工作线程合计 10,000 次调用。
- 额外在一份临时测试插件中生成 100 个独立 Mixin，复用同一个组名，每组两个候选。原版和改名版分别得到 225、330。两个无效版本各返回 100 条独立的 `AM196`。对比原版和改名版，检出 200 条选择记录变化。
- 本次原生运行环境为 Linux x64。Windows x64、macOS ARM64 的检查限于交叉发布和启动器结构，原生行为还需在相应平台验证。
