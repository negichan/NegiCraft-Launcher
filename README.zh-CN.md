<img src="src/NegiCraftLauncher.App.Avalonia/Assets/app.png" alt="NegiCraft Launcher" width="80" />

# NegiCraft Launcher

NegiCraft Launcher（简称 NCL）是一个美观、优雅、又有点笨蛋的 Minecraft 启动器。

![License](https://img.shields.io/badge/license-MIT-green?style=flat-square)
![Platform](https://img.shields.io/badge/platform-Windows-blue?style=flat-square)
![.NET](https://img.shields.io/badge/.NET-10-512BD4?style=flat-square&logo=dotnet&logoColor=white)

[English](README.md) · **简体中文**

## 功能特性

* **高效的实例管理**：下载官方游戏版本，管理多个独立目录的实例，支持自定义游戏根目录。
* **便捷的加载器与资源下载**：安装 Fabric、Quilt、Forge、NeoForge 等加载器，下载 Modrinth 上的 Mod，支持导入导出 Modrinth / CurseForge 整合包。
* **自动 Java 管理**：自动查找本机已安装的 Java，按需自动下载匹配的运行时。
* **多账户系统支持**：支持离线账户与实时皮肤头像预览，以及通过 OAuth 2.0 设备代码流登录微软账户（需使用经 Mojang 批准的 Client ID）。
* **界面自定义与桌宠**：自定义图片/视频背景与本地壁纸库、动画效果设置，以及配套的桌面宠物。

### 技术栈

.NET 10 (C#)、WPF 与 Avalonia。

## 开始使用

目前通过源码构建运行，命令见下文。运行需要安装 [.NET 10 Desktop Runtime](https://get.dot.net/10)。

| 平台 | 系统版本 | 架构 | 支持情况 |
|------|----------|------|----------|
| Windows | 10 / 11 | `x64` | ✅ 支持（WPF 界面） |
| macOS | 未验证 | `x64`、`arm64` | ⚠️ 仅有 Avalonia 代码分支 |
| Linux | 未验证 | `x64`、`arm64` | ⚠️ 仅有 Avalonia 代码分支 |

Windows 7 和 8 无法使用（.NET 10 本身不支持）。macOS 与 Linux 只是代码里留了分支，从没在 Windows 之外跑通过，能编译不代表能启动。

## 开发与贡献

克隆本仓库并使用 **.NET 10 SDK** 构建（仓库已附带 `global.json`）：

```bash
git clone https://github.com/negichan/NegiCraft-Launcher.git
cd NegiCraft-Launcher
dotnet build NegiCraftLauncher.slnx
```

开发模式下运行桌面端：

```bash
# 主力 Windows WPF 启动器
dotnet run --project src/NegiCraftLauncher.App

# Avalonia 分支（跨平台实验界面）
dotnet run --project src/NegiCraftLauncher.App.Avalonia
```

欢迎通过 [GitHub Issues](https://github.com/negichan/NegiCraft-Launcher/issues) 报告问题、提出建议，或直接提交 [Pull Request](https://github.com/negichan/NegiCraft-Launcher/pulls)。

## 版权声明

> 本软件并非官方 Minecraft 服务。未获得 Mojang 或 Microsoft 批准，也不与 Mojang 或 Microsoft 关联。

本项目基于 [MIT 许可证](LICENSE) 发布。

`libs/` 下内置了 [MinecraftSkinRender](https://github.com/Coloryr/MinecraftSkinRender) 的副本（MIT 许可证，含本地修改），原始许可证与说明见 `libs/MinecraftSkinRender/LICENSE` 与 `VENDOR.md`。

## 第三方资源与致谢

界面里的图标不全是本项目自己画的（完整版见 `src/NegiCraftLauncher.Raster/Assets/ICONS-NOTICE.md`）：

- **下载镜像**：可选社区镜像 [BMCLAPI](https://bmclapi2.bangbang93.com/) 由 **bangbang93** 提供，与 Mojang 官方下载源并列使用。
- **等距方块图标**（`block_*.png`，18 张，草方块 / 石头 / TNT / 铁砧等）来自 **[ccVaults](https://ccvaults.com/)**（ccLeaf 旗下的 Minecraft 素材库），按 1024×1024 原图打包。这些图**并非自由许可**——ccLeaf 保留所有权利，其服务条款也禁止抓取与再分发；此处按花子 2026-10-20 的决定使用并在此注明来源。删掉这些文件即可退回自绘兜底图标。
- **加载器标志**：Fabric 来自 FabricMC（MIT），NeoForge 来自 NeoForged（Unlicense），Quilt 来自 QuiltMC 的 `art` 仓库（未附许可证，注明来源）。商标权仍归各自所有者。
- 方块造型与贴图是 Minecraft 的美术资源，著作权归 Mojang / Microsoft。
