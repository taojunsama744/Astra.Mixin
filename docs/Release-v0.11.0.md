# Astra Mixin 0.11.0 · 自定义注入点

[快速开始](../README.md) · [编写规则](API.md#自定义注入点) · [规划流程与诊断](Engineering.md#注入点扩展) · [公开签名](PublicAPI.md)

**一个方法连续调用了三次，怎样只改给墨水计价的那一次？** 这一版允许作者用 C# 定义查找规则，按原始 IL 上下文选择目标。已有的参数修改、重定向与切片也可以复用同一条规则。

## 运行小票示例

解压完整包，在根目录执行。演示需要 .NET 11 运行时。只向 `--point` 传入自己信任的扩展，规划与审计时也会运行它。

```sh
dotnet demo/receipt/Receipt.App.dll
dotnet cli/Astra.Mixin.Cli.dll plan demo/receipt/Receipt.App.dll --mod demo/receipt/mods/Receipt.Rules.dll --point demo/receipt/points/Receipt.Points.dll::Receipt.Points.NamedLine
dotnet cli/Astra.Mixin.Cli.dll run demo/receipt/Receipt.App.dll --mod demo/receipt/mods/Receipt.Rules.dll --point demo/receipt/points/Receipt.Points.dll::Receipt.Points.NamedLine
```

[收银台](../samples/Receipt/App/Program.cs) 调用了三次 `Line`，每件 5 元。两笔纸的数量分别是 2 和 4，墨水数量为 3。

| 运行方式 | 数量计算 | 输出 |
|---|---|---|
| 直接启动 | `(2 + 3 + 4) × 5` | `total=45 observed=0` |
| 加入规则 | `(2 + 6 + 4) × 5` | `total=60 observed=1` |
| 把墨水移到首行，插件与规则保持不变 | `(6 + 2 + 4) × 5` | `total=60 observed=1` |

第三行用重新编译的变体实测。原始调用从 `IL_0011` 移到 `IL_0006`。如果仍固定选择第二次调用，数量翻倍的将是两件纸，结果会变成 55。按字面量查找仍得 60，基线报告也显示了位置变化。偏移对应这次 Release 构建。

## 三个工程各做什么

| 工程 | 职责 |
|---|---|
| [Receipt.App](../samples/Receipt/App/Program.cs) | 计算小票，不引用 Astra |
| [Receipt.Points](../samples/Receipt/Points/NamedLine.cs) | 在候选中查找签名匹配且前一条是指定字符串字面量的调用。只引用 Astra.Mixin 契约 |
| [Receipt.Rules](../samples/Receipt/Rules/Ink.cs) | 通过名称 `receipt.named` 复用查找器。`ModifyArg` 使数量翻倍，`At.Custom` 在调用正常结束后计数 |

三个工程都在 `samples`。框架仍保留契约、分析器、生成器、织入器、运行时和 CLI 六个源码工程。扩展可以随宿主工具单独构建和部署。已有插件无需注册任何自定义查找器即可继续使用内置选择器。

**查找规则的适用条件**　示例依赖紧邻调用的 `ldstr`。若商品名改由变量或其他方法提供，示例会失去匹配。保留默认的必需命中约束即可在启动前发现这种变化。

## 四份可以直接打开的报告

| 报告 | 预期结果 | 关键证据 |
|---|---|---|
| [正常组合](Audit-v0.11.0-Point.html) | `Ready` | 调用前修改第一个参数，调用后计数，两个处理器命中同一条调用 |
| [未注册查找器](Audit-v0.11.0-PointMissing.html) | `Blocked` | `AM251` 给出缺少的 ID。框架不会为了解决名称自动加载代码 |
| [更换扩展实现](Audit-v0.11.0-PointChange.html) | `Review` | `AM254` 提示提供类型和修订号变化，选择位置相同 |
| [墨水移到第一行](Audit-v0.11.0-PointMoved.html) | `Review` | `AM164` 标出新旧偏移，`AM167` 提示复查宿主方法体 |

可以自己复现第三份报告。第二条命令预期退出码为 3。HTML 文件名需要使用新路径。

```sh
dotnet cli/Astra.Mixin.Cli.dll plan demo/receipt/Receipt.App.dll --mod demo/receipt/mods/Receipt.Rules.dll --point demo/receipt/points/Receipt.Points.dll::Receipt.Points.NamedLine --json > receipt-plan.json
dotnet cli/Astra.Mixin.Cli.dll audit demo/receipt/Receipt.App.dll --mod demo/receipt/mods/Receipt.Rules.dll --point demo/receipt/points/Receipt.Points.dll::Receipt.Points.RevisedLine --baseline receipt-plan.json --html receipt-review.html
```

## 导出后单独运行

```sh
dotnet cli/Astra.Mixin.Cli.dll weave demo/receipt/Receipt.App.dll --mod demo/receipt/mods/Receipt.Rules.dll --point demo/receipt/points/Receipt.Points.dll::Receipt.Points.NamedLine --out receipt-export
dotnet receipt-export/Receipt.App.dll
```

输出仍为 `total=60 observed=1`。此例的 `Receipt.Points.dll` 只参与规划，导出目录中没有这个文件。执行时仍需保留包含处理器的 `Receipt.Rules.dll`。

## 升级与验证

- 统一使用 0.11.0 的契约、运行时、织入器和 CLI，目标保持 C# 15 与 .NET 11。升级时重新编译插件。旧版发行包和历史说明保留。
- 配置和清单仍为 `schema: 1`。计划改用 `SchemaVersion = 9`。`Hooks` 与 `Selections` 每行都要有 `CustomPoint` 字段。旧基线返回 `AM160`，请用新工具对已验证的原始输入重新生成。
- 本版独立自定义观察器支持调用、创建和字段读写。扩展也能进一步筛选已有的指令级补丁。`Head`、`Return`、构造回调、切片边界和任意跳转插入不在这套自定义接口内。原有入口、返回和组计数语义保持不变。
- 新增 [37 项专项测试](../tests/Astra.Mixin.Tests/InjectionPointChecks.cs)，包括跨请求隔离、倒序结果、偏移越界、冲突、局部变量和计划校验。另有 [CLI 集成](../eng/Commands/CheckPoints.cs) 与 [离线包消费测试](../eng/Commands/CheckPackages.cs)。运行 `python3 eng/check_points.py --bundle` 可以直接检查解压包内的示例。
