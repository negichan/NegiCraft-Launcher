# Privacy Policy

**Effective Date:** December 27, 2026  
**Project:** NegiCraft Launcher (`https://github.com/negichan/NegiCraft-Launcher`)

> **Disclaimer:** NegiCraft Launcher is NOT an official Minecraft product and is NOT approved by or associated with Mojang Studios or Microsoft Corporation.

## 1. Data Collection

NegiCraft Launcher **does not** collect, transmit, or sell any telemetry, analytics, crash reports, usage metrics, or personal information to the developer or any third party.

All launcher data—including settings, account sessions, instance metadata, logs, and caches—is stored **exclusively on your local device** (`settings.json`, `accounts.json`, `instances.json`, downloaded tools, and managed Java under `%APPDATA%\NCL\`; logs and caches under `NCL/` next to the executable, or `%APPDATA%\NCL\` on read-only locations).

## 2. Microsoft Account Authentication

- Microsoft sign-in uses the official **OAuth 2.0 Device Code Flow** directly between your device and official Microsoft / Xbox Live / Mojang endpoints:
  - `https://login.microsoftonline.com/consumers/oauth2/v2.0/devicecode`
  - `https://login.microsoftonline.com/consumers/oauth2/v2.0/token`
  - `https://user.auth.xboxlive.com/user/authenticate`
  - `https://xsts.auth.xboxlive.com/xsts/authorize`
  - `https://api.minecraftservices.com/authentication/login_with_xbox`
  - `https://api.minecraftservices.com/entitlements/mcstore`
  - `https://api.minecraftservices.com/minecraft/profile`
- Requested OAuth scopes are limited to the minimum required: `XboxLive.signin` and `offline_access`.
- NegiCraft Launcher **never sees, handles, or stores your Microsoft password**.
- Resulting session and refresh tokens are stored locally on your device and encrypted at rest using **Windows DPAPI** (`ProtectedData`, scoped to your current Windows user account).
- You can remove a stored account at any time from the account menu inside the launcher, or by deleting `%APPDATA%\NCL\accounts.json`.

## 3. External Authentication & Offline Mode

- If you voluntarily configure a third-party authentication server (Yggdrasil / authlib-injector), authentication requests are sent directly to the server URL you provided.
- Offline mode is provided solely for local single-player, offline, and testing purposes. It generates a deterministic local UUID on your device and does not contact any external server.

## 4. Network Requests to Third-Party Services

When you use corresponding features, the launcher may communicate directly with:

- **Mojang / Microsoft** (`launchermeta.mojang.com`, `piston-meta.mojang.com`, `resources.download.minecraft.net`, etc.) for official game versions, libraries, and assets.
- **Modrinth** (`api.modrinth.com`) and **CurseForge** (`api.curseforge.com`, only when an API key is configured) for mod, modpack, resource pack, shader, and data pack metadata.
- **Optional Download Mirrors** (only when mirror sources are enabled): **BMCLAPI** (`bmclapi2.bangbang93.com`), **MCIM** (`mod.mcimirror.top`, for Modrinth/CurseForge API, CDN, and CurseForge modpack file lookup), **Alibaba Cloud Maven** (`maven.aliyun.com`), and **Tencent Cloud Maven** (`mirrors.cloud.tencent.com`).
- **Official Maven Fallback:** `repo.maven.apache.org`, `maven.fabricmc.net`, `maven.neoforged.net`, and `maven.minecraftforge.net` when mirror downloads fail or official sources are selected.
- **CNB** (`cnb.cool`) and **GitHub** (`github.com` / `api.github.com`, plus optional acceleration mirrors) solely for checking and downloading launcher updates.

Each external service is governed by its own privacy policy.

## 5. Data Retention & Deletion

Because no data is stored on any developer-operated server, you have full control over your data. Deleting `%APPDATA%\NCL\` (and any local `NCL/` folder) removes all launcher settings, logs, caches, downloaded tools, and stored tokens.

## 6. Children's Privacy

NegiCraft Launcher does not knowingly collect personal information from anyone, including children. Microsoft accounts for minors are managed directly under Microsoft's family and privacy controls.

## 7. Contact

If you have questions about this Privacy Policy, please open an issue at:  
https://github.com/negichan/NegiCraft-Launcher/issues
