using System.Windows;
using OttenHost.Core.Games;
using OttenHost.Core.Models;
using OttenHost.Localization;
using OttenHost.Services.Import;

namespace OttenHost.Views;

public partial class DuplicateServerDialog : Window
{
    public ServerDuplicateOptions? ResultOptions { get; private set; }

    public DuplicateServerDialog(ServerProfile source, IGameDefinition game)
    {
        InitializeComponent();
        OttenHost.Controls.DarkTitleBarHelper.Enable(this);

        SubtitleText.Text = Loc.Format("Dup_Subtitle", source.Name, game.DisplayName);
        NewNameBox.Text = Loc.Format("Dup_DefaultNameFormat", source.Name);
        MapComboBox.ItemsSource = game.AvailableMaps;
        MapComboBox.Text = string.IsNullOrWhiteSpace(source.MapName) ? game.DefaultMap : source.MapName;
        IncludeSavegamesCheckBox.IsChecked = false;
    }

    private void Duplicate_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(NewNameBox.Text))
        {
            DarkMessageDialog.Show(this, Loc.Get("Dup_ErrMissingName"), Loc.Get("Dup_DialogName"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        ResultOptions = new ServerDuplicateOptions
        {
            NewName = NewNameBox.Text.Trim(),
            NewMapName = MapComboBox.Text?.Trim(),
            IncludeSavegames = IncludeSavegamesCheckBox.IsChecked == true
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
