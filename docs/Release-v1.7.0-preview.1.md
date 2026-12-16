# Astra Mixin 1.7.0-preview.1

[English guide](AuthorGuide.md) · [中文手册](API.md) · [Java comparison](MixinParity.en.md) · [Java 对照](MixinParity.md) · [路线图](Roadmap.md)

## Choose a smaller change

For a game that computes `(price * units + fee) + price * units / 5`, match the product that feeds the delivery calculation. Only the operation inside `@(...)` changes. At 100 per unit, 3 units and a fee of 60 the new quote is 270. The extra charge still uses the full subtotal.

```csharp
// Quote(int price, int units, int fee)
[Definition("price", Argument = 0, Type = typeof(int))]
[Definition("units", Argument = 1)]
[ModifyExpressionValue("Quote"), Expression("@(price * units) + fee")]
public static int Half(int subtotal) => subtotal / 2;
```

| Preview | What to try | Guide |
|---|---|---|
| 1.3 | Bind operands and exact members with `Definition`. Match one operand with `?`. Capture one operation in context. | [Expressions](Expressions.md) |
| 1.4 | Select flags, shifts, type tests, casts, strings, array allocation, length, reads or writes. | [Supported operations](Expressions.md#flags-types-arrays-and-strings) |
| 1.5 | Wrap an operation with typed inputs and a continuation. Review shared sites with `AM188`. | [Wrappers](Expressions.md#wrap-the-operation) |
| 1.6 | Opt in to isolated private members, simple conditional initialization and closed generic interfaces. | [Members](Members.md) |
| 1.7 | Bring along a private helper or closure, override an inherited virtual method, or keep an existing implementation behind an interface. | [Dispatch and original calls](Members.md#override-a-method-inherited-from-the-game) |

Update the CLI, runtime and author package together. The contract version is `1.7.0.0`. This version writes schema 21 and accepts valid plans from 17 through 21. Review changes with `audit --baseline` before saving a new plan. Keep the original game, previous tools, mod binaries and approved plan together for rollback. Older loaders reject newer contracts with `AM151`.

## 从 1.2 升级

上面的例子有两次相同的乘法。选择器用外层加法确定是哪一次，只给第一笔小计打折。即使游戏把附加费提前计算，仍按全价收取 60。遇到多个候选时先看 `targets --expressions`。向导只在上下文能唯一定位时提供 `c` 选项。

| 目标 | 选择 | 限制和诊断 |
|---|---|---|
| 定位重复的计算 | [表达式与别名](Expressions.zh-CN.md) | 一个处理器捕获一处，完整上下文须在切片内。操作数来自原始 IL，无法跨任意控制流推断。默认命中多处报 `AM131`。 |
| 改输入、保留原操作 | `WrapOperation` 和 `Func` 或 `Action` | `next` 每调用一次就执行一次内层操作。跨程序集共享表达式会提示 `AM188`，加 `--strict-expressions` 后阻止运行和导出。返回值的 `--strict-returns` 可单独控制。 |
| 给对象添加状态 | [`AutoMerge = true`](Members.zh-CN.md) | 默认关闭。私有状态按模组隔离。单层私有辅助类及受支持的同步闭包可以迁移。开放泛型、任意嵌套、异步状态机不在范围内。 |
| 只覆盖某个子类 | `VirtualOverride` | 需要已实现且未密封的可访问继承虚方法。两方覆盖同一目标的同一槽时报 `AM344`。 |
| 实现接口并复用游戏逻辑 | `Intrinsic` | 默认复用宿主的直接声明，缺失时走非递归回退。`Displace = true` 保留原实现并独占入口。遇到其他替换或钩子报 `AM184`。需要多方组合时优先选 `WrapMethod`。 |

升级时保留原版游戏、模组、工具和计划。外部工具需要识别四种新成员记录。详见[兼容性约定](Compatibility.md)。本版沿用 .NET 11 和首次加载前织入，未更改 [1.0 接口冻结记录](Freeze-v1.0.md)。

## Verify from a source checkout / 源码复测

```sh
dotnet restore Astra.Mixin.slnx
dotnet test Astra.Mixin.slnx -c Release --no-restore
dotnet pack Astra.Mixin.slnx -c Release --no-build --no-restore -o artifacts/packages
dotnet eng/bin/Release/net11.0/Astra.Build.dll check-public-api
dotnet eng/bin/Release/net11.0/Astra.Build.dll check-expressions
dotnet eng/bin/Release/net11.0/Astra.Build.dll check-contracts
```

For binary upgrade and rollback checks, supply the original 1.2 archive. 使用留存的 1.2 原包验证二进制兼容与回退。

```sh
dotnet eng/bin/Release/net11.0/Astra.Build.dll check-previous /path/to/Astra.Mixin-1.2.0-preview.1.zip --packages
```
