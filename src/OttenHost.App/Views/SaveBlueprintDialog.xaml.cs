using System.Windows;
using OttenHost.Core.Models;

namespace OttenHost.Views;

public partial class SaveBlueprintDialog : Window
{
    public BlueprintCaptureOptions? CaptureOptions { get; private set; }

    public SaveBlueprintDialog(ServerProfile sourceProfile, bool supportsMods)
    {
        InitializeComponent();
        OttenHost.Controls.DarkTitleBarHelper.Enable(this);

        NameBox.Text = $"{sourceProfile.Name} Vorlage";
        TagsBox.Text = supportsMods && !string.IsNullOrWhiteSpace(sourceProfile.Mods) ? "QoL, Custom" : "Standard";
        IncludeModsBox.IsEnabled = supportsMods;
        IncludeModsBox.IsChecked = supportsMods;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(NameBox.Text))
        {
            DarkMessageDialog.Show(this, "Bitte gib einen Blueprint-Namen ein.", "OttenHost", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var tags = TagsBox.Text
            .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim())
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        CaptureOptions = new BlueprintCaptureOptions
        {
            Name = NameBox.Text.Trim(),
            Description = DescriptionBox.Text.Trim(),
            Tags = tags,
            IncludeMods = IncludeModsBox.IsChecked == true,
            IncludeConfigDiffsFromDefault = IncludeConfigsBox.IsChecked == true,
            IncludeAutomationAndBackups = IncludeAutomationBox.IsChecked == true,
            IncludePasswords = IncludePasswordsBox.IsChecked == true
        };

        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
