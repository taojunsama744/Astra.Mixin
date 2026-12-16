# Astra Mixin 0.6.0 · 字段初始化与构造回调

[快速开始](../README.md) · [API 与执行顺序](API.md#字段初始化与构造回调) · [工程说明](Engineering.md#字段初始化的安全边界) · [错误定位](Engineering.md#错误定位)

现在可以在合并模板中直接声明每个对象拥有的只读列表。Astra 将字段与初始化代码写入宿主副本，保留 CLR 的 `readonly` 语义。正常创建对象时，即使多个构造器通过 `this(...)` 相互委托，也只创建一份列表。

```csharp
[Unique] private readonly List<string> history = new();

[Inject(Constructors.Instance, At.Return, ParameterTypes = new[] { typeof(string) })]
private void Open(string title, CallbackInfo ci) => history.Add(title);
```

## 运行 Notebook

解压完整包，在根目录用 .NET 11 运行。下面的命令无需联网。报告和导出目录使用新路径。

```sh
dotnet demo/notebook/Notebook.App.dll
dotnet cli/Astra.Mixin.Cli.dll run demo/notebook/Notebook.App.dll --mods demo/notebook/mods
dotnet cli/Astra.Mixin.Cli.dll plan demo/notebook/Notebook.App.dll --mods demo/notebook/mods --json > notebook.json
dotnet cli/Astra.Mixin.Cli.dll audit demo/notebook/Notebook.App.dll --mods demo/notebook/mods --baseline notebook.json --html notebook.html
dotnet cli/Astra.Mixin.Cli.dll weave demo/notebook/Notebook.App.dll --mods demo/notebook/mods --baseline notebook.json --out notebook-export
dotnet notebook-export/Notebook.App.dll
```

[原程序](../samples/Notebook/App/Program.cs) 没有引用 Astra。A 写入 `sky`，B 写入 `river`，最后 A 写入 `moon`。原程序只保留最新文本。

```text
A=draft(moon) B=travel(river)
```

启用 [Journal](../samples/Notebook/Journal/Journal.cs) 后，内存运行和独立导出都得到相同结果。

```text
Journal ready at 100
A=draft(moon)#101[draft>auto>sky>moon] B=travel(river)#102[travel>river]
```

| 发生时机 | 执行内容 | 如何验证 |
|---|---|---|
| 首次使用 `Note` | 创建原先不存在的静态构造器，将 `next` 初始化为 100，正常返回时调用 `Ready` | 只打印一次 `Journal ready at 100` |
| A 从 `Note()` 委托至 `Note(string)` | 内层分配编号与历史列表，正常返回时先记录标题。外层返回时追加 `auto` | A 的编号为 101，记录从 `draft>auto` 开始 |
| B 直接调用 `Note(string)` | 分配另一个编号和全新的列表，仅命中一个构造回调 | B 的编号为 102，历史中没有 A 的数据 |
| 两次修改 A | `Write` 返回回调记录每次输入，`ModifyReturnValue` 展示历史 | `sky` 和 `moon` 同时保留 |

本例的所有插件逻辑都合并进宿主。测试还将导出的宿主、运行时配置和 Astra 契约单独复制到新目录，确认没有模板 DLL 时也能运行。若模板调用了外部帮助类或引用其他插件的类型，请保留相应依赖。

## 构造链变化为什么需要复核

[正常报告](Audit-v0.6.0-Notebook.html) 列出三个构造方法和三个字段写入位置。[升级报告](Audit-v0.6.0-ConstructorChange.html) 来自同一程序的另一份构建。其中两条构造签名都保留，只将 `Note() : this("draft")` 改成直接设置标题。

新版无参构造器需要自行初始化字段，且不会执行 `Note(string)` 的回调。此时 A 的历史从 `auto` 开始。框架用 `AM193` 标记变化，传入原基线的 `run` 和 `weave` 返回 3，不运行宿主、不创建导出目录。用新宿主完成业务验证后，再保存新基线。

## 使用限制与升级

- 实例初始化先于原宿主字段赋值和基类调用。静态初始化先于宿主原静态逻辑。启用静态字段初始化代码或静态构造回调会清除对应宿主类型的 `BeforeFieldInit`，可能改变原应用的类型初始化时机。
- 构造回调只接受不可取消的 `At.Return`。构造器抛出异常时不会触发该层回调，已正常返回的内层回调不会回滚。静态回调使用 `[Inject(Constructors.Static, At.Return)] public static void Ready(CallbackInfo ci)`。
- 合并模板请保留无参空构造器或使用编译器生成的构造器。直接初始化表达式须能编译为受支持的直线 IL。遇到 `AM191` 时，把包含分支、局部变量或异常处理的表达式提取到静态 `[Unique]` 工厂。`Shadow` 字段禁止初始化。
- 契约程序集版本为 `0.6.0.0`，当前计划为 `SchemaVersion = 4`。使用同版契约重新编译插件，用本版工具对已验证的原始输入重新执行 `plan --json`。旧格式返回 `AM160`。不提供历史计划迁移。
- 仅对有权扩展的托管程序使用受信任的插件。只在插件作者控制的开发环境中验证。所有包均为本地交付。

## 复测

```sh
dotnet restore Astra.Mixin.slnx --source ./packages
dotnet build Astra.Mixin.slnx -c Release --no-restore
dotnet test Astra.Mixin.slnx -c Release --no-restore
python3 eng/check_lifecycle.py
dotnet run --project tests/Astra.Mixin.Tests -c Release --no-build -- --stress
```

- Linux x64，.NET SDK 11.0.101 和运行时 11.0.1。Debug、Release 各通过 389 项常规测试，构建均为零警告、零错误。
- [新增 39 项测试](../tests/Astra.Mixin.Tests/LifecycleChecks.cs) 覆盖三层构造链、多个直接调用基类的重载、基类调用虚方法、提前返回、异常与 `finally`、只读元数据、并发首次访问、不同加载上下文、模板检查、计划验证和升级对照。
- [Notebook 集成测试](../eng/Commands/CheckLifecycle.cs) 通过 `--bundle` 直接测试发行包二进制，使用 SDK 临时编译修改过构造链的宿主。可用 `--verifier` 指定 ILVerify。
- 额外验证了 100 个独立插件、100 层包装和 4 个工作线程合计 10,000 次调用。Linux x64 完成原生运行，Windows x64 和 macOS ARM64 完成交叉发布及启动器检查，尚未在这两个系统上原生运行。
