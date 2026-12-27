<div align="center">

<img src="src/NegiCraftLauncher.App/Assets/app.png" alt="NegiCraft Launcher" width="84" />

# NegiCraft Launcher

**现代、轻量、开源的 Minecraft: Java Edition 启动器。**

![License](https://img.shields.io/badge/license-MIT-green?style=flat-square)
![Version](https://img.shields.io/badge/version-0.9.2-informational?style=flat-square)
![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11%20(x64)-blue?style=flat-square)
![.NET](https://img.shields.io/badge/.NET-10-512BD4?style=flat-square&logo=dotnet&logoColor=white)

[English](README.md) · **简体中文**

<br />

<img src=".github/assets/home-zh-CN.png" alt="NegiCraft Launcher 首页（简体中文）" width="880" />

</div>

> **声明：** 本软件并非官方 Minecraft 产品。未获得 Mojang 或 Microsoft 批准，也不与 Mojang 或 Microsoft 关联。

---

## 简介

NegiCraft Launcher（简称 NCL）是一款基于 **.NET 10** 与 **WPF**（另保留 Avalonia 跨平台实验分支）构建的开源 Minecraft: Java Edition 启动器，注重界面质感、流畅帧率、实例隔离管理，并严格遵循 Microsoft 与 Mojang 的身份验证规范。

## 核心功能

- **官方版本与实例管理**：浏览并下载官方 Minecraft: Java Edition 正式版与快照，支持多实例隔离、自定义游戏目录、实例图标、JVM 参数、内存分配、GC 策略与进程优先级。
- **加载器与资源下载**：支持安装 Fabric、Quilt、Forge、NeoForge；集成 **Modrinth** 与 **CurseForge**（配置 API Key 后启用）的模组、整合包、资源包、光影与数据包检索，支持列表/卡片双视图切换、8 行卡片分页、图标与封面磁盘缓存以及自动依赖安装。
- **Java 运行时管理**：自动检测本机 Java 环境，按实例版本自动匹配，并支持按需下载缺失的运行时。
- **多账户认证体系**：
  - **Microsoft 账户登录（OAuth 2.0 设备代码流）**：直连官方 Microsoft Entra ID（`XboxLive.signin offline_access`）、Xbox Live、XSTS 与 Minecraft Services 接口，并执行正版所有权校验（`/entitlements/mcstore`）。
  - **外置登录（Yggdrasil / Authlib-Injector）**：支持用户自行配置社区认证服务器。
  - **离线模式（仅限测试）**：仅用于本地单机、离线与开发测试，无法加入正版验证服务器，界面内提供正版购买引导。
- **多语言界面（i18n）**：内置简体中文（`zh-CN`）、English（`en-US`）与 **跟随系统** 模式，支持运行时实时切换。
- **外观定制与桌宠**：支持图片/视频壁纸与本地壁纸库、动态磨砂玻璃配色、动画档位设置，以及应用内桌宠预览。

## 微软登录状态说明

标准的 Microsoft → Xbox Live → XSTS → Minecraft Services OAuth 2.0 登录流程已完整实现（见 `src/NegiCraftLauncher.Core/Auth/MicrosoftAuthClient.cs`）。

> **`v0.9.2` 说明：** 当前 Microsoft Entra ID / Mojang 应用资格仍在**申请审核中**，未内置 Client ID 的正式版在点击微软登录时会提示正在申请。开发者与审核人员可通过环境变量或本地 `.env` 文件传入已获批的 `NCL_MS_CLIENT_ID` 启用完整登录流程。

## 隐私与安全

- **无遥测与数据收集**：启动器不包含任何统计埋点、广告或个人信息收集。
- **不接触微软账户密码**：微软登录采用官方 OAuth 2.0 设备代码流，直接与 Microsoft 和 Mojang 官方服务器通信，启动器绝不读取、经手或存储用户密码。
- **令牌本地加密存储**：登录会话令牌使用 **Windows DPAPI**（`ProtectedData`，绑定当前系统用户）加密存储。
- **直连官方认证接口**：认证请求仅发往 `login.microsoftonline.com`、`user.auth.xboxlive.com`、`xsts.auth.xboxlive.com` 与 `api.minecraftservices.com`，不会向任何第三方发送凭据。
- **完全开源可审计**：全部源代码基于 MIT 许可证公开发布。完整声明见 [隐私政策（PRIVACY.md）](PRIVACY.md)。

## 发布范围与环境要求

**`v0.9.2`** 版本仅发布 **Windows WPF 启动器**，提供**非自包含单文件**版本（暂不单独发布独立桌宠程序）。

- **运行环境要求：** [.NET 10 Desktop Runtime (x64)](https://get.dot.net/10)

| 平台 | 系统版本 | 架构 | 支持情况 |
|------|----------|------|----------|
| Windows | 10 / 11 | `x64` | ✅ 支持（`v0.9.2` WPF 正式发布） |
| macOS | 未验证 | `x64`、`arm64` | ⚠️ 仅有 Avalonia 实验源码分支 |
| Linux | 未验证 | `x64`、`arm64` | ⚠️ 仅有 Avalonia 实验源码分支 |

由于 .NET 10 不支持 Windows 7 / 8，请使用 Windows 10 或 11。

## 从源码构建

克隆仓库并使用 **.NET 10 SDK** 构建（仓库已附带 `global.json`）：

```bash
git clone https://github.com/negichan/NegiCraft-Launcher.git
cd NegiCraft-Launcher
dotnet build NegiCraftLauncher.slnx
```

开发模式运行：

```bash
# 主力 Windows WPF 启动器
dotnet run --project src/NegiCraftLauncher.App

# Avalonia 跨平台实验分支
dotnet run --project src/NegiCraftLauncher.App.Avalonia
```

### 本地环境变量配置（可选）

可将 `.env.example` 复制为 `.env`（已加入 `.gitignore`，**切勿提交 `.env`**），或在构建/运行时通过环境变量注入：

```env
# 可选：经 Mojang 批准的 Microsoft Entra ID Client ID
NCL_MS_CLIENT_ID=

# 可选：CurseForge API Key，用于启用 CurseForge 搜索与浏览
CURSEFORGE_API_KEY=
```

### 发布命令（Windows x64 非自包含单文件）

```bash
dotnet publish src/NegiCraftLauncher.App/NegiCraftLauncher.App.csproj ^
  -c Release -r win-x64 --no-self-contained -p:SelfContained=false ^
  -p:PublishSingleFile=true -p:DebugType=none -p:DebugSymbols=false
```

## 参与贡献

欢迎通过 [GitHub Issues](https://github.com/negichan/NegiCraft-Launcher/issues) 反馈问题或建议，或提交 [Pull Request](https://github.com/negichan/NegiCraft-Launcher/pulls)。

## 许可证

本项目源代码基于 [MIT 许可证](LICENSE) 发布。

`libs/` 目录内置了 [MinecraftSkinRender](https://github.com/Coloryr/MinecraftSkinRender) 副本（MIT 许可证，含本地修改），原始许可与说明见 `libs/MinecraftSkinRender/LICENSE` 与 `VENDOR.md`。

## 第三方资源与商标声明

- **Minecraft** 是 Mojang Studios / Microsoft Corporation 的注册商标。实例图标采用自绘等距方块插画，不分发官方 `client.jar` 原始贴图文件。
- **资源平台接口**：[Modrinth](https://modrinth.com/) 与 [CurseForge](https://www.curseforge.com/)（需配置 API Key）。
- **可选下载镜像**：由 **bangbang93** 提供的 [BMCLAPI](https://bmclapi2.bangbang93.com/)，与 Mojang 官方下载源并列可选。
- **加载器标志**：Fabric（FabricMC，MIT）、NeoForge（NeoForged，Unlicense）、Quilt（QuiltMC `art` 仓库，已注明来源）。各商标归其各自所有者所有。
- 完整图标来源说明见 `src/NegiCraftLauncher.Raster/Assets/ICONS-NOTICE.md`。
