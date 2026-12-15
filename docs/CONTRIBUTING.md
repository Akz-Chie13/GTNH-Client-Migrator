# 构建与贡献指南

[项目首页](../README.md) · [玩家使用指南](README.md) · [问题与建议](https://github.com/Akz-Chie13/GTNH-Client-Migrator/issues) · [工作流记录](https://github.com/Akz-Chie13/GTNH-Client-Migrator/actions)

应用使用 C#、WPF 和 .NET Framework 4.8。Windows PowerShell 负责构建和测试。配置库生成脚本使用 Python 标准库，运行 EXE 无需安装 Python。

## 目录速查

| 位置 | 用途 |
| --- | --- |
| [src/](../src/) | 主窗口、实例识别、迁移与回滚、设置合并、配置库客户端和 EXE 更新 |
| [tests/](../tests/) | 迁移引擎、界面、更新与旧版备份兼容测试 |
| [build.ps1](../build.ps1) | 构建 Windows 单文件应用，可选运行测试 |
| [tools/](../tools/) | 发布 EXE、生成配置库和配置库离线测试 |
| [.github/workflows/](../.github/workflows/) | 两条独立的发布工作流 |
| [docs/releases/](releases/) · [docs/images/](images/) | 各版发布说明、图标和界面截图 |
| [legacy/](../legacy/) | 原版 Prism BAT 和兼容说明 |

默认分支 `main` 保存源码和文档。[`config-library`](https://github.com/Akz-Chie13/GTNH-Client-Migrator/tree/config-library) 是独立的数据分支，包含 [`index.json`](https://github.com/Akz-Chie13/GTNH-Client-Migrator/blob/config-library/index.json) 和 `packs/<SHA-256>.zip`。请在基于 `main` 的分支上修改源码，避免把两个分支的历史混在一起。

早期 BAT 发行版使用了名为 `main` 的标签。Git 提示名称有歧义时，可用 `refs/heads/main` 指定本地主分支，或用 `origin/main` 指定远程跟踪分支。旧标签可用 `refs/tags/main` 访问。

## 构建和测试

在 Windows 10 / 11 安装 .NET Framework 4.8 或更高版本后，从仓库根目录运行命令。构建脚本调用系统的 C# 编译器，把 WPF 界面和图标嵌入 EXE，无需另外安装 .NET SDK 或下载第三方包。

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -Test
```

- `build\` 保存中间文件和测试渲染图。`dist\` 同时生成 `GTNH-Client-Migrator.exe` 与 `GTNH-Client-Migrator-X.Y.Z.exe`，构建会核对清单、程序集、文件版本和两份 EXE 的 SHA-256。
- 构建前请关闭正在使用的这两份文件。省略 `-Test` 可只构建应用。旧的 `-Versioned` 参数仍可使用，两份文件都会更新。
- 测试使用临时实例和模拟下载，覆盖跨目录复制、同名世界与地图、设置合并、缓存校验、回滚中断与恢复、旧 BAT 兼容、界面和更新。原 BAT 的路径也由 [Legacy.ps1](../tests/Legacy.ps1) 引用。

修改配置库脚本时，运行 Python 离线测试。

```powershell
python -B -m unittest discover -s tools -v
```

若本地已有官方 Java 17+ 客户端，可用原始文件名和对应版本号验证提取过程。以下命令只检查本地 ZIP，不会发布配置包。

```powershell
python -B tools/config_library.py --check-client .\GT_New_Horizons_2.9.0_Java_17-26.zip --version 2.9.0
```

## 提交改动

- 描述要解决的问题、实际改动和验证结果。修改写入、备份或回滚逻辑时，请说明如何保护已有存档和旧备份。
- 界面改动可附上模拟实例截图。`-Test` 会在 `build\` 生成 `home.png`、`review-cached.png`、`review-preview.png`、`review-narrow.png` 和 `settings.png`，分别对应 [主窗口](images/home.png)、[正常预览](images/preview.png)、[配置不可用](images/preview-offline.png)、[窄窗口](images/preview-narrow.png) 和 [设置](images/settings.png)。
- 请避免提交个人游戏目录、存档、备份、客户端 ZIP 和本机构建产物。提交问题前请隐去本机用户名、服务器地址和令牌。

## 发布新版 EXE

1. 同步递增 [app.manifest](../src/app.manifest) 和 [MainWindow.cs](../src/MainWindow.cs) 的三段版本号，第四段保持 `0`。在 `docs/releases/vX.Y.Z.md` 填写发布说明，可参考 [v1.4.1](releases/v1.4.1.md)。
2. 把 `src/app.manifest` 的版本变更合入 `main` 后，[Windows 发布工作流](../.github/workflows/release.yml) 会运行配置库离线测试和 Windows 应用测试，构建两份 EXE。只改文档不会触发发版。
3. [发布脚本](../tools/publish_release.ps1) 检查标签、草稿和已有版本，防止重复发布或降级。上传草稿附件并核对大小、SHA-256 后，才将 `vX.Y.Z` 发布为最新正式版。可在 [Releases](https://github.com/Akz-Chie13/GTNH-Client-Migrator/releases) 核对固定文件名 `GTNH-Client-Migrator.exe` 和校验值。

## 维护配置库

[生成脚本](../tools/config_library.py) 使用 Python 标准库，只有维护配置库时需要 Python。它从 [GTNH 官方版本页](https://www.gtnewhorizons.com/version-history/) 查找 Java 17+ 的 Prism 正式版，按版本号去重。默认从 2.9.0 起，每次最多处理 4 个缺失版本，优先最新版本。每个新版本的完整客户端只在构建机上临时下载，后续检查会跳过已收录的版本。

脚本核对客户端结构和版本标记，筛选与 EXE 兼容的配置文件，保留文件内容并附上来源及[上游许可说明](https://github.com/GTNewHorizons/GT-New-Horizons-Modpack/blob/master/LICENSE)。索引记录版本、包大小、配置包与原包的 SHA-256 及官方出处。

[配置库工作流](../.github/workflows/config-library.yml) 仅允许在 `main` 上发布。计划每天北京时间 12:23 检查一次，也可从 [Actions](https://github.com/Akz-Chie13/GTNH-Client-Migrator/actions/workflows/config-library.yml) 手动填写正式版本号补录。没有缺失版本时不下载客户端、不提交变更。定时任务受 [GitHub 的调度规则](https://docs.github.com/en/actions/reference/workflows-and-actions/events-that-trigger-workflows#schedule) 限制。

修改工作流本身、`tools/config_library.py` 或 `tools/test_config_library.py` 并推送到 `main` 也会触发检查。若部分下载失败，脚本会返回退出码 `3`，工作流会先提交已通过校验的配置包，再报告失败。查看运行日志可确认需要重试的版本。
