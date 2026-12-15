# Astra Mixin 0.19.0 · 编译期诊断与快速修复

[快速开始](../README.md) · [编译期诊断与快速修复](API.md#编译期诊断与快速修复) · [诊断表](Engineering.md#错误定位) · [版本路线](MixinParity.md#路线与进度)

插件作者现在可以在构建时发现必需方法改名、泛型约束收紧、调用签名不匹配等问题。引用 `Astra.Mixin` 契约包会同时安装分析器、源生成器和 Roslyn 代码修复组件。宿主运行时不需要安装 Roslyn。

## 只给整数报价打折

[示例宿主](../samples/Workshop/App/Program.cs) 有两个 `Quote` 重载。`Quote(3)` 计算总价，`Quote("A")` 返回标签。[插件](../samples/Workshop/Rules/Rules.cs) 通过 `Invoker` 调用宿主的私有折扣方法，另用一个回调将手续费减 1。

在解压后的 `Astra.Mixin-0.19.0` 根目录用 .NET 11 运行以下命令。

```sh
dotnet demo/workshop/Workshop.App.dll
dotnet cli/Astra.Mixin.Cli.dll run demo/workshop/Workshop.App.dll --mod demo/workshop/mods/Workshop.Rules.dll
```

| 运行方式 | 输出 |
|---|---|
| 原程序 | `total=15 label=A fee=4` |
| 加载规则 | `total=13 label=A fee=3` |

[打开绑定报告](Audit-v0.19.0-Workshop.html) 可查看处理器实际选中的方法。也可以运行 `python3 eng/check_workshop.py --bundle` 验证规划、执行和独立导出。

## 一次修复一个问题

假设删掉 `Save` 的 `ParameterTypes`。两个方法都叫 `Quote`，编译时会出现 `ASA003`，并列出候选签名。处理器使用 `CallbackInfo<int>`，因此只有返回整数的重载符合要求。支持 Roslyn 代码修复的编辑器可以给出以下修改。

```diff
- [Inject(nameof(Counter.Quote), At.Return)]
+ [Inject(nameof(Counter.Quote), At.Return, ParameterTypes = new global::System.Type[] { typeof(int) })]
```

编辑器生成的类型使用 `global::` 前缀，以免与文件中的同名类型混淆。如果另一个重载也返回整数，单凭这个回调就无法确定目标。这时由插件作者选择参数类型。修复程序不会按声明顺序挑选第一个方法。

`Fee()` 返回 `int`。如果把 `Reduce` 的参数写成 `CallbackRef<long> result`，`ASA002` 可以将它改为 `CallbackRef<int> result`。如果漏写 `Before` 的回调，修复程序会添加 `CallbackInfo<int> callback`，并避开已有名称。

`dotnet build` 只报告错误。要在已经还原依赖的项目中批量修复，建议先确定重载，再让 SDK 重新加载项目并检查回调。一次传入两个诊断编号时，部分 SDK 可能只应用其中一组。检查源码差异后再构建。

```sh
dotnet format analyzers MyMod.csproj --diagnostics ASA003 --severity error --no-restore
dotnet format analyzers MyMod.csproj --diagnostics ASA002 --severity error --no-restore
dotnet build MyMod.csproj --no-restore
```

在发行包根目录运行 `python3 eng/check_fixes.py --bundle --format` 可在临时项目中复现实验。它先验证四种错误，再对一份同时含有三个可修复问题的源码应用以上两次修复，最后构建插件并运行宿主。需要安装 .NET 11 SDK，允许 MSBuild 使用本地通信管道。去掉 `--format` 仍可验证编译诊断和正确插件的行为。

## 从织入错误查回源码

```sh
dotnet cli/Astra.Mixin.Cli.dll explain ASA003
dotnet cli/Astra.Mixin.Cli.dll explain AM120 --json
```

第二条命令列出 `ASA003` 和 `ASA034`。前者表示存在多个候选，后者表示没有找到必需方法。`explain` 可离线查询 40 条分析器诊断和 7 条生成器诊断，省略编号可列出全部条目。

本版新增 `ASA034` 至 `ASA040` 和 `ASG007`，覆盖必需目标、泛型约束、闭合目标限制、`ModifyArg`、调用型 `Redirect`、目标方法形状、直接声明的 `Shadow` 与 `Overwrite`，以及 `Invoker` 的签名。具体规则见 [API 手册](API.md#编译期诊断与快速修复)。

## 升级和验证范围

- 使用 C# 15 和 .NET 11。建议将使用的 Astra 包升级到同一版本并重新编译插件。本版保持运行时公开 API 和计划格式 `SchemaVersion = 17`。
- 引用程序集可能省略私有成员。编译器无法确认成员是否存在时，会将检查留给织入器。部署前仍需针对实际宿主执行 `plan` 或 `audit`，核对名称映射、指令命中和插件冲突。
- [编译检查](../tests/Astra.Mixin.Tests/CompilerChecks.cs) 对照实际织入结果。[编辑器检查](../tests/Astra.Mixin.Tests/EditorChecks.cs) 覆盖 Roslyn 工作区中的单项修复、批量修复和重新编译。具体 IDE 是否显示快速操作取决于其 Roslyn 支持和加载配置。
