# FrosthavenViewer

FHViewer 是《霜港迷城》Steam PC 版的非官方战局助手。在本机只读访问游戏进程，用浏览器展示战场、NPC 行动预估、角色选牌、攻击修正和战利品牌序。

## 使用

1. 在 Windows 64 位系统上，从 [Releases](https://github.com/rooot16/FrosthavenViewer/releases) 下载并解压 `FHViewer-v0.2.1-win-x64.zip`。
2. 启动游戏并运行 `FHViewer.exe`，浏览器会自动打开。进入战斗后等待地图更新，使用期间保持控制台开启。
3. 单击单位查看详情。按住 Tab 显示血条、护盾和顺序，Esc 取消选择。左键拖动平移，中键拖动旋转，滚轮缩放。

游戏素材从本机安装目录读取。工具按名称读取主要战局字段和本地译名，不限制游戏版本。读取失败时自动重试。如果进入战斗后仍持续报错，请保留控制台提示。游戏修改字段名称、数据结构或素材布局后，部分功能仍可能需要适配。行动和抽牌均为估算，玩家操作、特殊效果和洗牌会改变结果。门后预览默认关闭。

## 构建

在安装了 .NET Framework 4.8 的 Windows 电脑上，使用 PowerShell 在仓库根目录运行 `.\build.ps1`。输出为根目录的 `FHViewer.exe`。
