# 旧版 Prism 迁移脚本

[返回项目首页](../README.md) · [下载最新版 EXE](https://github.com/Akz-Chie13/GTNH-Client-Migrator/releases/latest/download/GTNH-Client-Migrator.exe) · [查看原版发布记录](https://github.com/Akz-Chie13/GTNH-Client-Migrator/releases/tag/main)

[GTNH-Client-Migrate.bat](GTNH-Client-Migrate.bat) 保留原始内容，供旧用户和备份兼容测试使用。它调用 Windows PowerShell，要求新旧实例位于同一组 Prism Launcher 实例目录。

| 功能 | 原版 BAT | [Windows EXE](../docs/README.md) |
| --- | --- | --- |
| 选项、按键、服务器列表、地图与路标、矿脉、神秘节点、NEI 全局数据 | 支持 | 支持 |
| 跨启动器和自定义游戏目录 | 不支持 | 支持 |
| 单人世界与整合包设置 | 不支持 | 支持 |
| 回滚 BAT 创建的备份 | 支持 | 支持 |

## 使用原版 BAT

1. 在 Prism 中安装新版 GTNH，保留旧实例，关闭 Minecraft。
2. 双击 BAT，选择「预览并迁移」。从列表中选择实例目录，或粘贴 Prism 根目录或实例目录。
3. 依次选择旧实例和新实例。`Add` 表示新增，`Replace` 表示覆盖并备份，`Unchanged` 表示内容相同。核实后输入 `Y` 执行。

旧版备份保存在目标实例下的 `.gtnh-migration`。要撤销迁移，请关闭游戏，选择「回滚」并指定目标实例和备份编号。

**包含单人世界或整合包设置的备份，请使用 1.1 及以上版本的 EXE [执行回滚](../docs/README.md#备份与回滚)。**
