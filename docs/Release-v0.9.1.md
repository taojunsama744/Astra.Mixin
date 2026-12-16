# Astra Mixin 0.9.1 · 高频回调、冲突定位与导出验证

[快速开始](../README.md) · [回调规则](API.md#高频回调) · [冲突参与方](API.md#如何读冲突报告) · [公开签名](PublicAPI.md)

**现在可以逐个处理器选择 `CallbackRef`。** 需要同步修改参数、取消或变换返回值时，可以用它减少托管堆分配。原来的 `CallbackInfo` 仍然可用。同一个方法可以同时接受这两种回调，也能继续叠加 `WrapMethod` 和 `ModifyReturnValue`。

## 用四个插件处理同一批读数

[Pulse 宿主](../samples/Pulse/App/Program.cs) 有两路仪表。依次送入第 0 路的 3、第 1 路的 12、第 0 路的 −2、第 1 路的 5。解压完整包，在根目录运行以下命令。这里只需要 .NET 11 运行时。

```sh
dotnet demo/pulse/Pulse.App.dll
dotnet cli/Astra.Mixin.Cli.dll run demo/pulse/Pulse.App.dll --mods demo/pulse/mods
```

```text
readings=3,12,1,17 units=1,17 accepted=4
readings=12,60,-1,90 units=6,30 accepted=3 attempts=4 skipped=1
```

| 插件 | 介入位置 | 实际变化 |
|---|---|---|
| [Stats](../samples/Pulse/Stats/Stats.cs) | `WrapMethod` 包住每次记录，`CallbackInfo<string>` 追加摘要 | 即使入口提前返回，也能看到一共调用 4 次，其中 1 次未入账 |
| [Guard](../samples/Pulse/Guard/Guard.cs) | 入口 `CallbackRef<int>` | 把 12 限制为 10。遇到 −2 就返回 −1，跳过原主体和返回处理器 |
| [Scale](../samples/Pulse/Scale/Scale.cs) | `WrapOperation` 包装换算函数 | 把三笔有效读数换算成 6、20 和 10，两路最终用量分别为 6、30 |
| [Tariff](../samples/Pulse/Tariff/Tariff.cs) | 返回 `CallbackRef<int>` | 两路每单位分别计价 2、3。最后一笔的累计费用为 `30 × 3 = 90`，仪表仍保存用量 30 |

下例是 Guard 的入口。`ticks` 使用 `ref` 改写形参。`callback` 按值传入，它引用本次调用的取消状态与结果。

```csharp
[Inject(nameof(Meter.Record), At.Head, Cancellable = true)]
public static void Validate(int channel, ref int ticks, CallbackRef<int> callback)
{
    if (ticks < 0) callback.CancelWith(-1);
    else ticks = Math.Min(10, ticks);
}
```

`CallbackRef` 用于 `void` 目标，`CallbackRef<T>` 的 `T` 与目标返回类型一致。二者都是 `readonly ref struct`，只在当前同步调用中使用。同一个处理器中复制的值共享更新。不能把它放进普通对象字段、闭包或跨 `await` 使用。需要继续传递对象回调给现有代码时保持 `CallbackInfo`。只做 `T → T` 计算时仍可用 `ModifyReturnValue`。

## 性能实测

在 Linux x64、.NET 11.0.1 的 Release 构建上，用同一套 [100 插件压力场景](../tests/Astra.Mixin.Tests/StressWorld.cs) 对照两种回调。每个插件在被测方法中声明一个入口、一个返回、两个内部观察和一个实参变换。第二组额外为每个插件加一个 `WrapOperation`。每个规模先做两轮预热，再独立测量九轮，每轮连续调用 2,048 次。下表取 `mixed` 的耗时和当前线程托管分配量中位数。

| 插件数 | 对象回调 B/次 | 栈回调 B/次 | 对象回调 ns/次 | 栈回调 ns/次 | 加包装后的对象回调 ns/次 | 加包装后的栈回调 ns/次 |
|---:|---:|---:|---:|---:|---:|---:|
| 0 | 0 | 0 | 76.56 | 75.93 | 76.42 | 97.66 |
| 1 | 48 | 0 | 149.27 | 139.60 | 179.25 | 189.16 |
| 10 | 480 | 0 | 792.19 | 638.77 | 1,192.09 | 1,023.00 |
| 50 | 2,400 | 0 | 4,011.28 | 3,516.60 | 6,173.83 | 6,012.11 |
| 100 | 4,800 | 0 | 8,568.99 | 7,918.02 | 14,509.57 | 14,215.28 |

两组测得的每次分配字节数相同。100 个插件时，入口和返回共 200 个回调，每次调用省下 4,800 字节。**零分配只描述这段已预热的循环。** 规划、首次加载、异常、字符串构造和插件自己创建的对象都可能分配内存。耗时会受运行环境影响。加入调用包装后，单插件场景下的栈回调在这轮测量中略慢。请结合自己的负载复测。

原始记录包括织入、绑定、首次调用、混合路径和直接结果变换各阶段的数据。

- 普通负载的 [CallbackInfo](Stress-v0.9.1-CallbackInfo.json) 和 [CallbackRef](Stress-v0.9.1-CallbackRef.json)
- 加入包装后的 [CallbackInfo](Stress-v0.9.1-CallbackInfo-Wrap.json) 和 [CallbackRef](Stress-v0.9.1-CallbackRef-Wrap.json)

## 让冲突报告指出具体参与方

用全部四个常规插件保存基线，再额外加载 [Fixed](../samples/Pulse/Fixed/Fixed.cs)。它以优先级 999 对 `Record` 申请独占替换。

```sh
dotnet cli/Astra.Mixin.Cli.dll plan demo/pulse/Pulse.App.dll --mods demo/pulse/mods --json > pulse.json
dotnet cli/Astra.Mixin.Cli.dll audit demo/pulse/Pulse.App.dll --mods demo/pulse/mods --baseline pulse.json
dotnet cli/Astra.Mixin.Cli.dll audit demo/pulse/Pulse.App.dll --mods demo/pulse/mods --mod demo/pulse/conflict/Pulse.Fixed.dll --baseline pulse.json --json
```

第二条命令返回 0，见 [正常组合](Audit-v0.9.1-Pulse.html)。最后一条应返回 2，见 [五方冲突 AM184](Audit-v0.9.1-PulseConflict.html)。保留四个原插件时应去掉 Fixed，或把独占替换改成调用 `next` 的包装器。仅修改优先级不能解除独占冲突。

`Findings[].Participants` 还会列出重复 ID、接口归属和重定向冲突的参与方。`Resolution` 给出处理建议。可参照 [两处独占冲突](Audit-v0.9.1-Ownership.html) 和 [五个处理器中两个重定向冲突](Audit-v0.9.1-Conflict.html)。

## 导出检查与升级

```sh
dotnet cli/Astra.Mixin.Cli.dll weave demo/pulse/Pulse.App.dll --mods demo/pulse/mods --baseline pulse.json --out pulse-copy
dotnet pulse-copy/Pulse.App.dll
```

- 如需静态验证，按 [导出前验证](API.md#导出前验证) 给 `weave` 增加 `--verify-il` 和本地可信 ILVerify 可执行文件路径。验证器单独安装。检查覆盖临时目录内的所有 DLL，通过后才发布新目录。工具返回非零时提示 `AM230` 并清理临时输出。`stackalloc` 等指令可能无法通过验证，排查时请先确认原始程序集的结果。
- 保持 C# 15、.NET 11 与计划格式 7。契约程序集升级到 `0.9.1.0`。建议同步升级包和 CLI，重新编译插件后复核原基线。切换回调会改变方法签名及程序集指纹。核对差异、通过业务测试后再另存基线。存量 `CallbackInfo` 源码无需改写。
- `PlanSnapshot.Parse` 会检查入口偏移、正常返回指令、回调与返回值的类型及标志一致性。快照用于比较变动，应妥善保管已审核的原始输入和基线。
- [公开 API 清单](PublicAPI.md) 包含 75 个公开类型。发布前由测试检查签名差异。该清单记录当前接口，尚未承诺跨版本二进制兼容。插件和外部验证工具都要来自可信来源。

## 复测

```sh
dotnet restore Astra.Mixin.slnx --source ./packages
dotnet build Astra.Mixin.slnx -c Release --no-restore
dotnet test Astra.Mixin.slnx -c Release --no-restore
python3 eng/check_pulse.py
python3 eng/check_callbacks.py
python3 eng/check_callbacks.py --wrap
dotnet run --project tests/Astra.Mixin.Tests -c Release --no-build -- --stress
dotnet run --project tests/Astra.Mixin.Tests -c Release --no-build -- --stress --ref
```

[Pulse 集成检查](../eng/Commands/CheckPulse.cs) 支持 `--bundle` 使用随包二进制。指定 `--verifier` 时会额外编译一段使用 `stackalloc` 的独立测试程序，核对真实的失败诊断和清理行为。[分配量检查](../eng/Commands/CheckCallbacks.cs) 额外接受 `--reports`，用于将本次结果保存到新路径。

### 本次验证结果

- Linux x64，.NET SDK 11.0.101，运行时 11.0.1。Debug 与 Release 各通过 659 项测试，较 0.9.0 新增 56 项。两种构建均为零警告、零错误。
- 两种回调分别运行 100 个独立插件、700 个处理器和 100 层调用包装。每种模式检查了 12 次打乱顺序的并行规划、200 个取消位置、700 次异常后恢复、四个工作线程共享上下文的 10,000 次调用和 12 个上下文回收。
- Release 常规、压力和示例的成功验证记录合计 4,355 个方法实例，包含重复检查的程序集。特意触发 `AM230` 的负向测试单列。Pulse 的 16 种插件组合全部通过。
- 在 Linux x64 上运行程序和工具。Windows x64 与 macOS ARM64 的原生运行仍需在对应系统上验证。
