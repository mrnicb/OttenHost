using System.Windows;
using Microsoft.Win32;
using OttenHost.ViewModels;

namespace OttenHost.Views;

public partial class NewServerWizardWindow : Window
{
    private readonly NewServerWizardViewModel _vm;

    public NewServerWizardWindow(NewServerWizardViewModel vm)
    {
        InitializeComponent();
        OttenHost.Controls.DarkTitleBarHelper.Enable(this);
        _vm = vm;
        DataContext = vm;
        vm.Completed += _ =>
        {
            if (IsLoaded && IsVisible)
                Close();
        };
        vm.SwitchToAsamImportRequested += () =>
        {
            Tag = "SWITCH_ASAM";
            Close();
        };
    }

    private void BrowseInstallDir_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Installationsordner für den Server auswählen"
        };
        if (dialog.ShowDialog(this) == true)
            _vm.InstallDirectory = dialog.FolderName;
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
