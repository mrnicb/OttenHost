# Changelog

Alle relevanten Änderungen an **OttenHost** werden in dieser Datei dokumentiert.
Das Format basiert auf [Keep a Changelog](https://keepachangelog.com/de/1.1.0/), und die Versionierung folgt [Semantic Versioning](https://semver.org/).

## [0.2.1] - 2026-12-18

### Geändert
- **Einheitlicher dunkler Dialog (`DarkMessageDialog`):** Alle verbliebenen Standard-Windows-`MessageBox`-Dialoge in der gesamten App (inkl. Schließ-Bestätigung, Konfig-Editor, Blueprints, Cluster, Import/Erstellungs-Assistenten und Server-Aktionen) wurden auf einen einheitlichen dunklen Dialog mit Icon-Badge, `Enter`/`Esc`-Unterstützung, Scrollbereich sowie automatischem `Dispatcher`- und Owner-Fallback umgestellt.

### Behoben
- **Diagnose-Schwärzung erweitert (`DiagnosticsExportService`):** `SatisfactoryApiToken` sowie `RconPassword`-, `ApiToken`- und `SatisfactoryApiToken`-Startparameter werden beim Erstellen der Diagnose-ZIP zuverlässig redaktiert; automatisierte Tests prüfen zusätzlich `CurseForgeApiKey` und `SatisfactoryApiToken`.
- **Code-Bereinigung:** Ungenutzten XAML-Converter (`StringEqualsConverter`), verwaiste ViewModel-Properties (`GameFilters`, `SupportsPlayerManagement`, `Is7Dtd`/`IsPalworld`/`IsSatisfactory`/`IsMinecraft`) sowie veralteten Versionskommentar entfernt.

## [0.2.0] - 2026-12-18

### Hinzugefügt
- **Unterstützte Spiele (5 Built-in Provider + JSON-Manifeste):**
  - **ARK: Survival Ascended (ASA):** `GameUserSettings.ini` & `Game.ini`, Mods, Cross-ARK-Cluster, Source RCON, Peer-Port-Prüfung (`+2` Schritt).
  - **Palworld Dedicated Server:** `PalWorldSettings.ini` (inkl. `InvariantCulture` & verschachtelten Klammern), REST-API & Source RCON.
  - **7 Days to Die Dedicated Server:** `serverconfig.xml`, Telnet-Steuerung, Web-Admin-Integration.
  - **Minecraft (Vanilla, Paper/Purpur, Fabric, Forge, NeoForge, FTB):** Automatische Java-Runtime-Verwaltung (Temurin LTS 17 / 21 / 25 inkl. `UseCompactObjectHeaders`-Zwang für Java 25), CurseForge-`.zip`-Import, Direktstart über `java.exe`, `StandardInput`-Shutdown, `server.properties`-Editor, Welt-/Config-Migration und FTB-`startserver.bat`-Bootstrap.
  - **Satisfactory Dedicated Server:** Release/Experimental-Branch, `7777` (UDP+TCP) & `8888` (TCP), `Game.ini`/`Engine.ini`, optionale HTTPS-API.
- **Dashboard & Power-Tools:** Spiel-Reiter mit Online-Indikator, Live-Suche (Name, Spiel, Map, Cluster), Karten- vs. Tabellen-Ansicht, Bulk-Aktionen (*Alle starten*, *Alle stoppen*, *Alle sichern*, *Alle updaten*), 1-Klick **Server duplizieren** (Savegames standardmäßig abgewählt + freie Ports).
- **ASA Cross-ARK Cluster-Manager:** Dedizierte `Cluster`-Ansicht (`clusters.json`), Server-Zuordnung mit Config-Sync, gestaffeltes Starten/Stoppen/Updaten und 1-Klick Mod-/Blueprint-Rollout mit `.bak`.
- **Hybrid Mod-Manager:** ASA Mod-Liste mit Load-Order (`↑`/`↓`), Bulk-Paste, Offline-Katalog & optionalem CurseForge API-Key; Minecraft `mods/`-Verwaltung (`.jar` ↔ `.jar.disabled`).
- **Dual-Config-Editor & Blueprints:** Kategorisierter GUI-Editor + AvalonEdit Raw-Editor, `.bak`-Sicherung, Alt→Neu-Diff, Zwei-Wege-Profil-Sync, Online-Konfliktschutz und exportierbare Vorlagen.
- **Backups, Restore & Papierkorb:** Server-isolierte Backup-Ordner, ZIP-Eigentümerschaft (`ServerId` + Manifest), Restore-Mismatch-Schutz, Zeitpläne nach Intervall/Uhrzeit/Wochentag sowie Soft-Delete-Papierkorb (`TrashService`) mit Pfadschutz.
- **Live-Monitoring, Konsole & Automatisierung:** 60-Minuten CPU/RAM/Spieler-Verlaufscharts (`telemetry/*.jsonl`, 7-Tage-Rotation), Online-Spielerliste (Nachricht/Kick/Ban), Konsolen-Historie (`↑`/`↓`), farbliche Log-Level, Log-Export (`.txt`), Spieler-schonende Neustarts (`0 Spieler online`) und Windows-Firewall-Helfer.
- **Stabilität & Auslieferung:** Single-Instance-Mutex, System-Tray, Windows-Autostart, Process-Re-Attach, atomare JSON-Speicherung, GitHub Releases Auto-Updater (SHA-256-verifiziert) und Per-User Inno Setup Installer (`installer/OttenHost.iss`).
