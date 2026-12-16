# Astra Mixin 0.8.0 · 局部变量捕获与多实参修改

[快速开始](../README.md) · [捕获规则](API.md#局部变量捕获) · [实参规则](API.md#一次修改多个实参) · [实现与诊断](Engineering.md#捕获局部变量与修改实参)

**插件现在可以直接使用宿主在方法内部算好的值。** 假设打印店接到一笔 8 份订单，每份 6 元。店里每打印 4 份积 1 分，原程序记下积分，照常收取 48 元。插件允许用本单积分抵扣 2 份，再把每份单价减到 5 元，最终只收 30 元。

## 先找准局部变量

解压完整包，在根目录使用 .NET 11 运行时执行以下命令。第一条运行原程序，第二条读取该版本 DLL 的原始局部变量和指令，第三条启用插件。

```sh
dotnet demo/printlab/app/PrintLab.App.dll
dotnet cli/Astra.Mixin.Cli.dll locals demo/printlab/app/PrintLab.App.dll PrintLab.PrintDesk::Quote
dotnet cli/Astra.Mixin.Cli.dll run demo/printlab/app/PrintLab.App.dll --mods demo/printlab/mods
```

随包 Release 版中，`V_0` 为 `System.Int32`，在 `IL_0003` 写入。`Charge` 位于 `IL_001C`，旁边的 `assigned=[V_0]` 表示每条到达该处的路径都已显式写入这个槽位。`locals` 可用 `--json` 输出，能在没有 PDB、还没编写插件时查看。

## 一次处理两个实参

[宿主源码](../samples/PrintLab/App/Program.cs) 中的 `Quote` 计算积分，然后调用 `Charge(copies, 6)`。下面是独立编译的 [优惠插件](../samples/PrintLab/Offer/Offer.cs)。

```csharp
using Astra.Mixin;
using PrintLab;

[Mixin(typeof(PrintDesk), Id = "printlab.offer")]
public static class Offer
{
    [ModifyArgs(nameof(PrintDesk.Quote), typeof(PrintDesk), "Charge")]
    public static void Apply(ref int copies, ref int rate, [LocalCapture(0)] int credits)
    {
        copies = Math.Max(0, copies - credits);
        rate = Math.Max(1, rate - 1);
    }

    [Inject(nameof(PrintDesk.Quote), At.Return)]
    public static void Receipt(int requested, [LocalCapture(0)] int credits, CallbackInfo<int> info)
        => Console.WriteLine($"requested={requested} credits={credits} due={info.ReturnValue}");
}
```

`ModifyArgs` 拿到本次内层调用的实参副本，`LocalCapture` 按值读取积分。返回回调同时拿到外层订单的原始份数、返回时的积分和最终金额。运行结果如下。

```text
requested=8 credits=2 due=30
copies=6 rate=5 total=30 calls=1
```

`ModifyArg` 与 `ModifyArgs` 共享优先级和 `Order` 排序，后执行的处理器看到前一个处理器改过的值。每个接收者和实参表达式只求值一次。`ref` 只指向内层调用的临时实参。若要改变宿主自身的局部变量，可继续使用 `ModifyVariable`。

## 同一份插件遇到三种宿主

| 随包目录 | 原始实现 | 使用原版基线时的结果 | 实际报告 |
|---|---|---|---|
| `app` | 每 4 份积 1 分 | `Ready`，收费 30 元 | [已绑定的实参与槽位](Audit-v0.8.0-PrintLabApp.html) |
| `changed` | 每 2 份积 1 分 | `Review`，返回 3。单独验证新版结果为 20 元 | [AM165 公式变化](Audit-v0.8.0-PrintLabChanged.html) |
| `partial` | 只有达到门槛才计算积分 | `Blocked`，返回 2。存在未写入槽位的路径 | [AM213 分支漏赋值](Audit-v0.8.0-PrintLabPartial.html) |

```sh
dotnet cli/Astra.Mixin.Cli.dll plan demo/printlab/app/PrintLab.App.dll --mods demo/printlab/mods --json > printlab.json
dotnet cli/Astra.Mixin.Cli.dll audit demo/printlab/changed/PrintLab.App.dll --mods demo/printlab/mods --baseline printlab.json --html formula.html
dotnet cli/Astra.Mixin.Cli.dll audit demo/printlab/partial/PrintLab.App.dll --mods demo/printlab/mods --baseline printlab.json --html partial.html
```

报告文件需使用新路径。公式变化时，槽位、类型、调用偏移都相同。审计报告能定位积分写入前的差异。

```text
原版  V_0 IL_0003  ldarg.1 → ldc.i4.4 → div → [stloc.0]
新版  V_0 IL_0003  ldarg.1 → ldc.i4.2 → div → [stloc.0]
```

即使示例入口固定传入 8，`partial` 的 `Quote` 仍可能被其他代码以更小的数值调用，Astra 会在加载前阻止捕获。带基线的 `run` 和 `weave` 会在需要复核或检查失败时停下，不启动宿主，也不创建导出目录。

## 适用范围与升级

- `LocalCapture` 支持普通方法的 `Inject` 返回回调、调用和字段观察，以及 `ModifyArgs`。以所选构建的原始槽位为准，按值传入。切换优化等级或宿主版本时重新检查。编号和类型都相同也可能对应不同的业务变量。
- 赋值证明只依赖显式 `stloc` 和短指令形式。间接赋值或依赖异常处理前写入的场景可能被保守拒绝。构造器和入口回调暂不开放捕获。`ModifyArgs` 接受普通的按值调用，为每个显式实参声明一个精确匹配的 `ref` 参数。
- 仍使用 C# 15、.NET 11 和契约程序集 `0.8.0.0`。升级时重新编译插件。`SchemaVersion = 6` 新增 `CapturedLocals`、`ModifiedArguments` 和 `CaptureStores`。旧计划返回 `AM160`，请用本版工具在已验证的原始输入上重新生成基线。
- 只在有权扩展的托管应用上加载可信插件。发布包供本地使用。

## 如何复测

```sh
dotnet restore Astra.Mixin.slnx --source ./packages
dotnet build Astra.Mixin.slnx -c Release --no-restore
dotnet test Astra.Mixin.slnx -c Release --no-restore
python3 eng/check_capture.py
dotnet run --project tests/Astra.Mixin.Tests -c Release --no-build -- --stress
```

[集成检查](../eng/Commands/CheckCapture.cs) 可加 `--bundle` 直接运行归档内的二进制，`--verifier` 可指向本地 ILVerify。[联合测试](../tests/Astra.Mixin.Tests/CaptureChecks.cs) 覆盖正常与异常出口、循环和分支、实参求值、并发调用、签名诊断与计划完整性。

### 本次实测

- 在 Linux x64、.NET SDK 11.0.101、运行时 11.0.1 上构建。Debug 和 Release 各通过 520 项测试，比 0.7.0 增加 65 项。两种配置均为零警告、零错误。
- 同一调用点上，两个参数表达式分别求值一次。调用前观察、单实参修改、整组修改、第二次单实参修改、包装器、重定向、结果变换、调用后观察、返回回调依次留下 `123456789` 的记录。
- 一个插件内的 100 个 `ModifyArgs` 处理器共用两个实参临时槽，10,000 次并行调用均得到各自的预期结果。另有 100 个独立插件、100 层嵌套包装的压力测试。
- 源码工作区的常规、压力及导出示例检查中，ILVerify 累计检查 2,911 个方法实例，全部通过。该数字包含重复验证的程序集和不同构建配置。
- Linux x64 完成原生启动。Windows x64、macOS ARM64 完成交叉发布、启动器格式和运行时目标检查，尚未在对应系统上原生运行。
