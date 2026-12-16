# 设计、诊断与验证

[快速开始](../README.md) · [兼容性约定](Compatibility.md) · [0.20.1 候选版前评审](Release-v0.20.1.md) · [0.20.0 兼容性与性能](Release-v0.20.0.md) · [0.19.0 编译期诊断](Release-v0.19.0.md) · [0.18.0 闭合泛型](Release-v0.18.0.md) · [0.17.0 规划环境](Release-v0.17.0.md) · [0.16.1 多目标与回调](Release-v0.16.1.md) · [0.16.0 命名切片](Release-v0.16.0.md) · [0.15.0 名称映射](Release-v0.15.0.md) · [0.14.0 局部变量与重定向](Release-v0.14.0.md) · [0.13.0 成员混入](Release-v0.13.0.md) · [0.12.0 位置选择](Release-v0.12.0.md) · [Java Mixin 对照](MixinParity.md) · [0.11.0 自定义注入点](Release-v0.11.0.md) · [0.10.0 插件配置](Release-v0.10.0.md) · [0.9.1 高频回调与诊断](Release-v0.9.1.md) · [公开 API](PublicAPI.md) · [0.9.0 对象创建、数组与整方法包装](Release-v0.9.0.md) · [0.8.0 局部变量与实参](Release-v0.8.0.md) · [0.7.0 注入组与多目标](Release-v0.7.0.md) · [0.6.0 构造器与字段](Release-v0.6.0.md) · [0.5.0 接口与覆盖](Release-v0.5.0.md) · [0.4.0 成员合并](Release-v0.4.0.md) · [0.3.1 升级检查](Release-v0.3.1.md) · [0.3.0 包装链验证](Release-v0.3.0.md) · [0.2.1 压力测试](Release-v0.2.1.md) · [0.2.0 版本验证](Release-v0.2.0.md) · [API 手册](API.md)

## 组件与边界

| 工程 | 责任 |
|---|---|
| Astra.Mixin | 共享契约，定义类型特性、补丁选择器、回调及已织入标识 |
| Astra.Mixin.Generator | 增量生成同次编译的成员、类型明确的访问器和按环境区分的 Refmap |
| Astra.Mixin.Analyzers | 在编译插件时检查 `Inject` 回调、包装委托、变换签名和选择器 |
| Astra.Mixin.CodeFixes | 在支持 Roslyn 的编辑器里，根据已确定的类型和重载修改回调声明与选择器 |
| Astra.Mixin.Weaver | 读取托管元数据，统一校验目标、命中次数和冲突，使用 Mono.Cecil 生成副本 |
| Astra.Mixin.Runtime | 在独立可卸载的 `AssemblyLoadContext` 里加载已处理的宿主和独立 Mod |
| Astra.Mixin.Cli | 离线查询编译诊断、创建插件项目、解析配置、提取映射、查看局部变量、生成计划、检查升级与冲突、运行宿主、导出程序集 |
| Astra.Mixin.Tests | 现场编译不同宿主和插件，测试真实 IL 和源生成结果，另提供微基准 |

契约包将分析器、源生成器与代码修复组件作为编译工具一起交付，程序运行时不依赖 Roslyn。生成器使用 SDK 提供的 Roslyn API。若从源码使用 `ProjectReference`，需要像示例一样另引用分析器工程。通过 NuGet 引用契约包时无需重复配置。

### 处理流程

1. 将本次参与处理的宿主和插件读入内存，记录输入指纹。预检普通 IL、签名状态、程序集名称和重复织入标记。读取特性元数据时不运行插件代码。
2. 按请求解析名称映射，核对部署程序集，在内存中转换已选插件。按原始宿主查找声明类型、方法及指令。先检查全部插件，匹配不唯一或互斥补丁冲突时终止。执行计划用精确方法签名、程序集简单名和稳定的显式顺序，不依赖 Mod 目录的枚举顺序。
3. 保留原方法定义和调用标识，展开短指令，写入选中的变换。入口逻辑位于原方法第一条指令之前，原循环跳回方法首指令时不会再次触发入口。修改调用实参时只暂存实参，保留栈中原始接收者以维持基类直接调用的 `this` 身份。替换 `callvirt` 时保留空接收者检查。有返回值的选中出口先将结果写入声明返回类型的局部变量。全部出口共用的回调链共享尾部，按切片、序号或 `Tail` 区分的出口分别执行适用的回调链，原始跳转目标仍然有效。处理完后重新优化指令编码。
4. 生成新 MVID 并写入 `WovenAttribute`。CLI 的 `plan` 只生成内存结果，`run` 使用独立上下文，`weave` 先写临时目录再整体移动到全新路径。使用 `weave` 后若要换插件，从原始文件重新开始。
5. 宿主和插件共用 Astra 契约。宿主、Mod 和计划中每个托管依赖使用快照加载。动态依赖及原生库仍可能从文件系统解析。一个上下文中的同名依赖需选定同一份构建。该机制不提供沙箱。

`run` 使用引导程序所在的进程。`Assembly.GetEntryAssembly()`、`Assembly.Location`、工作目录和运行时开关可能与直接运行宿主不同。需要精确启动语义时，先用简单平面发布应用验证 `weave` 输出，或在自己的引导程序中明确配置依赖和资源目录。

### 环境与扩展的生命周期

1. [MixinWeaver](../src/Astra.Mixin.Weaver/MixinWeaver.cs) 解析清单和映射后构造只读 [MixinContext](../src/Astra.Mixin/MixinEnvironment.cs)，将插件加载顺序、宿主指纹、清单功能和映射环境传给本轮扩展。`--flag` 仅供扩展读取，清单的激活逻辑保持独立。
2. [PlanningSession](../src/Astra.Mixin.Weaver/PlanningSession.cs) 先复制工厂列表与显式注入点，再调用配置插件和服务的工厂。服务同步注册的对象归本次会话所有。注册表在 `Configure` 返回时关闭。每个配置插件完成 `OnLoad` 后才开始选择。
3. [MixinTargets](../src/Astra.Mixin.Weaver/MixinTargets.cs) 按实际程序集和类型名排序。不同宿主端的声明跳过投票。其余候选按插件注册顺序判断，首次拒绝后停止该候选的投票。允许的目标交给原有的选择器与成员规划器。审计同时保留已跳过的决策。
4. 成功完成规划和可写性检查后，插件可在 `OnPlanReady` 复核选中项。失败路径仍会尝试按逆序释放全部受管扩展实例。若清理也失败，`Weave` 保留先发生的异常，`Audit` 会同时列出两种错误。执行前的这些步骤均不需要加载宿主代码。
5. [EnvironmentValidation](../src/Astra.Mixin.Weaver/EnvironmentValidation.cs) 检查计划的扩展来源、标记排序、宿主端约束、投票长度与顺序、选中项、目标绑定及清单的一致性。保存的决定不会重新调用扩展。审计基线时仍会独立规划当前输入。

[专项测试](../tests/Astra.Mixin.Tests/EnvironmentChecks.cs) 使用四个并发工作线程执行 24 次请求，覆盖首个拒绝、依赖映射、清理错误和记录不一致。[Beacon 集成脚本](../eng/Commands/CheckBeacon.cs) 检查命令行与报告、不同路径的相同策略、升级复核和无策略程序集的独立导出。

### 一个 Mixin 绑定多个类

1. [MixinTargets](../src/Astra.Mixin.Weaver/MixinTargets.cs) 从特性参数读取目标列表，在宿主依赖图里解析，按程序集名和类名排序。清单、优先级与 ID 在模板层处理。`MemberPlan`、方法匹配、分组计数和合并在每个实际目标上分别处理。
2. [MappedSelectors](../src/Astra.Mixin.Weaver/MappedSelectors.cs) 为不同目标保存各自的选择器副本。两个类里的同名方法或字段可以分别改名。带显式声明类的内部操作和桥接仍按声明类解析。
3. [BridgeGenerator](../src/Astra.Mixin.Generator/BridgeGenerator.cs) 为静态访问生成 CLR 所需的额外首参数。规划时 [HostReferences](../src/Astra.Mixin.Weaver/HostReferences.cs) 跟踪补丁入口及直接调用的辅助方法，检查实际宿主。这一步无法覆盖反射、动态生成或独立使用的所有调用。
4. [Emitter](../src/Astra.Mixin.Weaver/Emitter.cs) 向回调载体传入 ID 和位置。赋值取消是出口回调的可选策略，普通对象与栈上回调遵守相同规则。计划比较同时检查 `CallbackId` 和 `CancelOnSet`。
5. [Twin 集成检查](../eng/Commands/CheckTwin.cs) 验证两类共享接口、逐类计数、方法缺席和独立导出。[多目标测试](../tests/Astra.Mixin.Tests/MultiTargetChecks.cs) 覆盖跨程序集、合并、构造链、接口和计划一致性。[Refmap 测试](../tests/Astra.Mixin.Tests/RefmapChecks.cs) 验证运行时改名及只读字段升级。

### 命名切片

[SliceWindows](../src/Astra.Mixin.Weaver/SliceWindows.cs) 分两步解析。`ReadScopes` 先在处理器内建立区分大小写的名称表，核对每个引用和声明。`SliceWindows` 再为每个实际目标单独解析原始 IL。缺少可选目标时保留声明，范围为空。相同 ID 的边界在一个目标内只求值一次。

多点观察器保留每个谓词和它自己的范围。先逐条检查指令是否在该谓词的范围内，再运行匹配，记录所有命中这个位置的选择器。`InstructionWindow.Find` 按原始顺序遍历这些范围的并集，每个候选最多进入一次扩展，之后才应用数量限制和全局序号。`InvokeAssign` 若将调用移到紧随的写入处，需要满足所有命中该调用的范围。多个分支只生成一个处理器绑定。

[SelectionReport](../src/Astra.Mixin.Weaver/SelectionPlan.cs) 保存每个选择器过滤后的候选。`PlanSnapshot` 核对摘要、边界、候选的顺序和范围、并集数量、最终偏移以及多目标的声明一致性。不同切片不合成跨越中间空白的单个范围。`PlanComparison` 检查切片变化，`AM303` 可独立于实际位置移动 `AM164` 出现。

[命名切片测试](../tests/Astra.Mixin.Tests/NamedSliceChecks.cs) 覆盖多段选择、重叠、缺席、全局序号、自定义扩展、赋值位置与无效计划。[Refmap 测试](../tests/Astra.Mixin.Tests/RefmapChecks.cs) 验证边界和选择器绑定改名后的成员。[录音室集成测试](../eng/Commands/CheckStudio.cs) 覆盖 CLI 计划、HTML 报告、复核、拒绝执行和独立导出。

### 名称映射与环境选择

[RefmapGenerator](../src/Astra.Mixin.Generator/RefmapGenerator.cs) 只读取显式加入 `AdditionalFiles` 的 `*.astra-map.json`。用 Roslyn 查询引用程序集，确认字段、重载及静态性。生成器与织入器通过链接同一个 [RefmapFormat](../src/Astra.Mixin.Weaver/RefmapFormat.cs) 源文件共享格式 1 的校验、排序与序列化。表写入 `AssemblyMetadataAttribute`，键为 `Astra.Mixin.Refmap.` 加环境名。

[Refmaps](../src/Astra.Mixin.Weaver/Refmaps.cs) 在依赖图和配置解析完成后、进入计划器之前，根据活动插件选择映射。默认路径直接使用原映像。选择映射后，[ReferenceRemapper](../src/Astra.Mixin.Weaver/ReferenceRemapper.cs) 在原始宿主图上核对所有目标，包括没有被处理器选中的条目。先以开发名称解析 [特性参数](../src/Astra.Mixin.Weaver/MappedSelectors.cs) 和 IL 成员引用，再统一转换类型引用。这样交换两个类型名时，先发生的改名不会污染下一次查找。

规划、运行与导出使用相同的转换结果，输入文件保持原样。映射摘要包含插件程序集简单名、环境和规范化后的签名对。原始 JSON 的空白、成员顺序和文件位置不影响摘要。`AM162` 检查原插件字节，`AM296` 单独记录映射变化。计划校验将映射条目、环境、摘要和插件输出哈希关联起来。哈希用于发现变化，不能证明文件的来源可信。

[映射回归测试](../tests/Astra.Mixin.Tests/RefmapChecks.cs) 动态编译互不依赖的开发版和部署版，验证选择器、私有成员、访问器、直接调用及格式错误。[车站集成验证](../eng/Commands/CheckStation.cs) 使用同一份插件走完生成、导出、升级、复核和独立运行流程。[包验证](../eng/Commands/CheckPackages.cs) 从本地源引入契约包，检查独立消费项目能生成映射并报告无效输入。

### 局部变量、常量和重定向

[LocalSelectors](../src/Astra.Mixin.Weaver/LocalSelectors.cs) 为两类选择器提供精确类型比较和按槽号升序的候选列表。`ModifyVariable` 先按切片内可达的 `ldloc` 或 `stloc` 确定目标槽位，再交给指令选择器处理次数和序号。`LocalCapture` 对每个实际命中点分别选槽，并要求所有选中位置解析到相同槽位。它们不查询织入器随后产生的局部变量。

`LocalFlow` 在下文的确定赋值检查之外，为每个查询槽位计算反向活跃集合。以读取和取地址为起点，沿普通控制流前驱回溯，遇到覆盖该槽位的存储则停止。`Live` 是确定赋值集合与活跃集合的交集。`LiveAfter` 使用后继位置的活跃性，并计入当前指令的存储。分析不跨异常转移推断值的延续，也不追踪引用别名。`LocalTypeOrdinal` 和捕获参数的 `TypeOrdinal` 参与基线比较，改成显式编号即使仍选同一位置也会报告 `AM163`。

`ModifyConstant` 与常量观察器、切片边界共用原始字面量匹配器。用原始位模式比较浮点值。字符串在内存中精确比较，计划以 UTF-16LE 字节的 SHA-256 标识内容。解析计划时检查指令、选择条件和处理器输入输出类型。

[RedirectChecks](../src/Astra.Mixin.Weaver/RedirectChecks.cs) 检查字段与数组签名。字段访问保留接收者空检查。实例写入先暂存已求值的右侧值，检查接收者后重新压栈。静态字段所属类型有类型初始化器时，通过 `RuntimeHelpers.RunClassConstructor` 保留初始化时机。数组重定向沿用下文的来源分析和下标检查。替代处理器接管实际操作，原始写入不会再执行一次。

[操作测试](../tests/Astra.Mixin.Tests/TypedOperationChecks.cs) 覆盖循环、切片、读写阶段、无效选择器、正负零、同址冲突和异常行为。[集成测试](../eng/Commands/CheckRoastery.cs) 对照四种插件组合、计划、原始 IL、独立导出、[正常审计](Audit-v1.0.0-preview.1-Roastery.html) 及 [冲突审计](Audit-v1.0.0-preview.1-RoasteryConflict.html)。

### 内置注入点与多点选择

1. [AdvancedSites](../src/Astra.Mixin.Weaver/AdvancedSites.cs) 将观察器转为原始指令上的匹配条件。`AlsoAt` 的分支按逻辑或合并。只遍历一次候选窗口，保留原始顺序和唯一性。多点共享 `Shift` 和签名。扩展只能进一步缩小候选范围。
2. [SiteSelector](../src/Astra.Mixin.Weaver/SiteSelector.cs) 先计算切片边界。`Jump` 的长短编码和无符号比较按分支家族归类。`Constant` 区分省略过滤条件和显式空值，浮点比较原始位模式。字符串匹配使用原值，报告使用摘要。
3. [SitePlanner](../src/Astra.Mixin.Weaver/SitePlanner.cs) 先验证调用。`InvokeAssign` 在声明窗口内沿受支持的单值转换检查局部写入，默认只看下一条指令。拒绝跳转、跳转表和异常区域的额外入口，写入必须留在同一切片内。无可证明写入时默认保留原调用，`RequireStore` 会阻止此回退。`LocalFlow` 仅为确实可达的写入放开当前槽位的捕获，其他槽仍需通过原有分析。
4. [SiteEmitter](../src/Astra.Mixin.Weaver/SiteEmitter.cs) 保留原始指令对象作为替换序列起点。分支判断前的回调只消费自己加载的参数。常量依次执行前置观察、加载、变换、后置观察。写入依次执行槽位变换、`stloc` 和赋值后观察。
5. [Emitter](../src/Astra.Mixin.Weaver/Emitter.cs) 根据原始 `ret` 选择适用的返回处理器，保留优先级、声明顺序、返回值和取消语义。未选中的独立出口无需改写。`Tail` 与普通 `Return` 同时生效时各自只执行一次。

[Signal 集成检查](../eng/Commands/CheckAdvanced.cs) 比较 `locals`、`plan`、`audit`、`run` 和独立导出，专门验证命中偏移相同而条件变化时的 `AM198`。见 [测试代码](../tests/Astra.Mixin.Tests/AdvancedPointChecks.cs) 和 [报告](Audit-v1.0.0-preview.1-Signal.html)。

### 注入点扩展

[契约](../src/Astra.Mixin/InjectionPoint.cs) 定义 `InjectionPoint`、`InjectionPointContext` 和 `InjectionInstruction`。自定义查找器在规划时读取不可变的指令描述，返回候选字节偏移。扩展工程只需引用契约。已有的六个源码工程保持原有职责，新增的 [Receipt](../samples/Receipt/App/Program.cs) 宿主、[规则](../samples/Receipt/Rules/Ink.cs) 和 [查找器](../samples/Receipt/Points/NamedLine.cs) 都是样例。

1. [SelectionPlan](../src/Astra.Mixin.Weaver/SelectionPlan.cs) 为单个请求建立注册表。每个活动的处理器按 `Point` 确定扩展实例与参数。未注册的 ID 会在绑定阶段被阻止，包括 `Require = 0` 的声明。
2. [SiteSelector](../src/Astra.Mixin.Weaver/SiteSelector.cs) 根据原始 IL 计算切片。[SitePlanner](../src/Astra.Mixin.Weaver/SitePlanner.cs) 为调用、成员、常量、局部变量及数组等提供基础匹配条件。`At.Custom` 的初始候选仅含调用、创建和字段读写。
3. [InstructionWindow.Find](../src/Astra.Mixin.Weaver/InjectionPoints.cs) 先执行基础匹配。声明了扩展时才创建切片和候选的只读视图，调用扩展并在规划期枚举结果。枚举上限为候选数加一。返回更多位置一定包含重复或越界。框架检查偏移合法性，按原 IL 顺序还原候选，再应用数量检查和序号。
4. 签名、前缀、创建类型、局部变量确定赋值与独占冲突检查继续在框架里执行。扩展不接收 Cecil 对象。`At.Custom` 观察器复用 `SiteEmitter`，进入既有的 Before 或 After 阶段，不改变原始指令的跳转目标。入口与返回回调保留原有执行和取消规则。
5. [PointLoader](../src/Astra.Mixin.Cli/PointLoader.cs) 按显式路径与类型名加载受信任的 CLI 扩展。每个提供程序集路径占用一个可卸载上下文，依赖优先使用提供程序集的解析器，共享 `Astra.Mixin` 契约。检查含 `--point` 的命令会执行指定扩展。上下文、只读视图与枚举上限均不提供安全隔离，也不保证第三方逻辑终止。

[自动化测试](../tests/Astra.Mixin.Tests/InjectionPointChecks.cs) 覆盖调用、对象创建、字段、捕获、常量、切片、顺序、可选缺席、异常和并发请求。[命令行测试](../eng/Commands/CheckPoints.cs) 验证未注册的失败路径、基线复核和移走扩展后的导出结果。[包测试](../eng/Commands/CheckPackages.cs) 重新编译查找器与规则，再把商品换到第一行，验证匹配结果与位置变化报告。

### 配置解析与调度

[PluginProfiles](../src/Astra.Mixin.Weaver/PluginProfiles.cs) 按严格的 JSON 选项读取配置和清单。只在本次请求内保存绝对路径，报告保留简单名与语义数据。先验证元数据，再选择要打开的入口。使用 [PluginResolution](../src/Astra.Mixin.Weaver/PluginResolution.cs) 按下列步骤计算顺序。

1. 按插件 ID 排列报告，对依赖、先后约束、规则和功能名去除输入顺序的影响。禁用的入口也要有合法元数据。
2. 将独立生效的插件放入队列。每当插件首次生效，唤醒等待它的规则。只有正向条件，队列耗尽时得到从初始条件可达的全部插件。关闭的功能不会触发传递启用。
3. 检查生效插件之间的版本范围。依赖提供方指向使用方，`before` 指向后继，`after` 从前驱连入。重复边只算一次。取入度为零且 ID 序号最小的插件，删除其出边并重复。若图中仍有节点，[OrderCycles](../src/Astra.Mixin.Weaver/OrderCycles.cs) 用非递归的 Kosaraju 算法分离强连通分量。跳过单节点分量，避免误报下游。对每个循环分量从序号最小的 ID 开始按广度查找一条经过该 ID 的最短闭合路径。同长时按 ID 序选择。报告列出路径中每条边的全部来源，包括折叠到同一边的多份声明。
4. 只为生效的入口建立程序集图。规划前对照 DLL 内全部 Mixin ID，再跳过未选中的类。仍按原规则检查整份入口的程序集引用。若静态引用指向未启用的入口，返回 `AM246`。运行时还会拦截该上下文中通过简单名解析这些入口的请求。插件可自行使用其他加载方式，因此只处理受信任的程序集。
5. 同一处理阶段先比较 `Priority` 和 `Order`，再比较插件名次、Mixin ID 与签名。字段初始化先比较 `Priority`，再比较插件名次和 Mixin ID。直接指定 DLL 的请求跳过插件名次。结果不改变 CLR 的按需加载语义。

结构检查成功后，审计先汇集各个 `AM242`、`AM243` 和每个循环分量的一条 `AM244`。多个规则有相同未启用原因时只列一次，保留前五种原因。若存在这些错误，不读取宿主或插件 DLL，不交付局部顺序，不比较基线。每个分量可能还有其他环，修复后请重新审计。可用 [Market 专项](../eng/Commands/CheckConflicts.cs) 的 `--scale` 选项复测 4,096 份清单的错误和恢复。该项独立于真实程序集的规模测试。

[ConflictImpact](../src/Astra.Mixin.Cli/ConflictImpact.cs) 从独占声明的程序集和 Mixin ID 反查生效规则。仅沿 `requires` 的反向边遍历，去重后按序列出消费者。`optional`、`before` 和 `after` 可以影响加载顺序，但不直接表明另一个插件必须存在。该汇总用于排查影响，最终运行条件仍由解析器和程序集检查决定。

[PlanSnapshot](../src/Astra.Mixin.Weaver/PlanSnapshot.cs) 读取保存的配置时会重新推导状态和顺序，检查插件列表、实际 Mixin 绑定、回调与初始化顺序。路径和清单文本排版不会单独触发 `AM248`。清单版本、显示名、依赖、条件或加载顺序变化需要复核。JSON 配置只处理声明，未执行脚本或访问插件仓库。

[专项测试](../tests/Astra.Mixin.Tests/ProfileChecks.cs) 用动态编译的入口验证顺序与执行结果。[集成测试](../eng/Commands/CheckProfiles.cs) 验证 Pulse 的两个配置、重定位、报告和独立导出。[离线安装测试](../eng/Commands/CheckPackages.cs) 通过打包后的 CLI 生成并编译模板，打开和关闭功能，再加入已有 Guard 插件。

### 两种回调的生命周期

[CallbackInfo](../src/Astra.Mixin/CallbackInfo.cs) 对每个处理器分配一个独立的对象。保留该对象不会影响下一次调用的状态。[CallbackRef](../src/Astra.Mixin/CallbackRef.cs) 使用 C# 的 `readonly ref struct` 和引用字段。它按值接收当前栈帧内的取消标志，有返回值时还引用结果槽。复制后仍能在当前处理器中观察对相同结果的修改。

[Emitter](../src/Astra.Mixin.Weaver/Emitter.cs) 只在需要时建立相应的局部变量。每次调用 `CallbackRef` 处理器前显式清空布尔标志。`Head` 先用 `initobj` 初始化返回值，保证直接取消能得到 `default(T)`，包括原方法关闭 `initlocals` 时。`Return` 使用正常出口汇合后的结果槽。通过 `ldloca` 取得当前调用中的地址，再用值类型构造指令传入视图。整个过程无需装箱或对象池。递归和并发调用使用各自的栈帧。此特例只允许在注入回调的末尾使用，宿主的按引用和仅栈签名仍受原限制。

[专项测试](../tests/Astra.Mixin.Tests/CallbackRefChecks.cs) 涵盖混用对象回调、直接变换和包装器，另检查无返回值、可空值、闭合泛型、引用类型、自定义结构体、合并成员与构造回调。[Pulse](../eng/Commands/CheckPulse.cs) 对照四个插件的 16 种组合。`--stress --ref` 使用与原压力测试相同的顺序和计算校验，只替换回调类型。

### 冲突归属与导出前验证

[AuditReport](../src/Astra.Mixin.Weaver/AuditReport.cs) 的 `Findings[].Participants` 标出重复 ID、重定向、接口或方法独占冲突中的参与方，`Resolution` 提供处理建议。`Sites[].Chain` 保留同一处的完整执行顺序。两组数据用途不同。例如 [Parcel 冲突](Audit-v1.0.0-preview.1-Conflict.html) 的五个声明中只有两个重定向互斥。若接口已经由宿主或基类实现，`Role = Host` 标出实际提供类型。

[CLI](../src/Astra.Mixin.Cli/Program.cs) 的 `weave --verify-il` 在输出目录移动前启动用户指定的可信本地工具。以运行时目录和临时目录里的 DLL 解析引用，检查临时目录内全部 DLL。通过进程参数列表传路径，工具失败时停止导出。集成检查同时覆盖多程序集、含空格和中文的路径、工具缺失、非法基线和实际的 `localloc` 验证失败。

[公开 API 清单](PublicAPI.md) 由 [PublicApi](../tests/Astra.Mixin.Tests/PublicApi.cs) 从编译后的三个程序集读取。回归测试按行比较已评审版本，报告首处差异。运行 `--public-api` 可输出当前签名。更新清单时应同步核对成员语义、默认行为、命令行和计划格式，这些内容无法全部通过签名识别。[ReadinessChecks](../tests/Astra.Mixin.Tests/ReadinessChecks.cs) 还会实际构造全部具体的方法补丁特性，验证 `Require`、`Allow`、`Expect`、`Ordinal`、取消及赋值后的观察时机等默认行为。

### 对象创建、数组读写与整方法包装

[SiteSelector](../src/Astra.Mixin.Weaver/SiteSelector.cs) 将 `Constructors.Instance` 作为被调用成员时只选择 `newobj`。输入为构造器的显式参数，结果为构造器的声明类型。创建操作没有接收者。实参调整、包装、重定向和结果变换使用普通调用的调度顺序。构造链中 `call .ctor` 的处理仍归 [LifecyclePlan](../src/Astra.Mixin.Weaver/LifecyclePlan.cs) 负责。

[ArraySources](../src/Astra.Mixin.Weaver/ArraySources.cs) 先用操作码排除不可能的候选，再从原始操作数栈向前追踪数组引用。读操作的下标下方是数组，写操作还需越过待写值。每一步记录指令和栈深，沿控制流前驱回溯，处理 `dup`、分支汇合和调用的实际栈效应。字段、参数、局部槽、显式转换、数组分配和返回数组的调用都能提供类型证据。`ldnull` 可与确定的数组类型汇合，单独出现时证据不足。汇合类型有歧义或无法识别来源时，`locals` 给出诊断，选中相关操作的插件在规划时收到 `AM223`。

[SiteEmitter](../src/Astra.Mixin.Weaver/SiteEmitter.cs) 保留原操作数的求值次数。需要数组和下标时，先将它们暂存，下标保留本机宽度。未重定向的读操作由原指令完成检查。写操作和重定向读取通过 `ldlen` 和无符号比较先排除空引用及越界，再将合法下标传给处理器。没有重定向时，最终的 `stelem` 负责写入及引用数组的协变检查。处理器自身的外部副作用不会随异常回滚。

[OperationEmitter](../src/Astra.Mixin.Weaver/OperationEmitter.cs) 最后安装 `WrapMethod`。它保留目标方法定义和虚分派入口，通过 [BodyCopy](../src/Astra.Mixin.Weaver/BodyCopy.cs) 将已织入内部操作的主体复制为同一类型上的私有方法，重映射形参、局部变量、跳转、`switch`、异常过滤器与处理区间。链尾调用私有主体，递归调用仍指向原入口。栈跟踪和反射枚举非公开成员时可能看到生成的辅助方法。包装链复用下文的强类型委托实现。

[联合测试](../tests/Astra.Mixin.Tests/DeepChecks.cs) 包含 100 层整方法包装、嵌套操作、异常和签名检查。[Climb 集成检查](../eng/Commands/CheckClimb.cs) 使用两个独立插件 DLL，核对四种组合、参数传递、短路、清单与独立导出。见 [正常组合](Audit-v1.0.0-preview.1-Climb.html) 和 [移除插件后的差异](Audit-v1.0.0-preview.1-ClimbChange.html)。

### 捕获局部变量与修改实参

1. [LocalInspection](../src/Astra.Mixin.Weaver/LocalInspection.cs) 和 [LocalCapture](../src/Astra.Mixin.Weaver/LocalCapture.cs) 共用原始槽位识别与控制流分析。先验证处理器的参数次序、按值捕获和编号，再对每个命中方法核对实际槽位、类型和每个选中位置。只有声明有效且允许缺席的空选择才会跳过目标相关的捕获检查。
2. 控制流分析以方法入口、异常处理器入口和过滤器入口为起点，沿普通后继、跳转和 `switch` 分支遍历。先计算可达集。每个需要读取的槽位再遍历一次，遇到写入该槽的 `stloc` 即停止沿该路径前进。只有能到达、且无法绕开存储到达的位置才可读取。分析结果按原方法、槽位缓存，循环和多插件共用结果。
3. 该检查只证明存在显式写入。`InitLocals`、`ldloca` 后的间接写入和 `out` 参数都不算作证据。`leave` 直接检查目标，不借用 `finally` 的存储作为证明。异常处理器内不会继承进入 `try` 前的赋值事实，因此部分实际安全的捕获也会被保守拒绝。工具不推断源码作用域或值的业务含义。
4. [SiteEmitter](../src/Astra.Mixin.Weaver/SiteEmitter.cs) 在原位置倒序暂存调用实参，保留原接收者和下层表达式。`ModifyArg` 和 `ModifyArgs` 使用同一组临时槽。后者按声明顺序 `ldloca`，随后为每个捕获项 `ldloc`，调用公开静态处理器。没有 `object[]`、装箱或运行时反射分派。正常完成后重新装载最终值，进入包装链或调用。`Return` 在共同尾部读取原槽位，独立于入口的形参快照。
5. 计划中的 `CapturedLocals` 和 `ModifiedArguments` 记录有序类型。每个目标的 `CaptureStores` 去重记录所有捕获槽的写入及其前面最多三条指令。位置固定、公式变化也能生成可读的 `AM165` 复核报告。若只有指令窗口以外的方法体变化，捕获方法仍提示核对赋值路径。该窗口帮助定位，并不完整还原表达式。

[联合测试](../tests/Astra.Mixin.Tests/CaptureChecks.cs) 验证循环、分支、异常、成员合并、九步调度和批量修改的并发行为。[PrintLab 集成检查](../eng/Commands/CheckCapture.cs) 用同一插件复现 [可运行、需复核及阻断三种结果](Release-v0.8.0.md)。

### 注入组和多目标选择

1. [Planner](../src/Astra.Mixin.Weaver/Planner.cs) 先读取唯一的补丁声明，再依次展开主目标与 `AlsoTarget`。每个候选单独匹配所属类型上直接声明的方法，参数类型按顺序、完整类型和程序集身份核对，保留平台类型转发支持。重复选择器或多条声明指向同一方法时阻止整批处理。
2. [SelectionPlan](../src/Astra.Mixin.Weaver/SelectionPlan.cs) 按目标检查 `Require` 和 `Allow`。原始候选先计数，再按 `Ordinal` 从中选择。硬性条件不通过时立即报错。`Expect` 的提示在审计输出阶段根据成功规划的候选数生成，因此不会跳过其他检查或阻止基线对比。
3. `Require = 0` 允许候选缺席。静态检查仍会验证可独立判断的声明和参数类型。没有匹配方法时，方法体、完整参数及返回类型等依赖实际目标的信息留待候选可用时校验。若方法存在，重载歧义、签名错误、未命中的切片边界、不支持的槽位和超出已有候选的序号仍会阻止操作。
4. 每个有效选择器生成一条 `SelectionReport`，包括缺席的方法和空的指令选择。只有实际选中位置的声明才进入 `Hooks`。`GroupReport` 按插件、Mixin ID、目标程序集、目标类型和区分大小写的组名统计成功绑定数。跳过的处理器不进入指令冲突检查，也不参与生成回调。只有回调的合并模板全部跳过时不改变宿主布局。若部分处理器被跳过，其他合并成员不得直接引用它们。
5. [PlanSnapshot](../src/Astra.Mixin.Weaver/PlanSnapshot.cs) 交叉检查选择记录、组计数、实际回调和原始指令指纹。一个处理器可以绑定多个方法，回调身份包含目标程序集与完整方法签名。基线对照按选择器分别记录命中、跳过、约束或组成员变化。即便组仍满足同一上下限，切换实际目标也要求复核。

[集成测试](../eng/Commands/CheckSelections.cs) 让同一插件二进制处理四个签名组合，覆盖 `Ready`、`Blocked` 和 `Review`。见 [API 规则](API.md#注入组与多目标) 以及 [计价示例](Release-v0.7.0.md)。

### 成员合并的实现

1. [MemberPlan](../src/Astra.Mixin.Weaver/MemberPlan.cs) 先核对模板结构与每个声明的角色。[ShadowResolver](../src/Astra.Mixin.Weaver/ShadowResolver.cs) 按主名、别名的顺序查询原始声明，对每个名字先查最近的兼容签名，再判断能否从宿主访问。`Unique` 和处理器的预留名称以完整 Mixin ID、零分隔符、Cecil 成员完整签名的 UTF-8 编码计算 SHA-256，截取前 96 位十六进制值，再附上原名。写入前检查原始名称和本次所有预约名称。重排文件或目录不改变结果。
2. [MemberReferences](../src/Astra.Mixin.Weaver/MemberReferences.cs) 检查方法签名、局部变量、异常类型及指令引用。宿主只获得明确声明的成员。外部辅助代码应公开，插件自己的私有访问权限不会随方法一起转移。对只读 `Shadow` 字段只接受直接加载。静态可达的普通处理器若直接调用未合并的模板成员，也会被拒绝。
3. 剔除未生效的可选处理器后，[UniqueNames](../src/Astra.Mixin.Weaver/UniqueNames.cs) 按宿主和原名汇总所有 `Rename`、`Error` 申请，统一检查宿主成员、本批预留名和其他申请。空闲时将预留名映射回原名，有冲突时保留各自的隔离名称或报 `AM273`。`Isolate` 不参与原名竞争。
4. 所有目标、位置、冲突及可写性检查通过后，[MemberEmitter](../src/Astra.Mixin.Weaver/MemberEmitter.cs) 先创建私有字段和方法签名，再复制指令。通过源定义到目标定义的映射重绑定字段与方法。来自其他程序集的基类成员通过宿主模块导入引用，保留原始调用指令，基类 DLL 无需写入。先建指令对象，再重建参数、局部变量、分支、`switch` 和异常边界。复制后的实例方法由真实宿主对象作为 `this` 调用。带初始值的字段按下文的构造链规则写入。
5. 普通处理器和合并处理器共用同一套排序规则。只有调用目标发生变化。`HookReport` 保留插件中的处理器名，`MemberReport` 记录从声明到目标的对应关系。生成的私有成员不加入本次选择范围。

成员合并会改变类型的私有布局。发布前应检查依赖私有反射、二进制序列化和自定义存档逻辑的代码。独立示例见 [Ledger](../samples/Ledger/App/Program.cs)。[集成测试](../eng/Commands/CheckMembers.cs) 对照整份计划、运行两种插件组合以及单独加载、验证导出并模拟只改变私有方法体的升级。

[Library 集成检查](../eng/Commands/CheckLibrary.cs) 交换两个独立插件的加载顺序，逐字比较两份计划，检查接口索引器以及两个私有计数器。随后只替换基类程序集，核对 [两处绑定变动](Audit-v1.0.0-preview.1-LibraryAlias.html) 和 `AM176`。当插件目录仍携带旧版同名依赖时，`AM152` 会先报告输入冲突。详见 [成员解析回归测试](../tests/Astra.Mixin.Tests/MemberResolutionChecks.cs)。

### 字段初始化的安全边界

[Initializers](../src/Astra.Mixin.Weaver/Initializers.cs) 识别 C# 编译器在 `object..ctor` 调用前生成的实例字段赋值及带 `BeforeFieldInit` 的模板静态初始化代码。只接受无参模板构造器。忽略 `nop`，剥离模板基类调用和末尾返回指令，拒绝自定义构造逻辑。每个字段单独检查前向分支、路径汇合、普通临时变量和操作数栈。分支不能跨出当前赋值，不能带异常区。实例赋值时单独保留 `ldarg.0` 留下的接收者，跟踪其上方的表达式栈深。表达式不能消耗或复制未完成构造的 `this`。每次写入必须只剩一个值，目标须为同一模板中静态性匹配且尚未写过的 `Unique` 字段。支持范围以编译后的 IL 为准。

[LifecyclePlan](../src/Astra.Mixin.Weaver/LifecyclePlan.cs) 按宿主类型检查构造链。只识别直接指向同类或直接基类构造器的 `call`，另建对象的 `newobj` 不计入链路。每个实例构造器须有一条可识别的边。对同类委托继续检查目标及环路。每个直接调用基类的构造器都获得一份独立的字段写入指令，插在原首指令之前，原分支目标与异常边界不移动到新增代码上。`readonly` 字段保留 `initonly`，写入位于 CLR 允许的实际构造方法内。此检查面向常规 C# 托管程序集，不能代替完整的 IL 验证。

静态初始化和静态回调为同一个宿主类型共享一份 `.cctor`。缺失时先在计划内建立只有 `ret` 的定义，整批校验通过后再加入类型。仅当涉及静态初始化代码或静态构造回调时才清除 `BeforeFieldInit`。实例和静态回调都复用普通返回回调的参数快照、正常出口和异常边界处理。原始构造器与初始化模板的指纹在改写前采集。

[Notebook 集成测试](../eng/Commands/CheckLifecycle.cs) 保持两个构造签名不变，把委托给其他重载的构造器改为直接调用基类。`audit` 报告 `AM193`，带基线的 `run` 和 `weave` 返回 3。无基线时可验证新链路的实际行为。字段写入顺序和构造回调约束见 [API 手册](API.md#字段初始化与构造回调)。

### 接口与独占替换

[InterfacePlan](../src/Astra.Mixin.Weaver/InterfacePlan.cs) 读取 C# 类声明的接口，以及由特性单独指定的接口。后者按前缀拼接 CLR 方法名，查找签名相同的非虚实例方法，索引器按访问器处理。沿继承关系收集父接口，要求同一父接口的实现方式与前缀一致。常规 C# 接口的显式实现优先按编译器生成的 `MethodImpl` 映射绑定，隐式实现按方法名和完整签名查找。多个接口可以共用同一个方法。所有接口方法和访问器最终写成私有、虚、最终方法，并通过 `MethodImpl` 绑定到接口声明。与宿主已有的同名公开方法互不干扰。没有方法的标记接口也会写入类型定义。

[Ownership](../src/Astra.Mixin.Weaver/Ownership.cs) 在修改程序集之前统一检查声明。目标及其基类已经提供某接口，或者多个模板为同一个目标类型链添加同一接口，均视作冲突。接口身份包括程序集。替换冲突按原始 `MethodDefinition` 分组，因此不同重载可以分别处理。完整替换独占目标方法，即使普通处理器只选择该方法内部的一条指令，也会触发冲突。

`Overwrite` 复用原始方法声明并创建新方法体，再复制完整的局部变量、分支、异常边界和对应的成员引用。直接递归调用按新实现处理。原始实现不会保留在隐藏副本里。直接通过别名再次调用当前替换方法会被拒绝。更复杂的递归关系仍需插件作者核对。

执行计划从所有处理器、接口和替换声明收集要写入的程序集。完全没有普通回调时仍检查目标可写性、静态引用、输入身份和重复织入标记。`plan`、`audit` 与导出的 `astra-plan.json` 可用于检查最终接口和成员名。只有 `plan --json` 和导出的计划可作为基线。

### 包装链的生成

`OperationEmitter` 为每个需要包装的原始调用点生成一个私有嵌套类型。它将原操作或唯一的重定向放在链尾，再按顺序从内向外生成静态方法。类型初始化器一次性构造只读委托，每个委托指向下一层静态方法。整个链的初始化由 CLR 协调，运行中的参数和接收者只通过调用栈传递。普通调用没有反射分派、`object[]` 或参数装箱步骤。

同一位置的包装和变换共享一份原始指令快照。入口保留原指令对象，生成方法不参与本次匹配。局部变量索引也只从原始方法读取，避免把新增加的临时槽位认作用户变量。`plan` 按处理阶段和优先级列出声明，同一方法中不同位置的实际执行顺序由控制流决定。定位时同时查看原始 `Offsets` 与 `Members` 或 `LocalIndex`。

### 泛型绑定和方法入口

1. [GenericTypes](../src/Astra.Mixin.Weaver/GenericTypes.cs) 分开处理声明类参数 `!0` 和方法参数 `!!0`，在替换后做重载匹配。检查约束只读托管元数据。对 `Box<int>.Read`，求值栈上的结果为 `int`，实际写出的成员引用仍携带形式返回类型 `!0`。误用替换后的签名可能导致运行时找不到方法。
2. [GenericProjection](../src/Astra.Mixin.Weaver/GenericProjection.cs) 在一个计划内，按原始方法和两组实参复用一份具体方法体。[BodyCopy](../src/Astra.Mixin.Weaver/BodyCopy.cs) 重建局部变量、跳转和异常边界，保留源指令偏移。所有同一组合的处理器共用排序、冲突检查及指纹。未实际命中的可选规则不发布辅助方法。
3. 通过整批检查后，原入口依次比较类和方法的运行时类型，命中时调用私有辅助方法。所有比较失败后执行原始首指令。原来跳回首指令的分支保持原指向。原始方法内部的递归调用会重新检查实参。闭合引用类的辅助方法显式接收对象，避免把 `Box<!0>` 当作 `Box<int>` 写入 IL。
4. 每个组合增加一份方法体，入口检查数量随组合数增长。匹配路径上，泛型参数与具体值类型之间的转换可能引入装箱。回调基准只测量原工作负载，不能据此推断泛型路径的分配或时延。
5. [专项测试](../tests/Astra.Mixin.Tests/GenericChecks.cs) 同时覆盖多组实参、多线程调用、重入、约束、快照和失败场景。[集成检查](../eng/Commands/CheckGeneric.cs) 验证命令行输出、HTML 转义、宿主升级、失败无残留及独立导出。RC3 可直接对照格式 17 的基线。

### 编译期与织入期怎样核对

[MemberLookup](../src/Astra.Mixin.Analyzers/MemberLookup.cs) 供 Roslyn 分析器和桥接生成器共用。使用编译器已有的元数据引用获取成员，保留类型所属程序集和嵌套泛型实参的身份。读取普通实现 DLL 时可以导入私有成员，遇到只包含公开契约的引用程序集时，把无法证明的缺失留给实际织入器。

[BindingChecks](../src/Astra.Mixin.Analyzers/BindingChecks.cs) 检查声明、约束和调用签名。[RepairHints](../src/Astra.Mixin.Analyzers/RepairHints.cs) 为可以确定修改内容的诊断提供全限定类型或参数表达式。[MixinCodeFixProvider](../src/Astra.Mixin.CodeFixes/MixinCodeFixProvider.cs) 基于语法节点编辑，保留原参数名和周边注释。缺失回调与错误回调使用同一批处理标识。构建时引用 .NET SDK 附带的 `DotnetTools/dotnet-format` 工作区程序集，契约包不复制编辑器依赖。代码修复组件通过私有编译引用固定 `System.Composition.AttributedModel 11.0.0`。打包后的消费者项目使用编辑器自带的实现。Linux CI 分别用两个 SDK 的 `dotnet format` 检查同一批交付包，覆盖重载选择和回调修复。运行编译器检查无需执行插件。

[CompilerChecks](../tests/Astra.Mixin.Tests/CompilerChecks.cs) 把同一个声明交给分析器及织入器，比对实际错误，同时覆盖可选目标、私有成员和不完整元数据。[EditorChecks](../tests/Astra.Mixin.Tests/EditorChecks.cs) 在 Roslyn 工作区里应用代码操作并再次编译、织入。`--diagnostics` 单独运行这两组测试。命令行 `explain` 用于反查有关联的诊断。`ASA` 和 `ASG` 对应编译阶段，`AM` 还涉及实际 IL 和配置阶段，两边可能是多对多关系。

## 错误定位

用 `explain ASA004` 查看编译期修复建议。`explain AM120` 保留编译期关联查询，`explain AM120 --weaver` 直接查询 AM 条目。没有关联时，`explain AM134` 也能直接给出处理建议。`explain --weaver --json` 导出整张 AM 表。[入门检查](../eng/Commands/CheckOnboarding.cs) 对照实际代码、CLI 和下表的编号，验证无效参数不会误写文件。加上 `--prerelease` 还会构建真实的临时预发布包并执行生成的示例。

| 编号 | 优先检查 |
|---|---|
| ASA001–ASA004 | `Inject` 方法的公开静态形状、回调返回类型、目标重载、接收者和参数 |
| ASA005 | 检查成员、跳转、常量、切片和数量限制。StringArg 只用于方法调用，StringArgIndex 从 0 开始且必须指向 string 形参 |
| ASA006 | 观察器可接收宿主实例、全部或零个外层形参和局部捕获。仅可取消的 Invoke 以回调上下文结尾 |
| ASA007 | 检查包装器是否公开、静态、同步，最后一项 `Func` 或 `Action` 是否精确匹配之前的参数和返回类型 |
| ASA008 | 结果和局部变量变换须为同步的 `T Handler(T)`。表达式模式可以在当前值后追加全部外层实参，比较结果使用 `bool` |
| ASA009 | 检查成员所属类型、角色冲突、初始化表达式和辅助方法形状 |
| ASA010 | 实例处理器需要实例目标，支持 `Head`、`Return`、`ModifyReturnValue`。去掉 `CaptureInstance` |
| ASA011 | `MixinInterface` 需要公开的普通或闭合泛型接口。检查继承、实参、实例方法及访问器 |
| ASA012 | `Overwrite` 使用普通同步方法，避免泛型、虚实现、按引用签名和重复角色 |
| ASA013 | 构造器只接受不可取消的 `Inject(..., At.Return)`，静态回调只接收 `CallbackInfo` 或 `CallbackRef` |
| ASA014 | 合并模板不支持参数化构造器、显式静态构造器及自定义构造逻辑 |
| ASA015 | 检查候选数下限、上限和预期值，允许 `Require = 0` |
| ASA016 | 检查组名、上下限、补丁声明及同一 Mixin 内的同名组约束 |
| ASA017 | 检查主目标与附加目标的方法名、参数类型和重复选择 |
| ASA018 | 检查 `LocalCapture` 所在补丁、参数位置、按值类型和槽位编号 |
| ASA019 | `ModifyArgs` 需要公开静态同步 `void` 方法、可选接收者和与调用参数一一对应的 `ref` 声明 |
| ASA020 | `WrapMethod` 的静态同步签名、实例、目标输入与末尾委托应一致 |
| ASA021 | `ModifyArray` 需指定向量类型、读写方向及匹配的元素签名。下标类型为 `int` |
| ASA022 | 创建点需使用具体、非泛型的普通引用类，不可捕获尚不存在的接收者 |
| ASA023 | 自定义注入点 ID 或适用位置有误。`At.Custom` 不可再带成员选择器，`PointArgument` 必须搭配 `Point` |
| ASA024 | 检查 `Shadow` 的名称、别名、方法前缀，以及是否同时指定了两种基类查找方式 |
| ASA025 | `UniqueConflict` 只能选择 `Isolate`、`Rename` 或 `Error` |
| ASA026 | 核对指定的公开接口、非空前缀及所有带前缀的方法，检查继承的签名和索引器 |
| ASA027 | `ModifyConstant` 必须有一个非空字面量，处理器参数和返回值都要与常量类型一致 |
| ASA028 | 检查 `Redirect` 的字段或数组方向、接收者、值类型和返回类型。数组下标为 `int` |
| ASA029 | 切片 ID 或引用无效。检查重复、缺少边界、拼写、默认切片和未使用的声明 |
| ASA030 | 检查 Mixin 的类型列表，或 OptionalMixin 的程序集简单名与完整类名。每个类只声明一种目标特性 |
| ASA031 | 回调 ID、位置或取消选项有误。赋值取消需要允许取消的有值返回回调 |
| ASA032 | 宿主端必须为 `MixinSide.Any`、`Client` 或 `Server` |
| ASA033 | 检查泛型类型实参、目标方法的泛型参数个数，以及 `CallGenericArguments` 的使用位置 |
| ASA034 | 找不到必需目标。核对方法名、参数类型和声明类。仅在允许缺失时使用 `Require = 0` |
| ASA035 | 类型实参违反泛型约束。检查诊断中的参数名、实际类型和约束 |
| ASA036 | 闭合目标不允许此次结构变更、包装、构造器操作或跨层影子绑定 |
| ASA037 | `ModifyArg` 形状或调用签名不匹配。多个同类型参数需要显式指定从 0 开始的索引 |
| ASA038 | 调用型 `Redirect` 应精确匹配返回类型和每个实参。实例方法还要在首位添加接收者 |
| ASA039 | 检查目标是否具有可织入的同步方法体、按值签名和受支持的返回类型 |
| ASA040 | 检查直接声明的 `Shadow` 或 `Overwrite` 成员、别名、类型和静态性 |
| ASA041 | `WrapWithCondition` 返回 `bool`，参数包括实例接收者和完整输入。只能选 `void` 调用或字段写入 |
| ASA042 | `ModifyReceiver` 的首参和返回值必须是同一接收者类型。可追加完整输入 |
| ASA043 | `Share` 要求不重复的标识和连续的 `ref` 参数，放在局部捕获之后、回调之前 |
| ASA044 | 检查 `Surrogate` 是否与唯一主处理器同名。主签名不匹配时恰好一个备用签名可用 |
| ASA045 | 把一个合法的 `Expression` 与单参数 `ModifyExpressionValue` 或 `WrapOperation` 配对。不要叠加成员选择器或调用筛选器 |
| ASA046 | 检查 `Unique` 属性或事件的访问器，去掉独立索引器、`required`、`init`、可重写实现或按引用结果 |
| ASA047 | 使用普通同步、非虚的 `Unique` 泛型辅助方法。检查按引用签名、`ref struct` 和 `unmanaged` 约束 |
| ASA048 | `AutoMerge` 中只使用单层、私有、非泛型的普通辅助类 |
| ASA049 | `VirtualOverride` 的签名须匹配继承自基类、具备实现且未密封的虚方法 |
| ASA050 | 将 `Intrinsic` 标在 `MixinInterface` 的直接或前缀接口实现方法上 |
| ASG001–ASG003 | 源成员组合范围、重复成员名或访问器声明 |
| ASG004 | 名称表格式、环境、重复名称或输出冲突。检查 `*.astra-map.json` |
| ASG005 | 开发程序集中的类、字段、重载或签名无法解析。核对引用版本及全部重载 |
| ASG006 | 检查字段类型、读写模式、静态性与只读限制 |
| ASG007 | 检查 `Invoker` 的声明类、方法名、静态模式、形参和返回值。构造器工厂用 `Constructors.Instance`，结果类型为精确的非抽象类 |
| ASG008 | 名称无法唯一推导。检查 Get、Is、Set、Call、Invoke 后缀，或显式填写实际成员名 |
| ASB001 | Mod 工程的目标框架与契约包不兼容。使用 .NET 11 SDK 和 `net11.0`。游戏原始 DLL 另做运行验证 |
| AM101–AM106 | 输入是否为普通托管 IL、重复程序集、签名、重复织入或缺失元数据依赖 |
| AM110–AM115 | Mixin 类、ID、目标类型和插件入口。`--mods` 目录中是否混入了依赖 DLL |
| AM116 | 处理器要能从托管 IL 正常调用。检查 `__arglist` 和 `UnmanagedCallersOnly` |
| AM120 | 目标方法须唯一。查看列出的候选并指定 `ParameterTypes` |
| AM121–AM128 | 目标方法体、返回点、实例参数、回调签名及参数传递模式 |
| AM130–AM133 | 指令变换的处理器签名、索引、匹配次数和支持范围 |
| AM134 | 同一位置有多个独占重定向。核对参与者和 IL 偏移，每个位置只保留一个 `Redirect`。调用可配合 `WrapOperation`，字段读取用 `ModifyExpressionValue`，数组读写用 `ModifyArray` |
| AM135 | 检查调用、字段、创建与数组选择器是否混用，确认声明类型、成员名与偏移方向 |
| AM136 | 内部观察器返回 `void`，参数按值传递。取消要求所有选择器为 Invoke，最后一个参数匹配外层方法。不得从 finally、fault 或异常过滤器提前返回 |
| AM137 | 切片边界丢失、歧义、顺序错误或区间为空，或对不支持的处理器使用切片 |
| AM138 | 检查目标操作的接收者、委托输入、返回类型。直接基类虚调用及无法安全移动的受保护调用不能包装 |
| AM139 | 检查表达式是否产生值、局部槽位是否存在且类型受支持，以及处理器签名是否匹配 |
| AM140 | 旧插件引用的宿主方法、属性访问器或字段已缺失，或签名、静态性变化。核对报错中的调用方和成员 |
| AM141 | 宿主成员或类型对插件不可见。检查可见性、程序集名和友元声明 |
| AM150 | 找不到托管依赖，或指定的 `--lib` 目录不存在。核对请求方、程序集名和搜索目录 |
| AM151 | 实际版本低于引用版本，或者区域性、公钥标记不匹配 |
| AM152 | 同名 DLL 内容冲突，或宿主依赖了显式插件入口。统一构建版本，移除多余的候选副本 |
| AM153 | 文件名与内部程序集名称不同。检查复制和重命名步骤 |
| AM160 | 基线 JSON、格式版本、必需字段或顺序无效。保留原文件，从当时的原始输入重新执行 `plan --json`。 |
| AM161 | 基线来自另一个宿主，核对程序集简单名 |
| AM162 | Mod 新增、删除或文件指纹变化，检查实际部署版本 |
| AM163 | 处理器新增、移除、目标或调度选项改变，核对 ID、签名、优先级和选择器 |
| AM164 | 选中的 IL 偏移或切片边界移动，重新确认候选数量和序号 |
| AM165 | 局部槽位布局或读写上下文变化，核对实际赋值来源与使用位置 |
| AM166 | 目标指令或相邻指令变化，比较 `Before` 和 `After` |
| AM167 | 方法体或异常处理区域变化，检查局部指令窗口之外的逻辑 |
| AM169 | 宿主或依赖文件变化。已知文件的哈希变化单独提示，依赖集合增减需要复核 |
| AM170 | 模板结构或声明不符合成员合并要求，检查自定义构造器、占位方法、重复或遗漏的角色以及宿主布局 |
| AM171 | `Shadow` 名称、类型、参数、返回值或静态性不匹配。默认只查直接声明，显式查找时核对声明类型与别名顺序 |
| AM172 | 只读字段发生写入或取地址，检查对应的 IL 偏移 |
| AM173 | 存在模板类型、不可访问的外部成员、模板外直接调用或不支持的指令 |
| AM174 | 生成的成员名已占用，检查插件 ID 和原始程序集 |
| AM175 | 实例处理器缺少宿主实例，或重复要求显式接收者 |
| AM176 | 成员绑定、名称策略、只读标记、`Shadow` 或 `Overwrite` 目标的原始实现变化 |
| AM180 | 接口类型或成员形状不支持，检查接口列表、属性、泛型及目标类型 |
| AM181 | 检查接口的实际签名和访问器实现。接口库升级后可能增加了必需成员 |
| AM182 | 原宿主、基类或多个插件重复实现同一接口，检查报告中的参与者 |
| AM183 | `Overwrite` 找不到精确目标，核对返回值、参数、静态性、重载和方法体 |
| AM184 | 替换与其他替换或注入争用同一个方法。保留一项独占操作或改用可组合回调 |
| AM185 | 接口新增、移除或分派关系变化。检查目标、契约和提供方 |
| AM186 | 替换方法直接通过别名回调自身。需保留原行为时改用可组合的注入方式 |
| AM187 | 不同 Mod 可能在同一条返回指令改值。核对执行顺序及取消行为。普通模式提示，`--strict-returns` 阻止运行和导出 |
| AM188 | 不同 Mod 修改同一表达式。核对原始指令、表达式、包装层次和处理器顺序。`--strict-expressions` 单独控制是否阻止 |
| AM190 | 构造器不可取消，不允许 `Head`、指令级补丁或直接结果变换 |
| AM191 | 初始化表达式不能安全迁移。检查诊断中列出的 IL 位置和字段。复杂逻辑可放入静态 `Unique` 工厂 |
| AM192 | 无法识别直接基类调用、委托目标或静态构造器，或委托链存在环路 |
| AM193 | 复核构造器签名、委托关系、原始方法体、类型初始化标志和字段初始化变化 |
| AM194 | 命中数量或序号设置无效，检查 `Require`、`Allow`、`Expect` 和 `Ordinal` |
| AM195 | 组名为空、范围无效或同组成员的上下限不一致 |
| AM196 | 成功绑定数量不在组允许范围内。检查哪些方法缺席、哪些处理器同时命中 |
| AM197 | 实际候选数量与 `Expect` 不同。仅提示，硬性范围已通过 |
| AM198 | 基线复核发现目标切换、约束或组计数发生变化，核对新旧绑定 |
| AM199 | 目标名称为空、参数类型列表有空值，或多个选择器指向同一方法 |
| AM201 | 目标是无 Main 的类库。请用 Runtime 的 `Host` API |
| AM210 | 局部捕获的位置或参数形状有误。连续指定不同槽位，默认按值传递。只在 Inject 上配合 `Writable = true` 使用 `ref` |
| AM211 | 当前宿主没有指定的原始槽位。用 `locals` 核对优化后布局 |
| AM212 | 实际槽位类型不匹配、固定或不适合按值捕获 |
| AM213 | 选中的指令不可达，或无法证明每条路径都先执行显式存储。检查诊断中的槽位和原始偏移 |
| AM214 | `ModifyArgs` 的返回类型、接收者、实参数量、类型或 `ref` 方式与原调用不符 |
| AM215 | 条件处理器必须返回 `bool`，匹配 `void` 调用或可变字段写入。检查接收者、访问限制和全部参数 |
| AM216 | 接收者替换只支持可访问的实例 `callvirt` 或字段操作。保持静态类型一致，不要选择直接基类调用或静态成员 |
| AM217 | `Share` 的标识、命名空间、参数位置或 `ref` 声明有误。不能同时标记为 `LocalCapture` |
| AM218 | 同一次调用中有处理器把同一 `Share` 槽声明为不同类型。统一类型，或更换 ID、命名空间 |
| AM219 | 找不到唯一主处理器或备用重载。检查列出的签名和局部变量类型。同名 `Surrogate` 只跟随普通 Head、Return、Tail 和 ModifyReturnValue |
| AM220 | 核对整方法包装的接收者、输入、委托和返回类型，排除标记为 `Synchronized` 的目标 |
| AM221 | 创建类型不支持、错误捕获接收者或创建签名无效。检查 `Constructors.Instance` 和重载 |
| AM222 | 数组变换应使用 `T[]`，处理器接收元素值，或依次接收数组、下标和元素值 |
| AM223 | 无法证明唯一的数组类型。用 `locals` 核对偏移，限定切片或提供静态类型明确的数组来源 |
| AM230 | ILVerify 返回非零。查阅工具输出中的程序集、方法与 IL 偏移，必要时验证未修改版本。检查包括复制的依赖 DLL |
| AM240 | 配置或清单无法读取，格式、路径或字段无效。核对 `schema` 和区分大小写的字段名 |
| AM241 | 插件 ID 或程序集名重复、依赖重复、排序约束指向自己或格式错误 |
| AM242 | 必需的插件未生效。检查它的功能开关、联动条件与禁用列表 |
| AM243 | 版本格式错误、范围为空或对方版本不在区间内。下界包含，上界排除 |
| AM244 | 已启用插件之间的依赖或排序约束成环。沿诊断中的循环检查各条边 |
| AM245 | 入口缺失、程序集名不符或 Mixin 声明不完整。清单须列出 DLL 中所有 Mixin |
| AM246 | 仍有代码引用未启用的入口程序集。检查引用链或独立拆分联动代码 |
| AM247 | 未知开关、未知禁用项、条件引用未声明的依赖，或 API 同时指定两种入口模式 |
| AM248 | 配置、插件元数据或执行顺序与基线有差异。核对报告后再更新基线 |
| AM250 | 注入点 ID 无效、重复注册、版本为空或选择条件冲突。检查 `Point` 与注册列表 |
| AM251 | 请求没有注册指定的注入点。使用 `--point`、`WeaveRequest.InjectionPoints` 或显式服务注册 |
| AM252 | 扩展抛出异常或未返回序列。检查 `Find` 和迭代器执行过程 |
| AM253 | 返回了重复偏移或候选集合以外的位置。只返回 `Candidates` 中的原始字节偏移 |
| AM254 | 规则 ID、提供类型、模块版本标识、修订号或参数变化。即使输出字节相同也需复核 |
| AM255 | 显式扩展加载失败。检查 DLL、完整类型名、依赖、公开无参构造器和契约版本 |
| AM260 | 内置筛选条件或多注入点组合无效。检查常量类型、`StringArg` 及其参数下标、`JumpKind`、`AtOrdinal`、执行阶段和 `AlsoAt` 的主属性 |
| AM261 | 检查 `InvokeAssign` 的 `AssignmentWindow`、`RequireStore`、转换路径、其他入口、异常区域和切片。用 `locals` 核实原始 IL |
| AM270 | `Shadow` 查找参数、前缀、别名或继承层次无效。检查 `DeclaringType` 是否在宿主的非泛型继承链上 |
| AM271 | 基类或成员对宿主不可见。检查程序集边界和访问修饰符 |
| AM272 | 无效的 `UniqueConflict` 枚举值 |
| AM273 | 严格保留原名失败。查看参与者并修改名称，或选择 `Rename`、`Isolate` |
| AM274 | 接口前缀或实现方式冲突，检查重复的接口、父接口和常规接口声明 |
| AM280 | 局部变量候选为空、歧义或类型序号越界。核对 `locals` 的 `Live`、`LiveAfter` 及切片内的读写 |
| AM281 | 捕获在多个位置选中了不同槽位。缩小切片、指定位置或拆分处理器 |
| AM282 | 字段或数组重定向的声明与实际操作不一致。检查读写方向、字段静态性、索引类型和可写性 |
| AM283 | 按名称选择需要当前游戏 DLL 匹配的 Portable PDB 和唯一可见的作用域。检查 `locals`，缩小切片或显式选槽 |
| AM290 | 外部或内嵌完整映射读取失败。检查文件、格式、重复声明与字段 |
| AM291 | 环境或插件不匹配、重复提供或没有可用表。检查 `--environment`、`--refmap` 和活动插件 |
| AM292 | 部署程序集、类名或类型种类不匹配。核对 `assembly` 与 `target` |
| AM293 | 实际字段或方法的名称、静态性、参数或返回类型与映射不符 |
| AM294 | 无法唯一确定选择器的映射。检查开发端参数列表 |
| AM295 | 插件 IL 中直接引用的成员签名与映射声明不一致 |
| AM296 | 与基线相比映射或环境有变化。复核条目和目标，确认后重新建立基线 |
| AM300 | 切片名称或引用不合法，或同一处理器重复声明相同 ID |
| AM301 | 选择器引用了不存在的切片。引用和声明要在同一个处理器上 |
| AM302 | 有切片未被使用。检查主选择器和每个 `AlsoAt` 的 `Slice`，包括默认切片 |
| AM303 | 切片声明、解析范围或候选偏移发生变化。按 `Before` 和 `After` 复核 |
| AM310 | 检查目标重复、空值、可选目标的程序集名和类型名。每个类只声明一种目标特性 |
| AM311 | 回调 ID 或 `CancelOnSet` 无效。核对返回类型、取消许可及注入位置 |
| AM312 | 同一 Mixin ID 的目标类集合发生变化，对比原计划与新计划 |
| AM313 | 从补丁能静态追踪到的宿主访问器或调用器与实际成员不符，检查字段是否已改成只读 |
| AM320 | 宿主端、环境标记或扩展列表无效。标记需要唯一且符合插件 ID 规则 |
| AM321 | 扩展身份不合法或重复注册，同一对象不能重复登记 |
| AM322 | 服务创建或 `Configure` 失败。核对出错服务和依赖 |
| AM323 | 配置插件创建、初始化、投票或最终复核失败。检查阶段、目标及单行理由 |
| AM324 | 显式扩展加载失败。核对 DLL 路径、公开完整类型名、接口和公开无参构造器 |
| AM325 | 释放扩展失败，检查 `Dispose` 实现 |
| AM326 | 环境标记、宿主端、扩展来源、顺序或版本改变，要求复核 |
| AM327 | 同一候选的判断、理由或投票顺序发生变化，或跳过的候选增减 |
| AM330 | 类或类型实参开放、不可见、不可用或同名类型来源有歧义。请指定宿主可用的闭合类型 |
| AM331 | 泛型实参数组为空或目标方法泛型参数个数不符。普通方法请省略该选项 |
| AM332 | 实参无法满足声明中的类型约束。检查类、值类型、公开无参构造函数、基类与接口要求 |
| AM333 | 闭合绑定不支持此 CLR 形状或成员操作。核对构造器、字段布局、整方法包装及按引用类型 |
| AM334 | 将 `CallGenericArguments` 用于方法调用以外的选择器 |
| AM335 | 闭合绑定有增减或变更，比较前后计划中的原始定义、两组实参与生成方法 |
| AM340 | 表达式语法、声明位置或选择器组合不合法。将单个 `Expression` 和单参数 `ModifyExpressionValue` 或 `WrapOperation` 放在同一处理器上，按提示检查列号 |
| AM341 | 属性、事件或后备字段无法安全绑定。使用普通访问器、可见委托和单一成员角色 |
| AM342 | 泛型辅助方法无法安全迁移。使用非虚同步 `Unique` 方法、按值参数和可见约束 |
| AM343 | 嵌套类无法迁移。检查嵌套深度、字段、基类、接口与同步方法签名 |
| AM344 | 未找到可覆盖的继承虚方法，或同一目标的同一虚方法有多个覆盖者。请检查方法归属与签名 |
| AM345 | `Intrinsic` 的接口槽或宿主方法不匹配。宿主缺少原方法时，回退实现不可调用自身 |

CLI 创建模板、解析配置、提取映射、计划和导出成功返回 0。清单解析和依赖错误返回 2。`audit` 通过返回 0，需要复核返回 3，受阻返回 2。`run` 和 `weave` 带 `--baseline` 时也执行检查，在复核或错误状态下停止。`run` 成功启动后透传宿主入口的退出码。命令或文件错误返回 1。自动化流程可以先执行 `audit --json`，避免将宿主自身的退出码当作检查状态。

### 如何验证已保存的顺序

[HookOrder](../src/Astra.Mixin.Weaver/HookOrder.cs) 同时用于生成计划和校验快照。按程序集、目标、执行阶段、优先级降序、显式 `Order` 升序、配置顺序、Mixin ID 和处理器签名比较。直接指定 DLL 时只对 `Mods` 按程序集名做序数排序，处理器同分时仍按 ID 和签名比较。保存的 `Hooks` 必须与上述规则一致。读入时逐对校验，发现矛盾用 `AM160` 拦下。更新插件后出现的有效顺序变化仍通过正常的基线审计报告。结构校验不能证明文件来源，已批准的基线需要单独妥善保存。

### 对照严格导出前后的 ILVerify 诊断

源码树中的 `dotnet run --project eng -c Release -- compare-il 原始.log 待导出.log --json` 比较两组同名程序集的完整英文验证输出。请保留全部标准输出和错误输出，使用相同版本、引用和参数。脚本保留重复诊断的次数，拒绝缺失汇总、统计不完整及程序集集合变化。待导出日志仍有任何错误时返回 2，诊断全部与原件一致也一样。它不修改 `weave --verify-il` 的行为。用 `dotnet run --project eng -c Release -- test-compare-il` 运行工具测试。详见[Serilog 案例与日志解释](PluginLab-v1.0.0-preview.1.md)。

### 保存计划与定位变化

`plan --out` 与 `refmap --out`、`schema --out` 复用同一文件写入流程。在目标目录写完临时文件，再以不覆盖已有文件的方式移动。命令行检查会让两个进程争用同一路径，验证只有一份完整计划被保留。升级比较在发现 `AM165`、`AM166`、`AM167` 时才按需索引当前方法或指令的处理器，正常路径不构建该索引。查看[入口指令变化的实测报告](Audit-v1.0.0-preview.2-Serilog.html)。

### 预览版契约检查

[报告序列化](../src/Astra.Mixin.Weaver/ReportJson.cs) 的设置由织入器和 CLI 共用。`schema plan`、`schema audit`、`schema resolve` 由当前程序集元数据导出，审计的 `Status` 等固定输出列必须存在。手写配置、清单及两种映射的 Schema 内嵌于工具中。[契约测试](../eng/Commands/CheckContracts.cs) 比较导出内容和已评审的七份 JSON 文件，再验证真实输入和输出。输入 Schema 负责结构，跨文件依赖、范围冲突、重复 JSON 键和准确目标绑定仍由框架检查。

[计划读取](../src/Astra.Mixin.Weaver/SingleEnumNameConverter.cs) 对非标志枚举只允许单个名称，保留单个名称的大小写和首尾空白兼容。旧的标准转换器会把多个名称按位组合，甚至将 `Head, Return` 当作 `Return`。非法值现在由 `AM160` 给出 JSON 路径。这个限制仅用于读取基线，合法计划的序列化和注入调度保持原样。

[交付包检查](../eng/Commands/CheckPublicApi.cs) 先比较三个库包、工具包与 CLI 发布目录中的核心 DLL 及公开签名文档，再用独立的本地 NuGet 源编译只引用 Runtime 的项目。它对最终解析出的三个库执行和源码测试相同的 Roslyn 签名检查。`--bundle` 切换到解压后的发行文件。`check-previous --packages` 另用 SDK ApiCompat 比较历史库，并回放旧插件、计划与输出。

[跨平台流程](../.github/workflows/verify.yml) 先在三个系统独立构建和测试。第二轮统一下载 Linux 生成的 ZIP，在各系统检查文件总表、运行架构、离线工具安装、模板、基线、运行与导出，再合并[平台结果](../eng/Commands/CheckPortable.cs)。详见[验收条件](Compatibility.md#同一份发行包的原生验证)。

### 开发期版本策略

当前写入计划格式 21，可读取格式 17 至 20 的基线。配置与插件清单各使用格式 1。无法验证旧计划时返回 `AM160`，请用对应版本的工具对原始输入重新规划。低版本运行时会拒绝要求新契约的插件。保留与工具同版的原始插件、计划和依赖，回退时一起切换。跨版本实测范围见[兼容性](Compatibility.md)。常规验证无需下载或解压历史发行包。

### 宿主升级时的预检

`audit` 汇总可独立解析的声明错误，以及所有已匹配位置的互斥重定向。依赖图构建失败、宿主引用无效等问题可能提前终止检查。正常的 `plan`、`run` 和 `weave` 仍在首个错误处停止。没有提供基线时，只检查当前组合是否可解析和织入。

`PlanSnapshot` 在写入前按程序集和方法签名生成指纹。哈希输入包括原始指令与位置、成员名和声明程序集、分支目标、局部类型、参数与返回类型、异常处理范围。字符串常量以摘要进入指纹。指令窗口保留选中位置及前后各最多两条指令。重排元数据表中无关行产生的令牌编号变化不影响比对。

用程序集名、Mixin ID 和完整处理器签名关联两版处理器。目标方法按声明程序集和完整签名关联。指令位置变化与上下文变化分别报告。相同槽位若赋值来源变化，会要求复核。工具不会猜测新槽位、改写磁盘上的插件源文件或替换基线。未检测到变化无法保证反射、外部数据和被调函数内部行为不变。详见 [API 手册](API.md#计划与升级检查)。

Weaver 先根据入口的静态引用查找宿主库，再处理插件和它们的辅助库。查找范围包含相邻目录、可解析的 `.deps.json` 和显式 `--lib` 目录。普通托管依赖按程序集简单名匹配，忽略大小写，完全相同的文件只保留一个映像。不同内容的候选副本会阻止规划。显式入口、共享契约和 .NET 基础库有独立的绑定规则。

当同名类型分别来自 `netstandard` 与 `System.Runtime` 等平台程序集时，Astra 使用 Cecil 跟踪类型转发。仅在两边都属于运行时框架、且解析到同一类型和程序集定义时承认等价。不同业务程序集中的同名类型仍然区分。

按插件处理器跟踪可定位的普通方法和类型初始化器，包括单独 DLL 中的辅助方法。宿主库之间直接核对元数据中的方法引用，跨库字段额外读取实际 IL 指令，区分实例与静态访问。报错包含调用方、目标程序集、成员签名，已知的调用位置还会列出 IL 偏移。检查支持可解析的普通基类及常见的私有和程序集内访问限制。友元判断按程序集简单名进行。

成员引用检查不分析分支可达性。可静态定位的方法中，即使某个分支很少走到，它引用的失效成员也可能阻止加载。反射、动态分派、计划外依赖、泛型实例、复杂继承与完整的 CLR 可访问性规则都需要额外验证。宿主版本号或散列发生变化时，旧插件仍须通过实际运行测试才能确认行为正确。

## 本版没有覆盖的范围

- 自有 C# 契约和选择器与 Java Mixin 的使用意图相近。没有逐个复刻 Java 注解、ASM 字节码或兼容 JAR。
- `ModifyConstant` 不变换 `null`、类字面量或隐式零比较。局部变量按槽位或类型选择，暂不支持按源码名称捕获。普通方法需要跳过主体并返回自定义值时，可选择显式可取消的入口回调。
- 数组注入支持静态类型可证明的一维向量元素读写，取地址、多维数组和分配操作除外。创建点仅支持普通非泛型具体类的 `newobj`。整方法包装不支持构造器或标记为 `Synchronized` 的方法。
- 宿主构造器只开放正常返回回调和受限的字段初始化。不处理值类型或接口上的目标、未指定实参的泛型方法、开放泛型声明类型、指针与按引用目标参数、编译器生成的异步或迭代器状态机入口、尾调用及多模块程序集。此版本不重写 PDB、强名称签名或原生映像。
- [本版验证进度](Compatibility.md#同一份发行包的原生验证)分别记录 Linux x64 同包报告与用户反馈的 Windows 开发环境快速检查。Windows x64 完整同包验证仍待补充，macOS arm64 原生验证暂缓。上一版的 [Windows 实机核验](Native-x64-v1.0.0-preview.1.md)覆盖 Release 回归、原生启动器与同包检查。

## 大型宿主与性能回归

插件作者继续使用原来的特性和配置。以下优化局限在框架内部。

- [SelectionPlan](../src/Astra.Mixin.Weaver/SelectionPlan.cs) 在大类上重复查找时按方法名建立索引。当前门槛是同一个类型至少有 128 个方法，并且已顺序扫描 7 次。方法名区分大小写，候选保留元数据顺序。索引只保存当前请求的原始方法定义，随本轮规划释放。相同类型名、不同程序集或宿主版本各自解析。
- [Planner](../src/Astra.Mixin.Weaver/Planner.cs) 仍在每个选择器上检查泛型参数个数、替换后的参数类型、可选策略、是否重名和方法体支持范围。静态构造器继续单独解析。没有切片声明、引用和附加注入点时，[切片解析](../src/Astra.Mixin.Weaver/SliceWindows.cs) 直接返回空集合。即使方法允许缺失，也会检查显式指定的切片。
- [MixinWeaver](../src/Astra.Mixin.Weaver/MixinWeaver.cs) 在一次请求中复用原始宿主哈希和按目标分组的结果。输出流按输入长度预分配，初始容量最多 1 MiB，之后正常增长。插件的所有校验仍在写入 IL 前完成。[MixinRuntime](../src/Astra.Mixin.Runtime/MixinRuntime.cs) 只复用共享契约程序集及其名称。宿主、插件、委托和回调都不存入跨请求缓存。

[规模用例](../tests/Astra.Mixin.Tests/ScaleChecks.cs) 先用独立计算的结果检查真实执行，再验证逆序输入、完整计划和输入文件。生成的 8192 个业务方法包括一个拥有 4096 个方法的大类，以及 64 个各含 64 个方法的普通类。另有重载、泛型和辅助方法。256 个独立 DLL 分别改变调用参数、返回结果、整数报价和指定闭合实例。每次运行都核对 256 个取消位置、全部选中方法和 32 组泛型结果。未选中的普通方法、文本报价、大小写不同的方法以及其他泛型组合保持原样。

[基准程序](../tests/Astra.Mixin.Tests/ScaleBench.cs) 把宿主与插件的生成放在计时区间外。每个新进程先记录一次完整织入，再预热两轮，取七轮中位数。运行时创建、首次调用和预热后 4096 次委托调用分开计时。内存指标来自 `GC.GetAllocatedBytesForCurrentThread`，代表同步路径上的托管分配量，无法推算进程峰值或长期驻留量。比较过程会拒绝计划不稳定、原始宿主不一致、目标指纹或绑定变化以及结果校验和不同的样本。耗时没有跨机器统一阈值。

## 如何复测

```sh
dotnet test Astra.Mixin.slnx -c Release
dotnet run --project tests/Astra.Mixin.Tests -c Release --no-build -- --scale
dotnet run --project tests/Astra.Mixin.Tests -c Release --no-build -- --scale-bench batch
dotnet run --project tests/Astra.Mixin.Tests -c Release --no-build -- --bench
dotnet run --project tests/Astra.Mixin.Tests -c Release --no-build -- --bench --json
dotnet run --project tests/Astra.Mixin.Tests -c Release --no-build -- --stress-returns src/Astra.Mixin.Cli/bin/Release/net11.0/Astra.Mixin.Cli.dll
dotnet run --project tests/Astra.Mixin.Tests -c Release --no-build -- --stress
dotnet run --project tests/Astra.Mixin.Tests -c Release --no-build -- --stress-bench
dotnet run --project tests/Astra.Mixin.Tests -c Release --no-build -- --stress-bench --wrap
dotnet pack Astra.Mixin.slnx -c Release --no-build -o artifacts/packages
dotnet run --project eng -c Release -- check-onboarding --prerelease
dotnet run --project tests/Astra.Mixin.Tests -c Release --no-build -- --stress --ref
dotnet run --project eng -c Release -- check-callbacks
dotnet run --project eng -c Release -- check-callbacks --wrap
dotnet tests/Astra.Mixin.Tests/bin/Release/net11.0/Astra.Mixin.Tests.dll --diagnostics
dotnet run --project eng -c Release -- check-workshop
dotnet run --project eng -c Release -- check-fixes --format
dotnet run --project eng -c Release -- check-generic
dotnet run --project eng -c Release -- check-beacon
dotnet run --project eng -c Release -- check-twin
dotnet run --project eng -c Release -- check-studio
dotnet run --project eng -c Release -- check-station
dotnet run --project eng -c Release -- check-roastery
dotnet run --project eng -c Release -- check-advanced
dotnet run --project eng -c Release -- check-points
dotnet run --project eng -c Release -- check-profiles
dotnet run --project eng -c Release -- check-pulse
dotnet run --project eng -c Release -- check-market
dotnet run --project eng -c Release -- check-bakery
dotnet run --project eng -c Release -- check-parcel
dotnet run --project eng -c Release -- check-members
dotnet run --project eng -c Release -- check-library
dotnet run --project eng -c Release -- check-extensions
dotnet run --project eng -c Release -- check-lifecycle
dotnet run --project eng -c Release -- check-climb
dotnet run --project eng -c Release -- check-capture
dotnet run --project eng -c Release -- check-selections
dotnet run --project eng -c Release -- check-audit
dotnet run --project eng -c Release -- check-packages
```

测试覆盖原始文件完整性、取消、顺序、参数变更、返回值、重载、分支、递归、异常与 finally、程序集隔离、重复织入、生成器、编译期诊断和指令匹配。额外的打包验证在临时 NuGet 缓存中验证 CLI、契约、Weaver 与 Runtime 包，执行正确与错误的插件编译、命令行运行、导出及失败恢复。

`--stress` 用 100 层包装链校验基线对照、并发规划、每个可取消位置、处理器抛错后的恢复、共享实例调用和加载上下文回收。`--stress-bench` 复用 0.2.1 的基础负载，追加 `--wrap` 测试加上包装器的负载。两者都输出分阶段计时和当前线程的托管分配量。时间数据不作为 CI 的通过条件。100 个独立成员插件的隔离测试放在常规测试中。复测方式与两组回调测量数据见 [0.9.1 验证记录](Release-v0.9.1.md#性能实测)。

### 1.0 正式版前的复测

[签名用例](../tests/Astra.Mixin.Tests/SignatureChecks.cs)检查每个公开的 `MethodPatchAttribute` 具体子类都有一行实例。普通目标、按指定类型闭合的目标和未选中的重载分别核对返回值。相同补丁遇到 11 种不支持的声明时，逐一检查 `AM121` 和零命中。另有结构体目标和局部槽写入次数的反例。`--verify-il` 覆盖表中 24 个可用组合。见[作者速查表](Signatures.zh-CN.md)。

[分档回归](../tests/Astra.Mixin.Tests/StressChecks.cs)在 1、10、100 个独立 DLL 下，按原序、逆序、固定种子乱序分别核对计划、输出哈希、完整调用轨迹与结果。单插件档重复相同输入。`--stress-returns` 另外启动真实 CLI，在普通模式和 `--strict-returns` 下各核对三次 JSON 和退出码。单插件不报共享，其他两档均检查两条返回链的 `AM187`、参与方顺序和冲突标记。严格模式应阻止这两档。

### Windows x64 调用基线

2026-12-16，Windows 10 构建 19045，i5-12600KF，16 个逻辑处理器，SDK 11.0.101，运行时 11.0.1，Release。独立执行三次 `--bench --json`，下表取三次输出的中位数。计时只用于比较同一环境，不设跨机器速度门槛。

| `Model.Compute(n)` 路径 | 织入至首次结果 ms | 热调用 ns/次 | 热调用 B/次 |
|---|---:|---:|---:|
| 原始 `n + 1` | 0.767 | 1.96 | 0 |
| 空 `CallbackInfo<int>` | 1.944 | 2.01 | 0 |
| 空 `CallbackRef<int>` | 1.764 | 2.02 | 0 |
| 空 `CallbackInfo<int>`，禁止内联 | 2.157 | 6.83 | 40 |
| 空 `CallbackRef<int>`，禁止内联 | 2.027 | 3.35 | 0 |
| `CallbackInfo<int>` 结果翻倍 | 1.937 | 6.12 | 40 |
| `CallbackRef<int>` 结果翻倍 | 2.069 | 1.97 | 0 |
| `ModifyReturnValue` 结果翻倍 | 1.581 | 1.97 | 0 |
| `WrapMethod` 转发 1 层 | 1.849 | 4.24 | 0 |
| `WrapMethod` 转发 10 层 | 2.513 | 23.73 | 0 |
| `WrapMethod` 转发 100 层 | 9.532 | 204.93 | 0 |

每种路径的 `startupMs` 从织入开始，包含新会话加载、委托绑定和首次执行。先预热两轮，再取九轮中位数，不含启动进程和编译插件。热调用另开会话，预热四轮，测九轮，每轮一百万次并检查结果总和。`ns` 和 `bytes` 是每次调用的中位耗时与当前线程托管分配。JSON 顶层 `allocatedBytes` 只描述独立大宿主的加载实验。

JIT 可以消除空处理器的开销。不要把空回调的 0 B 推广到有实际逻辑的回调。对比禁止内联的两行，再测自己的处理器。包装深度实验只用一个插件，每层仅转发一次。要测多个独立插件共同修改一次调用，使用 `dotnet run --project eng -c Release -- check-callbacks --wrap`。

### 历史微基准记录

在本次 Linux x64 环境中，0.1.1 的 Release 基准动态编译仅做 `n + 1` 的宿主。插件追加乘二逻辑。各路径使用同样的强类型委托，独立预热 4 轮，计时 9 轮，每轮 100 万次，检查每轮校验和。下表摘自一次运行。

| 路径 | 每次调用耗时中位数 | 当前托管线程的分配量 |
|---|---:|---:|
| 未加插件 | 2.52 ns | 0 B |
| `CallbackInfo<int>` 返回处理器 | 8.20 ns | 24 B |
| `ModifyReturnValue` 直接结果处理器 | 3.65 ns | 0 B |

数据只适用于这段极小算术逻辑和本次环境。原始路径少一次乘法。首轮织入包含程序集解析和 JIT 初始化，各路径共享首次初始化成本，不能用单次启动数据比较性能。计时未覆盖文件 I/O、启动、图形和真实业务。对频繁调用的纯结果变换，优先试验 `ModifyReturnValue`，再按实际场景分析。
