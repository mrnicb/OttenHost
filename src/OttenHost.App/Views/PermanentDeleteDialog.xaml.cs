using System.IO;
using System.Windows;
using OttenHost.Localization;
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
            Title = Loc.Format("PermDel_SingleTitle", item.Name);
            HeaderText.Text = Loc.Format("PermDel_SingleHeader", item.Name);
            SubtitleText.Text = Loc.Get("PermDel_SingleSubtitle");
            RemoveProfileCheckBox.Content = Loc.Get("PermDel_RemoveProfile");

            var isSafe = trashService.IsPathSafeToDelete(item.InstallDirectory, out var unsafeReason);
            if (!isSafe)
            {
                var reasonText = unsafeReason ?? string.Empty;
                DeleteInstallFolderCheckBox.IsChecked = false;
                DeleteInstallFolderCheckBox.IsEnabled = false;
                InstallPathInfoText.Text = Loc.Format("PermDel_PathBlockedInfo", reasonText);
                InPlaceWarningText.Text = Loc.Format("PermDel_PathBlockedBanner", item.InstallDirectory, reasonText);
                InPlaceWarningBanner.Visibility = Visibility.Visible;
            }
            else if (item.IsInPlaceLinked)
            {
                DeleteInstallFolderCheckBox.IsChecked = false;
                DeleteInstallFolderCheckBox.IsEnabled = Directory.Exists(item.InstallDirectory);
                InstallPathInfoText.Text = Loc.Format("PermDel_LinkedPathInfo", item.InstallSizeDisplay, item.InstallDirectory);
                InPlaceWarningText.Text = Loc.Get("PermDel_LinkedWarningBanner");
                InPlaceWarningBanner.Visibility = Visibility.Visible;
            }
            else
            {
                var exists = !string.IsNullOrWhiteSpace(item.InstallDirectory) && Directory.Exists(item.InstallDirectory);
                DeleteInstallFolderCheckBox.IsChecked = exists;
                DeleteInstallFolderCheckBox.IsEnabled = exists;
                InstallPathInfoText.Text = exists
                    ? Loc.Format("PermDel_ManagedPathInfo", item.InstallSizeDisplay, item.InstallDirectory)
                    : Loc.Format("PermDel_MissingPathInfo", item.InstallDirectory);
            }

            var hasBackups = !string.IsNullOrWhiteSpace(item.BackupDirectory) && Directory.Exists(item.BackupDirectory);
            var backupSafe = hasBackups && trashService.IsPathSafeToDelete(item.BackupDirectory, out _);
            DeleteBackupsCheckBox.IsChecked = false;
            DeleteBackupsCheckBox.IsEnabled = hasBackups && backupSafe;
            BackupPathInfoText.Text = hasBackups
                ? Loc.Format("PermDel_BackupPathInfo", item.BackupSizeDisplay, item.BackupDirectory)
                : Loc.Format("PermDel_NoBackupPathInfo", item.BackupDirectory);
        }
        else
        {
            Title = Loc.Get("PermDel_EmptyTrashTitle");
            HeaderText.Text = Loc.Format("PermDel_EmptyTrashHeader", items.Count);
            SubtitleText.Text = Loc.Get("PermDel_EmptyTrashSubtitle");
            RemoveProfileCheckBox.Content = Loc.Format("PermDel_RemoveAllProfiles", items.Count);
            DeleteButton.Content = Loc.Get("Trash_EmptyBtn");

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
                ? Loc.Format("PermDel_MultiInstallInfo", safeExistingTotalCount, TrashService.FormatByteSize(totalInstallBytes))
                : Loc.Get("PermDel_MultiInstallNone");

            if (anyInPlace)
            {
                InPlaceWarningText.Text = Loc.Get("PermDel_MultiLinkedWarning");
                InPlaceWarningBanner.Visibility = Visibility.Visible;
            }

            DeleteBackupsCheckBox.IsChecked = false;
            DeleteBackupsCheckBox.IsEnabled = existingBackupCount > 0;
            BackupPathInfoText.Text = existingBackupCount > 0
                ? Loc.Format("PermDel_MultiBackupInfo", existingBackupCount, TrashService.FormatByteSize(totalBackupBytes))
                : Loc.Get("PermDel_MultiBackupNone");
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
