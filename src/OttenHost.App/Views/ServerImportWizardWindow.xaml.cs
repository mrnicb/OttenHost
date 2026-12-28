using System.Windows;
using Microsoft.Win32;
using OttenHost.Localization;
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
        try
        {
            var dialog = new OpenFolderDialog
            {
                Title = Loc.Get("Import_BrowseSourceTitle")
            };
            if (dialog.ShowDialog(this) == true)
            {
                _vm.SelectedFolder = dialog.FolderName;
                await _vm.ScanFolderAsync();
            }
        }
        catch (Exception ex)
        {
            DarkMessageDialog.Show(
                this,
                Loc.Format("Import_ScanFailed", ex.Message),
                Loc.Get("Import_DialogTitle"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void BrowseCopyDest_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = Loc.Get("Import_BrowseCopyDestTitle")
        };
        if (dialog.ShowDialog(this) == true)
            _vm.CopyDestinationRoot = dialog.FolderName;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
