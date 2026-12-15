# Astra Mixin 1.0.0-preview.2 · 升级时定位受影响的插件

**2026-12-14 · 本地开发预览版 · C# 15 · .NET 11**

[快速开始](../README.md) · [升级报告实例](Audit-v1.0.0-preview.2-Serilog.html) · [兼容性约定](Compatibility.md) · [上一版记录](Release-v1.0.0-preview.1.md)

## 在 Windows x64 开始

1. 需要开发或编译插件时，安装微软的 [.NET SDK 11.0.101 x64](https://builds.dotnet.microsoft.com/dotnet/Sdk/11.0.101/dotnet-sdk-11.0.101-win-x64.exe)。已有符合 `global.json` 的稳定版 .NET 11 x64 SDK 可跳过安装。单独的 Runtime 不能编译插件。
2. 完整解压本版 ZIP，双击根目录的 `Check-Windows.cmd`。它使用本地 SDK 和随包 NuGet 源，在临时目录生成并编译插件，保存计划，运行审计并校验输出。无需 Python、Visual Studio 或管理员权限。脚本不安装软件，不更改系统 PATH，不上传数据。
3. 窗口显示 `PASSED` 时可按显示的本地路径查看 `First` 项目、`plan.json` 和 `report.html`。项目在临时目录，若想长期使用，请按快速开始另建项目。

**2026-12-14 补记**　用户反馈已按上述步骤完成 Windows 上的 .NET 安装与验证。本次按开发环境快速检查记录，未收到本机日志。脚本覆盖示例插件的编译、保存计划、审计和运行。完整同包验证和 Release 回归单独记录，详见[各平台进度](Compatibility.md#同一份发行包的原生验证)。

## 保存第一份可回退的计划

在解压目录运行下面的命令。第一次从已经通过业务验证的原始输入建立基线。第二次读取该文件，预期 `Ready`，退出码为 0。最后一步仍带着基线进入执行，预期输出 `quantity=4 total=18.00 calls=1`。

```sh
dotnet cli/Astra.Mixin.Cli.dll plan demo/Shop.dll --mods demo/mods --out shop-v1.json
dotnet cli/Astra.Mixin.Cli.dll audit demo/Shop.dll --mods demo/mods --baseline shop-v1.json --html shop-review.html
dotnet cli/Astra.Mixin.Cli.dll run demo/Shop.dll --mods demo/mods --baseline shop-v1.json
```

`--out` 直接写入无 BOM 的 UTF-8 JSON，终端编码不影响文件内容。它与 `--json` 同用时只写文件。指定已存在的文件会返回 1，旧文件保留。两个进程同时保存到同一路径时，只有一个能成功。继续使用 `plan --json` 可以读取标准输出。

## 看懂复核报告

上轮的 `Station.Bands.dll` 与旧计划交给新工具时，原版日志接收端通过。只替换接收端 DLL 后，`audit`、`run`、`weave` 均返回 3，宿主没有启动，导出没有生成。现在打开[这份实际审计](Audit-v1.0.0-preview.2-Serilog.html)，可以从 `AM165` 和 `AM166` 直接定位到 `station.bands` 的 `Classify`。原版 Serilog.dll 的 20 条 ILVerify 诊断仍会拦截整体严格导出。

| 编号 | 定位依据 | 建议 |
|---|---|---|
| `AM165` | 局部变量、读写或捕获来源 | 用 `locals` 对照两版槽位类型与赋值来源。见 [Parcel 的例子](Audit-v1.0.0-preview.2-Drift.html) |
| `AM166` | 原始指令的上下文 | 对照 `Before` 与 `After`，确认选择器仍命中预期操作 |
| `AM167` | 目标方法在指令窗口外的变化 | 检查完整方法及异常分支，补测受影响的执行路径 |

一条指令有多个处理器时，报告保留完整执行链。复核建议最多列出前五项，避免长链淹没其他诊断。自动化工具请读取 `Sites[].Chain`。`Participants` 继续专用于互斥冲突。切勿以重存计划代替业务复核。

## 兼容性复核

- 公开签名逐行一致，契约程序集版本保持 `1.0.0.0`，计划保持 `SchemaVersion = 17`。七份 JSON Schema 通过实测。新增信息使用既有的可空诊断字段。
- 覆盖 0.19.0、0.20.0、0.20.1、1.0.0-preview.1。每版检查三个 NuGet 库包并回放 Workshop、Generic、Twin，12 组 SDK ApiCompat 和 12 组旧插件回放通过。
- Linux x64 使用 SDK 11.0.101、运行时 11.0.1。Release 回归 1,430 项通过，0 项失败。独立规模试验覆盖 8,192 个生成方法、256 个插件、1,024 个钩子，257 个程序集通过 ILVerify。专项检查单列。
- `preview.2` 的 Windows x64 快速检查已收到用户反馈，完整同包报告和 Windows Release 回归仍待补充。上版的 1,426 项 Windows 测试只计入 `preview.1`。macOS arm64 暂缓。原始归档及三平台合并条件均保留。外部作者试用、许可和包名归属仍需确认。未向 NuGet.org 发布。
