# Astra Mixin 1.2.0-preview.1

[English overview](../README.md) · [中文入口](../README.zh-CN.md) · [路线图](Roadmap.md) · [Compatibility](Compatibility.md) · [API](PublicAPI.md)

## For mod authors

This source preview includes both stages. The [1.1 expression tutorial](Expressions.md) changes a subtotal without touching delivery. The [1.2 member tutorial](Members.md) adds a ledger and a receipt mod to the same game. OpenRA examples use the same features on real resource storage. Bring your own game files.

Upgrade the CLI, host loader and author package together. The contract assembly is `1.2.0.0`. The plan writer uses schema 19 and the reader accepts schemas 17, 18 and 19. Retain the original game, old tools, binaries and approved plan for rollback. The published [1.0 freeze record](Freeze-v1.0.md) describes the earlier RC3 archive.

## 第一阶段 · 选择表达式

[1.1.0-preview.1 源码](https://github.com/taojunsama744/Astra.Mixin/tree/0b03b4fc6bae48e770f02f09f3dea99053622e03) 引入 `[Expression]`，配合单参数 `[ModifyExpressionValue]`。既有显式成员写法保留。支持常见数值运算、六种比较、字段、属性读取和方法调用的组合。处理器可接收全部外层参数。它读取原始指令产生的值，保持操作数只求值一次。

1.2 进一步区分原运算和隐式升宽转换，处理无符号数与零的比较，并避免将 `!(a < b)` 误当成浮点 `a >= b`。直接使用 `new --expression` 时，多处匹配报 `AM131`。向导第 9 项可查看每处偏移，明确确认后才写入命中数与序号。游戏更新后即使命中数相同，也要复核位置。详见[表达式教程](Expressions.zh-CN.md)。

## 第二阶段 · 合并常见 C# 成员

`[Unique]` 可以放到字段、方法、属性或事件上。支持自动属性、私有写入器、只读属性、普通事件、手写访问器和受限的泛型辅助方法。可选择用 `[MixinInterface]` 公开行为。支持显式实现和带前缀的 C# 属性或事件。多个实现争用同一接口槽时报告 `AM181` 并列出候选。

名称默认隔离。`Rename` 在原名空闲时保名，`Error` 要求独占并在冲突时以 `AM273` 阻止输出。实例初始化按构造链执行一次。只声明 `[Unique]` 的模板无需额外添加空处理器。闭合泛型宿主不增加存储或泛型辅助方法。完整边界见[成员合并教程](Members.zh-CN.md)。

## 验收与重放

| 场景 | 预期结果 |
|---|---|
| FarmStand | 苹果 210、梨 360。两张收据各打印一次，累计 6 件。移除记账后仍能结算。重复表达式选第二处时只改变一次 |
| OpenRA 离线单机 | 原始容量 3,000，扩容后 4,500，拆除后归零，峰值保留 4,500。双倍矿石叠加后取出 500 剩 3,500。反序、停用和独立运行结果一致 |
| Oligopoly | 两模组启用后资金 `12000 → 8500 → 9250`，停用后 `10000 → 5000 → 6500`。独立运行使用 .NET 11 |
| 升级与回退 | RC2 Local.4、RC3、1.1 的原二进制及相应计划回放。升级实验的费率结果 `18 → 22 → 18`。旧版加载器遇到 1.2 模组以 `AM151` 停止 |

Windows x64 上本次 OpenRA 无窗口组合的 24 个程序集在原始和织入状态均有 192 条 ILVerify 诊断，逐条相同。严格校验仍会以 `AM230` 阻止发布。此结论只适用于该组合。Oligopoly 与 FarmStand 可通过严格验证。游戏、地图和个人存档不随框架分发。

先按 [README](../README.md#try-it-from-a-clone) 完成 Release 构建和打包。在 PowerShell 中用本地 ILVerify 11.0.1 路径替换下列示例路径。最后两条命令需要对应的游戏。

```powershell
dotnet test Astra.Mixin.slnx -c Release --no-restore
dotnet tests/Astra.Mixin.Tests/bin/Release/net11.0/Astra.Mixin.Tests.dll --verify-il .verify/ilverify.exe
python eng/check_public_api.py
python eng/check_expressions.py --verifier .verify/ilverify.exe
python eng/check_upgrade_lab.py --verifier .verify/ilverify.exe
python eng/check_openra.py --game "D:\Games\OpenRA" --report openra.json
python eng/check_oligopoly.py --game "D:\Games\Oligopoly\Oligopoly.dll" --verifier .verify/ilverify.exe --report trades.json
```

拥有旧包时，可用 `python eng/check_previous.py <旧包.zip> --packages` 核对三个库的二进制兼容性并回放插件。脚本先检查旧包指纹。发布前请针对预定的同一份 ZIP 分别运行 `eng/check_portable.py`，核对不同系统上的绑定和原始归档哈希。
