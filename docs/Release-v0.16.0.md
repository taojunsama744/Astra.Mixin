# Astra Mixin 0.16.0 · 命名切片

在一段录音里，开场和返场需要打标，中间的试音要跳过。它们调用的都是 `Play`。现在可以用两段命名范围和一个处理器表达这条规则。

[快速开始](../README.md) · [切片 API](API.md#命名切片) · [Java Mixin 对照](MixinParity.md#命名切片) · [诊断](Engineering.md#错误定位)

## 跑一次录音室示例

解压完整开发包，在包含 `README.md` 的目录使用 .NET 11 运行时。每个目录存放同一插件的一种构建，运行时一次选一个目录。

```sh
dotnet demo/studio/Studio.App.dll
dotnet cli/Astra.Mixin.Cli.dll run demo/studio/Studio.App.dll --mods demo/studio/mods
dotnet cli/Astra.Mixin.Cli.dll run demo/studio/Studio.App.dll --mods demo/studio/overlap
```

| 运行方式 | 第一段 | 第二段 | 实际输出 |
|---|---|---|---|
| 仅宿主 | 无 | 无 | `played=6 marked=0` |
| [开场与返场](Audit-v0.16.0-Studio.html) | 第 2、3 首 | 第 5 首 | `played=6 marked=235` |
| [两段重叠](Audit-v0.16.0-StudioOverlap.html) | 第 2、3 首 | 第 3、4 首 | `played=6 marked=234` |

[宿主](../samples/Studio/App/Program.cs) 的 `Record` 按顺序播放六首歌，`Marked` 逐位记录打标次序。下面显示每个版本实际覆盖的位置。点号表示这次播放没有打标。

```text
曲目              1  2  3  4  5  6
opening           ·  ✓  ✓  ·  ·  ·
encore            ·  ·  ·  ·  ✓  ·
普通版合并结果    ·  2  3  ·  5  ·

opening           ·  ✓  ✓  ·  ·  ·
encore（重叠版）  ·  ·  ✓  ✓  ·  ·
重叠版合并结果    ·  2  3  4  ·  ·
```

## 写法

从 [标记插件源码](../samples/Studio/Markers/Markers.cs) 取出普通构建的处理器如下。

```csharp
[Slice(Id = "opening", FromOwner = typeof(Session), From = nameof(Session.Start),
       ToOwner = typeof(Session), To = nameof(Session.Pause))]
[Slice(Id = "encore", FromOwner = typeof(Session), From = nameof(Session.Resume),
       ToOwner = typeof(Session), To = nameof(Session.Stop))]
[Inject(nameof(Session.Record), At.Invoke, Owner = typeof(Session), Member = nameof(Session.Play),
        Slice = "opening", Shift = Shift.After, CaptureInstance = true, Require = 3)]
[AlsoAt(At.Invoke, Owner = typeof(Session), Member = nameof(Session.Play), Slice = "encore")]
public static void Mark(Session session) => session.Marked = session.Marked * 10 + session.Last;
```

`Shift.After` 让处理器读到刚刚播放的曲目。`Require = 3` 检查两段合并后唯一的候选数。重叠版的第 3 首同时出现在两行候选里，只执行一次。若加上 `Ordinal = 1`，两个版本都只会标记第 3 首。

```sh
dotnet cli/Astra.Mixin.Cli.dll plan demo/studio/Studio.App.dll --mods demo/studio/overlap
```

在 `Slice opening` 和 `Slice encore` 下能找到一个共同的字节偏移。最后的 `Multi x3` 只列出三个执行位置。Debug 与 Release 的具体偏移可能不同。

## 边界变了而命中位置没变

先在已验证的普通版上创建计划，再用 `review` 目录下的版本对照。使用新的文件名保存输出。

```sh
dotnet cli/Astra.Mixin.Cli.dll plan demo/studio/Studio.App.dll --mods demo/studio/mods --json > studio-plan.json
dotnet cli/Astra.Mixin.Cli.dll audit demo/studio/Studio.App.dll --mods demo/studio/review --baseline studio-plan.json --html studio-review.html
```

第二条命令应返回 3。[复核报告](Audit-v0.16.0-StudioReview.html) 中，`AM162` 提醒插件文件发生变化，`AM303` 指出 `opening` 的起点从默认要求唯一变为 `FromOrdinal = 0`。现在只有一次 `Start`，两者选中的指令完全相同。若以后增加第二次 `Start`，默认声明会报歧义，指定序号则继续取第一次。带原基线的 `run` 和 `weave` 会在执行或导出之前停下。

## 边界逆序时停止

```sh
dotnet cli/Astra.Mixin.Cli.dll audit demo/studio/Studio.App.dll --mods demo/studio/reversed
```

这次 `encore` 的起点 `Stop` 在终点 `Resume` 之后。预期返回 2，`AM137` 指明失效的范围。详见 [逆序报告](Audit-v0.16.0-StudioReversed.html)。编译阶段还能通过 `ASA029` 查出名称上的错误，运行前的相应诊断为 `AM300` 至 `AM302`。

## 验证并导出

```sh
dotnet cli/Astra.Mixin.Cli.dll weave demo/studio/Studio.App.dll --mods demo/studio/mods --baseline studio-plan.json --out studio-out
dotnet studio-out/Studio.App.dll
```

输出应为 `played=6 marked=235`。`studio-out/astra-plan.json` 中的 `Selections[].Slices` 列出每个选择器的边界、范围和候选偏移。`Hooks[].Offsets` 列出合并后的实际位置。

## 从 0.15.0 升级

- 开发基线仍为 C# 15 和 .NET 11。使用同版工具和契约，重新编译插件及注入点扩展。原有匿名 `[Slice]` 继续生效。引用只在当前处理器上解析，每段声明都应有选择器引用。
- 计划从格式 13 升至 14。旧计划返回 `AM160`。保留历史文件，用当前工具在已验证的原始输入上重新创建基线。插件配置、清单与 Refmap 仍为格式 1。
- 自定义 `InjectionPoint` 每个目标接收一次去重后的并集。`Instructions` 相邻项可能跨过未纳入的区间。依赖连续指令的扩展请查看 `context.Slices`。普通 `At.Return`、`At.Tail` 可选择单段，`Head`、构造回调和整体包装不接受切片。
- 复测见 [专项测试](../tests/Astra.Mixin.Tests/NamedSliceChecks.cs)、[录音室集成脚本](../eng/Commands/CheckStudio.cs) 和 [本地包验证](../eng/Commands/CheckPackages.cs)。原生运行环境为 Linux x64。Windows x64 和 macOS ARM64 只做交叉发布检查。
