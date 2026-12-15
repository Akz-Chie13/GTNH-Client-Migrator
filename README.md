<p align="center">
  <img src="docs/images/icon.png" width="72" height="72" alt="">
</p>
<h1 align="center">GTNH Client Migrator</h1>
<p align="center">
  把 GT New Horizons 的单人存档、地图和个人设置迁到新实例。支持跨磁盘、跨启动器。<br>
  <strong>Windows 10 / 11 · 中文界面 · 单文件免安装 · .NET Framework 4.8+</strong>
</p>
<p align="center">
  <strong><a href="https://github.com/Akz-Chie13/GTNH-Client-Migrator/releases/latest/download/GTNH-Client-Migrator.exe">下载最新版 EXE</a></strong>
  · <a href="https://github.com/Akz-Chie13/GTNH-Client-Migrator/releases/latest">更新说明与 SHA-256</a>
  · <a href="docs/README.md">使用指南</a>
  · <a href="https://github.com/Akz-Chie13/GTNH-Client-Migrator/issues/new/choose">反馈问题</a>
</p>

## 第一次迁移

1. **准备实例**　用启动器装好新版 GTNH，保留旧实例，关闭 Minecraft。
2. **选择目录**　双击 `GTNH-Client-Migrator.exe`，把旧实例拖到「来源实例」，把新实例拖到「目标实例」。[各启动器的目录示例](docs/README.md#选择游戏目录)
3. **预览并确认**　点「预览迁移」，核对版本、覆盖项和磁盘空间。确认无误后点「开始迁移」。预览不会写入游戏目录。

![迁移预览示例，共两个世界，其中一个因重名另存，四个文件将在覆盖前备份](docs/images/preview.png)

## 哪些数据会跟过去

| 数据 | 处理方式 |
| --- | --- |
| [单人世界与对应地图](docs/README.md#单人世界与地图) | 默认迁移。同名世界内容有差异时另存一份，保留目标原世界。 |
| [按键、服务器列表、地图等个人数据](docs/README.md#迁移范围) | 比较文件内容，只复制有变化的文件。覆盖前自动备份。 |
| [整合包设置](docs/README.md#整合包设置) | 通过配置库比对新旧默认值，仅合并结构兼容的改动。缺少任一版本的原版配置时只跳过这一项。 |
| 模组与启动器账户 | 保留新实例原有的模组和账户信息。 |

**需要撤销时**，关闭游戏，在「备份回滚」中选择当时的目标实例和备份编号。[查看备份位置与回滚步骤](docs/README.md#备份与回滚)

## 更多帮助

- [更新迁移工具](docs/README.md#更新迁移工具) · [配置库收录版本](https://github.com/Akz-Chie13/GTNH-Client-Migrator/blob/config-library/index.json) · [常见问题](docs/README.md#常见问题)
- [构建与贡献指南](docs/CONTRIBUTING.md) · [历史版本](https://github.com/Akz-Chie13/GTNH-Client-Migrator/releases) · [旧版 BAT](legacy/README.md)
