# Astra Mixin 0.13.0 · 两个插件如何共享同一个宿主

[快速开始](../README.md) · [Java Mixin 对照](MixinParity.md) · [成员绑定规则](API.md#shadow-别名与继承) · [错误定位](Engineering.md#错误定位)

两个作者各写了一个 `visits` 字段和一个 `Count(int)` 方法，还各自提供了 `Read()`。把两个插件装到同一个书架上，怎样让计费插件读到 6 元、借阅插件读到 2 次？

这一版在原有六个核心工程内扩展了成员混入。`Shadow` 可以绑定基类中的旧名称，`Unique` 可以选择如何处理重名，`MixinInterface` 可以将不同接口的同名方法分别绑定到私有实现。

## 运行图书馆示例

解压完整包，用 .NET 11 运行时在根目录执行。宿主先借出一本书两天，再借出一本一天，库存从 3 降到 1。

```sh
dotnet demo/library/Library.App.dll
dotnet cli/Astra.Mixin.Cli.dll run demo/library/Library.App.dll --mod demo/library/mods/Library.Fees.dll
dotnet cli/Astra.Mixin.Cli.dll run demo/library/Library.App.dll --mod demo/library/mods/Library.Loans.dll
dotnet cli/Astra.Mixin.Cli.dll run demo/library/Library.App.dll --mods demo/library/mods
```

| 插件 | 预期输出 |
|---|---|
| 无 | `remaining=1 fees=0 loans=0 doubled=0` |
| 仅计费 | `remaining=1 fees=6 loans=0 doubled=0` |
| 仅借阅 | `remaining=1 fees=0 loans=2 doubled=4` |
| 两者都启用 | `remaining=1 fees=6 loans=2 doubled=4` |

[宿主](../samples/Library/App/Program.cs) 通过 `IFees.Read()` 读取费用，通过 `ILoans.Read()` 读取次数。最后一个数来自 `ILoans` 的索引器。缺少接口时，宿主用零作为默认值。

## 三个影响插件行为的选择

### 选哪个基类成员

[计费插件](../samples/Library/Fees/FeeTracker.cs) 调用另一个程序集里的 [Inventory](../samples/Library/Core/Inventory.cs)。下面的占位方法先去掉 `Base_`，然后只在 `Inventory` 查找 `Fee(int)`。当前示例使用旧名称 `Charge(int)`，每天收费 2 元。

```csharp
[Shadow(DeclaringType = typeof(Inventory), Prefix = "Base_", Aliases = new[] { "Charge" })]
private int Base_Fee(int days) => throw new NotSupportedException();
```

库存字段采用 `SearchBaseTypes = true`，先在整个范围查找 `Available`，再尝试 `Copies`。默认的 `[Shadow]` 仍只查宿主直接声明的成员。基类私有成员不可访问，见 [查找顺序和可见性](API.md#shadow-别名与继承)。

### 遇到重名怎么办

```csharp
[Unique(Conflict = UniqueConflict.Rename)] private int visits;
[Unique(Conflict = UniqueConflict.Rename)] private void Count(int amount) => visits += amount;
```

两个插件都使用这两行。单独启用时可以保留原名，共同启用时双方都改名。调换插件输入顺序，生成的计划仍完全相同。所有新增成员都保持私有。默认的 `Isolate` 总是分配独立名称。若其他代码依赖原名，可以选 `Error`，让重名在写入前暴露出来。见 [三种策略](API.md#unique-名称冲突)。

### 怎样分别调用两个 Read

[借阅插件](../samples/Library/Loans/LoanTracker.cs) 用 `[MixinInterface(typeof(ILoans), Prefix = "Loans_")]` 将 `Loans_Read` 和 `Loans_get_Item` 分别接到 `Read()` 与索引器。计费插件的 `Fees_Read` 只服务于 `IFees`。接口调用由 CLR 分派，宿主无需新增公开的 `Read` 方法。原有的常规 C# 接口实现继续可用，详见 [接口前缀](API.md#按前缀实现接口)。

## 核对计划与导出

```sh
dotnet cli/Astra.Mixin.Cli.dll plan demo/library/Library.App.dll --mods demo/library/mods --json > library.json
dotnet cli/Astra.Mixin.Cli.dll audit demo/library/Library.App.dll --mods demo/library/mods --baseline library.json --html library.html
dotnet cli/Astra.Mixin.Cli.dll weave demo/library/Library.App.dll --mods demo/library/mods --baseline library.json --out library-out
dotnet library-out/Library.App.dll
```

| 真实审计报告 | 返回码 | 要检查的内容 |
|---|---|---|
| [两个插件共存](Audit-v0.13.0-Library.html) | 0 | 两处 `protected` 绑定，四个独立私有名称和两个接口前缀。导出副本沿用原始 `Library.Core.dll`。 |
| [仅更新基类 DLL](Audit-v0.13.0-LibraryAlias.html) | 3 | `Copies`、`Charge` 分别改为 `Available`、`Fee`。原插件仍能工作，但对照原基线会得到两条 `AM176`，需复核后才能放行。 |
| [强制保留原名](Audit-v0.13.0-LibraryConflict.html) | 2 | 将一个插件的策略改为 `Error`，`visits` 与 `Count` 各产生一条 `AM273`。两组冲突均列出双方，不生成半成品。 |

后两种场景由 [集成脚本](../eng/Commands/CheckLibrary.cs) 在临时目录编译并验证。安装 .NET 11 SDK 与 Python 3 后，在解压目录运行 `python3 eng/check_library.py --bundle` 即可复现。若多个插件目录带了不同内容的同名基类 DLL，先按 `AM152` 清理部署副本，保证只加载预期的那一份依赖。

## 从 0.12.0 升级

1. CLI、运行时、织入器和契约包统一使用 0.13.0。重新编译插件和自定义注入点提供方。当前开发基线仍为 C# 15 和 .NET 11。
2. 计划从 `SchemaVersion = 10` 升到 `11`。新增 `Members[].Shadow`、`Members[].Unique` 与 `Interfaces[].Prefix`。旧计划返回 `AM160`。保留旧记录，用新工具在已验证的原始输入上重新生成基线，再比较待升级的宿主。插件清单和配置仍为格式 1。
3. 现有 `[Shadow]`、`[Unique]` 和无参 `[MixinInterface]` 可继续沿用默认写法。只有需要扩大查找范围、申请原名或按前缀实现接口时才添加选项。分析器新增 `ASA024` 至 `ASA026`，最终仍以实际程序集的规划结果为准。

原生测试环境为 Linux x64。Windows x64 与 macOS ARM64 检查交叉发布产物，尚未在对应系统上原生运行。
