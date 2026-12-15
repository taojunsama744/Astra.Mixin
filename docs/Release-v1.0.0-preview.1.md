# Astra Mixin 1.0.0-preview.1 · 首个本地预览版

[快速开始](../README.md) · [兼容性约定](Compatibility.md) · [验证数据](Compatibility-v1.0.0-preview.1.json) · [Java Mixin 对照](MixinParity.md#路线与进度)

本版把插件作者和宿主集成方常用的配置、命令和报告格式列入回归检查。C# 公开签名保持不变。本次交付供本地试用，仍需跨系统原生验证和兼容性复核才会进入 RC。

## 从 0.20.1 升级

- 工具和四个包的版本为 `1.0.0-preview.1`，程序集版本为 `1.0.0.0`。建议配套升级并保留原始文件。模板的插件清单仍使用独立的三段版本号。
- `plan` 格式仍为 17。旧版读入计划时可能把 `Head, Return` 当成 `Return`。本版拒绝逗号拼接、数字或未知枚举，报 `AM160` 并指出 JSON 路径，例如 `$.Hooks[0].Point`。规范计划可直接复核。若原计划被改写，请用当时的原始输入恢复。
- 手动构造 `CallbackInfo<T>` 并明确指定 `At.Head` 时，设置返回值现在与 `CallbackRef<T>` 一致，即使 `cancelOnSet` 是 `false` 也会尝试取消。未允许取消时抛出 `InvalidOperationException`，原值不变。常规插件的入口注入和出口回调写法保持原样。
- 新增 `schema` 与 `--version --json`。原有 `--version`、47 条编译期查询和 136 条 AM 离线说明继续可用。

## 试用新功能

在完整包根目录执行以下命令。前两条可直接查看运行环境和清单字段。后两条生成一份计划并用相同输入复核。`shop-plan.json` 请选用尚未使用的文件名，避免终端重定向覆盖既有基线。

```sh
dotnet cli/Astra.Mixin.Cli.dll --version --json
dotnet cli/Astra.Mixin.Cli.dll schema manifest
dotnet cli/Astra.Mixin.Cli.dll plan demo/Shop.dll --mods demo/mods --json > shop-plan.json
dotnet cli/Astra.Mixin.Cli.dll audit demo/Shop.dll --mods demo/mods --baseline shop-plan.json --json
```

最后一条的 `Status` 应为 `Ready`。将 `Point` 临时改为 `"Head, Head"` 可以在计划副本上复现 `Blocked`。使用 [VS Code 配置提示](Compatibility.md#给编辑器加上配置提示) 可在保存清单前发现多种拼写和类型错误。

## 兼容性矩阵

| 验证范围 | 结果 |
|---|---|
| Linux x64，.NET SDK 11.0.101，运行时 11.0.1 | Debug 和 Release 各通过 1,426 项，含全部 1,413 项原用例和 13 项新用例。执行了原生启动器、隔离入口和 Roslyn 实际修复 |
| Linux x64，.NET SDK 11.0.100，运行时 11.0.0 | 隔离工程通过 1,426 项、包消费和大规模用例。源码目录由 `global.json` 选择 11.0.101 或同系列更新 SDK |
| Windows x64，系统构建 19045，.NET SDK 11.0.101，运行时 11.0.1 | 2026-12-14 补录的[实机报告](Native-x64-v1.0.0-preview.1.md)通过原生启动器、8 项同包检查和 1,426 项 Release 回归，0 项失败。绑定摘要与 Linux x64 一致 |
| macOS arm64 | 已交叉发布并检查启动器、目标格式。原生执行待验证 |
| SDK ApiCompat | 对 0.19.0、0.20.0、0.20.1 各检查契约、织入器和运行时三个 NuGet 库包，共 9 次通过。允许程序集版本向前推进，另对[公开签名](PublicAPI.md)做逐行核对 |
| 插件实测 | 三个旧版本各回放 Workshop、Generic、Twin，核对旧 DLL、旧计划、结果与 `AM332`、`AM196` 详情 |
| JSON 与工具 | 7 份 Schema 与真实文件通过检查。10 个子命令、17 种错误输入、模板、`ASA004` 修复后重跑和 27 组本地包检查通过 |
| 规模与稳定性 | 8,192 个生成方法、256 个插件、1,024 个钩子、32 组闭合泛型、256 个取消位置。规模测试的 257 个程序集通过 ILVerify |

标准测试数按单次执行计算，表中其他检查单列。未将多套 SDK 或多种构建模式重复相加。此前的[性能数据](Release-v0.20.0.md)保留为历史记录，本轮没有新的性能承诺。

## 怎样复测

完整包解压后可以运行以下检查。前两条仅需 Python 3 和 .NET 11 SDK。第三条额外使用 Python 的 `jsonschema`，本轮使用 4.26.0。框架、示例和离线导出不依赖这个 Python 包。

```sh
python3 eng/check_onboarding.py --bundle
python3 eng/test_portable.py
python3 eng/check_contracts.py --bundle
```

如已保留历史归档，可用 `python3 eng/check_previous.py 路径/Astra.Mixin-0.20.1.zip --bundle --packages` 对实际包运行 SDK ApiCompat 和旧插件回放。脚本只接受登记过摘要的原始历史归档。源码测试、专用 IL 校验和三平台流程见[工程手册](Engineering.md)与[同包验证](Compatibility.md#同一份发行包的原生验证)。

## 预览发布后的补充验证

2026-12-14 在 Linux x64 用原始 ZIP 完成[两组真实组件接入试验](PluginLab-v1.0.0-preview.1.md)。AutoMixins 生成的计数器换用 Astra 后可复用原插件和计划，严格导出通过。Serilog 接收端升级触发复核，三组功能对照通过。原始 Serilog 核心库的 20 条 ILVerify 诊断均可复现，整体严格导出仍被阻止。试验与日志单独发放，原始归档保持不变。

## 距离 RC 还差什么

1. macOS arm64 原生验证暂缓。获得实机条件后，验证与 Linux x64、Windows x64 相同的原始归档，汇总三份原生结果。
2. 收集外部插件作者的试用反馈，继续复核对外承诺的 API、诊断编号和格式兼容范围。C# 12 与低版本运行时的支持仍留待正式版前单独评估。
3. 公开发行前确认自有代码许可、包名及发布渠道。本轮没有上传 NuGet.org。
