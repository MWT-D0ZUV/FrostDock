# FrostDock 2.3 · Barotrauma 工坊版本审核

FrostDock 是一个供 Windows 版《潜渊症》使用的实验性工具。项目参考了 [C Drive Savior 的工坊直读思路](https://steamcommunity.com/sharedfiles/filedetails/?id=3852119498)，感谢原作者。这个仓库分享个人实现，供原作者评估和交流，未获官方背书。

## 给原作者的阅读入口

| 文件 | 重点 |
| --- | --- |
| [Ui.cs](Ui.cs) | 如何在审核列表底部选择版本，如何让主菜单和模组页共用待审核数量，以及何时提示手动重启 |
| [Dock.cs](Dock.cs) | 读取 Steam 清单、记录逐项选择、冻结本地版本和按需扫描 SHA-256 |
| [Startup.cs](Startup.cs) | 客户端和自定义服务器共用工坊路径，通过 Harmony 接入游戏加载流程 |
| [Launcher.cs](Launcher.cs) | 通过启动器给游戏进程传入 .NET 启动钩子 |

有两个值得讨论的边界情况。工坊重新发布后，下载目录编号可能与清单中的旧编号不同。FrostDock 在选择版本时显示两者，确认后只在内存中调整载入编号。自定义服务器也可能位于工坊子目录，因此客户端和服务器都根据安装位置定位 Steam 库。

## 编译与试用

本版针对 Windows x64 和 Barotrauma 1.15.38.1 开发。构建脚本使用 PowerShell 7 中的 Roslyn、.NET 8 运行时、本机 .NET Framework 编译器和游戏目录中的程序集。请先检查 [build.ps1](build.ps1) 和源码。按实际游戏路径修改命令，在源码目录运行。

```powershell
pwsh -NoProfile -File .\build.ps1 -game 'E:\SteamLibrary\steamapps\common\Barotrauma'
```

编译后将 `FrostDock.exe`、`FrostDock.dll`、`FrostDock.Client.dll` 放入游戏目录下的 `LocalMods\FrostDock`。先保存原 Steam 启动选项，避免与其他工坊重定向工具同时启用。以下启动项中的路径需换成本机路径。

```text
"E:\SteamLibrary\steamapps\common\Barotrauma\LocalMods\FrostDock\FrostDock.exe" %command%
```

全新环境没有个人审核记录，首次启动时工坊包可能暂不载入。建议先用测试配置，进入「设置 → 扩展模组设置 → FrostDock」逐项审核，核对启用列表和依赖后再打开已有战役。恢复原启动项即可停用。操作细节见[使用说明](使用说明.md)。

## 已知限制

- 2.3 经过隔离加载、审核状态和布局尺寸测试，实际画面及不同模组组合仍需实机验证。游戏更新可能改变 Harmony 目标接口。
- 工坊直读依赖 Steam 目录中的文件。需要保留旧版时请在文件被覆盖前冻结。启动时不做全量 SHA-256 扫描，手动校验只能发现内容变化，无法证明代码安全。
- 仅包含 FrostDock 源码、编译脚本和文档。游戏程序集、参考模组、个人配置、存档及工坊内容均需由使用者自行提供或按需获取。
