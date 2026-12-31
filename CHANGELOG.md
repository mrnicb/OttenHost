# Changelog

Alle relevanten Änderungen an **OttenHost** werden in dieser Datei dokumentiert.
Das Format basiert auf [Keep a Changelog](https://keepachangelog.com/de/1.1.0/), und die Versionierung folgt [Semantic Versioning](https://semver.org/).

## [0.8.0] - 2026-12-31

### English
- **Capability-Driven `IGameDefinition` Architecture (`GameCapabilities`):** Introduced a declarative `GameCapabilities` flags/descriptor model on `IGameDefinition` (covering SteamCMD support, RCON/Telnet/HTTP remote admin, config editor formats, CurseForge/Steam Workshop mods, clustering, backups, and staging). Refactored `ServerDetailView`, `DashboardView`, `NewServerWizardWindow`, `ConfigEditorViewModel`, and `MainViewModel` to drive visibility, actions, and defaults from game capabilities instead of hardcoded game-ID checks.
- **New ArcaneMP Integration:** Added full **ArcaneMP** dedicated server support (`ArcaneMpGameDefinition`), including a new `JsonConfigAdapter` for nested `server.json` editing, DPAPI-encrypted `server-token` storage with automatic secret masking and `DiagnosticsExportService` redaction, `mod.curseforge.mods` integration, optional HTTP status API polling on TCP `27016` (`ArcaneMpHttpStatusClient`), user-data protection for `data/` and `resources/` during updates/backups/archives, and an optional MySQL/MariaDB Foundations setup hint.
- **5 New Tier-1 SteamCMD Games:** Added built-in game definitions, config schemas, default ports, verified SteamCMD AppIDs, crisp vector fallback icons (`GameIcons.xaml` & `GameIconBadge`), artwork resolution, and central SteamCMD staging cache support for **Valheim** (`896660`), **V Rising** (`1829350`), **Project Zomboid** (`380870`), **Enshrouded** (`2278520`), and **Rust** (`258550`) — bringing OttenHost to 11 built-in games.
- **Expanded Unit Test Coverage:** Added comprehensive test suites for `GameCapabilitiesTests`, `ArcaneMpGameDefinitionTests`, `JsonConfigAdapterTests`, and `ArcaneMpHttpStatusClientTests`, and extended `DiagnosticsExportServiceTests` to verify `server-token` and JSON/DPAPI secret redaction.

### Deutsch
- **Capability-gesteuerte `IGameDefinition`-Architektur (`GameCapabilities`):** Neues deklaratives `GameCapabilities`-Modell auf `IGameDefinition` (u. a. SteamCMD-Unterstützung, RCON/Telnet/HTTP-Fernverwaltung, Config-Editor-Formate, CurseForge-/Steam-Workshop-Mods, Clustering, Backups und Staging). `ServerDetailView`, `DashboardView`, `NewServerWizardWindow`, `ConfigEditorViewModel` und `MainViewModel` steuern Sichtbarkeit, Aktionen und Standardwerte nun direkt über Spiel-Capabilities statt fest kodierter Spiel-ID-Prüfungen.
- **Neue ArcaneMP-Integration:** Vollständige Unterstützung für **ArcaneMP**-Dedicated-Server (`ArcaneMpGameDefinition`) inkl. neuem `JsonConfigAdapter` für verschachteltes `server.json`-Editing, DPAPI-verschlüsselter Speicherung von `server-token` mit automatischer Maskierung und Schwärzung im `DiagnosticsExportService`, `mod.curseforge.mods`-Unterstützung, optionaler HTTP-Status-API-Abfrage auf TCP `27016` (`ArcaneMpHttpStatusClient`), Nutzerdatenschutz für `data/` und `resources/` bei Updates/Backups/Archiven sowie optionalem MySQL/MariaDB-Foundations-Hinweis.
- **5 neue Tier-1-SteamCMD-Spiele:** Eingebaute Spieldefinitionen, Config-Schemas, Standard-Ports, verifizierte SteamCMD-AppIDs, scharfe Vektor-Fallback-Icons (`GameIcons.xaml` & `GameIconBadge`), Artwork-Auflösung und Unterstützung für den zentralen SteamCMD-Staging-Cache für **Valheim** (`896660`), **V Rising** (`1829350`), **Project Zomboid** (`380870`), **Enshrouded** (`2278520`) und **Rust** (`258550`) — damit unterstützt OttenHost nun 11 Spiele direkt ab Werk.
- **Erweiterte Unit-Test-Abdeckung:** Neue Testsuiten `GameCapabilitiesTests`, `ArcaneMpGameDefinitionTests`, `JsonConfigAdapterTests` und `ArcaneMpHttpStatusClientTests` sowie erweiterte `DiagnosticsExportServiceTests` zur Absicherung der `server-token`- und JSON-/DPAPI-Schwärzung.

## [0.7.0] - 2026-12-28

### English
- **SteamCMD Staging Cache Management & Disk-Space Preflight (`DiskSpacePreflightService`):** Added a staging cache panel in **Settings** (`cache/steam-staging/`) with live asynchronous size calculation, refresh (`F5` / button), safe cleanup (guarding against active SteamCMD/staging/install/update operations, read-only files, symlinks, and protected system/root paths), and freed-space confirmation toast. Added non-blocking disk-space preflight warnings (`DarkMessageDialog`) before manual single/bulk backups, Full/Compact server archiving, and SteamCMD installs/updates (New Server Wizard, single-server updates, dashboard bulk/staging updates, and cluster updates).
- **Global Keyboard Shortcuts & Live Uptime:** Added `Ctrl+K` (expands collapsed sidebar if needed and focuses sidebar search), `Ctrl+N` (New Server Wizard), `Ctrl+,` (Settings), and `F5` (refreshes views, port conflicts, backups, archives, trash, and staging cache size). Added live server uptime (`ServerRuntimeState.FormatUptime`) on Dashboard server cards and Server Detail headers, refreshed on every monitoring tick.
- **Monitoring Chart Stats & Console Quick-Filters:** `TelemetryChartControl` now displays a compact **Min / Avg / Peak** summary footer (`TelemetryStats.Compute`) with unit suffixes (`%`, `MB`, player count) and a localized empty-state hint. Added quick-filter pills (**All**, **Warn / Error**, **RCON / System**) in **Console**, multi-line selection (`Extended`), and `Ctrl+C` / **Copy** clipboard support with toast feedback.
- **100% DE/EN Dialog & Wizard Localization + Async-Void Hardening:** Completed German and English localization across all remaining dialogs, wizards, and cluster prefixes (`ServerImportWizard`, `MinecraftLoaderInstallDialog`, `PermanentDeleteDialog`, `Save/Apply/EditBlueprintDialog`, `MinecraftMigrationDialog`, `OnlineSaveConfirmDialog`, `ConfirmActionDialog`, `DuplicateServerDialog`, `ClustersView`) — reaching 887 synchronized DE/EN keys with 100% key and placeholder parity. Wrapped `async void` click handlers in `ServerImportWizardWindow` and `MinecraftLoaderInstallDialog` with safe `try/catch` error dialogs.
- **Architecture Refactoring, Reliability & CI/Test Hardening:** Split `MainViewModel` into 5 cohesive partial files and `ServerProcessManager` into 4 partial files with 100% API and binding parity. Added `QueryFullProcessImageNameW` fallback in `WindowsPortProcessInspector`, replaced `.Result` in `JavaRuntimeService.ProbeJavaMajorVersion`, updated CI/Release workflows to Node 24 actions (`actions/checkout@v7`, `actions/setup-dotnet@v6`), hardened concurrency/re-attach tests (`HangWatchdogTests`, `SafetyAndRestartHotfixTests`), and added `DiskSpacePreflightServiceTests` & `UxMetricsAndFormattingTests`.

### Deutsch
- **SteamCMD-Staging-Cache-Verwaltung & Speicherplatz-Vorabprüfung (`DiskSpacePreflightService`):** Neuer Bereich in den **Einstellungen** für den SteamCMD-Staging-Cache (`cache/steam-staging/`) mit asynchroner Größenberechnung, Aktualisierung (`F5` / Button), sicherem Leeren (Sperre bei aktiven SteamCMD-/Staging-/Installations-/Update-Vorgängen, Behandlung schreibgeschützter Dateien & Symlinks, Schutz vor System-/Root-Pfaden) sowie Toast mit freigegebenem Speicherplatz. Nicht-blockierende Speicherplatz-Vorabwarnungen (`DarkMessageDialog`) vor manuellen Einzel-/Bulk-Backups, vollständigen/kompakten Server-Archivierungen sowie SteamCMD-Installationen und -Updates (Neuer-Server-Assistent, Einzel-Updates, Dashboard-Bulk-/Staging-Updates und Cluster-Updates).
- **Globale Tastenkürzel & Live-Laufzeit:** Neue Shortcuts `Strg+K` (klappt bei Bedarf die Sidebar aus und fokussiert die Suche), `Strg+N` (Neuer Server), `Strg+,` (Einstellungen) sowie `F5` (aktualisiert Ansichten, Port-Konflikte, Backups, Archive, Papierkorb und Staging-Cache-Größe). Live-Laufzeitanzeige (`ServerRuntimeState.FormatUptime`) auf Dashboard-Karten und im Server-Detail-Header mit automatischer Aktualisierung im Monitoring-Takt.
- **Monitoring-Statistiken & Konsolen-Schnellfilter:** `TelemetryChartControl` zeigt nun eine kompakte **Min / Ø / Peak**-Fußzeile (`TelemetryStats.Compute`) mit Einheiten (`%`, `MB`, Spielerzahl) und lokalisiertem Wartetext. Die **Konsole** bietet jetzt Schnellfilter-Pills (**Alle**, **Warn / Fehler**, **RCON / System**), Mehrfachauswahl (`Extended`) sowie `Strg+C` / **Kopieren** in die Zwischenablage inkl. Toast-Rückmeldung.
- **100 % DE/EN-Lokalisierung aller Dialoge/Assistenten & Async-Void-Härtung:** Vollständige deutsche und englische Lokalisierung aller verbliebenen Dialoge, Assistenten und Cluster-Präfixe (`ServerImportWizard`, `MinecraftLoaderInstallDialog`, `PermanentDeleteDialog`, `Save/Apply/EditBlueprintDialog`, `MinecraftMigrationDialog`, `OnlineSaveConfirmDialog`, `ConfirmActionDialog`, `DuplicateServerDialog`, `ClustersView`) — 887 synchronisierte DE/EN-Keys mit 100 % Key- und Platzhalter-Parität. `async void`-Klickhandler in `ServerImportWizardWindow` und `MinecraftLoaderInstallDialog` wurden mit `try/catch` und `DarkMessageDialog` abgesichert.
- **Architektur-Refactoring, Stabilität & CI-/Test-Härtung:** Aufteilung von `MainViewModel` in 5 kohäsive Partial-Dateien und `ServerProcessManager` in 4 Partial-Dateien bei 100 % API- und Binding-Parität. Neuer `QueryFullProcessImageNameW`-Fallback in `WindowsPortProcessInspector`, Entfernung von `.Result` in `JavaRuntimeService.ProbeJavaMajorVersion`, Upgrade der GitHub-Actions-Workflows auf Node 24 (`actions/checkout@v7`, `actions/setup-dotnet@v6`), Härtung zeitkritischer Tests (`HangWatchdogTests`, `SafetyAndRestartHotfixTests`) sowie neue Testsuiten (`DiskSpacePreflightServiceTests`, `UxMetricsAndFormattingTests`).

## [0.6.5] - 2026-12-26

### English
- **Direct World Selection After ZIP Import (`WorldImportService`):** Selecting a CurseForge/modpack ZIP in the import wizard now opens an inline configuration & optional world selection step right inside the wizard — choose between generating a fresh world, copying from an existing Minecraft server (with optional config/whitelist/ops merge), selecting a world folder, extracting a world ZIP, or restoring from an existing backup ZIP (with strict Zip-Slip protection and automatic `level-name` sync).
- **Preserve Target Server Name on Import & World Migration:** `MinecraftMigrationService` (`PreserveTargetServerName = true`) and `WorldImportService` no longer overwrite the new server's display name or `motd` with a source server's name or backup configs. `ServerPathGuard.EnsureUniqueServerName` prevents name collisions across new and imported servers (appending ` (Import)` when needed).
- **Automatic RCON Activation & Collision-Free Ports:** `PortConflictService.EnsureRconAndConflictFreePorts` now enables RCON/Telnet automatically for supported games (Minecraft, ARK: Survival Ascended, Palworld, 7 Days to Die), generates a secure password when empty, allocates collision-free RCON/Telnet ports (including after imports/migrations), and writes lowercase booleans (`enable-rcon=true`) to `server.properties`.
- **Unified Icons Across All Views (`GameArtworkService` & `GameIconBadge`):** Consolidated icon resolution into a single central `ResolveBadgeIcon` pipeline with cached in-memory `.exe` icon extraction and game-level local executable fallbacks (never leaking another server's custom or world icon), wired consistently across `MainWindow` (groups and server rows), `DashboardView` (cards and table), `ServerDetailView`, `BackupsView` (backups and archived servers), `TrashView`, `ClustersView`, `NewServerWizardWindow`, and `ServerImportWizardWindow`.
- **Localization & Tests:** Added synchronized DE/EN strings (`LocalizationTests` 100% key parity) and new unit tests in `WorldImportRconAndIconsTests`.

### Deutsch
- **Direkte Weltauswahl nach ZIP-Auswahl (`WorldImportService`):** Nach Auswahl einer CurseForge-/Modpack-ZIP im Import-Assistenten erscheint direkt im nächsten Schritt eine optionale Weltauswahl: neue Welt generieren, Welt aus vorhandenem Minecraft-Server übernehmen (optional inkl. Whitelist/Ops/wichtiger `server.properties`-Keys), Welt-Ordner wählen, Welt-ZIP entpacken oder aus einer bestehenden Backup-ZIP wiederherstellen (inkl. Zip-Slip-Schutz und automatischem `level-name`-Sync).
- **Servername beim Import & bei Welt-Übernahme schützen:** `MinecraftMigrationService` (`PreserveTargetServerName = true`) und `WorldImportService` überschreiben den Anzeigenamen bzw. das `motd` des neuen Servers nicht mehr mit dem Namen des Quell-Servers oder aus Backup-Configs. `ServerPathGuard.EnsureUniqueServerName` verhindert Namenskollisionen (z. B. ` (Import)`).
- **Automatische RCON-Aktivierung & kollisionsfreie Ports:** `PortConflictService.EnsureRconAndConflictFreePorts` aktiviert RCON/Telnet bei unterstützten Spielen (Minecraft, ARK: Survival Ascended, Palworld, 7 Days to Die) automatisch, erzeugt bei Bedarf ein sicheres Passwort, vergibt kollisionsfreie RCON-/Telnet-Ports (auch nach Import/Migration) und schreibt kleingeschriebene Booleans (`enable-rcon=true`) in `server.properties`.
- **Durchgängig einheitliche Icons in allen Ansichten (`GameArtworkService` & `GameIconBadge`):** Zentralisierte Icon-Auflösung (`ResolveBadgeIcon`) mit gecachter In-Memory-`.exe`-Icon-Extraktion und spielbezogenem lokalen `.exe`-Fallback (ohne fremde Custom-/World-Icons weiterzugeben) — einheitlich verdrahtet in `MainWindow` (Gruppen & Server-Zeilen), `DashboardView` (Karten & Tabelle), `ServerDetailView`, `BackupsView` (Backups & Archivierte Server), `TrashView`, `ClustersView`, `NewServerWizardWindow` und `ServerImportWizardWindow`.
- **Lokalisierung & Tests:** Neue DE/EN-Übersetzungen (100 % Key-Parität) sowie umfassende Unit-Tests in `WorldImportRconAndIconsTests`.

## [0.6.4] - 2026-12-26

### English
- **Task-Manager-Aligned RAM Monitoring (`ProcessMemoryMetrics`):** Fixed inflated RAM readings (e.g. `17259 MB` caused by `Process.WorkingSet64` including shared DLLs, disk-backed memory-mapped files, and multi-mapped virtual views such as Java ZGC). OttenHost now reads Windows **Private Working Set** via `GetProcessMemoryInfo` (`PROCESS_MEMORY_COUNTERS_EX2.PrivateWorkingSetSize`) with an `NtQueryInformationProcess` (`VM_COUNTERS_EX2`) fallback for older Windows 10 builds and a safe `WorkingSet64` fallback elsewhere.
- **Deduplicated Process-Tree Aggregation & Immediate Re-Attach Sampling:** `ServerProcessManager.MonitorLoopAsync` now captures a single process snapshot per tick and aggregates only unique descendant PIDs (guarding against duplicate rows, cycles, PID reuse via start-time checks, and other active server roots), keeping the header and **RAM History** chart synchronized. Re-attached servers now measure RAM immediately inside `AttachExistingProcess`.
- **Unit Tests:** Added `ProcessMemoryMetricsTests` covering binary MiB conversion, Private Working Set preference and fallback, PID deduplication, process-tree cycle/PID-reuse/exclusion guards, and live Windows measurement.

### Deutsch
- **Task-Manager-konforme RAM-Anzeige (`ProcessMemoryMetrics`):** Behebt überhöhte RAM-Werte (z. B. `17259 MB`, weil `Process.WorkingSet64` geteilte DLLs, Memory-Mapped Files und mehrfach abgebildete virtuelle Ansichten wie bei Java ZGC mitzählt). OttenHost liest unter Windows nun das **Private Working Set** über `GetProcessMemoryInfo` (`PROCESS_MEMORY_COUNTERS_EX2.PrivateWorkingSetSize`) inkl. `NtQueryInformationProcess`-Fallback (`VM_COUNTERS_EX2`) für ältere Windows-10-Builds sowie sicherem `WorkingSet64`-Fallback.
- **Deduplizierter Prozessbaum & sofortiger Messwert nach Re-Attach:** `ServerProcessManager.MonitorLoopAsync` erstellt pro Tick genau einen Prozess-Snapshot und summiert ausschließlich eindeutige Kind-PIDs (mit Schutz vor Duplikaten, Zyklen, PID-Reuse via Startzeitprüfung sowie fremden Server-Prozessen), sodass Header-Anzeige und **RAM-Verlauf** exakt synchron bleiben. Nach einem Re-Attach wird der RAM-Wert in `AttachExistingProcess` nun sofort ermittelt.
- **Unit-Tests:** Neue Testklasse `ProcessMemoryMetricsTests` für binäre MiB-Umrechnung, Private-Working-Set-Priorisierung & Fallback, PID-Deduplizierung, Zyklus-/PID-Reuse-/Ausschluss-Schutz im Prozessbaum sowie Live-Messung unter Windows.

## [0.6.3] - 2026-12-25

### English
- **Central SteamCMD Staging Cache (`SteamCmdStagingService`):** Added a shared staging directory (`cache/steam-staging/<appId>/`) with atomic `staging-state.json` metadata (`AppId`, `BuildId`, `UpdatedAtUtc`, `SourcePath`). When updating 2 or more servers sharing the same Steam AppID and beta branch, SteamCMD downloads the build **once** into staging instead of downloading it separately for every instance.
- **Local Delta-Sync with User-Data Protection:** Synchronizes only new or changed files (size + timestamp ±2 s) from staging into each server folder using either atomic **`DeltaCopy`** (safe default) or optional **`Hardlink`** mode (`CreateHardLinkW` with automatic copy fallback). User data (`Saved/`, `SavedArks/`, `SaveGames/`, `Config/`, `WindowsServer/`, `Saves/`, `world/`, `worlds/`, `Mods/`, `UserData/`, `Clusters/`, `Backups/`, `Logs/`, INI/XML/JSON configs, `.ark`/`.arkprofile`/`.arktribe`/`.sav`/`.bak`/`.lock`/`.lck`) is never overwritten, while `steamapps/*.acf` manifests stay up to date.
- **Instant Update-Cache Invalidation & UI Controls:** After a successful sync, `ServerProcessManager.ClearUpdateAvailable` immediately clears the update-available flag and updates `InstalledBuildId` for all affected profiles. Single-server `Update` (with optional `Validate`) stays unchanged as fallback. Added a **Staging Sync Mode** selector in **Settings** (`Delta-Copy` / `Hardlink`), updated dashboard bulk-update labels (`DE` & `EN`), and added comprehensive unit tests (`SteamCmdStagingServiceTests`).

### Deutsch
- **Zentraler SteamCMD-Staging-Cache (`SteamCmdStagingService`):** Neues gemeinsames Staging-Verzeichnis (`cache/steam-staging/<appId>/`) mit atomarer `staging-state.json` (`AppId`, `BuildId`, `UpdatedAtUtc`, `SourcePath`). Beim Gruppen-Update von mindestens 2 Servern derselben Steam-AppID und desselben Beta-Branches lädt SteamCMD das Update nur noch **einmalig** ins Staging statt mehrfach pro Instanz.
- **Lokaler Delta-Sync mit Nutzerdatenschutz:** Überträgt nur neue oder geänderte Dateien (Dateigröße + Zeitstempel ±2 s) lokal vom Staging in jeden Serverordner — wahlweise als atomare **`DeltaCopy`** (sicherer Standard) oder optional im **`Hardlink`**-Modus (`CreateHardLinkW` mit automatischem Copy-Fallback). Nutzerdaten (`Saved/`, `SavedArks/`, `SaveGames/`, `Config/`, `WindowsServer/`, `Saves/`, `world/`, `worlds/`, `Mods/`, `UserData/`, `Clusters/`, `Backups/`, `Logs/`, INI/XML/JSON-Configs, `.ark`/`.arkprofile`/`.arktribe`/`.sav`/`.bak`/`.lock`/`.lck`) werden niemals überschrieben, während `steamapps/*.acf`-Manifeste sauber aktualisiert werden.
- **Sofortige Update-Cache-Invalidierung & UI-Steuerung:** Nach erfolgreichem Sync setzt `ServerProcessManager.ClearUpdateAvailable` das Update-Flag und die `InstalledBuildId` für alle betroffenen Profile sofort zurück. Der Einzelserver-`Update`-Button (inkl. optionalem `Validate`) bleibt als Fallback unverändert. Neue Auswahl für den **Staging-Sync-Modus** in den **Einstellungen** (`Delta-Copy` / `Hardlink`), aktualisierte Gruppen-Update-Beschriftungen (`DE` & `EN`) sowie umfangreiche Unit-Tests (`SteamCmdStagingServiceTests`).

## [0.6.2] - 2026-12-25

### English
- **Sidebar Icons Synced with Dashboard (`ServerGameGroup` & `MainWindow.xaml`):** Sidebar game group headers now receive the same resolved icon source as dashboard cards (`CustomIconPath` → Minecraft `server-icon.png` → installed local `.exe` icon → vector fallback) and refresh live on the UI thread when `GameArtworkService.ArtworkUpdated` fires. Individual sidebar server rows also show a compact `16×16` icon badge whenever a server has a custom icon or `server-icon.png`.
- **Compact Sidebar Group Titles:** Shortened long group headers such as `Minecraft (CurseForge / Java)` to `Minecraft` in the sidebar (with the full display name preserved as `ToolTip`).

### Deutsch
- **Sidebar-Icons an Dashboard angeglichen (`ServerGameGroup` & `MainWindow.xaml`):** Die Spielgruppen-Köpfe in der linken Sidebar nutzen nun exakt dieselbe aufgelöste Icon-Quelle wie die Dashboard-Karten (`CustomIconPath` → Minecraft `server-icon.png` → lokales `.exe`-Icon → Vektor-Fallback) und aktualisieren sich bei `GameArtworkService.ArtworkUpdated` live auf dem UI-Thread. Einzelne Server-Zeilen zeigen zusätzlich ein kompaktes `16×16`-Icon-Badge, sobald ein eigenes Icon oder `server-icon.png` vorhanden ist.
- **Kompakte Sidebar-Gruppentitel:** Lange Gruppennamen wie `Minecraft (CurseForge / Java)` werden in der Sidebar kompakt als `Minecraft` angezeigt (voller Name bleibt per `ToolTip` sichtbar).

## [0.6.1] - 2026-12-25

### English
- **Reactive Config Editor Localization (`ConfigSchemaLocalizer`):** Fixed the language-switching bug where toolbar buttons, category names, warning banners, diff titles, status lines, and parameter metadata inside **Configuration (GUI & Raw)** stayed in German when switching to English. All 18 categories and common Minecraft, ASA, Palworld, 7DTD, and Satisfactory parameters now switch live between `DE` and `EN` with automatic cache invalidation on `LanguageChanged`.
- **Clean Game-Artwork Separation & Legacy Cache Reset (`GameArtworkService` & `GameIconBadge`):** Automatically deletes legacy wide `steam_*.jpg`/`steam_*.png`/`steam_*.tmp` banner files from `cache/icons/` while preserving `custom_*` icons, separates optional Steam store banners into `cache/banners/`, and keeps `GameIconBadge` strictly square with priority *Custom icon → Minecraft `server-icon.png` → local `.exe` icon (extracted in-memory, never copied/exported) → crisp vector fallback*.
- **Demo Mode & Refreshed Screenshots:** Includes `--data-dir=<path>` and `--demo-screenshots=<dir>` (`scripts/capture-screenshots.ps1`) along with refreshed `v0.6.0+` screenshots in `docs/screenshots/` and updated README galleries.

### Deutsch
- **Reaktive Lokalisierung im Config-Editor (`ConfigSchemaLocalizer`):** Behebt den Sprachwechsel-Bug, bei dem Toolbar-Buttons, Kategorien, Warnbanner, Diff-Titel, Statuszeilen und Parameter-Beschreibungen in **Konfiguration (GUI & Raw)** bei `EN` auf Deutsch blieben. Alle 18 Kategorien sowie die wichtigsten Minecraft-, ASA-, Palworld-, 7DTD- und Satisfactory-Parameter wechseln jetzt live zwischen `DE` und `EN` inkl. Cache-Invalidierung bei `LanguageChanged`.
- **Saubere Icon-/Banner-Trennung & Cache-Reset (`GameArtworkService` & `GameIconBadge`):** Entfernt veraltete breite `steam_*.jpg`/`steam_*.png`/`steam_*.tmp`-Banner-Caches aus `cache/icons/` (ohne `custom_*`-Icons anzufassen), trennt optionale Steam-Store-Banner sauber in `cache/banners/` und nutzt in `GameIconBadge` strikt quadratische Icons in der Reihenfolge *Custom-Icon → Minecraft `server-icon.png` → lokales `.exe`-Icon (nur im Arbeitsspeicher extrahiert, nie kopiert/exportiert) → Vektor-Fallback*.
- **Demo-Modus & aktualisierte Screenshots:** Enthält `--data-dir=<pfad>`, `--demo-screenshots=<ordner>` (`scripts/capture-screenshots.ps1`) sowie die frischen Screenshots in `docs/screenshots/` und aktualisierte README-Galerien.

## [0.6.0] - 2026-12-25

### English
- **Fluent Dark Redesign & Live Theme System (`ThemeService` & `ThemePaletteEngine`):** Upgraded `DarkTheme.xaml` with refined rounded Fluent cards (`CornerRadius="12"`, `Padding="20"`), sleek `8 px` scrollbars, `GhostButtonStyle`, `PillBadgeStyle`, and `ToggleSwitchCheckBoxStyle` switches across Settings, Overview, and Backups. All 15 theme brushes across 26 XAML files now use `DynamicResource` for instant live theme switching without restart.
- **6 Curated Dark Presets + Custom Color Editor:** Choose between **OttenHost Midnight**, **Obsidian Carbon**, **Emerald Modpack**, **Crimson Forge**, **Amethyst Dusk**, **Nordic Frost**, or **Custom** (accent, canvas, surface & sidebar quick-swatches + validated `#RRGGBB` inputs with automatic hover/border generation and WCAG contrast protection), persisted in `AppSettings`.
- **Hybrid Game-Icon System (`GameArtworkService` & `GameIconBadge`):** Supports custom server icons (clickable 48 px icon + context menu in Server Detail), automatic Minecraft `server-icon.png` loading (unlocked via `BitmapCacheOption.OnLoad`), lazy background caching of official Steam Store artwork (`cache/icons/`, zero copyrighted assets committed to Git), and crisp vector fallbacks (`GameIcons.xaml`) across sidebar, dashboard, detail header, wizard, backups, archives, and trash.
- **Redesigned Sidebar with Live Search:** Added a live search box (name or game, case-insensitive, clear `×` button) above the status filter pills, game icons + count pills on group headers, active server highlights, tooltips, and live right-aligned player count pills for running servers.
- **Documentation & Tests:** Updated `README.md` / `README.de.md` feature lists and added unit tests for `ThemePaletteEngine`, `GameArtworkService`, and `SidebarFilterHelper`.

### Deutsch
- **Fluent-Dark-Redesign & Live-Theme-System (`ThemeService` & `ThemePaletteEngine`):** Überarbeitetes `DarkTheme.xaml` mit modernen, abgerundeten Fluent-Karten (`CornerRadius="12"`, `Padding="20"`), schlanken `8 px`-Scrollbars, `GhostButtonStyle`, `PillBadgeStyle` und `ToggleSwitchCheckBoxStyle`-Schaltern in Einstellungen, Übersicht und Backups. Alle 15 Theme-Brushes in 26 XAML-Dateien nutzen nun `DynamicResource` für sofortigen Live-Wechsel ohne Neustart.
- **6 dunkle Presets + Benutzerdefinierter Farbeditor:** Wahl aus **OttenHost Midnight**, **Obsidian Carbon**, **Emerald Modpack**, **Crimson Forge**, **Amethyst Dusk**, **Nordic Frost** oder **Benutzerdefiniert** (Akzent, Canvas, Kartenfläche & Sidebar per Farbfeldern oder validiertem `#RRGGBB`-Hex-Feld inkl. automatischer Hover-/Rahmen-Berechnung und WCAG-Kontrastschutz), gespeichert in `AppSettings`.
- **Hybrides Game-Icon-System (`GameArtworkService` & `GameIconBadge`):** Unterstützt eigene Server-Icons (klickbares 48-px-Icon + Kontextmenü in der Detailansicht), automatisches Laden von Minecraft-`server-icon.png` (ohne Dateisperre via `BitmapCacheOption.OnLoad`), verzögertes Hintergrund-Caching offizieller Steam-Artworks (`cache/icons/`, keine geschützten Logos im Git-Repo) sowie scharfe Vektor-Fallbacks (`GameIcons.xaml`) in Sidebar, Dashboard, Detail-Header, Assistent, Backups, Archiv und Papierkorb.
- **Neu gestaltete Sidebar mit Live-Suche:** Kompaktes Suchfeld (Name oder Spiel, case-insensitive, Clear-`×`-Button) über den Status-Filter-Pills, Spiel-Icons + Zähler-Pills in den Gruppenköpfen, klares Active-Highlight, Tooltips sowie kompakte Spieler-Pills bei laufenden Servern.
- **Dokumentation & Tests:** `README.md` / `README.de.md` aktualisiert und Unit-Tests für `ThemePaletteEngine`, `GameArtworkService` und `SidebarFilterHelper` ergänzt.

## [0.5.4] - 2026-12-25

### English
- **Background Archiving & Ghost-Profile Fix:** `ArchiveServerDialog` now closes immediately after confirming and runs archiving as a non-blocking background job in `BackgroundTaskService`, with a dedicated progress banner and **Cancel** button inside the **Archived Servers** tab. Once completed, the profile is immediately removed from `servers.json`, the sidebar, and `SelectedServer` on the UI thread, while a strict per-server lock (`IsArchiving` / `_activeArchiveServerIds`) prevents double-triggering and blocks Start, Duplicate, Delete, and Save while archiving is active.
- **Safe Closing During Active Archives:** Closing OttenHost warns when an archive job is running and waits briefly after cancellation so temporary `.tmp` archive files are cleaned up before exit.
- **Dark Dialog & Structured Archive Errors:** Enabled native Windows dark titlebar (`DarkTitleBarHelper.Enable`) and wrapped subtitle text in `ArchiveServerDialog`. Replaced all hardcoded German error messages in `ServerArchiveService` with structured `ArchiveErrorCode` / `ServerArchiveException` codes mapped to `Strings.de.xaml` and `Strings.en.xaml`.
- **Bilingual Release Notes (`ReleaseNotesLocalizer`):** Automatically extracts the active UI language (`en` / `de`) from GitHub release notes supporting both `<!-- lang:en -->` / `<!-- lang:de -->` markers and `### English` / `### Deutsch` headings (with clean fallback for legacy releases), and localized the update dialogs and release-notes preview.

### Deutsch
- **Hintergrund-Archivierung & Geister-Profil-Fix:** `ArchiveServerDialog` schließt sich jetzt sofort nach dem Bestätigen und führt die Archivierung als nicht-blockierenden Hintergrund-Job im `BackgroundTaskService` aus — inklusive eigenem Fortschrittsbalken und **Abbrechen**-Button im Tab **Archivierte Server**. Nach Abschluss wird das Profil garantiert sofort auf dem UI-Thread aus `servers.json`, Sidebar und `SelectedServer` entfernt; eine strikte Sperre pro Server (`IsArchiving` / `_activeArchiveServerIds`) verhindert Doppelklicks und sperrt währenddessen Start, Duplizieren, Löschen und Speichern.
- **Sicheres Schließen bei laufenden Archivierungen:** Beim Beenden von OttenHost warnt der Dialog bei aktiven Archivierungen und wartet nach dem Abbruch kurz auf das saubere Entfernen temporärer `.tmp`-Dateien.
- **Dunkle Titelleiste & strukturierte Archiv-Fehler:** Native dunkle Windows-Titelleiste (`DarkTitleBarHelper.Enable`) und `TextWrapping` in `ArchiveServerDialog` aktiviert. Alle hartcodierten deutschen Meldungen in `ServerArchiveService` wurden durch strukturierte `ArchiveErrorCode` / `ServerArchiveException`-Codes ersetzt und vollständig über `Strings.de.xaml` / `Strings.en.xaml` lokalisiert.
- **Zweisprachige Patch-Notes (`ReleaseNotesLocalizer`):** Extrahiert automatisch die passende Sprachsektion (`en` / `de`) aus GitHub-Release-Notes (`<!-- lang:en -->` / `<!-- lang:de -->` sowie `### English` / `### Deutsch`, inkl. Fallback für ältere Releases). Alle Update-Dialoge und die Banner-Vorschau sind nun vollständig zweisprachig.

## [0.5.3] - 2026-12-25

### Hinzugefügt / Added
- **Server-Archivierung (`ServerArchiveService` & `ZstdSharp.Port`):** Offline-Server lassen sich nun atomar (`.tmp` → Verifizierung → finaler Name) als **`.tar.zst` (Zstandard, Standard)** oder **`.zip` (Windows-kompatibel)** archivieren — wahlweise **Vollständig** (ohne `logs/`, `crash-reports/`, `cache/`, `*.lock`/`*.lck`) oder **Kompakt** (nur Spielstände, Configs & Mod-Listen für SteamCMD-Spiele, spart 80–95 % Speicherplatz) mit den Stufen *Ausgewogen* und *Maximal*.
- **Sicherheit & Pfadschutz:** DPAPI-sicheres `archive-manifest.json` (niemals Klartext-Passwörter/Tokens im Archiv), `ServerPathGuard`-Schutz gegen Löschen gemeinsam genutzter Quellordner oder stilles Überschreiben beim Wiederherstellen, strikter Zip-Slip-Schutz (inkl. Blockade von TAR-Symlinks/Hardlinks) sowie sauberes `.tmp`-Cleanup bei Abbruch.
- **UI-Integration (`ArchiveServerDialog`, `BackupsView`, `SettingsView`):** Neuer Button **„Archivieren…“** im Server-Detail-Header (wenn `Offline`), zweiter Tab **„Archivierte Server“** unter *Backups & Restore* mit Ersparnis-Anzeige (`Originalgröße → Archivgröße`), *Wiederherstellen* (inkl. SteamCMD-Update-Hinweis bei kompakten SteamCMD-Archiven), *Ordner öffnen*, *Löschen* sowie optionaler Archiv-Ordner-Auswahl in den Einstellungen.

## [0.5.2] - 2026-12-25

### Behoben & Gehärtet / Fixed & Hardened
- **Schutz gegen doppelte Servernamen & gemeinsame Install-Ordner (`ServerPathGuard`, `NewServerWizardViewModel`, `TrashService`):** Verhindert das Anlegen von Servern mit doppeltem Namen (case-insensitive) oder überlappenden Installationspfaden (inkl. Papierkorb), warnt vor nicht-leeren Bestandsordnern (mit eindeutigem `<Ordner>_2`-Vorschlag oder Wechsel zum Import) und schützt beim endgültigen Löschen Dateien, die noch von einem anderen Profil oder laufendem Prozess genutzt werden.
- **Sicherer Stopp & Neustart re-attachter Prozesse (`ServerProcessManager`):** Explizites Tracking von umgeleitetem `StandardInput`/`StandardOutput`. Re-attachte Prozesse ohne RCON/StdIn versuchen `CloseMainWindow` und werden danach sauber per `Kill(entireProcessTree: true)` beendet. `RestartServerAsync` startet niemals eine zweite Instanz, solange der alte Prozess noch läuft (`HasExited == true`), und der Port-Konflikt-Check greift vor jedem Start.
- **Keine doppelten `[Stdout]` + `[LogFile]` Minecraft-Logs:** Beim Start einer neuen Java-/Minecraft-Instanz mit umgeleitetem `Stdout` werden verbleibende `LogFile`-Tailer (`latest.log`) einer vorherigen re-attachten Sitzung zuverlässig beendet.

## [0.5.1] - 2026-12-25

### Hinzugefügt & Verbessert / Added & Improved
- **3-stufiges Server-Re-Attach (`ServerProcessManager` / `JsonDataStore` / `WindowsPortProcessInspector`):** Laufende Server werden beim App-Start nun zuverlässig über `running-servers.json` (±2 s Toleranz, Legacy-Fallback auf `runtime-state.json`), Pfad-/CommandLine-Abgleich sowie einen TCP-GamePort-Fallback für Java/Forge/NeoForge wieder eingebunden.
- **Pre-Start-Konfigurationsabgleich & Port-Konfliktschutz (`PreStartConfigSyncService`):** Synchronisiert vor dem Start Ports, `max-players`, RCON-Einstellungen und Passwörter (geschwärzt im Log) in `server.properties`, `user_jvm_args.txt` (inkl. Java-21/25-Guard) und bestehende ASA-/Palworld-/7DTD-/Satisfactory-Configs. Fremde Prozesse auf dem Ziel-GamePort blockieren den Start mit einer klaren Meldung (Port, Prozessname, PID).
- **Minecraft-Admin-StdIn-Fallback (`PlayerAdminService`):** Broadcast, Kick, Ban und Zugriffslisten-Live-Sync (`ExecuteMinecraftAdminCommandAsync`) fallen bei deaktiviertem oder nicht erreichbarem RCON automatisch auf `StandardInput` zurück und liefern ansonsten eine verständliche Fehlermeldung.
- **Auto-Backup-Fix & Minecraft-sichere Live-Backups (`BackupService` / `AutomationSchedulerService`):** Verhindert verlorene Zeitpläne nach App-Neustarts durch Uptime-Anchoring (`StartedAt`), ergänzt Retry-Cooldown (5 Min.), `BackupScheduleStatus` sowie Überlappungsschutz. Laufende Minecraft-Backups senden `save-off` → `save-all` → garantiert `save-on` im `finally`-Block und überspringen `session.lock`/`*.lock`/`*.lck` sowie gesperrte Dateien.
- **Backup-Tab-Statuszeile & SteamCMD-Sichtbarkeit:** Zeigt im Backup-Tab nun *Letztes Backup*, *Nächstes geplantes Backup* und ggf. *Letzter Fehler* sowie einen sauberen Leerzustand an; `Backup vor SteamCMD-Update` wird für Nicht-Steam-Spiele ausgeblendet.
- **JVM-Preset-Info-Box & RAM-Tooltips:** Beschreibende, lokalisierte Dropdown-Labels plus dynamische 1–2-zeilige Info-Box unterhalb der JVM-Preset-Auswahl (inkl. Java-25-Hinweis für ältere Modpacks) sowie praxisnahe Tooltips für Min./Max. RAM in `ServerDetailView` und `NewServerWizardWindow`.
- **Einheitliche Lokalisierung (DE/EN-Bereinigung):** Vollständiger Abgleich von `Strings.de.xaml` und `Strings.en.xaml` (100 % Key-Parität), Live-Sprachumschaltung ohne gemischte Texte in Sidebar, Dashboard, Server-Details, Backup-, Mod-, Monitoring- und Konsolen-Tab sowie in den Dialogen und ViewModels.

## [0.5.0] - 2026-12-25

### Hinzugefügt & Verbessert / Added & Improved
- **Minecraft Spieler-Erkennung (0-Spieler-Fix):** `RemoteAdminRouter` nutzt nun primär den vollständigen TCP Server List Ping (SLP) mit RCON-Fallback für Spielerzahlen; `PlayerAdminService` unterstützt RCON mit SLP-Sample-Fallback sowie bereinigtem Parser für `§`-Farbcodes, ANSI-Sequenzen und Gruppen-Präfixe. `ServerProcessManager` verfolgt zusätzlich Join-/Leave-Ereignisse aus der Konsole (`GetTrackedConsolePlayers`, geschützt vor Chat-Spoofing) als Fallback im Monitoring-Tab.
- **Minecraft Loader-Installer (NeoForge, Forge, Fabric, Paper, Purpur, Vanilla):** Neuer Dienst `MinecraftLoaderInstallerService` und dunkler Dialog `MinecraftLoaderInstallDialog` mit dynamischer Versions- und Build-Auswahl (inkl. optionalen Snapshots), Fortschrittsanzeige, Log-Ausgabe, Abbrechen-Funktion sowie automatischem `PreLoaderInstall`-Backup bei bestehenden Serverdateien. Ebenfalls direkt im `NewServerWizard` als Hintergrund-Installation verfügbar.
- **Minecraft Zugriffslisten-Manager (Whitelist / OP / Bans):** Neuer Dienst `MinecraftAccessListService` mit atomarem JSON-Schreiben, Deduplizierung, Mojang-UUID-Lookup (mit Offline-UUID-v3-Fallback) und kompakter UI im Tab *Monitoring & Spieler* für `whitelist.json`, `ops.json` (Level 1–4) und `banned-players.json` inkl. Best-Effort-Live-Sync über RCON oder StdIn.
- **JVM Performance-Presets (`MinecraftJvmPresets`):** Auswahl von `Standard`, `Aikar's Flags (G1GC)` (automatisch skaliert für `<12 GB` / `≥12 GB` RAM), `Generational ZGC` (Java 24+ ohne veraltetes Flag) und `Java 25 Compact Headers` (erzwingt Java 25) sowohl im `NewServerWizard` als auch in den Minecraft-Server-Einstellungen – inklusive Schutz vor doppelten oder widersprüchlichen GC-Flags in `user_jvm_args.txt`.

## [0.4.4] - 2026-12-19

### Hinzugefügt & Verbessert / Added & Improved
- **Neues OttenHost-Branding:** Multi-Size-Otter-Shield-Icon (`OttenHost.ico`, 7 Auflösungen von `16×16` bis `256×256`) für Executable, Titelleiste, Taskleiste, System-Tray und Installer (`OttenWindowStyle`), eingebettetes Logo (`OttenHost-logo.png`) im Sidebar-Header und Dashboard-Empty-State sowie angepasste Inno-Setup-Banner (`wizard-sidebar.bmp`, `wizard-small.bmp`) und Hero-Banner in `README.md` / `README.de.md`.

## [0.4.3] - 2026-12-18

### Hinzugefügt / Added
- **Mehrsprachigkeit (Deutsch & Englisch) mit Live-Umschaltung:** Neues Lokalisierungs-Fundament (`LanguageResolver`, `LocalizationService`/`Loc`, `Strings.en.xaml` als Fallback-Basis & `Strings.de.xaml`) sowie `AppSettings.UiLanguage` (`Auto`, `de`, `en`). Bei `Auto` erkennt OttenHost die Windows-UI-Sprache (`de` → Deutsch, sonst Englisch). Sprachwechsel in den Einstellungen greift sofort ohne Neustart.
- **Zweisprachige Dokumentation:** Englische Haupt-`README.md` und deutsche `README.de.md` mit direktem Sprachumschalter im Kopfbereich.
- **Unit-Tests (`LocalizationTests`):** Prüft `Auto`-Erkennung, Fallback-Verhalten bei unbekannten Sprachcodes/fehlenden Keys sowie exakte Key-Parität und nicht-leere Werte zwischen `Strings.en.xaml` und `Strings.de.xaml`.

## [0.4.2] - 2026-12-18

### Gehärtet & Verbessert
- **Eager DPAPI-Migration & `.bak1–.bak3`-Bereinigung (`JsonDataStore`):** Bestehende Klartext-Secrets werden im installierten Modus bereits direkt beim Laden einmalig atomar nachverschlüsselt; vorhandene `.bak1–.bak3`-Dateien werden nachverschlüsselt (bzw. korrupte Legacy-Backups entfernt), sodass keine Klartext-Zugangsdaten auf der Platte verbleiben.
- **Nicht-destruktiver DPAPI-Reentry-Fallback:** Nicht entschlüsselbare `dpapi1:`-Werte bleiben in einem `[JsonIgnore]`-Shadow-Dictionary erhalten, bis der Nutzer aktiv einen neuen Wert einträgt – der Hinweis **„⚠ Zugangsdaten neu eingeben“** überlebt Neustarts und erscheint als Badge auf der Server-Karte und im Detail-Header.
- **`ExtraLaunchArgs`-Schutz & präzisere Secret-Erkennung:** `ExtraLaunchArgs` wird im installierten Modus ebenfalls per DPAPI geschützt. `SecretProtector.IsSecretPropertyKey` wird gemeinsam von `JsonDataStore` und `DiagnosticsExportService` genutzt und vermeidet Fehlalarme bei harmlosen Keys wie `PrimaryKey` oder `Hotkey`.
- **Hang-Watchdog gehärtet:** Parallele Prüfungen (`Parallel.ForEachAsync`, max. 4 gleichzeitig), echte Applikations-Pings für Satisfactory (`HealthCheck`), Minecraft (Status-Handshake) und 7DTD (HTTP-Status auf WebAdmin-Port) sowie `10 Min.` Standard-Start-Schonzeit für neue ASA-Profile.
- **Hygiene:** `AppVersion` wird zentral aus `AssemblyInformationalVersion` (`AppUpdateService.GetCurrentAppVersion`) gelesen; `README.md` dokumentiert nun das DPAPI-Threat-Model.

## [0.4.1] - 2026-12-18

### Hinzugefügt
- **Hang-Watchdog (Opt-in pro Server):** Erkennt eingefrorene Server trotz laufendem Prozess über `HangWatchdogService` mit konfigurierbarer Start-Schonzeit (`HangWatchdogGracePeriodMinutes`, Standard `5`), Prüfintervall (`HangWatchdogIntervalSeconds`, Standard `60`) und Fehlerschwelle (`HangWatchdogFailureThreshold`, Standard `3`, standardmäßig deaktiviert).
- **Wartungs-Pause & Protokoll-Pings:** Pausiert automatisch während `Installing`, `Updating`, `Stopping`, `Starting` und laufenden Backups (`BackupService.IsBackupRunning`). Nutzt leichtgewichtige Pings über RCON / Telnet / Palworld-REST / Satisfactory-HTTPS bzw. TCP-Port-Fallback (Minecraft, 7DTD-WebAdmin, Satisfactory).
- **Integration in Crash-Loop-Schutz & UI:** Bei Erreichen der Fehlerschwelle erfolgen Log-Eintrag, optionale Discord-Webhook-Meldung und sauberer Neustart (`Graceful Stop → Force-Kill → Start`); Watchdog-Neustarts zählen in den bestehenden Crash-Loop-Schutz (3× in 5 Min.). Neuer Einstellungsbereich im Tab **Übersicht & Einstellungen** in `ServerDetailView.xaml`.

## [0.4.0] - 2026-12-18

### Hinzugefügt & Verbessert
- **DPAPI-Secrets-Verschlüsselung (`SecretProtector`):** Im installierten Modus werden alle Passwörter, API-Keys und Tokens in `settings.json`, `profiles.json` und `trash.json` per Windows-DPAPI (`DataProtectionScope.CurrentUser`, Präfix `dpapi1:`) verschlüsselt gespeichert (`System.Security.Cryptography.ProtectedData`). In-Memory-Objekte bleiben im Klartext; bestehende Klartext-Konfigurationen werden beim nächsten Speichern automatisch migriert.
- **Sicherer Fallback bei PC-/Benutzerwechsel:** Nicht entschlüsselbare `dpapi1:`-Einträge verursachen keinen Crash, sondern leeren das betroffene Feld, setzen `SecretNeedsReentry` und zeigen beim Start einmalig einen dunklen `DarkMessageDialog`-Hinweis.
- **Portabler Modus:** Im portablen Modus (`./data`) bleiben Zugangsdaten bewusst unverschlüsselt für einfache Umzüge; `SettingsView` zeigt dafür einen dezenten Warnhinweis an. `DiagnosticsExportService` schwärzt zusätzlich auch `dpapi1:`-Werte in `ExtraLaunchArgs`.
- **CI-Feinschliff (`.github/workflows/ci.yml`):** NuGet-Caching (`actions/setup-dotnet`), Formatierungsprüfung (`dotnet format OttenHost.sln --verify-no-changes --no-restore`) sowie `-warnaserror:IDE0005` ausschließlich in der CI ergänzt.

## [0.3.5] - 2026-12-18

### Behoben
- **Synchroner Live-SteamCMD-Fortschritt ohne Zurückspringen:** `DirectProgress<T>` und der neue monotone `SteamCmdProgressTracker` beheben Out-of-Order-Races aus `System.Progress<T>` bei schnellen `stdout`-Bursts, verhindern Rückschritte innerhalb derselben Phase und garantieren per Trailing-Edge-Flush immer die Auslieferung des neuesten/höchsten Werts. Zusätzlich laufen `content_log.txt`-Polling (`750 ms`), `BackgroundTaskService` und UI-Listen (`ServerCardViewModel`, `MainViewModel`, `NewServerWizardViewModel`, `ClustersViewModel`) thread-sicher und sauber gebündelt.
- **Einheitliche Prozent-Formatierung:** Banner, Dashboard, Wizard und untere Statusleiste nutzen jetzt einheitlich `SteamCmdService.FormatPercent` (z. B. `87.6 %` bzw. `100 %`); die Prozent-Spalte in der Statusleiste wurde dafür auf `62 px` verbreitert.

## [0.3.4] - 2026-12-18

### Hinzugefügt & Verbessert
- **Sofort sichtbare neue Server (`ServerStatus.Installing`):** Neu erstellte Server werden jetzt direkt vor dem SteamCMD-Download gespeichert und im Dashboard sowie in der Sidebar mit dem Status `Wird installiert…` angezeigt. Die Installation läuft im `BackgroundTaskService` weiter, auch wenn der Wizard geschlossen wird (*„Im Hintergrund weiterführen“*).
- **Live-SteamCMD-Fortschritt inkl. `content_log.txt`-Polling:** `SteamCmdService` parst Phasen (`downloading`, `verifying`/`validating`, `preallocating`, `reconfiguring`, `staging`, `committing`), Prozentwerte, Byte-Angaben (`KB`/`MB`/`GB`) sowie Bootstrapper-Ausgaben und ergänzt sie durch Polling von `logs\content_log.txt` gegen stdout-Block-Buffering. Nicht messbare Phasen zeigen eine unbestimmte Fortschritts-Animation statt `0 %`. Die Fortschrittsanzeige erscheint in der unteren Hintergrund-Leiste, auf den Dashboard-Karten/Tabellenzeilen und in der Server-Detailansicht (inkl. `Abbrechen`-Button).
- **SteamCMD-Download-Begrenzung (MB/s):** Neue globale Einstellung `SteamCmdMaxDownloadSpeedMbPerSec` (`0` = unbegrenzt) in `SettingsView.xaml`, die vor jedem `app_update` über `+set_download_throttle <kbps> true` direkt in SteamCMD / `config\config.vdf` gesetzt wird (bei `0` wird ein altes Limit wieder aufgehoben).

## [0.3.3] - 2026-12-18

### Hinzugefügt & Verbessert
- **Vollständige offizielle ASA-Map-Liste:** `ArkAscendedGameDefinition` und `ServerImportService` unterstützen nun alle 12 offiziellen ARK: Survival Ascended Maps inkl. `_WP`-Suffix (`TheIsland_WP`, `ScorchedEarth_WP`, `TheCenter_WP`, `Aberration_WP`, `Extinction_WP`, `Astraeos_WP`, `Ragnarok_WP`, `Valguero_WP`, `LostColony_WP`, `Genesis_WP`, `Dragontopia_WP`, `BobsMissions_WP`).
- **Zukunftssichere freie Map-Eingabe:** Die Map-Auswahl in `ServerDetailView` und `ServerImportWizardWindow` nutzt jetzt genau wie `NewServerWizardWindow` und `DuplicateServerDialog` eine editierbare `ComboBox` (`IsEditable="True"`), sodass Mod- und künftige DLC-Maps jederzeit direkt eingegeben werden können.
- **Automatische `*_WP`-Erkennung beim Import:** Startskripte (`.bat`/`.cmd`/`.ps1`) erkennen neben allen bekannten offiziellen Maps jetzt auch beliebige zukünftige oder benutzerdefinierte Maps mit `_WP`-Suffix.

## [0.3.2] - 2026-12-18

### Geändert & Verbessert
- **CI-Workflow (`.github/workflows/ci.yml`):** Baut und testet `OttenHost.sln` automatisch bei jedem `push` auf `main` und bei jedem `pull_request` auf `windows-latest` (.NET 10).
- **Code-Hygiene (`.editorconfig`):** Einheitliche Formatierungsregeln für C#, XAML, YAML und JSON sowie aktive `IDE0005`-Prüfung auf ungenutzte `using`-Direktiven beim Build.
- **Bereinigte Dateinamen:** Interne Iterations-Namen wurden fachlich umbenannt (`ServerCardViewModel.ModsAndTelemetry.cs`, `PowerToolsAndUpdaterTests.cs`, `PolishAndStabilityTests.cs`).
- **Repository & Dokumentation:** Shields.io-Badges (Release, CI, Lizenz, Plattform), Screenshots-Sektion in `README.md` sowie passende GitHub-Topics ergänzt.

## [0.3.1] - 2026-12-18

### Behoben
- **Dialog-Überlauf bei langen Release-Notes:** `DarkMessageDialog` und `ConfirmActionDialog` begrenzen `MaxHeight`/`MaxWidth` dynamisch auf den sichtbaren Arbeitsbereich (`SystemParameters.WorkArea`), nutzen einen echten `*`-Scrollbereich (`ScrollViewer`) mit fest angehefteter Button-Leiste unten und erlauben Größenänderungen (`ResizeMode="CanResize"`).
- **Saubere Release-Notes-Darstellung:** Rohe Markdown-Zeichen (`###`, `**`, `` ` ``, Links) werden vor der Anzeige im Update-Banner, im Release-Notes-Dialog und im kompakten Update-Bestätigungsdialog automatisch für Plain-Text bereinigt und passend gekürzt (`AppUpdateService.FormatReleaseNotesForPlainText`).

## [0.3.0] - 2026-12-18

### Hinzugefügt
- **Dashboard & Navigation:**
  - Persistenter Fensterzustand (Größe, Position, Maximiert) inkl. Multi-Monitor-Schutz beim Abtrennen eines Zweitbildschirms.
  - Globale Tastenkürzel (`Ctrl+S` Speichern, `Ctrl+F` Suche fokussieren, `F5` Aktualisieren, `Esc` Suche/Overlay schließen).
  - Server anpinnen (`★`) sowie auswählbare Dashboard-Sortierung (*Online zuerst*, *Name A–Z*, *Spiel*, *Spielerzahl*).
  - Frei ziehbare (`GridSplitter`) und auf Icon-Breite einklappbare Sidebar.
- **Config-Editor & Mod-Manager:**
  - UI-Virtualisierung (`VirtualizingStackPanel`) + 180-ms-Such-Debounce, Suchfeld-Placeholder mit `×`-Clear-Button sowie Rückfrage bei ungespeicherten Änderungen beim Datei- oder Serverwechsel.
  - Live-Validierung für Ganzzahlen, Ports (`0–65535`), Dezimalpunkte statt deutschem Komma sowie XML-/INI-/Palworld-Syntaxprüfung vor dem Speichern.
  - ASA Mod-Manager mit Live-Filter, *Alle an / Alle aus*, *IDs kopieren* und „Ungespeichert“-Indikator; Minecraft Mod-Manager mit Drag & Drop für `.jar`-Dateien und Löschen-Button.
- **Auto-Updater & Installer-Pipeline:**
  - GitHub Actions baut ab sofort automatisch auch `OttenHost-Setup.exe` (Inno Setup) und nimmt `OttenHost.exe` + `OttenHost-Setup.exe` gemeinsam in `SHA256SUMS.txt` und das Release auf.
  - Update-Banner mit Release-Notes-Dialog, *Version überspringen*, automatischem Aufräumen von `OttenHost.exe.old`, begrenztem Retry-Schutz im Update-Skript sowie optionalem Autostart-Task (`--minimized`) und `CloseApplications` im Installer.

### Verbessert & Gehärtet
- **Nicht-blockierender App-Start & Thread-Safety:** Process-Re-Attach und initiale Backup-Indexierung laufen asynchron nach dem Fensterstart; `MainViewModel` nutzt thread-sichere Server-Lookups und aktualisiert Dashboard-Statistiken nur noch bei tatsächlichen Status-/Spieleränderungen.
- **Backup, SteamCMD & Crash-Loop-Schutz:** Vorab-Speicherplatzprüfung (`DriveInfo`) und atomares `.zip.tmp`-Schreiben bei Backups, automatischer 1× Retry bei temporären SteamCMD-Fehlern sowie Crash-Loop-Schutz (pausiert Auto-Restart nach 3 Abstürzen innerhalb von 5 Minuten inkl. Toast & Webhook).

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
