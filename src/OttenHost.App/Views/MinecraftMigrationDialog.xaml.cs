using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using OttenHost.Controls;
using OttenHost.Services.Java;
using OttenHost.ViewModels;

namespace OttenHost.Views;

public partial class MinecraftMigrationDialog : Window
{
    private readonly ServerCardViewModel _targetServer;
    private readonly IReadOnlyList<ServerCardViewModel> _otherServers;
    private readonly MinecraftMigrationService _migrationService;

    public string SelectedSourceDirectory { get; private set; } = string.Empty;
    public ServerCardViewModel? SelectedSourceServer { get; private set; }
    public MinecraftMigrationOptions Options { get; private set; } = new();

    public MinecraftMigrationDialog(
        ServerCardViewModel targetServer,
        IReadOnlyList<ServerCardViewModel> otherMinecraftServers,
        MinecraftMigrationService migrationService)
    {
        InitializeComponent();
        DarkTitleBarHelper.Enable(this);

        _targetServer = targetServer;
        _otherServers = otherMinecraftServers;
        _migrationService = migrationService;

        SubtitleText.Text = $"Ziel-Server: \"{targetServer.Name}\" ({targetServer.Profile.InstallDirectory}). Vor dem Überschreiben wird im Ziel automatisch eine Sicherheits-ZIP erstellt.";

        ProfileCombo.ItemsSource = _otherServers;
        if (_otherServers.Count > 0)
        {
            ProfileCombo.SelectedIndex = 0;
            UseProfileRadio.IsChecked = true;
        }
        else
        {
            UseProfileRadio.IsEnabled = false;
            UseFolderRadio.IsChecked = true;
        }

        UpdateSourceInputsEnabled();
        RefreshPreview();
    }

    private void SourceMode_Changed(object sender, RoutedEventArgs e)
    {
        UpdateSourceInputsEnabled();
        RefreshPreview();
    }

    private void Inputs_Changed(object sender, SelectionChangedEventArgs e) => RefreshPreview();
    private void Inputs_Changed(object sender, RoutedEventArgs e) => RefreshPreview();
    private void FolderBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshPreview();

    private void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "Quell-Minecraft-Serverordner auswählen"
        };
        if (dlg.ShowDialog() == true)
        {
            UseFolderRadio.IsChecked = true;
            FolderBox.Text = dlg.FolderName;
            RefreshPreview();
        }
    }

    private void UpdateSourceInputsEnabled()
    {
        if (ProfileCombo is null || FolderBox is null)
            return;

        ProfileCombo.IsEnabled = UseProfileRadio.IsChecked == true && _otherServers.Count > 0;
        FolderBox.IsEnabled = UseFolderRadio.IsChecked == true;
    }

    private (string Dir, ServerCardViewModel? Server) ResolveCurrentSource()
    {
        if (UseProfileRadio.IsChecked == true && ProfileCombo.SelectedItem is ServerCardViewModel card)
            return (card.Profile.InstallDirectory, card);

        return (FolderBox.Text.Trim(), null);
    }

    private MinecraftMigrationOptions BuildOptions()
    {
        var mode = ServerPropertiesMigrationMode.MergeImportantKeys;
        if (PropertiesModeCombo.SelectedItem is ComboBoxItem item && item.Tag is string tag)
        {
            mode = tag switch
            {
                "Full" => ServerPropertiesMigrationMode.FullCopy,
                "Skip" => ServerPropertiesMigrationMode.Skip,
                _ => ServerPropertiesMigrationMode.MergeImportantKeys
            };
        }

        return new MinecraftMigrationOptions
        {
            CopyWorld = CopyWorldBox.IsChecked == true,
            PropertiesMode = mode,
            CopyWhitelist = CopyWhitelistBox.IsChecked == true,
            CopyOps = CopyOpsBox.IsChecked == true,
            CopyBannedLists = CopyBannedBox.IsChecked == true,
            CopyEula = CopyEulaBox.IsChecked == true,
            CreatePreMigrationBackup = BackupTargetBox.IsChecked == true
        };
    }

    private void RefreshPreview()
    {
        if (PreviewText is null || StartMigrationBtn is null)
            return;

        var (srcDir, srcCard) = ResolveCurrentSource();
        var options = BuildOptions();

        var runningIssues = new List<string>();
        if (_targetServer.IsRunningOrStarting)
            runningIssues.Add($"Zielserver \"{_targetServer.Name}\" läuft aktuell (muss gestoppt sein).");
        if (srcCard is not null && srcCard.IsRunningOrStarting)
            runningIssues.Add($"Quellserver \"{srcCard.Name}\" läuft aktuell (muss gestoppt sein).");

        if (runningIssues.Count > 0)
        {
            OnlineWarningText.Text = string.Join(" ", runningIssues) + " Bitte stoppe laufende Server zuerst, damit Welt-Dateien konsistent kopiert werden.";
            OnlineWarningBanner.Visibility = Visibility.Visible;
        }
        else
        {
            OnlineWarningBanner.Visibility = Visibility.Collapsed;
        }

        var preview = _migrationService.BuildPreview(srcDir, options);
        var lines = new List<string>();
        foreach (var item in preview.ItemsToCopy)
            lines.Add($"• {item}");
        foreach (var warn in preview.Warnings)
            lines.Add($"⚠ {warn}");
        if (lines.Count == 0)
            lines.Add("Keine passenden Dateien zum Übernehmen ausgewählt oder gefunden.");

        PreviewText.Text = string.Join(Environment.NewLine, lines);

        var sameFolder = !string.IsNullOrWhiteSpace(srcDir) &&
                         string.Equals(Path.GetFullPath(srcDir).TrimEnd('\\', '/'),
                                       Path.GetFullPath(_targetServer.Profile.InstallDirectory).TrimEnd('\\', '/'),
                                       StringComparison.OrdinalIgnoreCase);

        StartMigrationBtn.IsEnabled = runningIssues.Count == 0 &&
                                      !sameFolder &&
                                      !string.IsNullOrWhiteSpace(srcDir) &&
                                      Directory.Exists(srcDir) &&
                                      preview.ItemsToCopy.Count > 0;
    }

    private void Start_Click(object sender, RoutedEventArgs e)
    {
        var (srcDir, srcCard) = ResolveCurrentSource();
        SelectedSourceDirectory = srcDir;
        SelectedSourceServer = srcCard;
        Options = BuildOptions();
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
