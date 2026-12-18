# OttenHost

**OttenHost** ist ein moderner Multi-Game Dedicated Server Manager für Windows (.NET 10 / WPF), inspiriert von CSBrad/ASAM – mit aufgeräumtem Dark-Theme-UI, Zero-Setup für SteamCMD, verlustfreiem ASAM-Import und einer erweiterbaren Spiel-Architektur.

## Kernfunktionen (MVP)
- **Zero-Setup SteamCMD:** Prüft beim ersten Start automatisch `%LocalAppData%\OttenHost\tools\steamcmd` (bzw. `./data/tools/steamcmd` im Portabel-Modus) und lädt SteamCMD selbstständig herunter.
- **Unterstützte Spiele ab Werk:**
  1. **ARK: Survival Ascended (ASA)** (App-ID `2430930`): `GameUserSettings.ini` & `Game.ini`, Mods (`-mods=...`), Cluster/Cross-ARK (`-clusterid`, `-ClusterDirOverride`), Source RCON.
  2. **7 Days to Die Dedicated Server** (App-ID `294420`): `serverconfig.xml` (GUI + Raw XML), Telnet-Konsole, Web-Admin-Link, Savegame-Verwaltung.
  3. **Palworld Dedicated Server** (App-ID `2394010`): `PalWorldSettings.ini` (`OptionSettings=(...)` Formular + Raw-Editor), REST-API & Source RCON, Savegame-Verwaltung.
- **Universeller „Bestehenden Server importieren“-Assistent:** Unterstützt ASAM-Ordner, reguläre Steam-Client-Installationen (`steamapps\common`, inkl. automatischer **„Im Steam-Ordner suchen“**-Funktion über `libraryfolders.vdf`) sowie beliebige Server-Ordner für **ASA**, **Palworld** und **7 Days to Die**.
  - **Verknüpfen (In-Place):** Übernimmt den Originalpfad ohne Dateien zu verschieben, zu kopieren oder zu löschen (inkl. Toggle für SteamCMD-Updates, um Konflikte mit dem Steam-Client zu vermeiden).
  - **Kopieren (Klonen):** Kopiert wahlweise den gesamten Server oder nur Savegames + Configs ins OttenHost-Verzeichnis; Originalordner bleibt unangetastet.
- **Erweiterte Backups & 1-Klick-Restore:**
  - Intervall-Vorlagen (`15 Min`, `30 Min`, `1 Std`, `6 Std`, `24 Std` oder frei), optional *„nur sichern, wenn der Server läuft“*, *„Backup beim Stoppen“* und *„Backup vor SteamCMD-Updates“*.
  - Crash-sichere Erstellung: sendet vor dem Packen bei laufendem Server zuerst den Save-Befehl (`SaveWorld` / `Save` / `saveworld`), wartet konfigurierbar ab und packt dann Savegames + Configs als `<Spiel>_<Map>_yyyy-MM-dd_HH-mm.zip`.
  - Aufbewahrung nach Anzahl (`MaxBackups`) und Alter (`MaxAgeDays`), frei wählbarer globaler oder pro-Server Backup-Ordner (z. B. zweite Festplatte / NAS), Auslöser-Tags & Kurz-Notizen sowie automatisches Stoppen + Sicherheits-Snapshot vor einem Restore.
- **Dual-Config-Editor:** Kategorisierter GUI-Editor mit Suche & Reset + syntax-highlighted Raw-Editor (AvalonEdit) mit Live-Synchronisation und automatischer `.bak`-Sicherung vor dem Speichern.
- **Dashboard, Konsole & Automatisierung:** Live-CPU/RAM/Spieler-Metriken, sauberer Graceful-Shutdown über RCON/Telnet/REST, Auto-Backup (ZIP) + 1-Klick-Restore, geplante Neustarts mit In-Game-Warnung, Crash-Auto-Restart, Port-Konflikt-Prüfung, Discord Webhook & optionaler Discord-Bot.

## Speicherort & Portabler Modus
Standardmäßig speichert OttenHost Profile, Einstellungen, Backups und SteamCMD unter:
- `%LocalAppData%\OttenHost`

Für den **portablen Modus** lege einfach einen leeren Ordner `data` oder eine Datei `portable.flag` neben `OttenHost.exe` an (oder starte mit `OttenHost.exe --portable`). Dann liegen alle Daten in `./data`.

## Bauen, Testen & Single-File Publish (`OttenHost.exe`)

```powershell
# Solution bauen
dotnet build OttenHost.sln -c Release

# Unit-Tests ausführen
dotnet test OttenHost.sln -c Release

# Als einzelne, eigenständige Windows-x64 Executable veröffentlichen
dotnet publish src\OttenHost.App\OttenHost.App.csproj -p:PublishProfile=win-x64-singlefile
```
Die fertige `OttenHost.exe` (Self-Contained Single-File ohne benötigte .NET-Installation) liegt danach unter `publish\win-x64\OttenHost.exe`.

---

## Neues Spiel hinzufügen (Erweiterungs-Anleitung)

OttenHost trennt Spieldefinitionen sauber von der Core-Engine. Es gibt zwei Wege:

### Option A: Per JSON-Manifest (ohne Neukompilierung)
1. Lege eine `.json`-Datei in `%LocalAppData%\OttenHost\games\` (oder `./data/games/` bzw. `./games/`) ab. Eine fertige Vorlage liegt unter [`games/example-valheim.json.sample`](games/example-valheim.json.sample).
2. Definiere dort `id`, `displayName`, `steamAppId`, `serverExecutableRelativePath`, Standardports, `launchArgumentsTemplate` (mit Platzhaltern wie `{Map}`, `{GamePort}`, `{SessionName}`, `{ExtraArgs}`), `configFiles` und `configSchemas`.
3. Klicke in OttenHost unter **Globale Einstellungen → Manifeste neu laden** (oder starte die App neu).

### Option B: Als C#-Provider (`IGameDefinition`)
1. Erstelle eine neue Klasse in `src\OttenHost.GameDefinitions\`, die `OttenHost.Core.Games.IGameDefinition` implementiert (siehe [`ArkAscendedGameDefinition.cs`](src/OttenHost.GameDefinitions/ArkAscendedGameDefinition.cs) als Referenz).
2. Implementiere Ports, Config-Dateien, Feld-Schemas für den GUI-Editor, `BuildLaunchArguments(...)`, Save/Log-Pfade und optionale RCON/Telnet-Quick-Commands.
3. Registriere die Klasse in `GameDefinitionRegistry.RegisterBuiltIn()` in [`GameDefinitionRegistry.cs`](src/OttenHost.GameDefinitions/GameDefinitionRegistry.cs).
