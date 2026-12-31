<p align="center"><img src="docs/icon.png" width="120" alt="GeekCleaner 图标"></p>

# GeekCleaner

[English](README.md) | **简体中文**

一个类似 Geek Uninstaller 的 Windows 卸载与清理工具：看清磁盘被什么占用，彻底卸载程序，清理垃圾，整理文件。

单个 `.exe`，无需安装，除了 Windows 10/11 自带的 .NET Framework 4.x 之外没有任何依赖。界面为简体中文。

## 功能

- **概况** —— 一页看清电脑配置、每个磁盘被什么占用、可以放心腾出多少、哪些设置要留意。启动后自动在后台检查。
- **彻底卸载** —— 先运行程序自带的卸载，再顺藤摸瓜找出隐藏组件、服务、计划任务、浏览器策略、代理、hosts 和注册信息；每项写明理由，由你确认后清除，最后重新检查，确认已经清干净。
- **清理** —— 分三档：放心清理、先看一眼、由你判断。只有“放心清理”默认勾选。
- **空间** —— 按类型、按时间、按文件夹看占用，点进去就是具体文件。
- **整理文件** —— 按类型、内容或年份归类散放的文件；找出重复文件；把旧的大文件搬到其他磁盘。先看清单再移动，不覆盖同名文件，随时可以撤销。
- **开机启动、默认应用** —— 开关随时可以改回来，另外列出第三方后台服务（只看不改）；在一个地方决定什么文件用什么程序打开。
- **隔离区** —— 清除的文件 7 天内可以恢复，整批或单个都行。
- **不误删** —— 游戏库、系统文件夹、其他程序的文件夹受保护；备份不成功的项目不删除。

## 下载

到 [Releases](https://github.com/liliyawanttosleep/GeekCleaner/releases/latest) 下载 `GeekCleaner.exe`，双击运行（会请求管理员权限）。

## 编译

只需要带 .NET Framework 4.x 的 Windows（系统自带）。不需要 SDK，也不需要 NuGet。

```bat
build.bat
```

它会用矢量绘图代码重新生成 `src\app.ico`，再用 `%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe` 编译出 `GeekCleaner.exe`。

程序启动时会请求管理员权限（读取和删除系统级内容需要）。

## 安全提示

本工具会删除文件和注册表项。文件和文件夹先移入隔离区（`X:\GeekCleaner.Quarantine\`），7 天内可在程序里恢复；注册信息和系统改动也会一起备份。确认之前请逐项检查清单。

0.5 及更早的版本有一个严重缺陷：卸载只剩卸载条目的 Steam 游戏时，可能把整个 Steam 目录（含全部游戏）当成残留删除。**请升级到 0.6 或以上**，详见[开发日志](docs/DEVLOG.zh-CN.md)。

## 给贡献者和 AI Agent

请先读 [AGENTS.md](AGENTS.md)，再读开发日志：[中文](docs/DEVLOG.zh-CN.md) · [English](docs/DEVLOG.en.md)。里面记录了已经实现的内容、哪些验证过哪些没有、工具链的限制，以及后续可以做的方向。
