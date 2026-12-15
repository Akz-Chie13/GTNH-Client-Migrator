# GTNH Client Migrator

Windows 上的 GT New Horizons 客户端迁移工具。把单人世界和个人数据复制到新实例，使用配置库比对整合包设置，支持跨目录、跨磁盘和不同启动器。保留新版模组，确认后才写入。

**[下载最新版 Windows 单文件 EXE](https://github.com/Akz-Chie13/GTNH-Client-Migrator/releases/latest/download/GTNH-Client-Migrator.exe)** · [版本说明与 SHA-256](https://github.com/Akz-Chie13/GTNH-Client-Migrator/releases/latest) · [配置库已收录版本](https://github.com/Akz-Chie13/GTNH-Client-Migrator/blob/config-library/index.json)

![GTNH 客户端迁移主窗口](docs/main.png)

## 使用 EXE

运行环境为 Windows 10 / 11 和 .NET Framework 4.8 或更高版本。只需 `GTNH-Client-Migrator.exe` 一个文件，无需安装。使用源码时，请先按下方的构建说明生成 EXE。

1. 在启动器中安装好新版 GTNH，保留旧实例，关闭 Minecraft。
2. 打开 EXE，分别填写**来源实例**和**目标实例**。可以粘贴路径、拖入文件夹、点「浏览」，或用「选择实例」查找 Prism 实例。两处路径可来自不同的磁盘和启动器。
3. 核对输入框下方的 GTNH 版本和游戏路径。长路径可悬停查看。点「数据迁移」左边的齿轮进入「设置」，可查看配置库状态、关闭按需下载或检查应用更新。
4. 默认勾选「迁移单人世界」。如果只需要多人地图、个人设置等数据，可在预览前取消勾选，省去扫描单人存档的时间。预览后改选会自动重新计算。
5. 点「预览迁移」，核对实例摘要、另存的世界数、跳过原因和磁盘空间。可点铅笔更改目录。长时间比对时可点「取消预览」或按 Esc。迁移和回滚的预览都不会写入游戏目录，正式执行期间不能取消。
6. 「查看覆盖项」直接列出会被替换或合并的文件。「文件明细」支持搜索路径、设置键名和处理说明。**明细里的筛选只影响显示，改变迁移范围请使用主界面的勾选框。** 核实后点「开始迁移」，再次确认目标后执行。

![标准窗口的迁移预览示例](docs/preview.png)

[查看窄窗口预览示例](docs/preview-narrow.png)。截图使用模拟数据。

## 更新迁移工具

首次从 BAT 或 1.3.1 及更早的 EXE 升级时，请手动下载一次新版。自 1.4.0 起，程序启动后会在后台向此仓库的 GitHub Releases 检查正式版。齿轮上的圆点表示有可用更新。可在「设置 → 应用更新」中关闭启动检查，选择会保存在当前 Windows 用户的本机设置中。关闭后仍可手动点「检查更新」。检查失败不会阻止迁移和回滚。

点「下载并安装」并确认后，程序会核对 EXE 的发布路径、文件大小、GitHub 提供的 SHA-256、程序集名称和版本。校验通过后在原位置替换并重启工具，原文件名不变。更新会关闭当前预览，请重新选择目录。工具不会安装或升级 GTNH 游戏及模组。

旧版保存在 EXE 旁的 `原文件名.v旧版本号.bak`，遇到同名文件会改用唯一编号。新版启动失败时程序会尝试恢复原文件。若需要手动恢复，先关闭工具，再把保留的旧版备份复制为另一个以 `.exe` 结尾的文件并运行。程序所在目录只读或被其他程序占用时，可从发布页下载到可写目录。

![配置库和应用更新](docs/originals.png)

## 如何选目录

| 布局 | 应选择的文件夹示例 |
| --- | --- |
| Prism Launcher 或 MultiMC 实例 | `D:\PrismLauncher\instances\GTNH 2.9.0`，也可直接选里面的 `.minecraft` 或 `minecraft` |
| 其他启动器使用独立游戏目录 | `E:\Games\GTNH\.minecraft` 或直接含有 `config` 的游戏文件夹 |
| 启用了版本隔离 | `E:\Games\.minecraft\versions\GTNH 2.9.1`，以实际存放该版本配置的文件夹为准 |

也可以粘贴 Prism 根目录、`instances` 或 `versions` 目录后按 Enter，从列表中选择实例。Prism 的自定义 `InstanceDir` 会从 `prismlauncher.cfg` 读取。

程序从游戏目录中的 `config\DreamCoreMod.properties` 读取 `displayedModpackVersion`，或从 `config\GTNewHorizons\dreamcraft.cfg` 读取 `S:ModPackVersion`。两端都需要能识别出 GTNH 版本。若启动器的两个版本实际共用同一个游戏目录，请先为新版准备独立目录。支持在共用的 `.minecraft` 与其 `versions` 下的隔离版本之间迁移。遇到符号链接或目录联接时，请改用实际路径。

选择来源或目标时，程序会检查服务端标记。同时发现 `server.properties` 和 `eula.txt`，或其中之一与 `startserver` 启动脚本并存时，将拒绝迁移。旧版本在这类目录中创建的备份仍可通过「备份回滚」恢复。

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

预览底栏分别显示要写入的文件大小、要备份的原件大小、目标盘可用空间。两个大小都只统计有变化的文件。两者之和是空间需求的下限，请额外给清单和磁盘分配开销留出余量。已知空间不足时会拦截执行，释放空间后可点「重新预览」。无法读取可用空间时显示「未知」。正式写入前会再次检查。

### 单人世界

世界默认一起迁移，包括区块、维度、玩家和世界内的模组数据。跳过临时文件 `session.lock`。`saves\NEI` 单独处理。请在预览前关闭游戏，避免存档变化。

- 目标没有同名目录时，按原目录名迁入。比较同名存档时两边都忽略临时的 `session.lock`，其余文件列表和内容一致时不重复复制。回滚仍检查新增的锁文件。
- 同名但内容有差异时，保留原有世界，另存为 `世界名 (迁移)`，必要时追加编号。世界内部的显示名称保持原样。程序不会混合两套区块。
- 路径为 `journeymap\data\sp\世界名` 的单人地图和路标按存档目录名匹配，随另存的世界改名。找不到对应存档、另存位置已有独立地图或目标同名地图文件内容冲突时，整组跳过，可在文件明细查看原因。取消勾选「迁移单人世界」会同时排除这些地图和路标，保留多人地图、JourneyMap 通用设置及 NEI 全局数据。
- 备份回滚会检查新增、缺失和改写的存档文件。验证通过后，将整份迁入的世界移到本次备份下的 `reverted\saves`，不删除其内容。

### 整合包设置

**整合包设置只使用配置库中对应版本的原版配置。** 来源或目标缺少可用配置时，程序会跳过这一项，保留目标实例的 `config`。单人存档、地图、游戏选项和其他个人数据仍按预览迁移。回滚已有备份也不依赖配置库。

点顶部齿轮可查看上次预览的配置库使用情况，切换「按需下载原版配置」。点击顶部的「数据迁移」或「备份回滚」切换页面，也可再次点击齿轮或按 `Esc` 返回。配置库开关仅对本次运行生效，更改后需要重新预览迁移。回滚预览不受影响。

- 预览时先检查 `%LOCALAPPDATA%\GTNH-Client-Migrator\config-v1` 中的配置库缓存。校验通过的配置包可离线使用。应用不再扫描本地客户端 ZIP、`originals` 目录或其他实例来查找原版配置。
- 按需下载默认开启。缺少缓存时，程序只向 GitHub 配置库请求正式版索引和所需的配置包。同一版本只取一份，最多下载两个小包。程序会检查文件大小、SHA-256、压缩包内容和 GTNH 版本。请求不包含本地路径、存档或个人设置，也不下载完整客户端或模组。关闭开关后只用缓存。
- [配置库](https://github.com/Akz-Chie13/GTNH-Client-Migrator/tree/config-library) 从 GTNH 2.9.0 起自动收录正式版。遇到网络超时或服务暂不可用时，会在 GitHub 原始文件地址和同一仓库的 [GitHub API](https://docs.github.com/en/rest/repos/contents#get-repository-content) 之间切换，每个文件最多重试一次。两条路径使用相同的校验规则。没有可用配置时，预览中的「整合包设置」会显示跳过原因。鼠标悬停在 `config` 上可查看详情。
- 交换实例、切换按需下载或取消预览等操作会在左下角显示单行提示。底部进度条在 5 秒内走满后自动收起，悬停可暂停，也可以点击右侧 × 关闭。


程序逐个比较对应的原版配置文件。分组、键名、值类型或列表结构有差异时跳过该文件。结构相同的文件只迁移旧实例相对旧版默认值的改动，保留新版默认值、注释、排版和目标已改动的设置。同一项在两端都有不同改动时，以目标为准。原版中缺失的键不会写入。

例如，某项旧版默认值为 1，新版默认值为 2。旧实例仍为 1 时沿用新版的 2。旧实例已改为 3 时迁移为 3。如果目标已自行改为 4，则保留 4。

JSON 对象数组需要在新旧原版配置和两个实例中都有可对应的唯一 `id` 或 `uuid`。只要标识一致，换序后也能按对象合并。标识缺失、重复或不一致时，保留目标数组，并在文件明细中说明原因。独立且兼容的其他字段仍可迁移。发现原版结构变化时跳过整个文件。

支持可识别的 UTF-8 Forge 配置、简单键值和 INI 分组、JSON，扫描扩展名为 `.cfg`、`.config`、`.properties`、`.ini`、`.json`、`.toml` 的候选文件。复杂语法、重复键、超过 4 MiB 的单个文件和无法验证的配置会跳过。版本标记文件、依赖声明、任务与资源等内容不参与合并。原版配置数据不随源码分发。

## 备份与回滚

- **Prism 实例**的备份位于含 `instance.cfg` 的实例根目录下的 `.gtnh-migration`。直接选择该实例的游戏子目录也使用同一位置。
- **独立游戏目录**的备份位于游戏目录下的 `.gtnh-migration`。每次有变更的迁移都有一个独立的备份编号。请保留原目录位置、备份清单和原件。
- 要撤销迁移，关闭 Minecraft，进入「备份回滚」，选中当时的目标实例和备份，先「预览回滚」再「开始回滚」。回滚会恢复被覆盖的原件，撤销新增的文件。如果文件在迁移后又被改写，程序会提示冲突路径并停止。多次迁移时建议从最近一次开始撤销。
- 写入中断时，程序会尝试撤销本次已写入的文件。如果进程被强制结束，或提示自动回滚未完成，请保留备份并重新预览回滚。
- 回滚预览与执行前都会检查文件占用、只读限制及内容变化。若执行中途失败，程序会尝试恢复到本次回滚前的状态，报告已完成和待处理的数量，并尝试在备份目录写入 `rollback-*.txt`。请先退出游戏，关闭占用文件的程序，核对只读属性后选择原备份重新预览。如提示需要人工核对，请先保存进度记录、`rollback-*` 中间副本及 `reverted\saves` 里的世界，避免覆盖其他程序写入的新内容。

## 从源码构建

在仓库根目录打开 Windows PowerShell，执行以下命令。构建脚本调用 .NET Framework 自带的 C# 编译器，将 WPF 界面和图标一同嵌入 EXE。无需安装 .NET SDK 或下载第三方包。

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -Test
```

一次编译同时更新 `dist\GTNH-Client-Migrator.exe` 和 `dist\GTNH-Client-Migrator-1.4.1.exe`，并核对清单版本、程序集版本、文件版本和 SHA-256。两份任选其一即可。构建前关闭正在运行的这两个文件。旧命令的 `-Versioned` 参数仍可使用，两份文件都会更新。省略 `-Test` 可只构建应用。

测试使用临时实例和模拟下载，覆盖跨目录复制、同名世界和地图、设置换序与冲突、缓存校验、回滚中断与恢复、原 BAT 兼容、界面操作、更新校验和运行中的 EXE 恢复。窗口预览图输出到 `build`。下方的 Python 离线测试用于验证配置库脚本。

## 发布新版 EXE

同步递增 `src/app.manifest` 和 `src/MainWindow.cs` 的三段版本号，第四段保持 0。可在 `docs/releases/vX.Y.Z.md` 填写发布说明。版本清单进入 `main` 后，[Windows 发布工作流](.github/workflows/release.yml) 在 Windows 上执行测试并构建。只有上传的草稿附件通过大小和 SHA-256 校验后，才会以 `vX.Y.Z` 发布为最新正式版。已存在的标签、草稿或更高版本会阻止重复发布。

## 维护配置库

[生成脚本](tools/config_library.py) 使用 Python 标准库，只有维护配置库时需要 Python。它从 [GTNH 官方版本页](https://www.gtnewhorizons.com/version-history/) 查找 Java 17+ 的 Prism 正式版，按版本号去重。默认从 2.9.0 起，每次最多处理 4 个缺失版本，优先最新版本。每个新版本的完整客户端只在构建机上临时下载，后续检查会跳过已收录的版本。

脚本核对客户端结构和版本标记，筛选与 EXE 兼容的配置文件，保留文件内容，并附带来源及[上游许可说明](https://github.com/GTNewHorizons/GT-New-Horizons-Modpack/blob/master/LICENSE)。独立的 `config-library` 分支只保存 `index.json` 和 `packs/<SHA-256>.zip`。索引记录版本、包大小、配置包和原包的 SHA-256 及官方出处。生成失败的版本留待下次重试。

[配置库工作流](.github/workflows/config-library.yml) 仅允许在 `main` 上发布。计划每天北京时间 12:23 检查一次，也可从 [Actions](https://github.com/Akz-Chie13/GTNH-Client-Migrator/actions/workflows/config-library.yml) 手动填写正式版本号补录。没有缺失版本时不下载客户端、不提交变更。定时任务受 [GitHub 的调度规则](https://docs.github.com/en/actions/reference/workflows-and-actions/events-that-trigger-workflows#schedule) 限制。

以下命令可在本地运行离线测试和检查已下载的原包，不会发布配置库。第二条命令需替换为实际 ZIP 路径及对应版本号。

```powershell
python -B -m unittest discover -s tools
python -B tools/config_library.py --check-client .\GT_New_Horizons_2.9.0_Java_17-26.zip --version 2.9.0
```

## 原 BAT 版本

[GTNH-Client-Migrate.bat](GTNH-Client-Migrate.bat) 仍可在同一个 Prism 实例集合中迁移原先的六类个人数据。EXE 可以回滚旧 BAT 的备份。**包含单人世界或整合包设置的新备份，请使用 1.1 及以上版本的 EXE 回滚。** 原 BAT 不支持这些新增路径。

目录查找或手动迁移可参考 [Prism 数据目录文档](https://prismlauncher.org/wiki/getting-started/data-location/) 和 [GTNH 客户端迁移指南](https://gtnh.huijiwiki.com/wiki/安装游戏)。
