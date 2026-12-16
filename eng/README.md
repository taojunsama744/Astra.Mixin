# Astra.Build

工程工具与框架共用仓库 `global.json` 指定的 .NET 11 SDK，无需安装额外的脚本运行时。请在仓库根目录执行命令。首次运行可以直接查看命令列表和单项参数。

```sh
dotnet run --project eng -c Release -- --help
dotnet run --project eng -c Release -- check-portable --help
```

## 常用检查

| 命令 | 用途 | 需要的输入 |
| --- | --- | --- |
| `test-freeze`、`test-portable`、`test-compare-il` | 工具自测 | 仓库里的基线和文档 |
| `check-freeze`、`check-contracts` | 核对公开 API、命令、诊断和 JSON 契约 | Release 构建 |
| `check-public-api`、`check-packages` | 验证本地包及独立消费项目 | Release 构建及打包 |
| `check-previous` | 回放旧版插件和计划 | 受支持的原版 ZIP |
| `bundle` | 生成发行 ZIP 和 SHA-256 文件 | Release 构建及打包 |
| `check-portable` | 在当前平台解压、编译包内工具并核验发行包，或合并三个平台的报告 | 可信 ZIP、同目录校验文件 |

连续执行多项检查时可以复用构建结果。以下示例使用新目录保存发行包，已有 ZIP、校验文件和报告会保留。

```sh
dotnet build Astra.Mixin.slnx -c Release
dotnet pack Astra.Mixin.slnx -c Release --no-build --no-restore -o artifacts/packages
dotnet eng/bin/Release/net11.0/Astra.Build.dll check-contracts
dotnet eng/bin/Release/net11.0/Astra.Build.dll check-public-api
dotnet eng/bin/Release/net11.0/Astra.Build.dll bundle --output-dir artifacts/local
```

旧命令的文件名去掉扩展名后，把下划线换成连字符即可。例如 `check_public_api` 现在叫 `check-public-api`。支持 `--bundle` 的命令可在完整解压的发行包里运行。需要验证 IL 时，用 `--verifier` 指定可信的 ILVerify 可执行文件。历史发行说明中的命令适用于当时发布的压缩包。

## 维护

- [Program.cs](Program.cs) 注册命令并处理参数和退出码。各项检查位于 [Commands](Commands/)，共用的构建依赖定位逻辑在 [BuildDependencies.cs](Commands/BuildDependencies.cs)。
- [Schema.cs](Schema.cs) 离线检查当前七份 Draft 2020-12 契约用到的关键字。增加关键字时需要同步扩展校验和测试，遇到不支持的关键字会报错。
- [frozen-1.0.json](frozen-1.0.json) 作为资源编入工具。旧版回放使用已审核的版本和哈希，常规验证不会重写基线。
- [verify.yml](../.github/workflows/verify.yml) 列出了各平台执行的完整检查和顺序。工具本身不打入框架的 NuGet 包。
