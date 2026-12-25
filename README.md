**English** | [Deutsch](README.de.md)

<p align="center">
  <img src="docs/assets/banner.jpg" alt="OttenHost – Multi-Game Dedicated Server Manager" width="100%" />
</p>

# OttenHost

[![Latest Release](https://img.shields.io/github/v/release/mrnicb/OttenHost)](https://github.com/mrnicb/OttenHost/releases)
[![CI Build](https://img.shields.io/github/actions/workflow/status/mrnicb/OttenHost/ci.yml?branch=main&label=CI)](https://github.com/mrnicb/OttenHost/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/github/license/mrnicb/OttenHost)](LICENSE)
[![Platform](https://img.shields.io/badge/.NET-10%20%7C%20Windows-512BD4)](https://dotnet.microsoft.com/download/dotnet/10.0)

## Development Note
This project was developed extensively with AI assistance, iteratively tested, and validated against real game-server setups.

**OttenHost** is a modern multi-game dedicated server manager for Windows (`.NET 10` / WPF) featuring a bilingual dark-theme UI (**English & German**, live switching without restart), zero-setup SteamCMD & Java management, non-destructive server import, and an extensible game-definition architecture.

## Screenshots

### Dashboard & Redesigned Sidebar (`v0.6.0`)
![OttenHost Dashboard](docs/screenshots/dashboard.png)

### Server Detail View (Hero Header & Settings)
![OttenHost Server Detail](docs/screenshots/server-detail.png)

### Dual Config Editor (GUI & Raw)
![OttenHost Config Editor](docs/screenshots/config-editor.png)

### Backups & Archived Servers (`.tar.zst` / `.zip`)
![OttenHost Backups & Archives](docs/screenshots/backups.png)

### ASA Cross-ARK Cluster Manager
![OttenHost Cluster Manager](docs/screenshots/clusters.png)

### Appearance & Live Theme System
![OttenHost Themes & Settings](docs/screenshots/settings-themes.png)

## Supported Games
- **ARK: Survival Ascended (ASA)** – SteamCMD `2430930`, `GameUserSettings.ini` & `Game.ini`, all 12 official maps (`_WP`) + free custom input, Cross-ARK Cluster Manager, hybrid mod manager, Source RCON
- **Palworld Dedicated Server** – SteamCMD `2394010`, `PalWorldSettings.ini`, REST API & Source RCON
- **7 Days to Die Dedicated Server** – SteamCMD `294420`, `serverconfig.xml`, Telnet & Web Admin
- **Minecraft (CurseForge / Modpacks / Vanilla)** – Temurin LTS Java 17/21/25 auto-download, Forge/NeoForge/Fabric/Paper/FTB bootstrap, `server.properties`, `mods/` toggle (`.jar` ↔ `.jar.disabled`), world migration & Source RCON
- **Satisfactory Dedicated Server** – SteamCMD `1690800` (Release / Experimental), `7777` (UDP+TCP) & `8888` (TCP), `Game.ini`/`Engine.ini`, HTTPS API
- **Extensible:** Add custom games via JSON manifests in `%LocalAppData%\OttenHost\games\` (sample: [`games/example-valheim.json.sample`](games/example-valheim.json.sample)) or via a C# `IGameDefinition`

## Highlights
- **Dashboard Power Tools:** Game tabs, live search (sidebar & dashboard), card ↔ table view toggle, sorting & pinning, staggered bulk actions (*Start / Stop / Backup / Update All*), live SteamCMD progress & 1-click **Duplicate Server**
- **Fluent Dark Redesign & Dynamic Themes (`v0.6.0`):** 6 curated dark presets (*Midnight, Obsidian Carbon, Emerald Modpack, Crimson Forge, Amethyst Dusk, Nordic Frost*) plus **Custom Theme Editor** with quick-swatches, validated `#RRGGBB` hex inputs, WCAG contrast protection, live switching without restart, and modern Toggle-Switches
- **Hybrid Game-Icon System (`v0.6.0`):** Custom per-server icons, automatic Minecraft `server-icon.png`, lazy cached official Steam artwork (`cache/icons/`), and crisp WPF vector fallbacks
- **Server Archiving (`.tar.zst` & `.zip`):** Background archiving with **Full** / **Compact** modes, Zstandard compression, progress banner, cancellation with `.tmp` cleanup, and DPAPI-safe manifests
- **Universal Server Import:** ASAM folders, Steam client installs (`steamapps\common`) & CurseForge `.zip` archives (*In-Place* or *Copy*)
- **Dual Config Editor & Blueprints:** Virtualized GUI + raw syntax editor with live validation, `.bak` backups, old → new diff, two-way profile sync & JSON templates
- **ASA Clusters & Mod Manager:** Cross-ARK assignment, staggered cluster operations, mod/blueprint sync, ASA load order, offline/CurseForge metadata & Minecraft `.jar` drag & drop
- **Backups & Trash:** Isolated backup directories per `ServerId`, disk-space checks, atomic `.zip.tmp` writes, restore mismatch warnings, schedules & soft-delete Trash bin
- **Live Monitoring, Watchdog & Player Admin:** 60-minute CPU/RAM/player history charts, opt-in **Hang-Watchdog** (parallel protocol probes & crash-loop integration), live player list (message/kick/ban), console command history (`↑`/`↓`), color-coded log levels & `.txt` export
- **Automation & Windows Integration:** "Only restart when 0 players online", crash-loop protection, single-instance mutex, system tray, process re-attach, Windows Firewall rules (UDP/TCP), Discord webhook/bot & live **EN / DE** language switching

## Installation & Delivery
1. **Portable Single-File EXE:** Download `OttenHost.exe` from [GitHub Releases](https://github.com/mrnicb/OttenHost/releases) and launch it directly (no manual .NET installation required).
   - Default data path: `%LocalAppData%\OttenHost`
   - Portable mode: Create an empty `data` folder or `portable.flag` file next to `OttenHost.exe` (or pass `--portable`)
2. **Windows Installer (`OttenHost-Setup.exe`):** Per-user install via [Inno Setup](installer/OttenHost.iss) to `%LocalAppData%\Programs\OttenHost` so the built-in GitHub auto-updater (SHA-256 verified) can replace the executable without a UAC prompt.

> **Windows SmartScreen Note:** Unsigned community builds may trigger a SmartScreen warning (*"Windows protected your PC"*) on first launch. After verifying the hash against `SHA256SUMS.txt` from the GitHub release, click *"More info → Run anyway"* to launch.

## Development, Build & Tests

Prerequisite: [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (Windows x64).

```powershell
# Build solution in Release mode
dotnet build OttenHost.sln -c Release

# Run unit tests
dotnet test OttenHost.sln -c Release --no-build

# Publish single-file executable -> publish\win-x64\OttenHost.exe
dotnet publish src\OttenHost.App\OttenHost.App.csproj -p:PublishProfile=win-x64-singlefile
```

## Security & Credentials
In installed mode, passwords, API keys, tokens, and `ExtraLaunchArgs` are encrypted locally using Windows DPAPI (`CurrentUser`). This protects against other Windows accounts and offline file access, but not against processes already running under the same Windows user context. In portable mode (`./data`), credentials intentionally remain plaintext so the folder can be moved between PCs.

## License
Released under the [MIT License](LICENSE).
