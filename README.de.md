[English](README.md) | **Deutsch**

<p align="center">
  <img src="docs/assets/banner.jpg" alt="OttenHost – Multi-Game Dedicated Server Manager" width="100%" />
</p>

# OttenHost

[![Latest Release](https://img.shields.io/github/v/release/mrnicb/OttenHost)](https://github.com/mrnicb/OttenHost/releases)
[![CI Build](https://img.shields.io/github/actions/workflow/status/mrnicb/OttenHost/ci.yml?branch=main&label=CI)](https://github.com/mrnicb/OttenHost/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/github/license/mrnicb/OttenHost)](LICENSE)
[![Platform](https://img.shields.io/badge/.NET-10%20%7C%20Windows-512BD4)](https://dotnet.microsoft.com/download/dotnet/10.0)

## Hinweis zur Entwicklung
Dieses Projekt wurde maßgeblich KI-gestützt entwickelt, iterativ getestet und auf realen Game-Server-Setups erprobt.

**OttenHost** ist ein moderner Multi-Game Dedicated Server Manager für Windows (`.NET 10` / WPF) mit zweisprachiger Dark-Theme-UI (**Deutsch & Englisch**, Live-Umschaltung ohne Neustart), Zero-Setup für SteamCMD & Java, verlustfreiem Server-Import und erweiterbarer Spiel-Architektur.

## Screenshots (`v0.8.0`)

| | |
| :---: | :---: |
| ![OttenHost Dashboard](docs/screenshots/dashboard.png)<br>**Dashboard & Sidebar** | ![OttenHost Server-Detailansicht](docs/screenshots/server-detail.png)<br>**Server-Detailansicht (Hero-Header & Einstellungen)** |
| ![OttenHost Config-Editor](docs/screenshots/config-editor.png)<br>**Dual-Config-Editor (GUI & Raw)** | ![OttenHost Backups & Archiv](docs/screenshots/backups.png)<br>**Backups & Archivierte Server (`.tar.zst` / `.zip`)** |
| ![OttenHost Cluster-Manager](docs/screenshots/clusters.png)<br>**ASA Cross-ARK Cluster-Manager** | ![OttenHost Themes & Einstellungen](docs/screenshots/settings-themes.png)<br>**Erscheinungsbild & Live-Theme-System** |

## Unterstützte Spiele
- **ARK: Survival Ascended (ASA)** – SteamCMD `2430930`, `GameUserSettings.ini` & `Game.ini`, alle 12 offiziellen Maps (`_WP`) + freie Eingabe, Cross-ARK-Cluster-Manager, Hybrid Mod-Manager, Source RCON
- **Palworld Dedicated Server** – SteamCMD `2394010`, `PalWorldSettings.ini`, REST-API & Source RCON
- **7 Days to Die Dedicated Server** – SteamCMD `294420`, `serverconfig.xml`, Telnet & Web-Admin
- **Minecraft (CurseForge / Modpacks / Vanilla)** – Temurin LTS Java 17/21/25 Auto-Download, Forge/NeoForge/Fabric/Paper/FTB-Bootstrap, `server.properties`, `mods/`-Toggle (`.jar` ↔ `.jar.disabled`), Welt-Migration & Source RCON
- **Satisfactory Dedicated Server** – SteamCMD `1690800` (Release / Experimental), `7777` (UDP+TCP) & `8888` (TCP), `Game.ini`/`Engine.ini`, HTTPS-API
- **ArcaneMP** (`arcanemp`) – `server.json`, optionales HTTP-Status-Polling (`TCP 27016`), CurseForge-Mod-IDs, Hinweis zu optionalem MySQL 8.x / MariaDB 10.6+ (für Foundations), `server-token`-Schutz per Windows-DPAPI & Diagnose-Schwärzung
- **Valheim Dedicated Server** – SteamCMD `896660`, automatische Game-/Peer-/Query-Port-Reservierung & lokale Weltsicherung
- **V Rising Dedicated Server** – SteamCMD `1829350`, `ServerHostSettings.json`, Source RCON & PersistentData-Saves
- **Project Zomboid Dedicated Server** – SteamCMD `380870`, `servertest.ini`, Source RCON & Steam-Workshop-Mods
- **Enshrouded Dedicated Server** – SteamCMD `2278520`, `enshrouded_server.json` & lokale Savegame-Sicherung
- **Rust Dedicated Server** – SteamCMD `258550`, `server.cfg`, Source RCON & prozedurale Weltgenerierung
- **Erweiterbar:** Eigene Spiele per JSON-Manifest unter `%LocalAppData%\OttenHost\games\` (Vorlage: [`games/example-valheim.json.sample`](games/example-valheim.json.sample)) oder als C#-`IGameDefinition`

## Highlights
- **Capability-System (`v0.8.0`):** Jedes Spiel deklariert seine Fähigkeiten – OttenHost blendet pro Spiel automatisch nur unterstützte Tabs, Buttons, Einstellungen und Config-Schemas ein
- **SteamCMD-Staging-Cache mit Delta-Sync (`v0.8.0`):** Serverdateien einmal pro Steam-AppID zentral herunterladen und per lokalem Delta-Sync auf beliebig viele Instanzen verteilen
- **Dashboard Power-Tools:** Spiel-Reiter, Live-Suche (Sidebar & Dashboard), Karten- ↔ Tabellen-Ansicht, Sortierung & Anpinnen, gestaffelte Bulk-Aktionen (*Alle starten / stoppen / sichern / updaten*), Live-SteamCMD-Fortschritt & 1-Klick **Server duplizieren**
- **Fluent-Dark-Design & Live-Themes:** 6 dunkle Presets (*Midnight, Obsidian Carbon, Emerald Modpack, Crimson Forge, Amethyst Dusk, Nordic Frost*) plus **Benutzerdefinierter Farbeditor** mit Quick-Swatches, validiertem `#RRGGBB`-Hex-Feld, WCAG-Kontrastschutz, Live-Wechsel ohne Neustart & modernen Toggle-Switches
- **Hybrides Game-Icon-System:** Eigene Server-Icons, automatisches Minecraft-`server-icon.png`, lazy gecachte offizielle Steam-Artworks (`cache/icons/`) und scharfe WPF-Vektor-Fallbacks
- **Server-Archivierung (`.tar.zst` & `.zip`):** Hintergrund-Archivierung im **Vollständig**- oder **Kompakt**-Modus mit Zstandard-Kompression, Fortschrittsbalken, Abbrechen inkl. `.tmp`-Cleanup und DPAPI-sicherem Manifest
- **Universeller Server-Import:** ASAM-Ordner, Steam-Client-Installationen (`steamapps\common`) & CurseForge-`.zip`s (wählbar *In-Place* oder *Kopie*)
- **Dual-Config-Editor & Blueprints:** Virtualisierter GUI- + Raw-Syntax-Editor mit Live-Validierung, `.bak`-Sicherung, Alt→Neu-Diff, Zwei-Wege-Profil-Sync & JSON-Vorlagen
- **ASA-Cluster & Mod-Manager:** Cross-ARK-Zuordnung, gestaffelter Cluster-Betrieb, Mod-/Blueprint-Sync, ASA Load-Order, Offline-/CurseForge-Metadaten & Minecraft `.jar` Drag & Drop
- **Backups & Papierkorb:** Isolierte Backup-Ordner pro `ServerId`, Speicherplatzprüfung, atomares `.zip.tmp`-Schreiben, Restore-Mismatch-Warnung, Zeitpläne & sicherer Soft-Delete-Papierkorb
- **Live-Monitoring, Watchdog & Spieler-Admin:** 60-Minuten CPU/RAM/Spieler-Verlaufscharts, opt-in **Hang-Watchdog** (parallele Protokoll-Pings & Crash-Loop-Integration), Live-Spielerliste (Nachricht/Kick/Ban), Konsolen-Historie (`↑`/`↓`), farbliche Log-Level & `.txt`-Export
- **Automatisierung & Windows-Integration:** „Nur bei 0 Spielern neu starten“, Crash-Loop-Schutz, Single-Instance-Mutex, System-Tray, Process-Re-Attach, Windows-Firewall (UDP/TCP), Discord Webhook/Bot & Live-Sprachwechsel (**DE / EN**)

## Installation & Auslieferung
1. **Portable Single-File EXE:** `OttenHost.exe` aus den [GitHub Releases](https://github.com/mrnicb/OttenHost/releases) herunterladen und starten (keine manuelle .NET-Installation nötig).
   - Standard-Datenpfad: `%LocalAppData%\OttenHost`
   - Portabler Modus: Leeren Ordner `data` oder Datei `portable.flag` neben `OttenHost.exe` anlegen (oder `--portable` übergeben)
2. **Windows-Installer (`OttenHost-Setup.exe`):** Per-User-Installation über [Inno Setup](installer/OttenHost.iss) nach `%LocalAppData%\Programs\OttenHost` – damit funktioniert der eingebaute GitHub-Auto-Updater (SHA-256-verifiziert) ohne Admin-/UAC-Prompt.

> **Hinweis zu Windows SmartScreen:** Unsignierte Community-Builds können beim ersten Start eine SmartScreen-Meldung (*„Der Computer wurde durch Windows geschützt“*) auslösen. Über *„Weitere Informationen → Trotzdem ausführen“* lässt sich die Datei nach Prüfung der `SHA256SUMS.txt` aus dem GitHub-Release sicher starten.

## Entwicklung, Build & Tests

Voraussetzung: [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (Windows x64).

```powershell
# Solution im Release-Modus bauen
dotnet build OttenHost.sln -c Release

# Unit-Tests ausführen
dotnet test OttenHost.sln -c Release --no-build

# Single-File Executable erstellen -> publish\win-x64\OttenHost.exe
dotnet publish src\OttenHost.App\OttenHost.App.csproj -p:PublishProfile=win-x64-singlefile
```

## Sicherheit & Zugangsdaten
Im installierten Modus werden Passwörter, API-Keys, Tokens (inkl. `server-token`) und `ExtraLaunchArgs` lokal per Windows-DPAPI (`CurrentUser`) verschlüsselt – inklusive nicht-destruktivem Fallback, sodass auf anderen Maschinen/Konten nicht entschlüsselbare `dpapi1:`-Werte beim Speichern erhalten bleiben, bis sie neu eingegeben werden. Das schützt vor anderen Windows-Benutzern und Offline-Dateizugriff, jedoch nicht vor Prozessen, die bereits im selben Windows-Benutzerkontext laufen. Im portablen Modus (`./data`) werden Zugangsdaten zugunsten der Portabilität bewusst unverschlüsselt gespeichert (mit sichtbarem Warnhinweis in den Einstellungen).

## Lizenz
Veröffentlicht unter der [MIT-Lizenz](LICENSE).
