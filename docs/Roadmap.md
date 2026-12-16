# Astra Mixin 路线图与验收记录

[作者指南](GameMods.md) · [Java Mixin 能力对照](MixinParity.md) · [RC3 验证](Release-v1.0.0-rc.3.md) · [1.0 接口冻结](Freeze-v1.0.md) · [API](API.md) · [兼容性](Compatibility.md) · [测试与诊断](Engineering.md)

更新于 2026-12-16。当前为 `1.7.0-preview.1` 开发预览版，契约程序集 `1.7.0.0`，写入计划格式 21，接受格式 17 至 20 的基线。1.0 冻结记录、原发行包和游戏文件分别保留。

## 目标与边界

让 C# 模组作者在可控制首次加载的托管游戏里，找到要改的规则、用少量强类型代码修改、和其他 Mod 一起验证，再安全地升级或停用。每个新增能力都要能说明一个作者遇到的具体问题。

沿用特性、Roslyn、Mono.Cecil、预检和独立加载上下文。优先复用现有选择器、签名校验与发射路径。普通调用避免新增反射、全局状态或每次调用分配。GitHub 公开源码，NuGet 包由本地构建生成。跨运行时、跨游戏的支持范围以实测为准。

## P0 · 正式版前

| 编号 | 任务 | 验收条件 | 状态 |
|---|---|---|---|
| P0.1 | `ModifyReturnValue` 读取外层参数 | 旧 `T → T` 继续工作。允许当前值加完整目标参数。只折扣发电厂，其他产品原价。验证组合、取消和错误签名。 | 通过，含七局 OpenRA 图形单机 |
| P0.2 | `WrapWithCondition` 条件执行 | 只跳过指定的副作用，外层逻辑照常继续。核对求值次数、多个条件、空接收者、包装器与重定向组合。 | 通过 |
| P0.3 | `Share` 在同一次调用内共享数据 | 不同 Mod、不同目标、递归和并发调用互不干扰。验证类型错误、异常和取消。 | 通过 |
| P0.4 | 更可靠的 `InvokeAssign` | 识别可证明的中间转换，保护分支汇合、异常区域和切片。保留原有明确选择，无法确定时可诊断。 | 通过 |
| P0.5 | 局部变量捕获 | 槽号、类型、匹配 PDB 中的名称和词法作用域。歧义、未赋值或类型不符时停止。 | 通过 |
| P0.6 | 第二款真实 C# 游戏 | Oligopoly 的 .NET 8 原始游戏程序集在 .NET 11 下完成六组对照。保留签名保护。 | 通过 |
| P0.7 | 公开契约与候选包验收 | 新旧插件、旧计划、运行和回退均有证据。双 SDK、Debug/Release、ILVerify、独立消费、打包后回放、规模及输入完整性都要检查。 | [Windows 候选版通过](Release-v1.0.0-rc.3.md)，OpenRA 严格导出仍被原有诊断阻止 |

## P1 · 按作者价值评估并交付

| 编号 | 任务 | 验收条件 | 状态 |
|---|---|---|---|
| P1.1 | `ModifyReceiver` | 改变调用接收者，保留类型、实参、空值规则和调用次数。 | 通过 |
| P1.2 | 可写局部变量 | 通过 `Writable=true` 和 `ref` 显式写回原槽。原有按值读取保持不变。 | 通过 |
| P1.3 | 访问器、调用器名称推导 | 命名约定能唯一确定时减少手写字符串，显式名称仍优先。歧义不能猜。 | 通过 |
| P1.4 | 构造器工厂 | 用明确签名创建实例，缺失或错配时给出诊断。保留只读字段和初始化约束。 | 通过 |
| P1.5 | 备用处理器签名 | 游戏升级后只选唯一匹配的备选，全部失配或多个同等候选时清晰报错。 | 通过，含多目标 |
| P1.6 | 编辑器导航和代码生成 | 缩短从目标选择、签名生成到冲突修复的路径。对照 IDE 与命令行结果。 | 通过 |
| P1.7 | 映射与重命名 | 验证新特性在开发名和部署名下均能定位，重命名和重载变化不会静默改错对象。 | 通过 |

## P2 · 1.0 之后的研究

| 编号 | 主题 | 研究应回答的问题 | 状态 |
|---|---|---|---|
| P2.1 | Expressions | 同值常量能否按上下文选择？ | 完成直线算术原型，拒绝分支及歧义。无通用语法 |
| P2.2 | 其他 CLR | 区分目标 DLL、工具、游戏运行时和插件目标框架 | 完成 .NET 8 / 10 对照和 10 的隔离移植实验。主包仍为 11 |
| P2.3 | Unity Mono | 区分可读 IL、Mono 运行时、加载器和 IL2CPP | 完成边界评估及 .NET Standard 2.1 类库试验。未验证 Unity Player |
| P2.4 | 受限热重载 | 新会话、卸载与撤销能否满足改完即试？ | 14 个上下文释放，外部引用反例成立。采用重新加载会话 |

[研究记录与复现步骤](Research.md) · [独立实验脚本](../eng/Commands/CheckResearch.cs)。研究结论不扩大发行支持范围。

## 如何维护

1. 开始工作时先读本页和对应的 [Java 对照](MixinParity.md)。一次只改相关路径，不调整无关架构或示例。
2. 每项任务记录可运行入口、对应测试、失败边界和验证版本。实现、验证、研究结论分别记录。不把原型计入稳定 API。
3. 更改公开契约、诊断号或序列化时核对旧版调用。旧工具必须明确拒绝它无法理解的声明。保留失败样本和恢复办法。
4. 交付前从新包复测并核对补丁。原版 DLL、历史 ZIP 与存档不覆盖。平台结论只适用于实际运行过的包。

## 验收记录

| 版本 | 核验内容 | 结果与边界 |
|---|---|---|
| RC2 Local.4 | 既有 OpenRA 和源码定位 | 已核对原包 SHA-256 为 `9d1e65625c5840be4e0728180d9d3a9fa57ac5411ff24f970bda3d996a9a6a77`。OpenRA 图形单机实测见 Local.3，Local.4 只重验诊断。第三方原有 IL 诊断仍会阻止严格导出。 |
| RC3 开发 · P0.1 | [示例](../samples/OpenRA/PowerPlant/Mixin.cs) 与[行为测试](../tests/Astra.Mixin.Tests/Program.cs) | Release 1,508 项通过，ILVerify 通过，OpenRA 两种处理器共存时基线 Ready、严格检查 AM187。Local.4 旧 CLI 拒绝新插件 AM151。 |
| RC3 开发 · P0.2–5、P1.1–2 | [条件与接收者](../tests/Astra.Mixin.Tests/OperationGuards.cs) · [共享](../tests/Astra.Mixin.Tests/ShareChecks.cs) · [赋值](../tests/Astra.Mixin.Tests/AdvancedPointChecks.cs) · [局部变量](../tests/Astra.Mixin.Tests/NamedLocalChecks.cs) | Release 1,558 项及 ILVerify 通过。10,000 次预热后简单共享回调无新增线程托管分配。独立与嵌入 PDB、符号丢失、同名作用域及错误位置均已测试。 |
| RC3 开发 · P0.6 | [Oligopoly 实测](../samples/Oligopoly/README.md) | 原价、增加初始资金、折扣、叠加、反序、停用六组均通过。导出按 .NET 11 运行，严格 IL 验证通过。osu! 官方带签名程序集只做只读预检，因 AM104 停止。 |
| RC3 开发 · P1.3–7 | [桥接与映射](../tests/Astra.Mixin.Tests/RefmapChecks.cs) · [备用重载](../tests/Astra.Mixin.Tests/SurrogateChecks.cs) · [编辑器](../tests/Astra.Mixin.Tests/EditorChecks.cs) · [向导](../eng/Commands/CheckGameMods.cs) | 1,593 项与 ILVerify 通过。开发和部署两套名称、嵌套类型、签名漂移、主签名优先和备选歧义均已验证。离线工程默认 12，改返回值为 15，按 ID 跳过一笔操作为 3。 |
| RC3 预验收 · P0.7 | [双 SDK](../eng/Commands/CheckCompatibility.cs) · [升级实验](../eng/Commands/CheckUpgradeLab.cs) · [原包回放](../eng/Commands/CheckPrevious.cs) | 增加多类备用重载用例后共 1,594 项。Windows x64 的 SDK 11.0.100 与 11.0.101、Debug/Release、ILVerify、实际 NuGet 消费与旧版原始计划回放均通过。 |
| RC3 预验收 · 性能 | `--scale`、`--stress`、`--stress --ref`、`--scale-bench` | 8,192 个方法、256 个插件、1,024 个处理器的反序计划一致。六轮与 Local.4 配对，批量重复织入分配中位数由 38.15 MB 降到 36.80 MB，耗时由 58.06 ms 到 57.27 ms。小场景可能稍慢，计时不构成跨机器承诺。 |
| RC3 预验收 · 边界 | [OpenRA](../samples/OpenRA/README.md) · [研究](Research.md) | OpenRA 单机组合的 26 个程序集原有 299 条 IL 诊断，新增 0、消失 0。严格导出报 AM230 并保持目标目录不存在。研究原型未进入稳定 API。 |
| RC3 · Windows x64 | [实际客户端收据](Release-v1.0.0-rc.3.md#openra-图形单机) · [命令与示例](../samples/OpenRA/README.md) | 300、150、360、210、180、100、300。七局均完成建筑放置并退出，原游戏 2,647 个文件逐一复核。 |

## 1.0 接口冻结和最终验收

2026-12-15 以原版 RC3 的实际程序集、[119 个公开类型](PublicAPI.md)、七份 JSON 结构和 CLI 为基准，冻结到 1.0.0。新检查位于测试与工程脚本中。未改变产品运行逻辑，未覆盖已验收的 RC3 归档。

| 任务 | 当前证据 | 状态 |
|---|---|---|
| 作者接口与默认行为 | [冻结约定](Freeze-v1.0.md) · [独立检查](../eng/Commands/CheckFreeze.cs) · [回归用例](../tests/Astra.Mixin.Tests/ReadinessChecks.cs) | Windows 和 Linux 上 SDK 11.0.100、11.0.101 各通过 1,597 项，含 3 项新增检查 |
| 升级与回退 | 隔离副本试用 1.0.0 版本号。RC2 Local.4 与 RC3 各三个库均通过 ApiCompat。旧启动器与原插件运行、试用和撤销结果为 18、22、18 | 通过，仅为本地演练 |
| 游戏 Mod | 保留 RC3 编译好的价格与交易 Mod，分别使用 RC3 和演练版预检 | 两款游戏计划一致。OpenRA 严格模式仍阻止冲突，Oligopoly 实际交易与停用恢复通过 |
| Windows x64 | 原始 ZIP 十项同包复测、原生启动器、原包 1,594 项回归、ILVerify、规模及向导 | 通过 |
| Linux x64 | QEMU 软件模拟的 Debian 12 x64，使用与 Windows 完全相同的 ZIP 和 Linux 版 .NET 11 | 十项同包检查、Linux 启动器、ILVerify 与规模通过。原包首轮 1,593 通过、1 失败，两次复跑均 1,594 通过。冻结版 1,597 通过。[分配断言复核](Freeze-v1.0.md#linux-分配断言复核) |
| macOS arm64 | Mach-O 交叉发布及架构检查通过。[Apple Silicon 复测入口](../eng/Commands/VerifyRc3.cs) 已准备 | 待在 Mac 上运行 |
| 三平台汇总 | [汇总规则](../eng/Commands/CheckPortable.cs) 和[反例](../eng/Commands/TestPortable.cs) | 尚缺 `osx-arm64`，不生成三平台通过记录 |

## 2026-12-16 评审复核

以下结果来自冻结后的工作区源码，保留原 RC3 归档记录。

| 任务 | 验收结果 |
|---|---|
| [方法签名支持表](Signatures.zh-CN.md) · [English](Signatures.md) | 13 类方法补丁逐项验证，普通目标 13 项、闭合方法 11 项通过 ILVerify。两种闭合包装器按约定拒绝 |
| [多模组复测](Engineering.md#10-正式版前的复测) | 1、10、100 个模组，核对输入重排、执行轨迹、实际结果及 CLI 普通和严格两种策略 |
| [调用与分配基线](Engineering.md#windows-x64-调用基线) | 11 种路径，覆盖原版、空回调、禁止内联、数值修改及 1、10、100 层包装。Windows x64 实测，耗时不作为通用阈值 |

## 第一阶段 · 1.1 表达式

- [表达式教程](Expressions.zh-CN.md) · [English](Expressions.md) · [运行用例](../tests/Astra.Mixin.Tests/ExpressionChecks.cs) · [离线复测](../eng/Commands/CheckExpressions.cs)
- 使用原始 IL 选择算术、比较、字段和调用组合。处理器接收当前结果，也可按值接收全部外层参数。CLI 可列出候选并生成模组。保持明确的命中数、切片、序号及基线复核规则。
- 农贸摊示例只给苹果小计打折，苹果 210、梨 360。OpenRA 离线实测使用两处容量表达式，容量由 3,000 变为 4,500，拆除后归零。反序传参和撤销均符合预期。

## 第二阶段 · 1.2 成员合并

- [成员合并教程](Members.zh-CN.md) · [English](Members.md) · [声明与运行测试](../tests/Astra.Mixin.Tests/AssociatedChecks.cs) · [两模组源码](../samples/FarmStandMods)
- 在普通宿主类上合并字段、属性、事件与受限泛型辅助方法。保留初始化顺序、构造链和私有存储。通过普通或带前缀的接口共享行为。多个候选报 `AM181`，严格保名冲突报 `AM273`。
- 农贸摊用一次折扣、两张收据验证三模组组合。OpenRA 用仓库建造、拆除和双倍矿石验证实际容量与峰值，检查卸载后恢复。复测入口为 [FarmStand](../eng/Commands/CheckExpressions.cs) 和 [OpenRA](../eng/Commands/CheckOpenra.cs)。
- [两阶段版本说明与复测命令](Release-v1.2.0-preview.1.md)记录契约升级、向导消歧、跨版本使用限制和实际游戏边界。

## 1.3 · 按上下文定位表达式

支持 `@(price * units) + fee`、单操作数通配符和 `Definition` 绑定。计数、切片、预览和升级检查使用原始 IL。覆盖两次乘法顺序互换、槽位与重载消歧。

## 1.4 · 常见游戏运算

支持位运算、移位、类型判断、显式数值与引用转换、字符串字面量，以及一维、交错和矩形数组的常用读取、写入、创建与长度查询。见[运行与异常测试](../tests/Astra.Mixin.Tests/ValueExpressionChecks.cs)。

## 1.5 · 操作包装与组合诊断

支持在表达式、字段和数组上使用强类型 `WrapOperation`。同一表达式的跨模组改值报告 `AM188`，可选 `--strict-expressions`。覆盖对向条件、嵌套包装、输入求值和严格拒绝。见[操作测试](../tests/Astra.Mixin.Tests/ExpressionOperationChecks.cs)。

## 1.6 · 私有成员自动合并

`AutoMerge = true` 按模板启用。支持闭合泛型接口、继承槽位、独立程序集中的泛型事件，以及带分支和临时变量的受控初始化。见[回归测试](../tests/Astra.Mixin.Tests/AutoMergeChecks.cs)。

## 1.7 · 嵌套辅助类、闭包和方法分派

`AutoMerge` 支持一层私有辅助类、编译器生成的闭包和委托缓存。`VirtualOverride` 只覆盖指定宿主继承的虚方法。`Intrinsic` 可复用已有宿主方法、提供缺失时的回退实现，或显式保留原方法并替换入口。对同槽多方覆盖、间接递归和同址独占冲突提供诊断。见[合并用例](../tests/Astra.Mixin.Tests/AdvancedMemberChecks.cs)与[1.3 至 1.7 升级说明](Release-v1.7.0-preview.1.md)。

## 后续按用例推进

构造器范围、状态机和 IDE 定位按实际模组需求单独评审。开发期热替换仍需先验证对象状态、订阅和外部引用的释放与回滚，不属于 1.7 的交付。

## 1.0 冻结结论

P0 和 P1 各七项已经交付，P2 四项研究结论见[实验记录](Research.md)。1.0 作者接口已经冻结。正式发布前还要核对 Mac 同包结果，确认三平台绑定一致，并对最终发布文件单独验收。已有第三方 IL 诊断保留原有阻止规则。其他 CLR、Unity 和进程内热替换仍在发布范围之外。
