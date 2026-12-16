# 只改小计，保留配送费

[English](Expressions.md) · [中文教程](Tutorial.zh-CN.md) · [签名支持表](Signatures.zh-CN.md) · [示例源码](../samples/FarmStand/Program.cs) · [下一步，叠加记账和收据模组](Members.zh-CN.md)

农贸摊卖 3 个单价 100 的苹果，另收配送费 60。只给苹果打五折，正确结果是 **210**。把最后的 360 除以二会连配送费一起打折。用 `Expression` 选中 `price * units`，就能让游戏继续执行原来的加法。

## 从游戏 DLL 生成处理器

先按[源码构建步骤](../README.md#try-it-from-a-clone)完成 Release 编译和打包。在仓库根目录执行以下命令。若使用便携包，两个路径分别换成 `cli/Astra.Mixin.Cli.dll` 和 `demo/farmstand/FarmStand.dll`。

```sh
dotnet src/Astra.Mixin.Cli/bin/Release/net11.0/Astra.Mixin.Cli.dll targets samples/FarmStand/bin/Release/net11.0/FarmStand.dll --expressions "Stand::Quote"
dotnet src/Astra.Mixin.Cli/bin/Release/net11.0/Astra.Mixin.Cli.dll new farm.half --game samples/FarmStand/bin/Release/net11.0/FarmStand.dll --target "Stand::Quote" --expression "price * units" --out .local/Half
```

列表按原始 IL 顺序显示表达式、结果类型和偏移。也可以在交互向导中选 **9 修改表达式结果**。预览不运行游戏。直接用 `--expression` 生成时要求目标唯一。编辑 `.local/Half/Mixin.cs`，把 `return current;` 改成下面这一行。

```csharp
return item == "apple" ? current / 2 : current;
```

```sh
dotnet run --project .local/Half/Mod.csproj -c Release --property:AstraCheck=true
dotnet run --project .local/Half/Mod.csproj -c Release
```

预期输出为 `apple=210 pear=360 affordable=True`。梨维持原价。游戏原有的“250 金币是否够用”检查也会看到新价格。

## 手写规则

在已有的 `[Mixin]` 类里可以只接收当前值，也可以在它后面按值接收全部外层参数。使用与表达式结果相同的类型。若要改比较结果，使用 `bool`。

```csharp
[ModifyExpressionValue("Quote")]
[Expression("price * units")]
public static int Discount(int current, string item, int price, int units, int fee)
    => item == "apple" ? current / 2 : current;

[ModifyExpressionValue("CanBuy")]
[Expression("coins >= total")]
public static bool AllowPurchase(bool current, int coins, int total)
    => current || coins + 10L >= total;
```

处理器接收指令执行后的值。操作数求值一次，除零、受检溢出和原方法的异常处理继续生效。多个处理器按既有优先级和顺序接力，返回 `current` 就能保留之前的改动。

| 要选的位置 | 示例 | 边界 |
|---|---|---|
| 算术 | `price * rate`、`(amount + 4) / 5`、`n % 3`、`-n` | 支持 `+ - * / %`、负号和括号。匹配实际 IL，保留受检运算。支持普通数值及可识别的 `decimal` 运算符调用 |
| 比较 | `coins >= total`、`n != 0` | 支持 `== != < <= > >=` 的布尔结果和常见条件跳转。标有 `[branch]` 的条件可能与源码方向相反，处理器接收所写条件的真假 |
| 字段、属性和调用 | `this.Item.Base`、`this.Item.Rate`、`this.Item.Read(n) * this.Item.Rate` | 用实例路径或静态类型名。属性也可写成编译后的 `get_Rate()`。内部调用不重放 |
| 缺少参数名或局部变量 | `$0 * $1`、`#0 * n` | 参数和槽位均从 0 开始。实例不占参数编号。在 PowerShell 和 POSIX shell 中用单引号保护 `$`。升级后复核槽位 |

此语法匹配原始托管 IL。只识别同一基本块内能证明来源的操作，不能执行任意 C#、跨分支猜测来源、恢复已折叠的常量或读取字符串字面量。使用部署后的名称，重命名时重新预览。现有三参数 `ModifyExpressionValue` 仍可精确指定成员及调用重载。

## 命中不唯一时

- `AM131` 给出候选数和原始偏移。先缩小表达式或用 `Slice` 把整段计算圈进来。也可在向导里选择对应的行，核对偏移后输入 `y` 确认。如果选了两处中的第二处，向导会写入 `Require = 2, Ordinal = 1`。以后候选总数改变会停止织入。即使数量没变，升级后也要复核顺序。单独设置 `Require = 2` 会改两处。
- `ASA045` 或 `AM340` 表示表达式语法或配对错误。检查报错列，使用单参数 `ModifyExpressionValue`，不要再混入成员或字符串过滤器。
- `AM139` 表示结果或参数类型不匹配。以 `targets --expressions` 的结果类型为准。外层方法的返回类型可能不同。
- 游戏更新时用 `audit --baseline` 对照原计划。位置移动需要复核，默认条件下目标消失或重复会阻止执行。运行 `dotnet run --project eng -c Release -- check-expressions` 可重现这些升级场景。
