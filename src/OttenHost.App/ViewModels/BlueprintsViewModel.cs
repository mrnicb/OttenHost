using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using OttenHost.Core.Games;
using OttenHost.Core.Models;
using OttenHost.GameDefinitions;
using OttenHost.Services.Blueprints;
using OttenHost.Views;

namespace OttenHost.ViewModels;

public sealed class BlueprintCardViewModel
{
    public ServerBlueprint Blueprint { get; }
    public string GameDisplayName { get; }
    public string GameAccentHex { get; }
    public string Id => Blueprint.Id;
    public string Name => Blueprint.Name;
    public string Description => string.IsNullOrWhiteSpace(Blueprint.Description) ? "Keine Beschreibung hinterlegt." : Blueprint.Description;
    public string TagsDisplay => Blueprint.Tags.Count > 0 ? string.Join(" · ", Blueprint.Tags) : "Allgemein";
    public string ModsSummary => string.IsNullOrWhiteSpace(Blueprint.ModIds)
        ? "Keine Mods"
        : $"{Blueprint.ModIds.Split(',', StringSplitOptions.RemoveEmptyEntries).Length} Mod(s)";
    public int ConfigOverrideCount => Blueprint.ConfigOverrides.Values.Sum(d => d.Count);
    public string ConfigSummary => $"{ConfigOverrideCount} Config-Setting(s)";

    public BlueprintCardViewModel(ServerBlueprint blueprint, IGameDefinition? game)
    {
        Blueprint = blueprint;
        GameDisplayName = game?.DisplayName ?? blueprint.GameId.ToUpperInvariant();
        GameAccentHex = game?.AccentHex ?? "#3B82F6";
    }
}

public sealed partial class BlueprintsViewModel : ObservableObject
{
    private readonly BlueprintService _blueprintService;
    private readonly GameDefinitionRegistry _registry;
    private readonly Func<IReadOnlyList<ServerCardViewModel>> _getServers;
    private readonly Action<string> _showToast;

    public ObservableCollection<BlueprintCardViewModel> Blueprints { get; } = [];
    public ObservableCollection<IGameDefinition> GameFilters { get; } = [];

    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private string _selectedGameFilterId = "ALL";

    public bool IsEmpty => Blueprints.Count == 0;

    public BlueprintsViewModel(
        BlueprintService blueprintService,
        GameDefinitionRegistry registry,
        Func<IReadOnlyList<ServerCardViewModel>> getServers,
        Action<string> showToast)
    {
        _blueprintService = blueprintService;
        _registry = registry;
        _getServers = getServers;
        _showToast = showToast;
        Refresh();
    }

    partial void OnSearchTextChanged(string value) => Refresh();
    partial void OnSelectedGameFilterIdChanged(string value) => Refresh();

    [RelayCommand]
    public void Refresh()
    {
        var filterGame = string.Equals(SelectedGameFilterId, "ALL", StringComparison.OrdinalIgnoreCase)
            ? null
            : SelectedGameFilterId;

        var items = _blueprintService.ListBlueprints(filterGame);
        Blueprints.Clear();

        foreach (var bp in items)
        {
            if (!string.IsNullOrWhiteSpace(SearchText))
            {
                var matches = bp.Name.Contains(SearchText, StringComparison.OrdinalIgnoreCase)
                              || bp.Description.Contains(SearchText, StringComparison.OrdinalIgnoreCase)
                              || bp.Tags.Any(t => t.Contains(SearchText, StringComparison.OrdinalIgnoreCase));
                if (!matches)
                    continue;
            }

            Blueprints.Add(new BlueprintCardViewModel(bp, _registry.GetById(bp.GameId)));
        }

        OnPropertyChanged(nameof(IsEmpty));
    }

    [RelayCommand]
    public void SetGameFilter(string? gameId)
    {
        SelectedGameFilterId = string.IsNullOrWhiteSpace(gameId) ? "ALL" : gameId;
    }

    [RelayCommand]
    public async Task ApplyToServerAsync(BlueprintCardViewModel? card)
    {
        if (card is null) return;

        var matchingServers = _getServers()
            .Where(s => string.Equals(
                BlueprintService.NormalizeGameId(s.Game.Id),
                BlueprintService.NormalizeGameId(card.Blueprint.GameId),
                StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (matchingServers.Count == 0)
        {
            MessageBox.Show($"Es ist aktuell kein Server für \"{card.GameDisplayName}\" eingerichtet.", "Blueprint anwenden", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dlg = new ApplyBlueprintDialog(card.Blueprint, matchingServers, _blueprintService)
        {
            Owner = Application.Current.MainWindow
        };
        if (dlg.ShowDialog() != true || dlg.SelectedServer is null)
            return;

        var target = dlg.SelectedServer;
        var shouldRestart = false;

        if (target.IsRunningOrStarting)
        {
            var onlineDlg = new OnlineSaveConfirmDialog(
                target.Name,
                $"\"{target.Name}\" läuft aktuell. Empfohlen: Server sauber stoppen, Blueprint anwenden (.bak wird erstellt) und neu starten.")
            {
                Owner = Application.Current.MainWindow
            };
            onlineDlg.ShowDialog();

            if (onlineDlg.SelectedAction == OnlineSaveAction.Cancel)
                return;

            if (onlineDlg.SelectedAction == OnlineSaveAction.StopSaveRestart)
            {
                await target.StopAsync();
                shouldRestart = true;
            }
        }

        var applied = _blueprintService.ApplyBlueprintToServer(card.Blueprint, target.Profile, target.Game, createConfigFilesIfMissing: true);
        target.PersistProfileOnly();
        target.ConfigEditor.LoadSelectedFile();

        if (shouldRestart)
            await target.StartAsync();

        _showToast($"Blueprint \"{card.Name}\" auf \"{target.Name}\" angewendet ({applied.Count} Bereich(e) aktualisiert).");
    }

    [RelayCommand]
    public void EditBlueprint(BlueprintCardViewModel? card)
    {
        if (card is null) return;
        var dlg = new EditBlueprintDialog(card.Blueprint) { Owner = Application.Current.MainWindow };
        if (dlg.ShowDialog() == true)
        {
            _blueprintService.SaveBlueprint(card.Blueprint);
            Refresh();
            _showToast($"Blueprint \"{card.Blueprint.Name}\" aktualisiert.");
        }
    }

    [RelayCommand]
    public void DuplicateBlueprint(BlueprintCardViewModel? card)
    {
        if (card is null) return;
        var copy = _blueprintService.DuplicateBlueprint(card.Blueprint);
        Refresh();
        _showToast($"Blueprint dupliziert: \"{copy.Name}\"");
    }

    [RelayCommand]
    public void ExportBlueprint(BlueprintCardViewModel? card)
    {
        if (card is null) return;
        var dlg = new SaveFileDialog
        {
            Title = "Blueprint als JSON exportieren",
            Filter = "OttenHost Blueprint (*.json)|*.json",
            FileName = $"{card.Name}.json"
        };
        if (dlg.ShowDialog() == true)
        {
            _blueprintService.ExportBlueprint(card.Blueprint, dlg.FileName);
            _showToast($"Blueprint exportiert: {dlg.FileName}");
        }
    }

    [RelayCommand]
    public void ImportBlueprint()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Blueprint-JSON importieren",
            Filter = "JSON-Dateien (*.json)|*.json"
        };
        if (dlg.ShowDialog() == true)
        {
            try
            {
                var bp = _blueprintService.ImportBlueprint(dlg.FileName);
                Refresh();
                _showToast($"Blueprint \"{bp.Name}\" importiert.");
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Import fehlgeschlagen:\n{ex.Message}", "Blueprint importieren", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    [RelayCommand]
    public void DeleteBlueprint(BlueprintCardViewModel? card)
    {
        if (card is null) return;
        var confirm = MessageBox.Show($"Blueprint \"{card.Name}\" wirklich löschen?", "Blueprint löschen", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        _blueprintService.DeleteBlueprint(card.Id);
        Refresh();
        _showToast($"Blueprint \"{card.Name}\" gelöscht.");
    }
}
