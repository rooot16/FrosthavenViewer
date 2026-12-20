# FrosthavenViewer

[下载最新版本](https://github.com/rooot16/FrosthavenViewer/releases) · 《霜港迷城》Steam PC 版非官方战局助手，支持 Windows x64。两个版本按使用场景任选其一。

| 版本 | 适合场景 | 启动方式 |
| --- | --- | --- |
| Web | 在浏览器或副屏查看全局战场、战利品牌序和战斗统计 | 解压后运行 FHViewer.exe，保持控制台开启 |
| Mod | 在游戏内悬停查看卡牌，点击 NPC 预览路径、范围和目标 | 退出游戏后安装，随游戏启动，F10 显隐 |

## Mod 版

完整包包含 BepInEx 5.4.23.6 x64。首次安装时解压至 Frosthaven.exe 同级。已有兼容的 BepInEx 5 时，请只复制 `BepInEx/plugins/FHViewer/FHViewer.dll`。详见 [Mod 使用说明](Mod/README.md)。

## Web 版

Web 版在本机只读访问游戏进程，不需要安装 Mod。网页由本地程序生成。

1. 在 Windows 64 位系统上，从 [Releases](https://github.com/rooot16/FrosthavenViewer/releases) 下载并解压 `FHViewer-Web-v0.4.5-win-x64.zip`。
2. 启动游戏并运行 `FHViewer.exe`，浏览器会自动打开。进入战斗后等待地图更新，使用期间保持控制台开启。
3. 单击单位查看详情。按住 Tab 显示血条、护盾和顺序，Esc 取消选择。WASD 或左键拖动平移，中键拖动旋转，滚轮缩放。
4. 在「场景规则」查看本关说明。点击带下划线的敌方修正牌可定位预计抽牌的敌人。玩家详情显示普通短休的首次烧牌和重选预测。

第 68、83 关的双行动头目分别按两张牌的先攻参与预览。战役脚本的特殊效果只覆盖部分情况，详见[战役机制检查表](CAMPAIGN.md)（含剧透）。

游戏素材从本机安装目录读取。工具按名称读取主要战局字段和本地译名，不限制游戏版本。读取失败时自动重试。如果进入战斗后仍持续报错，请保留控制台提示。游戏修改字段名称、数据结构或素材布局后，部分功能仍可能需要适配。行动和抽牌均为估算，玩家操作、特殊效果和洗牌会改变结果。门后预览默认关闭。

## 构建

在安装了 .NET Framework 4.8 的 Windows 电脑上，使用 PowerShell 在仓库根目录运行 `.\build.ps1`。输出为根目录的 `FHViewer.exe`。

Mod 版需要 .NET SDK、游戏安装目录和 BepInEx 5。运行 `.\Mod\build.ps1 -Game "D:\Steam\steamapps\common\Frosthaven"`，生成 `Mod/out/BepInEx/plugins/FHViewer/FHViewer.dll`。加载器未安装到游戏目录时可用 `-Loader` 指定包含 BepInEx 文件夹的目录。仓库不包含游戏程序集。
