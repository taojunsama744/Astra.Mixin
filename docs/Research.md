# RC3 后续研究与复现

[路线图](Roadmap.md) · [Java 对照](MixinParity.md) · [升级与回退](Compatibility.md)

2026-12-15，Windows x64。以下实验回答 P2 的四个问题。RC3 的稳定用法仍是 .NET 11 工具链、普通托管 IL 和可控制的首次加载。

## 复现

在解压后的完整发行包根目录运行。三个路径换成本机的工具路径。不传 `--sdk8` 或 `--sdk10` 时只跳过对应的独立测试。没有 `--verifier` 时不报告严格 IL 验证。源码目录先构建并打包，省略 `--bundle`。

```powershell
dotnet run --project eng -c Release -- check-research --bundle --sdk8 "D:\sdk8\dotnet.exe" --sdk10 "D:\sdk10\dotnet.exe" --verifier "D:\tools\ilverify.exe" --report research.json
```

脚本在临时目录中编译[测试宿主](../eng/research/Shop.cs)、[模组](../eng/research/Rules.cs)和[实验引导程序](../eng/research/Probe.cs)。它只使用本地包源，不修改全局 SDK、游戏或现有项目。每次输出使用新的文件名。

## P2.1　区分同值常量

只改 `units * 5 + 5` 中与数量相乘的单价，后一项固定费用保持 5。通过现有 `ModifyConstant` 与自定义 `InjectionPoint` 组合，在全部原始指令上先检查栈深、连续性和允许的操作，再从候选中返回对应偏移。处理器无需引用 Cecil。

| 输入 | 观察结果 |
|---|---|
| `units * 5 + 5` | 选中 IL_0001。购买两件由 15 变为 25 |
| `5 + units * 5` | 选中 IL_0002。仍为 25 |
| `units * 5 + units * 5` | 两个候选，AM131 阻止选择 |
| 条件分支、仅加法 | 分别为零个候选，AM131 阻止执行 |

这个原型只接受该宿主签名、完整直线方法体和指定的单字节指令。现有扩展视图不足以对任意分支汇合、异常边、栈类型、数据依赖做完整证明。需要通用表达式语言的作者可先参考 [MixinExtras Expressions](https://github.com/LlamaLad7/MixinExtras/wiki/Expressions)。Astra 暂时保留精确成员、切片、常量和可信扩展，未增加字符串表达式 API。

## P2.2　区分四种版本

游戏最初使用什么框架编译、Mod 引用哪一版契约、织入工具在哪个 CLR 中运行、最终副本由谁启动，都会影响结果。表中全部 Mod 使用发布候选的 net11.0 包，CLI 运行时为 11.0.1。

| 原始目标 | 原始运行时 | Astra 会话 / 严格 IL | 用原游戏配置独立启动导出副本 |
|---|---|---|---|
| net11.0 | 11.0.1 | 通过 | 25 与 11，符合预期 |
| net10.0 | 10.0.16 | 通过 | 缺少 `System.Runtime 11`。指定 11.0.1 后通过 |
| net8.0 | 8.0.34 | 通过 | 同样缺少 `System.Runtime 11`。指定 11.0.1 后通过 |
| netstandard2.1 类库 | 无独立入口 | 在桌面 .NET 11 加载，调用与 IL 验证通过 | 不适用 |

原游戏输出 `quote=15 tick=1`，Mod 预期 `quote=25 tick=11`。原始 DLL 及其运行配置保持不变。非模块导出遇到单一旧版 `Microsoft.NETCore.App` 配置时会提示 `dotnet --fx-version 11.0.1 Shop.dll`。请用实际安装的兼容补丁版本。这个命令只用于测试独立副本，不会移植第三方游戏依赖。

将 Mod 工程本身设为 net8.0、net10.0 或 netstandard2.1 时，当前包会先给出 `ASB001`。对照实验使用 SDK 8.0.428、10.0.405 和 11.0.101。旧游戏 DLL 经新 CLR 运行成功，不能据此将旧 CLR 列入发布支持范围。

### 单独移植工具链

另在独立源码副本中将 `Directory.Build.props` 的目标框架改为 `net10.0`，语言版本改为该 SDK 的 `latest`，用对应 SDK 构建 CLI 和测试。初次回归发现测试工程的编辑器组件发生 MSB3277 版本冲突。仅在此副本中，将 CodeFixes 的 `System.Composition.AttributedModel` 包引用改成来自 `$(MSBuildToolsPath)/DotnetTools/dotnet-format/` 的同名 DLL，设置 `Private="false"`。再从该副本打包契约并用 net10.0 的 Workshop 工程测试。

副本中构建无警告，1,594 项、规模测试和 ILVerify 通过。验证器本身使用 .NET 11，受检程序集与引用来自 10.0.16。离线安装、重载修复、回调修复和运行均通过。这个实验没有验证 .NET 10 版的完整发行、升级矩阵或实际游戏图形客户端。其产物与 RC3 包严格分开。

把相同源码副本改为 net8.0 时，生成器的共享映射格式首先遇到 `CS0117`，缺少 `RespectNullableAnnotations`、`RespectRequiredConstructorParameters` 和 `AllowDuplicateProperties`。解决这三个编译问题仍需继续验证其他 API、编译器和实际运行。保留当前校验强度。

## P2.3　Unity Mono

Unity 的 [API 兼容级别](https://docs.unity3d.com/6000.0/Documentation/Manual/dotnet-profile-support.html)和[脚本后端](https://docs.unity3d.com/6000.0/Documentation/Manual/scripting-backends.html)是不同维度。实验只证明普通 .NET Standard 2.1 类库可被桌面工具读取和织入，并能在 .NET 11 桌面会话中执行。当前环境未完成 Unity Player 或 Unity Mono 实机运行。

要进入支持矩阵，还需一个有权接入的 Mono 游戏或自建 Player、与其 API 配置匹配的契约、首次加载前的加载器入口，并验证游戏生命周期、资源加载和退出。IL2CPP 的最终原生程序不走此托管 IL 路径。RC3 对两种 Unity 后端均不作兼容承诺。

## P2.4　受限热重载

实验在同一宿主进程内保留已批准的第一版计划，加载不同版本的同名插件，复核后再用新会话试运行，最后用旧计划创建新会话撤销。价格依次为 25、19、25，每个会话的计数均从 11 开始。新插件相对旧基线为 `Review`，原计划仍为 `Ready`。

保留一个旧委托时，即使原会话已调用 `Dispose`，旧上下文仍存活。释放引用后，14 个上下文全部通过弱引用检查。参见微软对[协作卸载](https://learn.microsoft.com/en-us/dotnet/standard/assembly/unloadability)的说明。强制 GC 只用于实验。

对游戏作者，现有可用路径是退出旧会话、释放事件订阅和委托、重新加载。对 OpenRA 这种自行加载模块的游戏，使用新的游戏进程。不会自动迁移对象、线程、原生资源或存档，也没有在运行中的进程内替换代码。
