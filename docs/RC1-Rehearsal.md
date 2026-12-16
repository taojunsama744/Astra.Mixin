# Astra Mixin · RC1 本地升级演练

2026-12-14 · C# 15 · .NET SDK 11.0.101 · Linux x64

**旧启动程序和旧插件可以在本轮试验的新运行时上使用原计划。** 在定价发生变化时，程序保留旧实例。遇到方法改名时，程序阻止本次切换。切回旧实例后，四件货物的费用仍为 18，原有调用计数连续。

## 哪些版本实际跑过

| 输入版本 | 运行版本 | 验证范围 |
|---|---|---|
| 1.0.0-preview.3 | 1.0.0-preview.3 | [Linux 与 Windows 真实同包记录](Native-x64-v1.0.0-preview.3.md)。两个系统各 10 项检查、1,433 项标准回归 |
| 1.0.0-preview.2 | 1.0.0-preview.3 | Linux 独立项目的旧启动程序、旧插件、三个宿主和已保存计划 |
| 1.0.0-preview.3 | 1.0.0-rc.1 演练构建 | Linux 双版本演练、SDK 与 CLI 判断一致、导出 ILVerify、升级回退 |
| 1.0.0-rc.1 演练构建 | 同一演练构建 | Linux 全新编译、Release 回归、真实包消费者和规模验证 |

本次从已校验的 preview.3 原始 ZIP 解出源码，在隔离目录把构建版本改为 `1.0.0-rc.1`。没有变更框架核心实现。新增的演练项目、检查脚本和复核文档保存在工作区。原始归档和日常开发版本仍是 preview.3。演练包只用于本地验证，包内参考文档保留构建来源版本。未创建正式版本标签，未上传公共源。

## 从旧插件开始

[独立示例](../samples/UpgradeLab/README.md)使用 NuGet 包，宿主不引用 Astra。插件只针对原宿主编译。启动程序只引用 Runtime。仓库外的临时目录使用单独的包源和缓存，避免误用框架工程引用。

取原工具生成的计划，用新运行时读取。新的依赖布局由新项目构建，启动程序仍使用旧 DLL。每轮核对启动程序、插件、三个宿主及计划文件六个哈希。框架 API 在启动前检查即将执行的 `WeaveResult`，通过后直接复用同一份内存映像。

| 场景 | 预期 | 实测行为 |
|---|---|---|
| 原方法与空单 | `Ready`，退出码 0 | 四件按 5 元计，减 2 得 18。空单直接取消，原方法未执行 |
| 单价从 5 变为 6 | `Review`，退出码 3 | `AM169` 和 `AM166`。旧实例继续返回 18，导出未落盘 |
| `Quote` 改名为 `Estimate` | `Blocked`，退出码 2 | `AM120`。原运行实例仍可使用，未输出残缺目录 |
| 单独测试新规则 | 隔离试算 | 四件为 22，十件为 58。新实例计数从零开始 |
| 恢复原实例 | 保留原状态 | 四件为 18，累计调用 4 次。原计划及所有旧二进制文件未变 |
| 故意把折扣改为 3 | 业务断言拒绝 | 提示预期 18、实际 17，定位到 `Plugin/Rebate.cs` |

旧实例由演练程序保留，切换由应用层显式控制。框架不会替业务恢复已写入数据库或发往外部系统的数据。应用仍需处理并发请求、状态迁移与副作用。加载上下文只处理受信代码。

## 兼容性检查

- `1.0.0-rc.1` 在 Linux x64 上编译零警告、零错误。标准回归 1,433 项通过，0 项失败。实际 NuGet 包的 27 项接入检查通过。
- 0.19.0、0.20.0、0.20.1、preview.1、preview.2、preview.3 各三个库通过 SDK ApiCompat。共 18 组包比较和 18 组原始 Workshop、Generic、Twin 插件及计划回放。两组计数分开统计。
- 三个核心库共 112 个公开类型，签名清单一致。对照 preview.3 验证七份 JSON Schema、织入诊断编号、编译器诊断目录和计划格式 17。契约程序集版本保持 `1.0.0.0`。
- 4,096 份模拟清单通过逆序、错误定位与恢复检查。另有 256 个真实插件、1,024 个处理器、8,192 个生成方法。宿主与插件共 257 个程序集通过 ILVerify。商店恢复后的 9 个导出程序集另行验证。

## 从源码复测

在已构建并打包的框架目录运行下面的命令。第二条使用已登记的旧版 ZIP，第三条核对三个库包和历史插件。演练构建用隔离源码目录执行相同步骤，选择 preview.3 作为上一版。可为接入测试追加 `--verifier` 与可信 ILVerify 的路径。

```sh
dotnet run --project eng -c Release -- check-upgrade-lab
dotnet run --project eng -c Release -- check-upgrade-lab --previous artifacts/Astra.Mixin-1.0.0-preview.2.zip
dotnet run --project eng -c Release -- check-previous artifacts/Astra.Mixin-1.0.0-preview.2.zip --packages
```

需要重新生成双版本演练包时，在含新版脚本的源码根目录运行以下命令。`trial-feed` 需放入本机从受信源码构建的三个演练版库包。脚本会在创建目标文件前解压并实跑双版本测试。

```sh
dotnet run --project eng -c Release -- bundle-upgrade-lab artifacts/Astra.Mixin-1.0.0-preview.3.zip --trial-packages trial-feed --output UpgradeLab.zip
```

`dotnet run --project eng -c Release -- bundle` 现在会保留已有的 ZIP 和校验文件。重建同版本交付物时，请传入 `--output-dir` 指向新目录。新文件有自己的哈希，需要单独验证。

## 仍待确认

macOS arm64 原生测试按计划暂缓。Windows 已通过 preview.3，新的演练包尚未在 Windows 实机运行。外部插件作者的反馈、Astra 自有代码许可及包名归属仍待确认。此次独立项目由项目内编写，不计作外部试用。1.0 公开兼容范围尚未正式冻结。
