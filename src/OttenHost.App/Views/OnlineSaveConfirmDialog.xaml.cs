using System.Windows;
using OttenHost.Localization;

namespace OttenHost.Views;

public enum OnlineSaveAction
{
    Cancel,
    SaveOnly,
    StopSaveRestart
}

public partial class OnlineSaveConfirmDialog : Window
{
    public OnlineSaveAction SelectedAction { get; private set; } = OnlineSaveAction.Cancel;

    public OnlineSaveConfirmDialog(string serverName, string? extraDetails = null)
    {
        InitializeComponent();
        OttenHost.Controls.DarkTitleBarHelper.Enable(this);

        SubtitleText.Text = Loc.Format("OnlineSave_SubtitleForServer", serverName);
        if (!string.IsNullOrWhiteSpace(extraDetails))
            DetailText.Text = extraDetails;
    }

    private void StopSaveRestart_Click(object sender, RoutedEventArgs e)
    {
        SelectedAction = OnlineSaveAction.StopSaveRestart;
        DialogResult = true;
        Close();
    }

    private void SaveOnly_Click(object sender, RoutedEventArgs e)
    {
        SelectedAction = OnlineSaveAction.SaveOnly;
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        SelectedAction = OnlineSaveAction.Cancel;
        DialogResult = false;
        Close();
    }
}
