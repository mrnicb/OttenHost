using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using OttenHost.Core.Games;
using OttenHost.Core.Models;
using OttenHost.Localization;
using OttenHost.Services.Archive;
using OttenHost.Services.Validation;

namespace OttenHost.Views;

public partial class ArchiveServerDialog : Window
{
    private sealed record OptionItem<T>(T Value, string Label)
    {
        public override string ToString() => Label;
    }

    private readonly ServerProfile _profile;
    private readonly IGameDefinition _game;
    private readonly ServerArchiveService _archiveService;
    private readonly IReadOnlyList<ServerProfile> _activeProfiles;
    private readonly IReadOnlyList<TrashedServerEntry> _trashedEntries;

    private CancellationTokenSource? _cts;
    private bool _isRunning;

    public ArchiveResult? Result { get; private set; }

    public ArchiveServerDialog(
        ServerProfile profile,
        IGameDefinition game,
        ServerArchiveService archiveService,
        IEnumerable<ServerProfile> activeProfiles,
        IEnumerable<TrashedServerEntry> trashedEntries)
    {
        InitializeComponent();

        _profile = profile;
        _game = game;
        _archiveService = archiveService;
        _activeProfiles = activeProfiles.ToList();
        _trashedEntries = trashedEntries.ToList();

        SubtitleText.Text = Loc.Format("Archive_DialogSubtitle", profile.Name, game.DisplayName);

        ModeCombo.ItemsSource = new[]
        {
            new OptionItem<ArchiveMode>(ArchiveMode.Full, Loc.Get("Archive_Mode_Full")),
            new OptionItem<ArchiveMode>(ArchiveMode.Compact, Loc.Get("Archive_Mode_Compact"))
        };
        var defaultMode = ServerArchiveService.GetDefaultModeForGame(game);
        ModeCombo.SelectedIndex = defaultMode == ArchiveMode.Compact ? 1 : 0;

        FormatCombo.ItemsSource = new[]
        {
            new OptionItem<ArchiveFormat>(ArchiveFormat.TarZst, Loc.Get("Archive_Format_TarZst")),
            new OptionItem<ArchiveFormat>(ArchiveFormat.Zip, Loc.Get("Archive_Format_Zip"))
        };
        FormatCombo.SelectedIndex = 0;

        CompressionCombo.ItemsSource = new[]
        {
            new OptionItem<ArchiveCompressionPreset>(ArchiveCompressionPreset.Balanced, Loc.Get("Archive_Comp_Balanced")),
            new OptionItem<ArchiveCompressionPreset>(ArchiveCompressionPreset.Maximum, Loc.Get("Archive_Comp_Maximum"))
        };
        CompressionCombo.SelectedIndex = 0;

        if (!ServerPathGuard.CanDeleteInstallDirectory(profile.InstallDirectory, profile.Id, _activeProfiles, _trashedEntries, out var conflictName))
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

    private async void StartBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_isRunning)
            return;

        var mode = (ModeCombo.SelectedItem as OptionItem<ArchiveMode>)?.Value ?? ArchiveMode.Full;
        var format = (FormatCombo.SelectedItem as OptionItem<ArchiveFormat>)?.Value ?? ArchiveFormat.TarZst;
        var preset = (CompressionCombo.SelectedItem as OptionItem<ArchiveCompressionPreset>)?.Value ?? ArchiveCompressionPreset.Balanced;
        var note = NoteBox.Text?.Trim();

        _isRunning = true;
        OptionsPanel.IsEnabled = false;
        StartBtn.IsEnabled = false;
        ProgressPanel.Visibility = Visibility.Visible;
        StatusText.Text = Loc.Get("Archive_Status_Preparing");
        PercentText.Text = "0 %";
        ArchiveProgressBar.IsIndeterminate = true;

        var localCts = new CancellationTokenSource();
        _cts = localCts;

        try
        {
            var progress = new Progress<ArchiveProgress>(p =>
            {
                ArchiveProgressBar.IsIndeterminate = p.IsIndeterminate;
                ArchiveProgressBar.Value = Math.Clamp(p.Percent, 0, 100);
                PercentText.Text = p.IsIndeterminate ? "…" : $"{Math.Round(p.Percent)} %";
                StatusText.Text = p.TotalFiles > 0
                    ? $"{p.Stage} ({p.ProcessedFiles}/{p.TotalFiles}): {Path.GetFileName(p.CurrentFile)}"
                    : $"{p.Stage}: {Path.GetFileName(p.CurrentFile)}";
            });

            var result = await _archiveService.ArchiveServerAsync(
                _profile,
                _game,
                mode,
                format,
                preset,
                note,
                isServerRunning: false,
                allActiveProfiles: _activeProfiles,
                trashedEntries: _trashedEntries,
                deleteSourceDirectory: true,
                progress: progress,
                cancellationToken: localCts.Token);

            Result = result;
            DialogResult = true;
            Close();
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = Loc.Get("Archive_CancelledStatus");
            ArchiveProgressBar.IsIndeterminate = false;
            DarkMessageDialog.Show(
                Loc.Get("Archive_CancelledMsg"),
                Loc.Get("Archive_DialogHeader"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ArchiveProgressBar.IsIndeterminate = false;
            DarkMessageDialog.Show(
                Loc.Format("Archive_ErrorMsg", ex.Message),
                Loc.Get("Archive_DialogHeader"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            _isRunning = false;
            OptionsPanel.IsEnabled = true;
            StartBtn.IsEnabled = true;
            if (ReferenceEquals(_cts, localCts))
                _cts = null;
            localCts.Dispose();
        }
    }

    private void CancelBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_isRunning)
        {
            _cts?.Cancel();
            return;
        }

        DialogResult = false;
        Close();
    }

    private void Dialog_Closing(object? sender, CancelEventArgs e)
    {
        if (_isRunning)
        {
            e.Cancel = true;
            _cts?.Cancel();
        }
    }
}
