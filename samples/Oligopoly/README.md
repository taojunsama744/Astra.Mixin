# Oligopoly · 在实际交易中验证 Mod

这是独立开发的三个测试 Mod。游戏来自 [dotnet/dotnet-console-games 的 Oligopoly](https://github.com/dotnet/dotnet-console-games/tree/5942b3f566ded952aca18fe66a313515a0c3bbe2/Projects/Oligopoly)，上游作者与版权信息见该项目。Astra 发行包不含它的源码、程序集和数据文件。

## 自己操作

在完整包的 `samples/Oligopoly` 下，将游戏构建输出放到 `Game` 目录，或把环境变量 `OligopolyDll` 设为其 DLL 的绝对路径。用 .NET 11 SDK 在本目录执行 `.\Play.cmd --check`，确认只有 Starter 与 Sale。随后双击 [Play.cmd](Play.cmd) 即可自己交易。手动入口不会加载自动操作的 Scenario。

在终端可用 `.\Play.cmd --starter` 只加初始资金，用 `.\Play.cmd --sale` 只改价格，用 `.\Play.cmd --original` 停用玩法 Mod。要只看计划，把 `--check` 放在这些选项前面。每次编辑玩法 Mod 后重新启动。

## 自动验证

使用固定提交 `5942b3f566ded952aca18fe66a313515a0c3bbe2`。在上游目录用 .NET 8 SDK 执行 `dotnet build Projects/Oligopoly/Oligopoly.csproj -c Release`，保留生成的 DLL 和运行配置。再到完整 Astra 发行包根目录，用 .NET 11 SDK 和 ILVerify 执行以下命令。替换游戏和验证器路径。

```powershell
dotnet run --project eng -c Release -- check-oligopoly --bundle --game "D:/games/Projects/Oligopoly/bin/Release/net8.0/Oligopoly.dll" --verifier "D:/tools/ilverify.exe" --report trade.json
```

源码仓库中先按根目录说明构建及打包，运行时去掉 `--bundle`。脚本仅编译 Astra 的 Mod，游戏目录保持原样。输入必须是自己信任的游戏。上游项目使用 net8.0，本例的注入与独立导出回放均使用 Astra 的 .NET 11 运行时。独立启动时显式传入 `dotnet --fx-version`，不修改游戏运行配置。

| 启用组合 | 初始资金 | 买入后 | 卖出后 |
|---|---:|---:|---:|
| 原规则 | 10,000 | 5,000 | 6,500 |
| [Starter](Starter/Mixin.cs) | 12,000 | 7,000 | 8,500 |
| [Sale](Sale/Mixin.cs) | 10,000 | 6,500 | 7,250 |
| 叠加或反序 | 12,000 | 8,500 | 9,250 |
| 停用 | 10,000 | 5,000 | 6,500 |

玩家买两份第一家公司和一份第二家公司，再卖出一份第一家公司。首家公司折扣同时作用于买入、卖出和估值，第二家公司仍为 2,000。游戏自己读入内嵌资源并计算持有量、资金和总值。

所有场景使用同一份 [Scenario](Scenario/Trade.cs) 提供固定按键、跳过清屏与光标操作，并在退出后跳过随机事件。它通过 `Share` 保存交易前资金，在返回时读取实际交易结果。脚本对比两次收据与原始文件哈希。只想手动游戏时仅启用玩法 Mod，勿加载 Scenario。
