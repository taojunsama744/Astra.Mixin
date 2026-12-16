# Astra Mixin 0.5.0 · 接口扩展与完整方法替换

[快速开始](../README.md) · [接口扩展](API.md#接口扩展) · [完整方法替换](API.md#完整方法替换) · [诊断编号](Engineering.md#错误定位)

**三个独立 Mod 让同一个账户提供奖励、领取奖励和更换计算公式。** 宿主项目仍然只依赖 .NET。提供方与消费方只共享一个小型接口库，运行时直接通过 CLR 接口调用协作。

## 运行完整示例

解压完整包，使用 .NET 11 运行时从包根目录执行。运行和生成报告均无需联网。指定的 HTML 和导出目录须是新路径。

```sh
dotnet demo/ledger/Ledger.App.dll
dotnet cli/Astra.Mixin.Cli.dll run demo/ledger/Ledger.App.dll --mods demo/rewards/mods --lib demo/rewards/lib
dotnet cli/Astra.Mixin.Cli.dll plan demo/ledger/Ledger.App.dll --mods demo/rewards/mods --lib demo/rewards/lib --json > rewards.json
dotnet cli/Astra.Mixin.Cli.dll audit demo/ledger/Ledger.App.dll --mods demo/rewards/mods --lib demo/rewards/lib --baseline rewards.json --html rewards.html
dotnet cli/Astra.Mixin.Cli.dll weave demo/ledger/Ledger.App.dll --mods demo/rewards/mods --lib demo/rewards/lib --baseline rewards.json --out rewards-export
dotnet rewards-export/Ledger.App.dll
```

| 参与者 | 职责 |
|---|---|
| [Ledger.App](../samples/Ledger/App/Program.cs) | 给 A 记两笔 10 分，给 B 记一笔 10 分，最后读取两个账户的实际余额 |
| [Ledger.Api](../samples/Ledger/Api/IRewards.cs) | 定义 `IRewards.Visits` 和 `IRewards.Claim()`，放在 `lib` 目录 |
| [Ledger.Rewards](../samples/Ledger/Rewards/Rewards.cs) | 用 `MixinInterface` 给账户添加奖励接口，使用 `Unique` 保存次数，使用 `Shadow` 读取私有公式并写回积分 |
| [Ledger.Promo](../samples/Ledger/Promo/Promo.cs) | 入账后通过接口领取奖励。若对象没有提供该接口，保留正常结果 |
| [Ledger.Rate](../samples/Ledger/Rate/Rate.cs) | 用 `Overwrite` 将私有 `Bonus(int)` 公式改为 `3 × 奖励次数` |

[集成测试](../eng/Commands/CheckExtensions.cs) 枚举三个 Mod 的全部 8 种启用组合。

| 组合 | 结果 |
|---|---|
| 缺少 Rewards 或 Promo，共 6 种 | `A=10,20 B=10 balances=20,10` |
| Rewards 和 Promo | `A=12,26 B=12 balances=26,12` |
| 全部启用，包括 Rate | `A=13,29 B=13 balances=29,13` |

第二笔入账先把 A 的余额从 13 提到 23，接着第二次奖励再加 6 分。B 的奖励次数独立，从第一次开始。示例中的接口提供方和替换方没有注入回调，完整计划共 1 个回调、1 个接口和 1 个替换操作。

## 冲突如何处理

- [通过预检的报告](Audit-v0.5.0-Rewards.html) 展示从接口声明到宿主私有实现的分派映射、奖励字段和被替换的方法签名。
- [两项冲突的报告](Audit-v0.5.0-Ownership.html) 来自额外加入的高优先级测试插件。它既试图再次实现 `IRewards`，又试图替换同一个 `Bonus`。`audit` 同时列出 `AM182` 与 `AM184`。`run` 和 `weave` 返回 2，宿主没有执行，也没有创建导出目录。
- 从保存好的配置中移除接口提供方，会触发 `AM185`。带基线运行时返回 3，等待人工复核。没有提供基线时，示例允许该接口缺席。直接移走消费方依赖的接口 DLL 则是缺少依赖，返回 `AM150`。
- 一次完整替换独占所选方法，不能和同方法上的普通注入并用。保留原行为时优先考虑 `Inject` 或调用方的 `WrapOperation`。通过 `Shadow` 不能取回被替换前的实现。

## 开发期兼容策略

契约程序集为 `0.5.0.0`。当前维护一个计划格式 `SchemaVersion = 3`，所有计划都有 `Hooks`、`Targets`、`Members` 和 `Interfaces`。旧计划会返回 `AM160`。升级工具后，用本版契约重新构建开发中的插件，对验证过的原始宿主与插件重新执行 `plan --json`，将结果另存为新基线。

当前不承诺所有历史二进制兼容，也不要求日常构建回放历次 ZIP。继续检查程序集身份、缺失成员、宿主原始实现变化、冲突和重复织入。宿主变化检查可以防止插件绑定到错误的目标。历史文档仍随包保留，复现历史结果时请使用相应版本的源码和脚本。

## 实测范围

- Linux x64，.NET SDK 11.0.101，运行时 11.0.1。Debug 和 Release 各 350 项常规测试通过，构建均为零警告、零错误。
- [接口测试](../tests/Astra.Mixin.Tests/InterfaceChecks.cs) 涵盖纯接口插件、手写读写属性、重载、显式实现、接口继承、标记接口、跨库目标、同名异程序集接口、缺失实现以及并发规划。
- [替换测试](../tests/Astra.Mixin.Tests/OverwriteChecks.cs) 涵盖私有和静态方法、递归、虚方法分派、异常过滤、`finally`、精确重载选择、原始方法指纹与冲突检查。
- 另有 100 层包装、4 个工作线程合计 10,000 次调用、异常恢复与加载上下文回收测试。使用 ILVerify 检查代表性宿主、合并结果、插件及工具自身的织入输出。
- Linux x64 已原生运行。Windows x64 和 macOS ARM64 已交叉发布并检查启动器，仍需对应系统的原生验证。

只使用受信任且有权扩展的托管程序。新增接口限公开、顶层、非泛型接口。暂不支持自动属性、事件、索引器、默认接口方法、构造器和字段初始化逻辑的迁移。间接递归、共享状态同步和实际业务正确性仍需插件作者验证。

## 从源码复测

```sh
dotnet restore Astra.Mixin.slnx --source ./packages
dotnet build Astra.Mixin.slnx -c Release --no-restore
dotnet test Astra.Mixin.slnx -c Release --no-restore
python3 eng/check_extensions.py
dotnet run --project tests/Astra.Mixin.Tests -c Release --no-build -- --stress
```

`eng/check_extensions.py --bundle` 直接验证发行包二进制，并使用 SDK 在临时目录编译冲突案例。加 `--verifier` 可传入本机的 ILVerify 可执行文件路径。
