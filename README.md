<div align="center">

<img src="src/NegiCraftLauncher.App/Assets/app.png" alt="NegiCraft Launcher" width="84" />

# NegiCraft Launcher

**A modern, lightweight, open-source launcher for Minecraft: Java Edition.**

![License](https://img.shields.io/badge/license-MIT-green?style=flat-square)
![Version](https://img.shields.io/badge/version-0.9.3-informational?style=flat-square)
![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11%20(x64)-blue?style=flat-square)
![.NET](https://img.shields.io/badge/.NET-10-512BD4?style=flat-square&logo=dotnet&logoColor=white)

**English** · [简体中文](README.zh-CN.md)

<br />

<img src=".github/assets/home-en-US.png" alt="NegiCraft Launcher Home (English)" width="880" />

</div>

> **Disclaimer:** NOT AN OFFICIAL MINECRAFT PRODUCT. NOT APPROVED BY OR ASSOCIATED WITH MOJANG OR MICROSOFT.

---

## Overview

NegiCraft Launcher (NCL) is an open-source Minecraft: Java Edition launcher built with **.NET 10** and **WPF** (with an experimental Avalonia cross-platform branch). It focuses on clean UI design, responsive frame pacing, isolated instance management, and strict compliance with Microsoft and Mojang authentication standards.

## Features

- **Official Version & Instance Management** — Browse and download official Minecraft: Java Edition releases and snapshots, organize multiple isolated game instances, customize game directories, icons, JVM arguments, memory allocation, GC strategies, and process priority.
- **Mod Loaders & Resource Discovery** — Install Fabric, Quilt, Forge, and NeoForge. Search and install mods, modpacks, resource packs, shaders, and data packs from **Modrinth** and **CurseForge** (when an API key is configured), with unified list/card views, 8-row card pagination, disk image caching, and automatic dependency resolution.
- **Java Runtime Management** — Automatically detect installed Java runtimes, select a compatible version per instance, and download missing runtimes when needed.
- **Multi-Account Authentication** —
  - **Microsoft Account (OAuth 2.0 Device Code Flow)** — Uses official Microsoft Entra ID (`XboxLive.signin offline_access`), Xbox Live, XSTS, and Minecraft Services endpoints, including game ownership entitlement verification (`/entitlements/mcstore`).
  - **External Auth (Yggdrasil / Authlib-Injector)** — Supports user-configured community authentication servers.
  - **Offline Mode (Testing Only)** — Provided strictly for local single-player, offline, and development testing. It cannot be used to join online-mode official servers, and the UI encourages purchasing Minecraft.
- **Bilingual UI (i18n)** — Built-in Simplified Chinese (`zh-CN`), English (`en-US`), and **Follow System** language modes with live hot-switching.
- **Customization & Companion** — Image and video wallpapers with local library management, dynamic frosted glass UI tokens, smooth motion settings, and an optional in-app desktop companion preview.

## Microsoft Account Sign-In Status

The standard Microsoft → Xbox Live → XSTS → Minecraft Services OAuth 2.0 authentication flow is implemented in full (`src/NegiCraftLauncher.Core/Auth/MicrosoftAuthClient.cs`).

> **Note (`v0.9.3`):** Application registration approval with Mojang / Microsoft is currently **in progress**. Release builds shipped without a pre-approved `NCL_MS_CLIENT_ID` display an application-in-progress notice when clicking Microsoft sign-in. Developers and reviewers may supply an approved Client ID via environment variable or local `.env` file (`NCL_MS_CLIENT_ID`).

## Privacy & Security

NegiCraft Launcher is designed with user privacy and account safety as first principles:

- **No Telemetry or Tracking** — The launcher collects no analytics, usage metrics, or personal information.
- **No Password Handling for Microsoft Accounts** — Microsoft authentication uses the official OAuth 2.0 Device Code Flow directly against Microsoft and Mojang endpoints. The launcher never sees, handles, or stores Microsoft passwords.
- **Encrypted Token Storage** — Stored session tokens are protected at rest using **Windows DPAPI** (`ProtectedData`, scoped to the current user).
- **Direct Official Endpoints** — Authentication requests go strictly to `login.microsoftonline.com`, `user.auth.xboxlive.com`, `xsts.auth.xboxlive.com`, and `api.minecraftservices.com`. No credentials are transmitted to any third-party server or proxy.
- **Open Source & Auditable** — All source code is publicly available under the MIT License. See our full [Privacy Policy](PRIVACY.md).

## Release Scope & System Requirements

The **`v0.9.3`** release targets **Windows WPF only** as a **framework-dependent single-file executable** (no standalone desktop pet package is released in `v0.9.3`).

- **Requirement:** [.NET 10 Desktop Runtime (x64)](https://get.dot.net/10)

| Platform | OS Versions | Architecture | Status |
|----------|-------------|--------------|--------|
| Windows | 10 / 11 | `x64` | ✅ Supported (`v0.9.3` WPF Release) |
| macOS | Untested | `x64`, `arm64` | ⚠️ Experimental Avalonia source branch only |
| Linux | Untested | `x64`, `arm64` | ⚠️ Experimental Avalonia source branch only |

Windows 7 and 8 are not supported by .NET 10.

## Building from Source

Clone the repository and build with the **.NET 10 SDK** (a `global.json` is included):

```bash
git clone https://github.com/negichan/NegiCraft-Launcher.git
cd NegiCraft-Launcher
dotnet build NegiCraftLauncher.slnx
```

Run in development mode:

```bash
# Primary Windows WPF launcher
dotnet run --project src/NegiCraftLauncher.App

# Experimental Avalonia cross-platform branch
dotnet run --project src/NegiCraftLauncher.App.Avalonia
```

### Local Environment Configuration (Optional)

Copy `.env.example` to `.env` (already gitignored — **never commit `.env`**) or pass environment variables at build/runtime:

```env
# Optional: Microsoft Entra ID Client ID (approved for Minecraft authentication)
NCL_MS_CLIENT_ID=

# Optional: CurseForge API key for CurseForge browsing & search
CURSEFORGE_API_KEY=
```

### Publish (Framework-Dependent Single-File, Windows x64)

```bash
dotnet publish src/NegiCraftLauncher.App/NegiCraftLauncher.App.csproj ^
  -c Release -r win-x64 --no-self-contained -p:SelfContained=false ^
  -p:PublishSingleFile=true -p:DebugType=none -p:DebugSymbols=false
```

## Contributing

Bug reports, suggestions, and pull requests are welcome via [GitHub Issues](https://github.com/negichan/NegiCraft-Launcher/issues) and [Pull Requests](https://github.com/negichan/NegiCraft-Launcher/pulls).

## License

This project's source code is distributed under the [MIT License](LICENSE).

`libs/` contains a vendored copy of [MinecraftSkinRender](https://github.com/Coloryr/MinecraftSkinRender) (MIT License, with local modifications); see `libs/MinecraftSkinRender/LICENSE` and `VENDOR.md`.

## Third-Party Resources & Trademarks

- **Minecraft** is a trademark of Mojang Studios / Microsoft Corporation. Launcher icons for instances are custom isometric block illustrations rather than redistributed official `client.jar` textures.
- **Resource APIs:** [Modrinth](https://modrinth.com/) and [CurseForge](https://www.curseforge.com/) (when configured with an API key).
- **Optional Download Mirror:** [BMCLAPI](https://bmclapi2.bangbang93.com/) by **bangbang93**, offered alongside official Mojang download sources.
- **Loader Logos:** Fabric (FabricMC, MIT), NeoForge (NeoForged, Unlicense), Quilt (QuiltMC `art` repository, attributed). All trademarks belong to their respective owners.
- Full icon attribution is listed in `src/NegiCraftLauncher.Raster/Assets/ICONS-NOTICE.md`.
