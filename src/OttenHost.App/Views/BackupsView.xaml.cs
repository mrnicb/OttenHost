using System.Windows;
using System.Windows.Controls;
using OttenHost.ViewModels;

namespace OttenHost.Views;

public partial class BackupsView : UserControl
{
    public BackupsView()
    {
        InitializeComponent();
    }

    private void ResetFilter_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.BackupFilterServerId = "ALL";
    }

    private void RefreshArchives_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.Archives.Refresh();
    }
}
