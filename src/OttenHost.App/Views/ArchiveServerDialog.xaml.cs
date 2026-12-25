using System.Windows;
using System.Windows.Controls;
using OttenHost.Controls;
using OttenHost.Core.Games;
using OttenHost.Core.Models;
using OttenHost.Localization;
using OttenHost.Services.Archive;
using OttenHost.Services.Validation;

namespace OttenHost.Views;

/// <summary>
/// Lightweight configuration dialog for background server archiving.
/// </summary>
public partial class ArchiveServerDialog : Window
{
    private sealed record OptionItem<T>(T Value, string Label)
    {
        public override string ToString() => Label;
    }

    public ArchiveMode SelectedMode { get; private set; }
    public ArchiveFormat SelectedFormat { get; private set; }
    public ArchiveCompressionPreset SelectedCompression { get; private set; }
    public string Note { get; private set; } = string.Empty;

    public ArchiveServerDialog(
        ServerProfile profile,
        IGameDefinition game,
        IEnumerable<ServerProfile> activeProfiles,
        IEnumerable<TrashedServerEntry> trashedEntries)
    {
        InitializeComponent();
        DarkTitleBarHelper.Enable(this);

        SubtitleText.Text = Loc.Format("Archive_DialogSubtitle", profile.Name, game.DisplayName);

        ModeCombo.ItemsSource = new[]
        {
            new OptionItem<ArchiveMode>(ArchiveMode.Full, Loc.Get("Archive_Mode_Full")),
            new OptionItem<ArchiveMode>(ArchiveMode.Compact, Loc.Get("Archive_Mode_Compact"))
        };
        var defaultMode = ServerArchiveService.GetDefaultModeForGame(game);
        SelectedMode = defaultMode;
        ModeCombo.SelectedIndex = defaultMode == ArchiveMode.Compact ? 1 : 0;

        FormatCombo.ItemsSource = new[]
        {
            new OptionItem<ArchiveFormat>(ArchiveFormat.TarZst, Loc.Get("Archive_Format_TarZst")),
            new OptionItem<ArchiveFormat>(ArchiveFormat.Zip, Loc.Get("Archive_Format_Zip"))
        };
        SelectedFormat = ArchiveFormat.TarZst;
        FormatCombo.SelectedIndex = 0;

        CompressionCombo.ItemsSource = new[]
        {
            new OptionItem<ArchiveCompressionPreset>(ArchiveCompressionPreset.Balanced, Loc.Get("Archive_Comp_Balanced")),
            new OptionItem<ArchiveCompressionPreset>(ArchiveCompressionPreset.Maximum, Loc.Get("Archive_Comp_Maximum"))
        };
        SelectedCompression = ArchiveCompressionPreset.Balanced;
        CompressionCombo.SelectedIndex = 0;

        if (!ServerPathGuard.CanDeleteInstallDirectory(profile.InstallDirectory, profile.Id, activeProfiles, trashedEntries, out var conflictName))
        {
            SharedPathWarningText.Text = Loc.Format("Archive_SharedPathWarning", conflictName ?? string.Empty);
            SharedPathWarningText.Visibility = Visibility.Visible;
        }

        UpdateHints();
    }

    private void ModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateHints();
    private void FormatCombo_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateHints();

    private void UpdateHints()
    {
        if (ModeHintText is null || FormatHintText is null)
            return;

        if (ModeCombo.SelectedItem is OptionItem<ArchiveMode> modeItem)
        {
            ModeHintText.Text = modeItem.Value == ArchiveMode.Compact
                ? Loc.Get("Archive_Mode_Compact_Hint")
                : Loc.Get("Archive_Mode_Full_Hint");
        }

        if (FormatCombo.SelectedItem is OptionItem<ArchiveFormat> formatItem)
        {
            FormatHintText.Text = formatItem.Value == ArchiveFormat.TarZst
                ? Loc.Get("Archive_Format_TarZst_Hint")
                : Loc.Get("Archive_Format_Zip_Hint");
        }
    }

    private void StartBtn_Click(object sender, RoutedEventArgs e)
    {
        SelectedMode = (ModeCombo.SelectedItem as OptionItem<ArchiveMode>)?.Value ?? ArchiveMode.Full;
        SelectedFormat = (FormatCombo.SelectedItem as OptionItem<ArchiveFormat>)?.Value ?? ArchiveFormat.TarZst;
        SelectedCompression = (CompressionCombo.SelectedItem as OptionItem<ArchiveCompressionPreset>)?.Value ?? ArchiveCompressionPreset.Balanced;
        Note = NoteBox.Text?.Trim() ?? string.Empty;

        DialogResult = true;
        Close();
    }

    private void CancelBtn_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
