using System.IO;
using System.Windows;
using OttenHost.Services.Storage;
using OttenHost.ViewModels;

namespace OttenHost.Views;

public partial class PermanentDeleteDialog : Window
{
    public bool DeleteInstallFolders => DeleteInstallFolderCheckBox.IsEnabled && DeleteInstallFolderCheckBox.IsChecked == true;
    public bool DeleteBackupFolders => DeleteBackupsCheckBox.IsEnabled && DeleteBackupsCheckBox.IsChecked == true;

    public PermanentDeleteDialog(IReadOnlyList<TrashedServerItemViewModel> items, TrashService trashService)
    {
        InitializeComponent();
        OttenHost.Controls.DarkTitleBarHelper.Enable(this);

        if (items.Count == 1)
        {
            var item = items[0];
            Title = $"Endgültig löschen: {item.Name} – OttenHost";
            HeaderText.Text = $"\"{item.Name}\" endgültig löschen";
            SubtitleText.Text = "Diese Aktion kann nicht rückgängig gemacht werden. Wähle genau aus, welche Daten entfernt werden sollen.";
            RemoveProfileCheckBox.Content = "Serverprofil endgültig entfernen";

            var isSafe = trashService.IsPathSafeToDelete(item.InstallDirectory, out var unsafeReason);
            if (!isSafe)
            {
                DeleteInstallFolderCheckBox.IsChecked = false;
                DeleteInstallFolderCheckBox.IsEnabled = false;
                InstallPathInfoText.Text = $"Pfad aus Sicherheitsgründen gesperrt: {unsafeReason}";
                InPlaceWarningText.Text = $"Schutz aktiv: Der Installationsordner ({item.InstallDirectory}) kann nicht gelöscht werden ({unsafeReason}).";
                InPlaceWarningBanner.Visibility = Visibility.Visible;
            }
            else if (item.IsInPlaceLinked)
            {
                DeleteInstallFolderCheckBox.IsChecked = false;
                DeleteInstallFolderCheckBox.IsEnabled = Directory.Exists(item.InstallDirectory);
                InstallPathInfoText.Text = $"Verknüpfter Pfad ({item.InstallSizeDisplay}): {item.InstallDirectory}";
                InPlaceWarningText.Text =
                    "Achtung – Verknüpfter Ordner (In-Place): Dieser Server verweist auf eine bestehende/Steam-Client-Installation außerhalb von OttenHost. " +
                    "Der Installationsordner ist daher standardmäßig NICHT zum Löschen ausgewählt.";
                InPlaceWarningBanner.Visibility = Visibility.Visible;
            }
            else
            {
                var exists = !string.IsNullOrWhiteSpace(item.InstallDirectory) && Directory.Exists(item.InstallDirectory);
                DeleteInstallFolderCheckBox.IsChecked = exists;
                DeleteInstallFolderCheckBox.IsEnabled = exists;
                InstallPathInfoText.Text = exists
                    ? $"OttenHost-verwalteter Ordner ({item.InstallSizeDisplay}): {item.InstallDirectory}"
                    : $"Ordner auf der Festplatte nicht vorhanden: {item.InstallDirectory}";
            }

            var hasBackups = !string.IsNullOrWhiteSpace(item.BackupDirectory) && Directory.Exists(item.BackupDirectory);
            var backupSafe = hasBackups && trashService.IsPathSafeToDelete(item.BackupDirectory, out _);
            DeleteBackupsCheckBox.IsChecked = false;
            DeleteBackupsCheckBox.IsEnabled = hasBackups && backupSafe;
            BackupPathInfoText.Text = hasBackups
                ? $"Backup-Ordner ({item.BackupSizeDisplay}): {item.BackupDirectory}"
                : $"Kein Backup-Ordner vorhanden ({item.BackupDirectory})";
        }
        else
        {
            Title = "Papierkorb leeren – OttenHost";
            HeaderText.Text = $"Papierkorb leeren ({items.Count} Server)";
            SubtitleText.Text = "Alle Serverprofile im Papierkorb werden endgültig entfernt. Festplattendaten werden nur gelöscht, wenn du dies unten auswählst.";
            RemoveProfileCheckBox.Content = $"Alle {items.Count} Serverprofile endgültig entfernen";
            DeleteButton.Content = "Papierkorb leeren";

            var anyInPlace = items.Any(x => x.IsInPlaceLinked);
            var safeManagedCount = items.Count(x => !x.IsInPlaceLinked && Directory.Exists(x.InstallDirectory) && trashService.IsPathSafeToDelete(x.InstallDirectory, out _));
            var safeExistingTotalCount = items.Count(x => Directory.Exists(x.InstallDirectory) && trashService.IsPathSafeToDelete(x.InstallDirectory, out _));
            var totalInstallBytes = items.Sum(x => x.InstallFolderBytes ?? 0);
            var totalBackupBytes = items.Sum(x => x.BackupFolderBytes ?? 0);
            var existingBackupCount = items.Count(x => !string.IsNullOrWhiteSpace(x.BackupDirectory) && Directory.Exists(x.BackupDirectory) && trashService.IsPathSafeToDelete(x.BackupDirectory, out _));

            // If ANY in-place server is present, default unchecked to prevent accidental Steam/custom folder wipe.
            DeleteInstallFolderCheckBox.IsEnabled = safeExistingTotalCount > 0;
            DeleteInstallFolderCheckBox.IsChecked = !anyInPlace && safeManagedCount > 0;
            InstallPathInfoText.Text = safeExistingTotalCount > 0
                ? $"{safeExistingTotalCount} vorhandene Installationsordner (ca. {TrashService.FormatByteSize(totalInstallBytes)} gesamt)"
                : "Keine löschbaren Installationsordner gefunden.";

            if (anyInPlace)
            {
                InPlaceWarningText.Text =
                    "Achtung: Mindestens ein Server im Papierkorb ist verknüpft (In-Place / z. B. steamapps\\common). " +
                    "Daher ist das Löschen der Installationsordner standardmäßig abgewählt. Prüfe die Pfade vor dem Aktivieren sorgfältig!";
                InPlaceWarningBanner.Visibility = Visibility.Visible;
            }

            DeleteBackupsCheckBox.IsChecked = false;
            DeleteBackupsCheckBox.IsEnabled = existingBackupCount > 0;
            BackupPathInfoText.Text = existingBackupCount > 0
                ? $"{existingBackupCount} Backup-Ordner (ca. {TrashService.FormatByteSize(totalBackupBytes)} gesamt)"
                : "Keine vorhandenen Backup-Ordner gefunden.";
        }
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
