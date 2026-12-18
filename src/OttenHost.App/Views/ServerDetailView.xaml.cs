using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using OttenHost.ViewModels;

namespace OttenHost.Views;

public partial class ServerDetailView : UserControl
{
    public ServerDetailView()
    {
        InitializeComponent();
    }

    private void ProfileSetting_OnChanged(object sender, RoutedEventArgs e)
    {
        if (IsLoaded && sender is UIElement el && el.IsKeyboardFocusWithin && DataContext is ServerCardViewModel vm)
            vm.MarkProfileDirty();
    }

    private void BrowseCustomBackupDir_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ServerCardViewModel vm)
            return;

        var dialog = new OpenFolderDialog
        {
            Title = "Benutzerdefinierten Backup-Ordner auswählen (z.B. zweite Festplatte oder NAS)"
        };
        if (dialog.ShowDialog() == true)
        {
            vm.Profile.CustomBackupDirectory = dialog.FolderName;
            vm.PersistProfileOnly();
            vm.RefreshBackups();
        }
    }
}
