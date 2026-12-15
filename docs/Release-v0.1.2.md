# Astra Mixin 0.1.2 · 多程序集宿主与依赖兼容性

[快速开始](../README.md) · [嵌入 API](API.md#作为库嵌入) · [诊断手册](Engineering.md)

2026 年 12 月 12 日 · 本地开发版 · C# 15 · .NET 11

**同一个 Mod 现在可以同时修改入口程序和业务库。** 只要宿主静态引用了相应的本地托管库，插件作者就可以用原有的 `[Mixin(typeof(...))]` 选择其中的类型。项目仍保留 `AssemblyVersion 0.1.0.0`。旧版的两个入口 API 和插件声明方式继续可用。

## 先看一次真实调用

[Market 示例](../samples/Market) 把 4 件商品的结算拆成 5 个独立项目。单价 5 元，正常合计 20 元。插件修改计价结果并收取 2 元运费，最后得到 18 元。

| 程序集 | 职责 | 导出时的处理 |
|---|---|---|
| `Market.App` | 入口调用 `Checkout.Total` | 在正常返回时加 2 元运费 |
| `Market.Pricing` | `Pricing.Subtotal` 调用商品目录 | 通过 `ModifyReturnValue` 计算折扣 |
| `Market.Catalog` | 提供单价，由计价库间接引用 | 保留原字节 |
| `Market.Promo` | 同时声明两个 Mixin | 保留原字节 |
| `Market.Rules` | 只有插件引用的折扣算法 | 保留原字节，随插件运行 |

在完整包根目录执行以下命令。只需 .NET 11 运行时。最后一行展示把 7 件商品作为入口参数传给导出程序。

```sh
dotnet demo/market/Market.App.dll
dotnet cli/Astra.Mixin.Cli.dll plan demo/market/Market.App.dll --mods demo/market/mods --lib demo/market/lib --json
dotnet cli/Astra.Mixin.Cli.dll run demo/market/Market.App.dll --mods demo/market/mods --lib demo/market/lib
dotnet cli/Astra.Mixin.Cli.dll weave demo/market/Market.App.dll --mods demo/market/mods --lib demo/market/lib --out new-market
dotnet new-market/Market.App.dll 7
```

原版 0.1.1 对这个示例的 `plan` 会报告 `AM112`。不加插件时，它导出的程序仍缺少计价库和商品目录。0.1.2 在这两个场景下都能提供运行所需的普通托管依赖。

## 依赖选择与失败处理

1. 从入口程序集开始，沿着静态引用查找业务库。查找范围包括入口目录、可用的依赖清单和重复指定的 `--lib` 目录。循环引用只访问一次。显式传入的程序入口和插件入口按实际输入确定。
2. 再从插件查找辅助库。只放在插件目录的参考副本不能替代宿主缺失的业务库。`--mods` 目录顶层的每个 DLL 都按插件入口处理。辅助库应放在 `--lib` 目录，或用 `--mod` 单独指定同目录中的插件入口。
3. 已选中的候选依赖按简单名区分。字节相同的重复文件会合并。不同内容的同名候选会阻止整批处理，即使版本号相同。依赖版本低于声明、区域性或公钥标记不匹配也会失败。版本较高时仍会检查能静态定位的成员。
4. 宿主库之间校验普通方法和字段。插件路径从处理器出发，可跟踪到辅助 DLL 中的直接调用和类型初始化器。修改目标由程序集和类型共同确定。只有实际收到补丁的宿主或库会重新写入。
5. `plan --json` 列出的 `TargetAssembly` 和 `Dependencies` 可用于核对命中位置、版本和输入输出 SHA-256。`run` 读取已规划的字节。`weave` 输出平面目录，依赖检查失败时不留下目标目录。导出后更换 Mod 须从原始程序重新生成。

本版会提前拒绝缺失的静态依赖，包括某些只在可选分支使用的库。升级旧项目时，建议先用 `plan` 检查，按 `AM150–AM153` 补齐或统一依赖，再执行一次关键业务流程。不同插件在同一上下文中共享一份同名库。独立上下文可以分别使用不同版本。

## 验证结果

本地环境为 Linux x64、.NET SDK 11.0.101、运行时 11.0.1。使用原版归档作为兼容性样本，未重编旧版插件。

| 验证项 | 本次结果 |
|---|---|
| 原有 88 项和新增 24 项 | Debug 与 Release 各 112 项通过，构建 0 警告、0 错误 |
| 依赖边界 | 传递依赖、版本升降、同名不同内容、循环引用、跨库成员缺失、同名类型定位、文件变化后快照执行、不同上下文版本隔离均通过 |
| 商店全流程 | 原价 20，加载插件和独立导出均为 18。7 件商品合计 30。移走原始目录仍能运行 |
| 路径与输出 | 中文和空格路径、大写 `.DLL`、输入文件哈希、导出清单一致性、失败清理均通过 |
| 兼容性 | 0.1.0 插件的 7 个宿主升级场景通过。0.1.1 的 Shop 和原插件直接运行得到 18.00 |
| 本地包 | 空缓存安装 CLI，编译契约包消费者，再用 Runtime 和 Weaver 的 NuGet 包运行 Market |
| 独立 IL 校验 | 两个临时测试宿主共 27 个方法，Market 五个程序集共 8 个方法，全部通过 `dotnet-ilverify 11.0.1` |

| 平台 | 发布构建与启动器架构 | 原生运行 |
|---|---|---|
| Linux x64 | ELF x64 通过 | CLI 启动和完整测试通过 |
| Windows x64 | PE x64 交叉构建通过 | 当前环境未运行 |
| macOS ARM64 | Mach-O ARM64 交叉构建通过 | 当前环境未运行 |

[持续集成配置](../.github/workflows/verify.yml) 为三个系统分别设置原生测试，禁止在架构不匹配时把跳过当作通过。配置已在本地检查，未推送或触发远程构建。完整包提供通用的 .NET CLI，单独的跨平台原生启动器仅用于构建检查。

## 怎样复测

有 Python 3 和 .NET 11 运行时时，解压后执行 `python3 eng/check_market.py --bundle` 即可验证随包示例。使用源码时先按 [README](../README.md) 完成还原和 Release 构建，然后执行以下命令。

```sh
dotnet test Astra.Mixin.slnx -c Release --no-restore
dotnet test Astra.Mixin.slnx -c Debug --no-restore
python3 eng/check_market.py
dotnet pack Astra.Mixin.slnx -c Release --no-build --no-restore -o artifacts/packages
python3 eng/check_packages.py
```

可选的跨平台检查执行 `python3 eng/check_platforms.py`。目标启动器包需要在本机缓存或可用的 NuGet 源中，脚本接受多个 `--source` 参数。若只验证本机，例如 Windows x64，可执行 `python3 eng/check_platforms.py --rid win-x64 --require-native`。旧版升级检查需要原始归档，命令见 [审计记录](Audit-v0.1.0.md)。

## 尚未覆盖

本版限于可信的普通托管 DLL。程序集可卸载不等于安全隔离。反射、运行时拼接名称、部分泛型和复杂继承关系仍可能在运行时才暴露问题。依赖检查无法保证业务语义相同。资源卫星程序集、原生库、PDB、ReadyToRun、NativeAOT 及完整游戏平台部署尚未覆盖。采用特定发布布局的项目需要验证其启动参数和资源目录。
