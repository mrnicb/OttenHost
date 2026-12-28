using System.Globalization;
using System.Text.Json;
using System.Windows;
using OttenHost.Core.Models;
using OttenHost.Localization;

namespace OttenHost.Views;

public partial class EditBlueprintDialog : Window
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly ServerBlueprint _blueprint;

    public EditBlueprintDialog(ServerBlueprint blueprint)
    {
        InitializeComponent();
        OttenHost.Controls.DarkTitleBarHelper.Enable(this);
        _blueprint = blueprint;

        NameBox.Text = blueprint.Name;
        TagsBox.Text = string.Join(", ", blueprint.Tags);
        DescriptionBox.Text = blueprint.Description;
        ModIdsBox.Text = blueprint.ModIds;
        MaxPlayersBox.Text = blueprint.ProfileOverrides.MaxPlayers?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        BackupIntervalBox.Text = blueprint.ProfileOverrides.BackupIntervalMinutes?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        ExtraArgsBox.Text = blueprint.ProfileOverrides.ExtraLaunchArgs ?? string.Empty;
        ConfigOverridesJsonBox.Text = JsonSerializer.Serialize(blueprint.ConfigOverrides, JsonOptions);
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(NameBox.Text))
        {
            DarkMessageDialog.Show(this, Loc.Get("BpEdit_ErrEmptyName"), "OttenHost", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        Dictionary<string, Dictionary<string, string>> parsedOverrides;
        try
        {
            parsedOverrides = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(
                ConfigOverridesJsonBox.Text, JsonOptions)
                ?? new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            DarkMessageDialog.Show(this, Loc.Format("BpEdit_ErrInvalidJson", ex.Message), "OttenHost", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        _blueprint.Name = NameBox.Text.Trim();
        _blueprint.Description = DescriptionBox.Text.Trim();
        _blueprint.ModIds = ModIdsBox.Text.Trim();
        _blueprint.Tags = TagsBox.Text.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim()).Where(t => !string.IsNullOrWhiteSpace(t)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        _blueprint.ProfileOverrides.MaxPlayers = int.TryParse(MaxPlayersBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var mp) && mp > 0 ? mp : null;
        _blueprint.ProfileOverrides.BackupIntervalMinutes = int.TryParse(BackupIntervalBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var bi) && bi > 0 ? bi : null;
        _blueprint.ProfileOverrides.ExtraLaunchArgs = string.IsNullOrWhiteSpace(ExtraArgsBox.Text) ? null : ExtraArgsBox.Text.Trim();
        _blueprint.ConfigOverrides = parsedOverrides;

        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
