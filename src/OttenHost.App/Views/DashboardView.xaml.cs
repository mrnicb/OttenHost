using System.Windows;
using System.Windows.Controls;

namespace OttenHost.Views;

public partial class DashboardView : UserControl
{
    public DashboardView()
    {
        InitializeComponent();
    }

    private void ClearDashboardSearch_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is ViewModels.MainViewModel vm)
            vm.DashboardSearchText = string.Empty;
    }
}
