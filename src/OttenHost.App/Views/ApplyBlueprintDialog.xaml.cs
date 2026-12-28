using System.Windows;
using System.Windows.Controls;
using OttenHost.Core.Models;
using OttenHost.Localization;
using OttenHost.Services.Blueprints;
using OttenHost.ViewModels;

namespace OttenHost.Views;

public partial class ApplyBlueprintDialog : Window
{
    private readonly ServerBlueprint _blueprint;
    private readonly BlueprintService _blueprintService;

    public ServerCardViewModel? SelectedServer { get; private set; }

    public ApplyBlueprintDialog(
        ServerBlueprint blueprint,
        IReadOnlyList<ServerCardViewModel> matchingServers,
        BlueprintService blueprintService)
    {
        InitializeComponent();
        OttenHost.Controls.DarkTitleBarHelper.Enable(this);

        _blueprint = blueprint;
        _blueprintService = blueprintService;

        TitleText.Text = Loc.Format("BpApply_HeaderNamed", blueprint.Name);
        TargetServerCombo.ItemsSource = matchingServers;
        if (matchingServers.Count > 0)
            TargetServerCombo.SelectedIndex = 0;
        else
            ApplyButton.IsEnabled = false;
    }

    private void TargetServerCombo_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TargetServerCombo.SelectedItem is not ServerCardViewModel server)
        {
            DiffListView.ItemsSource = null;
            DiffCountText.Text = Loc.Get("BpApply_NoCompatibleServer");
            ApplyButton.IsEnabled = false;
            return;
        }

        SelectedServer = server;
        var diffs = _blueprintService.PreviewApply(_blueprint, server.Profile, server.Game);
        DiffListView.ItemsSource = diffs;
        DiffCountText.Text = diffs.Count == 0
            ? Loc.Get("BpApply_NoChanges")
            : Loc.Format("BpApply_ChangesCount", diffs.Count);
        ApplyButton.IsEnabled = true;
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedServer is null) return;
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
