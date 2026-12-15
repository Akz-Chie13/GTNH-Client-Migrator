# GTNH Client Migrator

Windows 上的 GT New Horizons 客户端迁移工具。把单人世界和个人数据复制到新实例，按新旧原包比对整合包设置，支持跨目录、跨磁盘和不同启动器。保留新版模组，确认后才写入。

![GTNH 客户端迁移主窗口](docs/main.png)

## 使用 EXE

运行环境为 Windows 10 / 11 和 .NET Framework 4.8 或更高版本。只需 `GTNH-Client-Migrator.exe` 一个文件，无需安装。使用源码时，请先按下方的构建说明生成 EXE。

1. 在启动器中安装好新版 GTNH，保留旧实例，关闭 Minecraft。
2. 打开 EXE，分别填写**来源实例**和**目标实例**。可以粘贴路径、拖入文件夹、点「浏览」，或用「选择实例」查找 Prism 实例。两处路径可来自不同的磁盘和启动器。
3. 核对输入框下方的 GTNH 版本和游戏路径。长路径可悬停查看。点「数据迁移」左边的齿轮进入「设置」，可以指定原包或关闭本次运行的按需下载。
4. 点「预览迁移」查看新增、覆盖、不变和跳过的文件数。预览不会写入游戏目录。第二列显示文件或目录。单人世界按文件统计，世界数量显示在类别旁。设置比对结果显示在底栏。
5. 在「文件明细」里可以搜索文件名、路径或处理说明。悬停查看完整的设置键名和跳过原因。筛选仅影响显示。点「开始迁移」，再次确认目标后执行。

## 如何选目录

| 布局 | 应选择的文件夹示例 |
| --- | --- |
| Prism Launcher 或 MultiMC 实例 | `D:\PrismLauncher\instances\GTNH 2.9.0`，也可直接选里面的 `.minecraft` 或 `minecraft` |
| 其他启动器使用独立游戏目录 | `E:\Games\GTNH\.minecraft` 或直接含有 `config` 的游戏文件夹 |
| 启用了版本隔离 | `E:\Games\.minecraft\versions\GTNH 2.9.1`，以实际存放该版本配置的文件夹为准 |

也可以粘贴 Prism 根目录、`instances` 或 `versions` 目录后按 Enter，从列表中选择实例。Prism 的自定义 `InstanceDir` 会从 `prismlauncher.cfg` 读取。

程序从游戏目录中的 `config\DreamCoreMod.properties` 读取 `displayedModpackVersion`，或从 `config\GTNewHorizons\dreamcraft.cfg` 读取 `S:ModPackVersion`。两端都需要能识别出 GTNH 版本。若启动器的两个版本实际共用同一个游戏目录，请先为新版准备独立目录。支持在共用的 `.minecraft` 与其 `versions` 下的隔离版本之间迁移。遇到符号链接或目录联接时，请改用实际路径。

## 复制哪些文件

| 类型 | 相对游戏目录的路径 |
| --- | --- |
| 游戏选项与按键 | `options.txt`、`optionsnf.txt` |
| 服务器列表 | `servers.dat` |
| JourneyMap 地图与路标 | `journeymap\config`、`journeymap\data`、`journeymap\icon` |
| VisualProspecting 矿脉 | `visualprospecting` |
| TCNodeTracker 神秘节点 | `TCNodeTracker` |
| NEI 全局数据 | `saves\NEI\global` |
| 单人世界 | `saves` 下含 `level.dat` 或 `level.dat_old` 的世界目录 |
| 整合包设置 | `config` 中通过原版结构比对的设置项 |

工具保留来源文件与目标独有文件，不迁移 `mods`、`coremods`、`nestedmods`、模组 JAR 或启动器账户。普通个人文件按 SHA-256 比较，内容相同则保持不变，内容不同则备份目标文件后覆盖。目标磁盘需有足够空间同时暂存待写入文件和覆盖前的原件。

### 单人世界

世界默认一起迁移，包括区块、维度、玩家和世界内的模组数据。跳过临时文件 `session.lock`。`saves\NEI` 单独处理。请在预览前关闭游戏，避免存档变化。

- 目标没有同名目录时，按原目录名迁入。两个同名世界的文件列表和内容一致时不重复复制。
- 同名但内容有差异时，保留原有世界，另存为 `世界名 (迁移)`，必要时追加编号。世界内部的显示名称保持原样。程序不会混合两套区块。
- 备份回滚会检查新增、缺失和改写的存档文件。验证通过后，将整份迁入的世界移到本次备份下的 `reverted\saves`，不删除其内容。

### 整合包设置

点击顶部齿轮，在当前窗口调整「原版配置」和「配置库」。可直接点击顶部的「数据迁移」或「备份回滚」切换页面，也可再次点击齿轮或按 `Esc` 返回之前的页面。更改会自动应用，退出程序后恢复默认设置。只查看设置会保留预览，更改原包路径或下载开关后需重新预览迁移，回滚预览不受影响。

![原版配置与配置库设置](docs/originals.png)

打开程序和切换页面时不弹提示。交换来源和目标、切换按需下载、恢复自动查找或更改设置导致预览失效时，左下角会显示一行提示。底部进度条在 5 秒内走满，随后提示自动收起。鼠标悬停可暂停，移开后继续，也可点右侧 × 提前关闭。预览结果、操作进度、错误信息和备份位置仍显示在工作页底栏。

程序需要两个版本的原版配置作参照。预览时按以下顺序分别查找，来源和目标可以使用不同方式。将鼠标悬停在 `config` 上可查看实际来源或跳过原因。

1. **手动指定**。在「原版配置」中选择或拖入未修改的客户端 ZIP、独立的原版游戏目录或其中的 `config` 文件夹。可以从 [GTNH 官方版本页](https://www.gtnewhorizons.com/version-history/) 获取 MultiMC/Prism ZIP。不要选择服务端或正在迁移的实例。手动指定的文件无效时会提示原因。「恢复自动查找」会清空两个路径，保留下载开关的状态。
2. **自动查找本地文件**。留空时，程序检查 EXE 所在目录、该目录及其上级目录下的 `originals`、用户目录下的 `Downloads` 和实例的上两层目录。可识别 `GT_New_Horizons_2.9.1_Java_17-26.zip` 这类标准文件名，也能读取保留 `config` 结构和版本标记的 `GTNH-2.9.1-Config.zip`。
3. **复用缓存**。下载的配置保存在 `%LOCALAPPDATA%\GTNH-Client-Migrator\config-v1`。校验通过即可离线使用。退出程序后可删除该目录，下次需要时再下载。
4. **按需下载**。默认开启，仅在预览时对缺少原版配置的正式版查询 GitHub 配置库。每次最多请求一次索引、两个小型配置包，同一版本只取一份。程序检查文件大小、SHA-256、压缩包内容和 GTNH 版本。请求只访问固定的索引路径和按哈希命名的配置包，不上传本地文件、存档或路径，也不下载完整客户端或模组。

**开发分支尚未启用线上配置库。** 在配置库首次发布前，请使用本地原包或已有缓存。配置库不可用、版本未收录、离线且无缓存、原包版本不符或下载校验失败时，只跳过整合包设置，单人世界和其他个人数据仍可迁移。

程序逐个比较对应的原版配置文件。分组、键名、值类型或列表结构有差异时跳过该文件。结构相同的文件只迁移旧实例相对旧版默认值的改动，保留新版默认值、注释、排版和目标已改动的设置。同一项在两端都有不同改动时，以目标为准。原版中缺失的键不会写入。

例如，某项旧版默认值为 1，新版默认值为 2。旧实例仍为 1 时沿用新版的 2。旧实例已改为 3 时迁移为 3。如果目标已自行改为 4，则保留 4。

支持可识别的 UTF-8 Forge 配置、简单键值和 INI 分组、JSON，扫描扩展名为 `.cfg`、`.config`、`.properties`、`.ini`、`.json`、`.toml` 的候选文件。复杂语法、重复键、超过 4 MiB 的单个文件和无法验证的配置会跳过。版本标记文件、依赖声明、任务与资源等内容不参与合并。原版配置数据不随源码分发。

## 备份与回滚

- **Prism 实例**的备份位于含 `instance.cfg` 的实例根目录下的 `.gtnh-migration`。直接选择该实例的游戏子目录也使用同一位置。
- **独立游戏目录**的备份位于游戏目录下的 `.gtnh-migration`。每次有变更的迁移都有一个独立的备份编号。请保留原目录位置、备份清单和原件。
- 要撤销迁移，关闭 Minecraft，进入「备份回滚」，选中当时的目标实例和备份，先「预览回滚」再「开始回滚」。回滚会恢复被覆盖的原件，撤销新增的文件。如果文件在迁移后又被改写，程序会提示冲突路径并停止。多次迁移时建议从最近一次开始撤销。
- 写入中断时，程序会尝试撤销本次已写入的文件。如果进程被强制结束，或提示自动回滚未完成，请保留备份并重新预览回滚。

## 从源码构建

在仓库根目录打开 Windows PowerShell，执行以下命令。构建脚本调用 .NET Framework 自带的 C# 编译器，将 WPF 界面和图标一同嵌入 EXE。无需安装 .NET SDK 或下载第三方包。

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -Test
```

生成文件为 `dist\GTNH-Client-Migrator.exe`。添加 `-Versioned` 可生成带版本号的文件，方便与旧版并存。省略 `-Test` 可只构建应用。测试使用临时实例和模拟下载，覆盖跨目录复制、世界重名、结构比对、冲突处理、缓存与校验、备份完整性、原 BAT 兼容和界面操作。窗口预览图输出到 `build`。

## 维护配置库

[生成脚本](tools/config_library.py) 使用 Python 标准库，只有维护配置库时需要 Python。它从 [GTNH 官方版本页](https://www.gtnewhorizons.com/version-history/) 查找 Java 17+ 的 Prism 正式版，按版本号去重。默认从 2.9.0 起，每次最多处理 4 个缺失版本，优先最新版本。每个新版本的完整客户端只在构建机上临时下载，后续检查会跳过已收录的版本。

脚本核对客户端结构和版本标记，筛选与 EXE 兼容的配置文件，保留文件内容，并附带来源及[上游许可说明](https://github.com/GTNewHorizons/GT-New-Horizons-Modpack/blob/master/LICENSE)。独立的 `config-library` 分支只保存 `index.json` 和 `packs/<SHA-256>.zip`。索引记录版本、包大小、配置包和原包的 SHA-256 及官方出处。生成失败的版本留待下次重试。

[GitHub Actions 工作流](.github/workflows/config-library.yml) 仅允许在 `main` 上发布。开发分支推送不会启动任务。将工作流合入默认分支并允许 Actions 写入仓库内容后，首次推送会触发构建，此后计划每天北京时间 12:23 检查一次。也可从 Actions 手动填写正式版本号补录。定时任务受 [GitHub 的调度规则](https://docs.github.com/en/actions/reference/workflows-and-actions/events-that-trigger-workflows#schedule) 限制。

以下命令可在本地运行离线测试和检查已下载的原包，不会发布配置库。第二条命令需替换为实际 ZIP 路径及对应版本号。

```powershell
python -B -m unittest discover -s tools
python -B tools/config_library.py --check-client .\GT_New_Horizons_2.9.0_Java_17-26.zip --version 2.9.0
```

## 原 BAT 版本

[GTNH-Client-Migrate.bat](GTNH-Client-Migrate.bat) 仍可在同一个 Prism 实例集合中迁移原先的六类个人数据。EXE 可以回滚旧 BAT 的备份。**包含单人世界或整合包设置的新备份，请使用 1.1 及以上版本的 EXE 回滚。** 原 BAT 不支持这些新增路径。

目录查找或手动迁移可参考 [Prism 数据目录文档](https://prismlauncher.org/wiki/getting-started/data-location/) 和 [GTNH 客户端迁移指南](https://gtnh.huijiwiki.com/wiki/安装游戏)。
