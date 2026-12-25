<img src="src/NegiCraftLauncher.App.Avalonia/Assets/app.png" alt="NegiCraft Launcher" width="80" />

# NegiCraft Launcher

NegiCraft Launcher (NCL for short) is a good-looking, elegant, slightly goofy launcher for Minecraft: Java Edition.

![License](https://img.shields.io/badge/license-MIT-green?style=flat-square)
![Platform](https://img.shields.io/badge/platform-Windows-blue?style=flat-square)
![.NET](https://img.shields.io/badge/.NET-10-512BD4?style=flat-square&logo=dotnet&logoColor=white)

**English** · [简体中文](README.zh-CN.md)

## Features

* **Instance & Version Management**: Download official Minecraft versions and manage multiple isolated instances with a customizable game directory.
* **Mod Loaders & Downloads**: Install Fabric, Quilt, Forge and NeoForge, download mods from Modrinth, and import or export Modrinth / CurseForge modpacks.
* **Java Runtime Management**: Automatically detect installed Java runtimes and download a compatible Java runtime when needed.
* **Multi-Account Support**: Offline accounts with skin/avatar preview, and Microsoft account sign-in via OAuth 2.0 Device Code Flow (requires a Mojang-approved Client ID).
* **Customization & Desktop Pet**: Custom image and video backgrounds with a local wallpaper library, motion settings, and a desktop pet companion.

### Built with

.NET 10 (C#), WPF and Avalonia.

## Getting Started

Build and run from source using the commands below. Running the launcher requires the [.NET 10 Desktop Runtime](https://get.dot.net/10).

| Platform | Versions | Architectures | Status |
|----------|----------|---------------|--------|
| Windows | 10 / 11 | `x64` | ✅ Supported (WPF UI) |
| macOS | Untested | `x64`, `arm64` | ⚠️ Avalonia branch only |
| Linux | Untested | `x64`, `arm64` | ⚠️ Avalonia branch only |

Windows 7 and 8 are not supported because .NET 10 does not support them. macOS and Linux support is only present as code branches and has never been run outside Windows — compiling does not guarantee it launches.

## Development and Contributing

Clone the repository and build with the **.NET 10 SDK** (a `global.json` is included):

```bash
git clone https://github.com/negichan/NegiCraft-Launcher.git
cd NegiCraft-Launcher
dotnet build NegiCraftLauncher.slnx
```

Run the desktop launcher in development mode:

```bash
# Primary Windows WPF launcher
dotnet run --project src/NegiCraftLauncher.App

# Avalonia branch (experimental cross-platform UI)
dotnet run --project src/NegiCraftLauncher.App.Avalonia
```

Feel free to open an [Issue](https://github.com/negichan/NegiCraft-Launcher/issues) or submit a [Pull Request](https://github.com/negichan/NegiCraft-Launcher/pulls) if you find a bug or have an idea.

## License

> NOT AN OFFICIAL MINECRAFT PRODUCT. NOT APPROVED BY OR ASSOCIATED WITH MOJANG OR MICROSOFT.

This project's source code is distributed under the [MIT License](LICENSE).

`libs/` contains a vendored copy of [MinecraftSkinRender](https://github.com/Coloryr/MinecraftSkinRender) (MIT license, with local modifications); see `libs/MinecraftSkinRender/LICENSE` and `VENDOR.md`.

## Third-Party Resources & Credits

Icons in the UI are not all drawn by this project (full details in `src/NegiCraftLauncher.Raster/Assets/ICONS-NOTICE.md`):

- **Download mirror**: [BMCLAPI](https://bmclapi2.bangbang93.com/) by **bangbang93** is available as an optional community mirror alongside official Mojang download sources.
- **Isometric block icons** (`block_*.png`, 18 images: grass block, stone, TNT, anvil, etc.) come from **[ccVaults](https://ccvaults.com/)** (by ccLeaf), bundled at their original 1024×1024 resolution. These images are **not freely licensed** — ccLeaf retains all rights and its terms prohibit scraping and redistribution. They are included per the maintainer's decision on 2026-10-20 with attribution here; deleting these files falls back to self-drawn icons.
- **Loader logos**: Fabric from FabricMC (MIT), NeoForge from NeoForged (Unlicense), Quilt from QuiltMC's `art` repository (unlicensed, attributed). Trademarks belong to their respective owners.
- Block shapes and textures are Minecraft artwork, copyrighted by Mojang / Microsoft.
