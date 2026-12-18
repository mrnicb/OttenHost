using System.Windows;
using Microsoft.Win32;
using OttenHost.ViewModels;

namespace OttenHost.Views;

public partial class ServerImportWizardWindow : Window
{
    private readonly ServerImportWizardViewModel _vm;

    public ServerImportWizardWindow(ServerImportWizardViewModel vm)
    {
        InitializeComponent();
        OttenHost.Controls.DarkTitleBarHelper.Enable(this);
        _vm = vm;
        DataContext = vm;
        vm.Completed += () =>
        {
            if (IsLoaded && IsVisible)
                Close();
        };
    }

    private async void BrowseSource_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Bestehenden Server-Ordner auswählen (ASAM, Steam oder beliebig)"
        };
        if (dialog.ShowDialog(this) == true)
        {
            _vm.SelectedFolder = dialog.FolderName;
            await _vm.ScanFolderAsync();
        }
    }

    private void BrowseCopyDest_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Zielordner für geklonte Kopie auswählen"
        };
        if (dialog.ShowDialog(this) == true)
            _vm.CopyDestinationRoot = dialog.FolderName;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
