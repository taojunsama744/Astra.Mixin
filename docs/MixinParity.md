# Astra Mixin 与 SpongePowered Mixin 的能力对照

[English comparison](MixinParity.en.md) · [当前路线图](Roadmap.md) · [模组作者指南](GameMods.md) · [API 手册](API.md) · [历史进度](#路线与进度)

## 当前对照

核对日期 2026-12-16。Astra 对照版本为 `1.7.0-preview.1`。这里按模组作者要完成的任务比较。Astra 按 CLR 的 IL、类型和首次加载规则工作，不能直接运行 Java 插件或读取 Java 配置。下面的编号对应[路线图](Roadmap.md)，状态以该页的验收记录为准。

| Java 组件 | 核对版本 | 责任范围 |
|---|---|---|
| [SpongePowered Mixin 标签](https://github.com/SpongePowered/Mixin/tags)与[构建配置](https://raw.githubusercontent.com/SpongePowered/Mixin/0.8.7/gradle.properties) | 0.8.7 | 核心注入、类合并、配置和字节码变换。GitHub Releases 的 Latest 标记曾停在 0.8.5。 |
| [Fabric Mixin](https://maven.fabricmc.net/net/fabricmc/sponge-mixin/) | 0.17.5+mixin.0.8.7 | Fabric 的下游维护分支，版本号与上游分开。 |
| [MixinExtras](https://github.com/LlamaLad7/MixinExtras/releases/tag/0.5.5) | 0.5.5 | 返回值和表达式变换、包装、共享状态、局部变量等扩展。 |
| [Fabric Loader 依赖清单](https://maven.fabricmc.net/net/fabricmc/fabric-loader/0.20.1/fabric-loader-0.20.1.json) | 0.20.1 | 该版本实际配套上述下游分支与扩展。游戏加载器本身单独评估。 |

### 注入点和选择器

按 [Java 内置点注册表](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/mixin/injection/InjectionPoint.java#L285-L297)逐项检查。

| Java | Astra | 差异与核验方向 |
|---|---|---|
| `HEAD` | `At.Head` | 支持改入口形参与取消。构造器另计。 |
| `RETURN`、`TAIL` | `At.Return`、`At.Tail` | 全部正常返回与最后一条物理返回指令。早退未必经过 Tail。 |
| `INVOKE` | `At.Invoke` | 可在调用前、后观察或提前结束外层方法。只跳过内层调用见 P0.2。 |
| [INVOKE_ASSIGN](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/mixin/injection/points/AfterInvoke.java) | `At.InvokeAssign` | Java 有 fuzz 与 skip。Astra 采用 `AssignmentWindow` 与 `RequireStore`，只跨越可验证的一进一出转换及 nop。默认窗口为 1。 |
| [INVOKE_STRING](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/mixin/injection/points/BeforeStringInvoke.java) | `StringArg`、`StringArgIndex` | Java 该点要求单字符串参数与 void 返回。Astra 可在多参数调用中选择可静态证明的固定字符串，但不会计算运行期表达式。 |
| `FIELD`、`NEW` | `At.Field`、`At.NewObject` | 字段区分读写。普通引用对象的构造由一条 newobj 完成。 |
| `JUMP`、`CONSTANT` | `At.Jump`、`At.Constant` | 跳转前观察、显式常量载入。没有完整的隐式零比较和类字面量变换。 |
| `LOAD`、`STORE` | `ModifyVariable` + `LocalAccess` | 支持原槽、类型序号及匹配 Portable PDB 的名称。CLR 的参数槽另用 `At.Head` 的 `ref` 修改，未提供同义的 argsOnly 开关。 |
| [CTOR_HEAD](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/mixin/injection/points/ConstructorHead.java) | 构造器仅开放不可取消的 `Return` | Java 对委托构造与初始化边界另有规则，Astra 不开放任意未初始化 this。 |
| 自定义点、多个 `@At`、`@Slice` | `InjectionPoint`、`AlsoAt`、命名切片 | 相容观察器按原始偏移取并集。不同阶段或签名不能随意混合。 |
| `ordinal`、`Shift`、`@Desc`、量词和正则 | `AtOrdinal`、`Ordinal`、`Before/After`、精确类型与参数列表 | 单点序号和全局序号独立，未提供任意指令平移或全套 Java 选择器语法。 |

### 核心方法与成员

| Java | Astra 现状 | 作者注意事项 |
|---|---|---|
| `@Mixin`、多目标、`@Pseudo` | `Mixin`、`AlsoTarget`、`OptionalMixin` | 可选类按部署程序集和类型名选择。编译时直接引用仍会产生硬依赖。 |
| [@Inject](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/mixin/injection/Inject.java)、`CallbackInfoReturnable` | `Inject`、`CallbackInfo<T>`、`CallbackRef<T>` | Java 的 [setReturnValue](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/mixin/injection/callback/CallbackInfoReturnable.java#L97-L101) 会取消。Astra 返回点赋值默认继续传递，显式选择 `CancelWith` 或 `Cancellable + CancelOnSet` 才中止后续处理。 |
| `@ModifyArg`、`@ModifyArgs` | 强类型单项修改、整组 `ref` 参数 | 可观察接收者。接收者替换见 P1.1。 |
| [@ModifyVariable](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/mixin/injection/ModifyVariable.java)、`LocalCapture` | 槽号、类型与序号、已赋值及活性检查 | 不依赖 PDB 的分析与基于调试符号的源码定位分开处理。 |
| `@ModifyConstant` | 五种强类型常量修改 | `null` 可以观察，任意表达式见 P2.1。 |
| [@Redirect](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/mixin/injection/Redirect.java) | 调用、构造、字段、一维向量元素 | 同址独占 AM134。数组长度及 instanceof 等模式未完全覆盖。 |
| `@Overwrite`、[`@Intrinsic`](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/mixin/Intrinsic.java) | `Overwrite`、`Intrinsic` | `MixinInterface` 的普通方法可转发给已有实现，缺失时回退。`Displace = true` 保留私有原实现，与同一宿主方法的其他替换及钩子互斥。 |
| 继承方法与内部辅助类 | [`VirtualOverride`、`AutoMerge`](Members.zh-CN.md) | 只覆盖可访问、已有实现且未密封的继承虚方法。自动合并限私有成员、单层私有辅助类及受支持的闭包。 |
| `@Shadow`、`@Unique`、`@Implements` | 别名、前缀、受限基类查找、[属性、事件和泛型辅助方法](Members.zh-CN.md)、闭合泛型接口 | 明确处理保名冲突。接口槽有两个候选时给出 `AM181`。 |
| `@Final`、`@Mutable` | 保留 CLR 只读与可访问性限制 | 不以去除 readonly 作为默认方案。 |
| `@Accessor`、[@Invoker](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/mixin/gen/Invoker.java) | 生成静态 partial 访问桥 | 支持 Get、Set、Is、Invoke、Call 推导。实例构造工厂显式写 `Constructors.Instance`。[桥接示例](API.md#名称推导和构造器工厂) |
| `@Group`、`require/expect/allow` | 组按成功绑定的处理器和目标对计数 | Astra 默认 Require=1，Expect 提示偏差。原始候选数与实际选中数分开，不能把 Java 的检查计数直接搬过来。 |
| [@Surrogate](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/mixin/injection/Surrogate.java) | 同名 `[Surrogate]` 重载 | 普通方法的入口、正常或尾返回、直接结果变换。主签名优先，备用签名不唯一报 AM219。[切换测试](../tests/Astra.Mixin.Tests/SurrogateChecks.cs) |
| [@Coerce](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/mixin/injection/Coerce.java) | 受限的多目标公共接收者 | 普通参数仍精确匹配。未开放任意引用降级、数值宽化或隐式装箱。 |

### MixinExtras 常用扩展

| Java 扩展 | Astra 1.7 与差异 |
|---|---|
| [ModifyReturnValue](https://github.com/LlamaLad7/MixinExtras/wiki/ModifyReturnValue) | 接收当前结果，可追加全部目标参数的入口浅快照。返回新值，默认继续传给其他 Mod。[OpenRA 半价](../samples/OpenRA/PowerPlant/Mixin.cs) |
| [ModifyExpressionValue](https://github.com/LlamaLad7/MixinExtras/wiki/ModifyExpressionValue) | 支持调用结果、对象创建、字段读取和[算术、比较、位运算、移位、类型测试、转换及数组表达式](Expressions.zh-CN.md)。 |
| [WrapOperation](https://github.com/LlamaLad7/MixinExtras/wiki/WrapOperation)、[WrapMethod](https://github.com/LlamaLad7/MixinExtras/wiki/WrapMethod) | 支持用强类型委托包装普通调用、对象创建、字段、数组、选定表达式或整个方法。受 CLR 签名、闭合泛型和构造器边界限制。 |
| [WrapWithCondition](https://github.com/LlamaLad7/MixinExtras/wiki/WrapWithCondition) | 支持 void 调用与字段写入。多个条件短路，跳过内层操作，保留后续逻辑。见[组合用例](../tests/Astra.Mixin.Tests/OperationGuards.cs)。 |
| [Share](https://github.com/LlamaLad7/MixinExtras/wiki/Share) | 在普通 Inject 与 ModifyReturnValue 末尾回调之前传 `ref T`。同一次目标调用共享，跨 Mod 需双方显式约定命名空间。使用栈帧局部变量。 |
| [Local 与 LocalRef](https://github.com/LlamaLad7/MixinExtras/wiki/Local) | `LocalCapture` 默认按值读取，Inject 可用 `Writable = true` 和 `ref T` 显式写回原槽。固定槽、歧义或无法证明已赋值时拒绝。 |
| [Sugar](https://github.com/LlamaLad7/MixinExtras/wiki/Sugar) | Astra 的扩展参数有固定顺序和适用范围。没有将共享和局部捕获组合到每一种注入器上。 |
| [ModifyReceiver](https://github.com/LlamaLad7/MixinExtras/wiki/ModifyReceiver) | 支持实例 callvirt 及字段读写，要求原接收者类型一致。直接基类调用、值类型和不安全的受保护访问受限。 |
| [Expression 与 Definition](https://github.com/LlamaLad7/MixinExtras/wiki/Expressions) | 支持 `?`、单处 `@(...)` 捕获、参数、局部槽、类型和精确成员别名。按原始 IL 验证操作数，不能跨任意控制流汇合点。多模组修改同一表达式会提示 `AM188`。 |

### 顺序、冲突与工具链

Java 0.8.7 的注入器有应用次序，同一次序再看 Mixin 优先级。Astra 按执行阶段、Priority 降序、Order 升序、可选的配置顺序、ID 与签名处理。直接交换 DLL 参数不能改变既定次序。Astra 对 Redirect 与 Overwrite 冲突实行显式阻止，普通跨 Mod 共用返回值产生 AM187，`--strict-returns` 可升级为错误。匹配的 Portable PDB 可以为 AM134、AM184、AM187、AM218 提供短路径与行号。

| Java 工作流 | Astra 的对应入口 | 需要知道的边界 |
|---|---|---|
| Mixin 配置、客户端/服务端列表、兼容级别 | `profile.json`、`astra.mod.json`、`MixinSide`、环境标志、版本依赖和启用条件 | 配置描述 Astra 插件。目标语言、加载器版本和契约版本分别检查。 |
| Mixin 配置插件、服务、扩展点 | `IMixinConfigPlugin`、`IMixinService`、`InjectionPoint` | 在规划时选择目标或筛选指令，只暴露只读视图。显式注册的代码需要受信任。 |
| 引用映射、编译期处理器、重混淆 | `*.astra-map.json`、Refmap 生成器、`--environment`、`--refmap` | 保持程序集名，支持嵌套类、重载和桥接。必须列出已映射方法的全部重载。没有通用 JAR 映射转换。 |
| 调试导出、计数检查、局部变量打印 | `targets`、`locals`、`plan`、`audit`、`weave --verify-il` | 检查原始 IL 与输出副本。装好第三方游戏所需资源和运行时后再实测。 |
| IDE 处理器补全与定位 | `new --interactive`、模板的 `nameof`、Roslyn 分析器和代码修复 | 仅对可确定的重载、回调、共享槽及可写槽提供修复。没有通用的跨语言 IDE 插件。 |
| 加载期间变换、代理热替换 | 首次加载前织入、独立会话或文件模块进程 | 可切换到新会话，不能让已运行游戏中的旧实例直接采用新定义。 |
| Java 专属语义 | 类初始化保护、受限成员合并、精确 CLR 签名 | `@Dynamic` 抑制、令牌约束、任意选择器和 JVM 代理没有逐一移植。 |

Java 生态有注解处理器、[Loom](https://docs.fabricmc.net/develop/loom/)、[加载器清单](https://docs.fabricmc.net/develop/loader/fabric-mod-json)、IDE 辅助及[字节码导出和调试选项](https://github.com/SpongePowered/Mixin/wiki/Mixin-Java-System-Properties)。Astra 有 Roslyn 分析器、生成器、代码修复、`targets`、`locals`、交互向导、`plan/audit`、基线保护、Refmap、独立加载及模块子进程。它们服务于能控制首次加载的托管游戏，不等于兼容所有 CLR 宿主。见 P0.6、P1.6、P1.7、P2.2–P2.4。

## 历史对照与设计依据

以下保留 Preview.1 的对照及后续历史里程碑，便于复核原设计。后续已补充 `StringArg`、`AtOrdinal`、可取消的 `At.Invoke`、`OptionalMixin`、文件模块、严格共享检查及源码定位。判断当前能力请以上面的表和路线图为准。

[快速开始](../README.md) · [本版验证](Release-v1.0.0-preview.1.md) · [路线与进度](#路线与进度) · [API 手册](API.md) · [公开签名](PublicAPI.md)

## 注入点

| Java Mixin | Astra 1.0.0-preview.1 | 已验证的行为和差异 |
|---|---|---|
| `HEAD` | `At.Head` | 入口回调、形参修改、取消。方法内跳回原首指令不会重复进入入口回调。 |
| `RETURN` | `At.Return` | 所有正常 `ret` 或按 `Ordinal` 选择，支持读取和修改结果。异常不算正常返回。 |
| `TAIL` | `At.Tail` | 只选范围内最后一条物理 `ret`。多条早退路径可以绕过它。 |
| `INVOKE` | `At.Invoke` | 按声明类型、方法名和参数类型定位 `call`、`callvirt`，在调用前后观察。 |
| `INVOKE_ASSIGN` | `At.InvokeAssign` | 非 `void` 调用紧接 `stloc` 时在写入后观察，否则在调用后观察。暂不跨越其他指令搜索写入。 |
| `FIELD` | `At.Field` | 可区分静态或实例字段的读取与写入，引用类型受签名限制。 |
| `NEW` | `At.NewObject` | 匹配创建普通引用对象的 `newobj`。CLR 将分配和构造实参消费合为一条指令。 |
| `JUMP` | `At.Jump` | 按 `JumpKind` 选择分支家族，包含短编码。仅允许分支前观察，排除 `switch` 和 `leave`。 |
| `CONSTANT` | `At.Constant` | 支持显式加载的 `int`、`long`、`float`、`double`、`string` 和 `null`。尚无类字面量与隐式零比较展开。 |
| `INVOKE_STRING` | `At.Custom` 或 `At.Invoke` 加注册的 `Point` | 可按实际调用前的字符串指令自定义过滤，见 [Receipt](../samples/Receipt/Points/NamedLine.cs)。目前没有同名内置点。 |
| `LOAD`、`STORE` | `ModifyVariable` 加 `LocalAccess` | 可按原始槽号或类型与序号选择，`Ordinal` 再选读写位置。没有源码名称匹配。 |
| 多个 `@At` | `[AlsoAt]` | 兼容的观察位置取并集，按原始偏移去重。各自选切片，共用执行阶段、数量条件和最终序号。 |
| `@Slice` | `[Slice]` | 支持默认切片、多条命名切片和成员、数组、跳转、常量边界。仅支持明确的前后边界移动。 |

[分支、返回与赋值测试](../tests/Astra.Mixin.Tests/AdvancedPointChecks.cs) · [原始 IL 选择流程](../src/Astra.Mixin.Weaver/AdvancedSites.cs) · [切片实现](../src/Astra.Mixin.Weaver/SiteSelector.cs)

## 处理器和成员

| 能力 | 现有实现 | 需要区分的范围 |
|---|---|---|
| 多个目标类 | `[Mixin(typeof(A), typeof(B))]` | 同一份声明独立绑定每个类。可跨宿主依赖，成员和注入组按类隔离。 |
| 回调注入 | `Inject`、`CallbackInfo<T>`、`CallbackRef<T>` | 支持回调 ID、位置和入口或出口取消。返回值赋值可显式开启 `CancelOnSet`。内部指令观察器采用不可取消的 `void` 签名。 |
| 修改调用参数 | `ModifyArg`、`ModifyArgs` | 支持单个参数与整组强类型 `ref` 参数，按原调用签名核对。 |
| 重定向 | `Redirect` | 支持方法调用、对象创建、字段读写和一维数组元素读写。同址独占。 |
| 常量变换 | `ModifyConstant` | 支持 `int`、`long`、`float`、`double` 和 `string` 的直接加载。`ldnull` 可以观察。 |
| 成员合并 | `Shadow`、`Unique`、`MixinInterface`、`Overwrite` | 按签名查找原始声明，分配属性和事件的独立存储，绑定普通及带前缀的接口。`Overwrite` 仍独占宿主直接声明的方法。 |
| 私有成员访问 | `Accessor`、`Invoker` | 按精确名称生成实例与静态字段读写、方法调用。只读字段仅支持读取。 |
| 选择、计数和分组 | `AlsoTarget`、`Group`、`Require`、`Expect`、`Allow` | 先限制候选数量，再应用单个 `Ordinal`。`Expect` 偏差产生提示，组按成功绑定的处理器和目标方法对计数。 |
| 配置与扩展 | `MixinEnvironment`、`IMixinConfigPlugin`、`IMixinService` | 在清单筛选后对每个目标独立投票，服务可以提供配置插件和自定义注入点。 |
| 名称映射 | `*.astra-map.json`、`Refmaps`、`--environment` | 生成插件专属的 CLR 签名表，按环境选择，可导出、更新和审计。 |

`WrapOperation`、`WrapMethod`、`ModifyExpressionValue` 和 `ModifyReturnValue` 可以组合已有行为。这些能力单独列出，避免将 MixinExtras 的常用思路计入 SpongePowered Mixin 核心。`GenerateMixin`、`AddMixin` 用于同一编译内的源代码组合，延续了对 AutoMixins 的参考。

## 命名切片

| SpongePowered Mixin 0.8.7 | Astra 1.0.0-preview.1 |
|---|---|
| [`@Inject.slice`](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/mixin/injection/Inject.java) 可以声明多段范围 | 在同一处理器上重复使用 `[Slice]` |
| [`@Slice.id`](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/mixin/injection/Slice.java) 标识一段范围 | `[Slice(Id = "opening", …)]`，空 ID 为默认切片 |
| [`@At.slice`](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/mixin/injection/At.java) 指向切片 | `[Inject(…, Slice = "opening")]` 和 `[AlsoAt(…, Slice = "encore")]` 分别引用 |

Astra 对每个目标单独求值。重叠范围按原始 IL 偏移去重，`Ordinal` 在整个过滤结果上生效。未声明的非空名称和没有被任何选择器使用的声明都会报错。一个处理器仍共享执行阶段和签名。`Shift` 支持 `Before` 和 `After`，不提供按任意指令数平移。

[录音室演示](Release-v0.16.0.md) · [详细语义](API.md#命名切片) · [切片测试](../tests/Astra.Mixin.Tests/NamedSliceChecks.cs)

## 名称映射与 Refmap

| 阶段 | SpongePowered Mixin 0.8.7 | Astra 1.0.0-preview.1 |
|---|---|---|
| 编译 | 注解处理器为注解中的字符串引用生成 refmap，配合构建工具的字节码重映射 | Roslyn 从开发程序集补全字段类型、完整方法签名和静态性，将每个环境的表写入插件元数据 |
| 选择 | [ReferenceMapper](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/mixin/refmap/ReferenceMapper.java) 按上下文查找，也有默认映射 | 默认沿用开发名称。`--environment` 指定环境，`--refmap` 可覆盖单个插件的表。指定环境缺失时报错 |
| 运行前 | 由 JVM 侧的转换工具和 Mixin 按其职责处理字节码与字符串引用 | 按宿主实际 CLR 签名核对，再在内存中改写插件的类型引用、成员引用和选定的特性参数。已部署的宿主无需重新命名 |
| 升级 | 映射来源及打包流程取决于构建工具链 | 静态性、参数或返回类型不匹配时停止。更换有效映射后，旧计划仍要求复核 |

Astra 使用自己的 JSON 格式。当前开发者提供名称对，工具自动推导签名。尚不支持导入 Java refmap、Tiny 或 SRG，也不会从两份二进制文件猜测名称对应关系。

[同一插件运行三个版本的示例](Release-v0.15.0.md) · [映射格式和限制](API.md#名称映射与-refmap) · [回归测试](../tests/Astra.Mixin.Tests/RefmapChecks.cs)

## 局部变量与操作变换

| SpongePowered Mixin 0.8.7 | Astra 1.0.0-preview.1 |
|---|---|
| [`@ModifyVariable`](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/mixin/injection/ModifyVariable.java) 支持 `index`、同类型 `ordinal`、名称与 `argsOnly` | `ModifyVariable` 接受槽号或 `typeof(T)`。`TypeOrdinal` 在切片内按原始槽号排列参与指定读写的变量。`Ordinal` 对应读写指令的序号。CLR 的形参单独处理。 |
| 局部变量捕获 | `LocalCapture` 支持显式槽号。按类型选择时还要求已赋值、在选中位置仍有后续用途。多个位置必须命中同一槽位。 |
| [`@ModifyConstant`](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/mixin/injection/ModifyConstant.java) 和 [`@Constant`](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/mixin/injection/Constant.java) 可选择多种字面量、`null` 和类字面量 | 五种强类型重载，浮点数按位比较。暂未提供 `null`、类型令牌的变换或隐式零比较展开。 |
| [`@Redirect`](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/mixin/injection/Redirect.java) 可重定向字段、数组元素、数组长度等 | 字段以声明类型、名称和方向匹配。数组按操作数栈证明的一维向量类型选择，可来自参数、局部变量或字段。尚无多维数组和数组长度重定向。 |

[咖啡订单示例](Release-v0.14.0.md) · [类型匹配和错误路径测试](../tests/Astra.Mixin.Tests/TypedOperationChecks.cs)

## 成员混入的语义差异

| SpongePowered Mixin 0.8.7 | Astra 1.0.0-preview.1 |
|---|---|
| [`@Shadow`](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/mixin/Shadow.java) 的 `aliases` 限于私有成员，方法默认前缀为 `shadow$` | `Aliases` 也能匹配宿主可访问的基类声明。`Prefix` 显式指定，且仅用于方法。`SearchBaseTypes` 和 `DeclaringType` 分别用于沿基类查找和精确限定类型。 |
| [`@Unique`](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/mixin/Unique.java) 的非公开方法冲突时改名，公开方法冲突时舍弃，`silent` 可关闭相应警告 | `[Unique]` 只新增私有成员。默认隔离，`Rename` 可以在没有冲突时保留原名。要求原名时使用 `Error`，冲突会中止整批织入。没有自动舍弃公开方法的行为。 |
| [`@Implements`](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/mixin/Implements.java) 和 [`@Interface`](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/mixin/Interface.java) 允许按以 `$` 结尾的前缀实现接口 | `[MixinInterface(typeof(ILoans), Prefix = "Loans_")]` 可绑定普通 C# 方法和索引器访问器。也保留常规 C# 接口声明。两条路径都由 CLR 的 `MethodImpl` 映射到私有实现。 |

[Library 示例](Release-v0.13.0.md) 让两个插件向同一个对象写入同名计数器，通过两个不同接口的 `Read()` 分别取得 6 和 2。将命令行中的插件顺序互换，计划保持一致。[回归测试](../tests/Astra.Mixin.Tests/MemberResolutionChecks.cs) 还覆盖私有基类成员被拒、虚方法分派和生成名称再次冲突。

## 多目标与回调的语义差异

| SpongePowered Mixin 0.8.7 | Astra 1.0.0-preview.1 |
|---|---|
| [`@Mixin`](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/mixin/Mixin.java) 的目标可以由类引用或名称给出 | 用 `typeof` 声明普通类或闭合泛型类。每个类上分别展开 `AlsoTarget`、计数并解析 `Shadow`。没有按任意字符串查找类或跳过整个缺失类的约定。 |
| [`@Accessor`](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/mixin/gen/Accessor.java) 和 [`@Invoker`](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/mixin/gen/Invoker.java) 允许接口桥接与名称推导 | 使用显式名称和 `static partial` 方法。静态成员通过 `typeof` 指定其声明类。当前不做名称推导、构造器工厂、只读字段写入或泛型桥接。 |
| [`CallbackInfoReturnable.setReturnValue`](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/mixin/injection/callback/CallbackInfoReturnable.java) 会取消回调 | 在出口可调用 `CancelWith(value)`，或同时指定 `Cancellable = true` 和 `CancelOnSet = true`。默认赋值继续传递结果。入口赋值会取消。内部指令观察器仍不支持取消。 |

[双店示例](Release-v0.16.1.md) · [多目标测试](../tests/Astra.Mixin.Tests/MultiTargetChecks.cs) · [映射后独立绑定](../tests/Astra.Mixin.Tests/RefmapChecks.cs)

## 环境与扩展的语义差异

| SpongePowered Mixin 0.8.7 | Astra 1.0.0-preview.1 |
|---|---|
| [`MixinEnvironment`](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/mixin/MixinEnvironment.java) 包含启动阶段、运行端与环境选项 | `MixinEnvironment` 是随请求传入的只读宿主端与标记。`MixinContext` 携带本次规划的宿主、启用功能及有效映射环境。Astra 没有进程级默认环境，也没有 Java 的 `PREINIT`、`INIT` 和 `DEFAULT` 阶段切换。 |
| [`IMixinConfigPlugin`](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/mixin/extensibility/IMixinConfigPlugin.java) 提供加载、按目标选择和应用前后回调 | `OnLoad` 初始化，`ShouldApplyMixin` 对每个映射后的目标给出判断与原因，`OnPlanReady` 可在写入前拒绝整批计划。配置插件覆盖本次请求，可根据 `candidate.Mod` 限定范围。当前不提供可变字节码节点、动态加入 Mixin 或逐类 `postApply`。 |
| [`IMixinService`](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/service/IMixinService.java) 连接宿主环境、类提供者和字节码处理等底层能力 | `IMixinService.Configure` 通过临时注册表提供本次配置插件和注入点。程序集解析、织入和执行仍由框架管理，没有开放替换整个类加载器或 IL 后端的接口。 |

[售票示例](Release-v0.17.0.md) · [生命周期与信任边界](API.md#规划环境与配置插件) · [并发和错误路径测试](../tests/Astra.Mixin.Tests/EnvironmentChecks.cs)

## 泛型与 CLR 签名

Java 的泛型方法经类型擦除后，通常只能按字节码中的声明和描述符定位。CLR 会保留运行时实参，Astra 可以把规则限定在 `Box<int>.Tag<string>`。选择器将类实参、目标方法实参、内部被调方法实参与普通参数列表分开处理。

| 任务 | Astra 1.0.0-preview.1 | 当前边界 |
|---|---|---|
| 只改一种实例化 | `[Mixin(typeof(Box<int>))]` 加 `GenericArguments` | 目标声明仍是引用类，必须指定全部实参。 |
| 注入调用点 | `CallGenericArguments` 配合 `CallParameterTypes` | 使用闭合后的栈类型，原调用保留泛型元数据。 |
| 影子字段与方法 | 将类参数替换为实际类型后绑定 | 只查当前类，影子方法自身须为普通方法。 |
| 验证 CLR 行为 | 可空值、数组、约束、递归、异常处理、并发隔离和 ILVerify | 不织入按引用的目标签名、开放泛型或异步入口。 |

[可运行示例](Release-v0.18.0.md) · [选择规则](API.md#闭合泛型) · [泛型测试](../tests/Astra.Mixin.Tests/GenericChecks.cs)

## 编译期检查与编辑器

SpongePowered Mixin 提供注解处理器，插件作者可以在构建时发现部分声明及映射问题。Astra 通过 Roslyn 分析器、增量生成器和代码修复提供程序处理对应场景。

| 任务 | Astra 1.0.0-preview.1 | 验证边界 |
|---|---|---|
| 检查目标和处理器 | 必需目标、重载、方法约束、调用签名、直接声明的影子及覆盖成员 | 实际命中指令、跨插件冲突和不完整元数据需要在织入期确认 |
| 检查桥接 | `Accessor` 和 `Invoker` 校验编译时可确定的成员 | 部署映射应用后再次检查可达桥接 |
| 修复常见错误 | `ASA002` 修正或补齐回调，`ASA003` 仅在能唯一选择时补参数类型 | 有多种同样合法的重载时由作者选择 |
| 定位错误 | `explain` 查询 47 条编译期诊断，`explain --weaver` 直接查询 136 条 AM 诊断 | 只提供离线说明，实际目标依赖所选程序集 |

[可运行示例](Release-v0.19.0.md) · [编译与织入对照测试](../tests/Astra.Mixin.Tests/CompilerChecks.cs) · [编辑器测试](../tests/Astra.Mixin.Tests/EditorChecks.cs)

## 路线与进度

以 SpongePowered Mixin 的核心使用场景为主线。下表保留原草案中的版本，便于区分已交付功能、待补能力与排期变化。已发布的版本号保持原样。

| 原草案 | 当前进度或安排 | 验收重点 |
|---|---|---|
| 0.11.0 注入点架构 | [0.11.0](Release-v0.11.0.md) 已有 | 宿主可按请求注册自定义 `InjectionPoint`。 |
| 0.12.0 高级位置和选择器 | [0.12.0](Release-v0.12.0.md) 与 [0.16.0](Release-v0.16.0.md) 已有 | `Tail`、`Jump`、`Constant`、多注入点及命名切片。切片是增加的能力。 |
| 0.13.0 成员与多目标类 | [0.13.0](Release-v0.13.0.md) 与 [0.16.1](Release-v0.16.1.md) 分批交付 | 为不同目标分别绑定成员、接口和方法，检查跨类冲突与字段读写。 |
| 0.14.0 局部变量、常量、重定向和回调 | [0.14.0](Release-v0.14.0.md) 与 [0.16.1](Release-v0.16.1.md) 分批交付 | 包含返回回调 ID 和赋值取消选项。指令内部仍限观察。 |
| 0.15.0 名称映射 | [0.15.0](Release-v0.15.0.md) 已有，0.16.1 补多类映射 | 插件专属 Refmap，按运行时签名解析，升级前复核。 |
| 0.16.0 环境、配置插件与服务 | [0.17.0](Release-v0.17.0.md) 已有 | 请求级环境、按目标的配置插件、服务注册与审计。上表列出了与 Java 生命周期的差异。 |
| 0.17.0 泛型及 CLR 特有类型 | [0.18.0](Release-v0.18.0.md) 已交付闭合泛型 | 类与方法实参隔离、`Shadow`、调用点、返回值、约束及 IL 校验。上表保留 CLR 签名边界。 |
| 0.18.0 编译期检查与开发体验 | [0.19.0](Release-v0.19.0.md) 已交付 | 编译诊断与织入结果对照、代码修复、桥接检查和离线查询。 |
| 0.19.0 兼容性、规模与性能 | [0.20.0](Release-v0.20.0.md) 已完成首轮 | 两套 .NET 11 SDK 和运行时，256 个混合插件、8192 个生成方法、32 种闭合绑定，记录首次与重复织入、执行和分配量。平台验证状态单列。 |
| 1.0.0 核心 API 稳定 | [0.20.1](Release-v0.20.1.md) 首轮评审完成，[1.0.0-preview.1](Release-v1.0.0-preview.1.md) 提供本地预览 | 核实同一份发行包的原生平台结果和[兼容性约定](Compatibility.md)，通过候选版验证后再冻结。 |

[preview.2](Release-v1.0.0-preview.2.md) 增加计划文件保护与处理器定位。[preview.3](Release-v1.0.0-preview.3.md) 将多项依赖错误、循环来源和多插件的冲突归属放在同一套审计流程中。回归覆盖五个历史版本的库包与原始插件、七份 JSON Schema 和交付包实际解析出的核心 DLL。公开签名与计划格式保持不变。

当前 [RC1 验收进度](Compatibility.md#同一份发行包的原生验证)按版本分别记录。[preview.3 双平台核验](Native-x64-v1.0.0-preview.3.md)已通过。[RC1 本地升级演练](RC1-Rehearsal.md)另在 Linux x64 检查原始插件与启动程序和旧计划能否继续使用。macOS arm64 原生验证暂缓。三平台汇总仍需同一份 ZIP 的三份原生报告。

[AutoMixins 迁移与 Serilog 升级实测](PluginLab-v1.0.0-preview.1.md)已在 Linux x64 完成。下一步收集外部插件作者的实际接入反馈，重点复核选择器、升级诊断与失败恢复。优化仍需验证插件写法、加载顺序和取消行为。每个选择器的独立序号已于 Local.4 实现。多插件共享映射表留作后续评估。当前开发环境保持 C# 15 和 .NET 11，旧语言与运行时支持范围在正式版前评估。

## 语义参考

SpongePowered Mixin 0.8.7 的 [注入点源码目录](https://github.com/SpongePowered/Mixin/tree/0.8.7/src/main/java/org/spongepowered/asm/mixin/injection/points) 包含 [BeforeReturn](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/mixin/injection/points/BeforeReturn.java)、[BeforeFinalReturn](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/mixin/injection/points/BeforeFinalReturn.java)、[JumpInsnPoint](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/mixin/injection/points/JumpInsnPoint.java)、[BeforeConstant](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/mixin/injection/points/BeforeConstant.java) 和 [AfterInvoke](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/mixin/injection/points/AfterInvoke.java)。Astra 在 Mono.Cecil 上独立实现相应的 CLR 行为。
