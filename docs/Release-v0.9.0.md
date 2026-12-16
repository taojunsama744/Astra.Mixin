# Astra Mixin 0.9.0 · 对象创建、数组读写与整方法包装

[快速开始](../README.md) · [对象创建](API.md#对象创建) · [数组读写](API.md#数组读写) · [整方法包装](API.md#整方法包装) · [实现与诊断](Engineering.md#对象创建数组读写与整方法包装)

**这次用两个独立插件改变同一轮计分。** 一个插件调整创建对象时的输入并给最终结果加分，另一个插件检查是否允许计分，并分别修改排行榜上的存值和读值。两个插件只引用宿主与 Astra 契约，互相无需引用。

## 跑一轮计分

解压完整包，在根目录执行。运行示例只需 .NET 11 运行时。

```sh
dotnet demo/climb/Climb.App.dll
dotnet cli/Astra.Mixin.Cli.dll run demo/climb/Climb.App.dll --mod demo/climb/mods/Climb.Bonus.dll
dotnet cli/Astra.Mixin.Cli.dll run demo/climb/Climb.App.dll --mod demo/climb/mods/Climb.Event.dll
dotnet cli/Astra.Mixin.Cli.dll run demo/climb/Climb.App.dll --mods demo/climb/mods
dotnet cli/Astra.Mixin.Cli.dll run demo/climb/Climb.App.dll --mods demo/climb/mods -- 0
```

| 宝石数 | 插件 | 数组存值 `saved` | 最终结果 `shown` | 计分次数 `rounds` |
|---:|---|---:|---:|---:|
| 5 | 无 | 15 | 15 | 1 |
| 5 | Bonus | 24 | 29 | 1 |
| 5 | Event | 16 | 32 | 1 |
| 5 | Bonus 和 Event | 25 | 55 | 1 |
| 0 | Bonus 和 Event | 0 | 0 | 0 |

### 同一轮的调用顺序

[原始方法](../samples/Climb/App/Program.cs) 只有四步。

```csharp
Rounds++;
var round = new Round(gems, 3);
board[lane] = round.Points;
return board[lane];
```

1. [Event](../samples/Climb/Event/Event.cs) 的 `WrapMethod` 优先级为 20，最先进入。宝石数小于等于 0 时直接返回 0，否则调用 `next`。
2. [Bonus](../samples/Climb/Bonus/Bonus.cs) 的 `WrapMethod` 优先级为 10，进入后继续调用 `next`。宿主把计分次数加 1。
3. 创建 `Round` 时，Bonus 的 `ModifyArgs` 把 5 和 3 各加 1，构造器算出 `6 × 4 = 24`。
4. Event 的 `ModifyArray` 写入处理器加上位置编号 1，数组保存 25。它的读取处理器将本次读到的值翻倍，宿主返回 50。
5. 控制权回到 Bonus，它把 50 加 5。Event 原样返回 55。

两层包装器都选中方法入口，其余三个处理器各占一个指令位置。[完整组合的审计报告](Audit-v0.9.0-Climb.html) 列出了全部四个位置。优先级决定同一阶段、同一位置的处理顺序。不同位置何时执行由宿主的控制流决定。

## 定位与升级检查

```sh
dotnet cli/Astra.Mixin.Cli.dll locals demo/climb/Climb.App.dll Climb.ScoreCard::Record
dotnet cli/Astra.Mixin.Cli.dll plan demo/climb/Climb.App.dll --mods demo/climb/mods --json > climb.json
dotnet cli/Astra.Mixin.Cli.dll audit demo/climb/Climb.App.dll --mod demo/climb/mods/Climb.Bonus.dll --baseline climb.json --html change.html
```

随包 Release 宿主在 `IL_0012` 创建 `Round`，在 `IL_0020` 写入 `System.Int32[]`，在 `IL_0023` 读回。切换构建后请重新运行 `locals` 查找位置。

最后一条命令刻意移除了 Event。预期退出码为 3，状态为 `Review`，报告路径需尚不存在。见 [移除后的报告](Audit-v0.9.0-ClimbChange.html)。带同一基线的 `run` 和 `weave` 会停止执行。即使剩下的插件可以独立运行，计分规则也已经发生了变化。

## 支持范围

- `At.NewObject` 选择调用方创建具体、非泛型普通引用类的 `newobj`，可观察、改实参、包装、重定向和变换结果。创建时没有接收者。宿主构造器自身仍只支持不可取消的返回回调和已有的字段初始化能力。
- `At.ArrayRead`、`At.ArrayWrite` 与 `ModifyArray` 选择类型明确的一维零起点数组元素。允许追加 `LocalCapture`。读操作的变换只影响本次取值。写操作保留越界、空数组引用和引用类型协变检查。多维数组、元素取地址和数组分配不在范围内。不能证明数组类型时用 `AM223` 指出位置。
- `WrapMethod` 使用强类型 `Func` 或 `Action`。实例和所有形参都须显式传递。每次 `next` 都会再执行内层，原方法的副作用可能重复发生。支持普通同步方法，排除构造器、带同步标记的目标、泛型、按引用签名及异步状态机。不能和 `Overwrite` 占用同一目标。
- 编译期新增 `ASA020` 至 `ASA022`。织入阶段新增 `AM220` 至 `AM223`。参见 [诊断表](Engineering.md#错误定位)。
- 保持 C# 15 与 .NET 11。契约程序集版本更新为 `0.9.0.0`，请同步更新工具和库并重新编译插件。计划升级到 `SchemaVersion = 7`，新增 `Operation`、`ArrayType` 与 `ArrayContext`。旧计划返回 `AM160`。用当前版本对已验证的原始输入重新生成基线，保留旧文件供版本对照。
- 仅为有权扩展的应用加载受信任的插件。插件具备当前进程的权限。发行包供本地使用。

## 验证记录

```sh
dotnet restore Astra.Mixin.slnx --source ./packages
dotnet build Astra.Mixin.slnx -c Release --no-restore
dotnet test Astra.Mixin.slnx -c Release --no-restore
python3 eng/check_climb.py
dotnet run --project tests/Astra.Mixin.Tests -c Release --no-build -- --stress
```

[集成检查](../eng/Commands/CheckClimb.cs) 可加 `--bundle` 直接运行随包二进制，加 `--verifier` 指向本地 ILVerify。[组合测试源码](../tests/Astra.Mixin.Tests/DeepChecks.cs) 包含构造器重载、递归、虚方法分派、异常过滤器、数组类型推断、并发和冲突案例。

- 在 Linux x64、.NET SDK 11.0.101、运行时 11.0.1 上实测。Debug 和 Release 各通过 603 项测试，较 0.8.0 新增 83 项。两种构建均为零警告、零错误。
- 反序声明 100 层 `WrapMethod`，按 `Order` 排好后并发执行 1,000 次，每层都检查输入。另一个组合测试并行执行 10,000 次，对每次调用分别检查数组存值与方法返回值。
- 原有压力测试使用 100 个独立插件、700 个处理器，覆盖 100 层 `WrapOperation`、200 次取消、700 次异常后恢复及 10,000 次共享上下文调用。12 个可卸载上下文均已回收。
- 源码工作区的常规、压力和导出示例检查中，ILVerify 累计检查 3,203 个方法实例，全部通过。该统计包含多个构建配置和重复检查的程序集。
- Linux x64 已原生启动。Windows x64 和 macOS ARM64 已验证交叉发布、启动器格式和运行时目标，尚未在对应系统上原生运行。
