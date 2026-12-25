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

    private void PickAccentSwatch_Click(object sender, RoutedEventArgs e) => PickSwatch("Accent", sender);
    private void PickCanvasSwatch_Click(object sender, RoutedEventArgs e) => PickSwatch("Canvas", sender);
    private void PickSurfaceSwatch_Click(object sender, RoutedEventArgs e) => PickSwatch("Surface", sender);
    private void PickSidebarSwatch_Click(object sender, RoutedEventArgs e) => PickSwatch("Sidebar", sender);

    private void PickSwatch(string slot, object sender)
    {
        if (DataContext is MainViewModel vm && sender is FrameworkElement el && el.DataContext is string hex)
            vm.PickCustomColor($"{slot}|{hex}");
    }
}
