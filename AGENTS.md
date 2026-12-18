---
description: Verbindliche Architektur- und Sicherheitsregeln für das OttenHost-Projekt (.NET 10 / WPF).
---

# OttenHost Entwicklungsregeln

1. **Einheitliche dunkle Dialoge:** In `OttenHost.App` für Hinweise, Fehler und Bestätigungen immer `DarkMessageDialog.Show(...)` (oder die spezialisierten dunklen Dialoge) statt `System.Windows.MessageBox.Show(...)` verwenden. Einzige Ausnahme ist der Notfall-Catch in `App.xaml.cs` (`DispatcherUnhandledException`), falls WPF-Ressourcen nicht geladen sind.
2. **WPF `System.IO` Imports:** `OttenHost.App.csproj` nutzt `<UseWPF>true</UseWPF>` und importiert `System.IO` trotz `<ImplicitUsings>enable</ImplicitUsings>` nicht implizit. `using System.IO;` in Dateien mit `Path`/`File`/`Directory` niemals blind entfernen.
3. **Sicheres `OnClosing` in `MainWindow`:** Innerhalb von `MainWindow.OnClosing` niemals synchron `Close()` aufrufen oder Dialoge vor dem Abbruch (`e.Cancel = true`) öffnen; Schließabfragen und Shutdown immer über `Dispatcher.BeginInvoke` mit Guard-Flags entkoppeln.
4. **Diagnose-Schwärzung (`DiagnosticsExportService`):** Jedes neue Passwort-, Token- oder API-Key-Feld in `AppSettings` oder `ServerProfile` muss direkt in `DiagnosticsExportService.SanitizeSettings` / `SanitizeProfile` (inkl. `LaunchPasswordArgRegex`) geschwärzt und in `DiagnosticsExportServiceTests` getestet werden.
