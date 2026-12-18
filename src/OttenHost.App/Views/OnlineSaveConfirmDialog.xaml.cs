using System.Windows;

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

        SubtitleText.Text = $"\"{serverName}\" läuft aktuell. Änderungen in den Config-Dateien können beim Beenden vom Spiel überschrieben werden und greifen erst nach einem Neustart.";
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
