using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using OttenHost.ViewModels;

namespace OttenHost.Views;

public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
    }

    private void BrowseDefaultBackupsDir_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
            return;

        var dialog = new OpenFolderDialog
        {
            Title = "Globalen Standard-Backup-Ordner auswählen"
        };
        if (dialog.ShowDialog() == true)
        {
            vm.Settings.DefaultBackupsDirectory = dialog.FolderName;
            vm.DataStore.SaveSettings(vm.Settings);
            vm.RefreshAllBackups();
        }
    }

    private void BrowseDefaultArchivesDir_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
            return;

        var dialog = new OpenFolderDialog
        {
            Title = "Standard-Archiv-Ordner auswählen"
        };
        if (dialog.ShowDialog() == true)
        {
            vm.Settings.DefaultArchivesDirectory = dialog.FolderName;
            vm.DataStore.SaveSettings(vm.Settings);
            vm.Archives.Refresh();
        }
    }
}
