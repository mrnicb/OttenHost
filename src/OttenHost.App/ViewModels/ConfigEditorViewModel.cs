using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OttenHost.Core.Config;
using OttenHost.Core.Games;
using OttenHost.Core.Models;
using OttenHost.Localization;
using OttenHost.Services.Config;
using OttenHost.Views;

namespace OttenHost.ViewModels;

public enum ConfigViewMode
{
    Gui,
    Raw,
    Split
}

public sealed class ConfigDiffEntry
{
    public string Key { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string OldValue { get; init; } = string.Empty;
    public string NewValue { get; init; } = string.Empty;
}

public sealed partial class ConfigCategoryItemViewModel : ObservableObject
{
    public string Key { get; }
    [ObservableProperty] private string _displayName;
    [ObservableProperty] private int _count;
    [ObservableProperty] private bool _isSelected;

    public ConfigCategoryItemViewModel(string key, string displayName, int count, bool isSelected)
    {
        Key = key;
        _displayName = displayName;
        _count = count;
        _isSelected = isSelected;
    }
}

public sealed partial class ConfigFieldItemViewModel : ObservableObject
{
    private readonly Action<ConfigFieldItemViewModel> _onChanged;

    public ConfigFieldSchema Schema { get; }
    public bool IsUnknownKey { get; }

    [ObservableProperty] private string _loadedValue;
    [ObservableProperty] private bool _isPresentInFile;
    [ObservableProperty] private bool _isMultiValue;
    [ObservableProperty] private int _repeatedCount;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasValidationError))]
    private string? _validationMessage;

    public bool HasValidationError => !string.IsNullOrWhiteSpace(ValidationMessage);

    private string _value;
    public string Value
    {
        get => _value;
        set
        {
            if (SetProperty(ref _value, value))
            {
                IsPresentInFile = true;
                ValidationMessage = ConfigValidationHelper.ValidateFieldValue(Schema, value);
                OnPropertyChanged(nameof(BoolValue));
                OnPropertyChanged(nameof(NumericValue));
                OnPropertyChanged(nameof(IsModifiedFromDefault));
                OnPropertyChanged(nameof(IsModifiedFromLoaded));
                OnPropertyChanged(nameof(IsDefaultUnset));
                _onChanged(this);
            }
        }
    }

    public bool BoolValue
    {
        get => bool.TryParse(_value, out var b) && b;
        set => Value = value ? "True" : "False";
    }

    public double NumericValue
    {
        get => PalWorldIniConfigAdapter.TryParseInvariantDouble(_value, out var v) ? v : SliderMin;
        set
        {
            var clamped = Math.Clamp(value, SliderMin, SliderMax);
            if (Schema.FieldType == ConfigFieldType.Int)
            {
                Value = Math.Round(clamped).ToString(CultureInfo.InvariantCulture);
            }
            else
            {
                var step = SliderStep;
                var rounded = step > 0 ? Math.Round(clamped / step) * step : clamped;
                Value = rounded.ToString("0.######", CultureInfo.InvariantCulture);
            }
        }
    }

    public string MultiLineText
    {
        get => _value;
        set
        {
            var normalized = value.Replace("\r\n", "\n", StringComparison.Ordinal);
            if (SetProperty(ref _value, normalized))
            {
                IsPresentInFile = true;
                RepeatedCount = GetMultiValues().Count;
                OnPropertyChanged(nameof(IsModifiedFromLoaded));
                OnPropertyChanged(nameof(IsDefaultUnset));
                _onChanged(this);
            }
        }
    }

    public IReadOnlyList<string> GetMultiValues()
        => _value.Replace("\r\n", "\n", StringComparison.Ordinal)
                 .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                 .Select(s => s.Trim())
                 .Where(s => !string.IsNullOrEmpty(s))
                 .ToList();

    public bool IsBool => !IsMultiValue && Schema.FieldType == ConfigFieldType.Bool;
    public bool IsEnum => !IsMultiValue && Schema.FieldType == ConfigFieldType.Enum;
    public bool IsPassword => !IsMultiValue && Schema.FieldType == ConfigFieldType.Password;
    public bool IsNumeric => !IsMultiValue && (Schema.FieldType == ConfigFieldType.Int || Schema.FieldType == ConfigFieldType.Float);
    public bool IsText => !IsMultiValue && !IsBool && !IsEnum && !IsPassword && !IsNumeric;

    public bool HasSlider => IsNumeric && Schema.Min.HasValue && Schema.Max.HasValue;
    public double SliderMin => Schema.Min ?? 0;
    public double SliderMax => Schema.Max ?? 100;
    public double SliderStep => Schema.Step ?? (Schema.FieldType == ConfigFieldType.Int ? 1 : 0.1);

    public bool IsDefaultUnset => !IsPresentInFile;
    public bool IsModifiedFromDefault => !string.Equals(_value, Schema.DefaultValue, StringComparison.OrdinalIgnoreCase);
    public bool IsModifiedFromLoaded => !string.Equals(_value.Replace("\r\n", "\n"), LoadedValue.Replace("\r\n", "\n"), StringComparison.Ordinal);

    [ObservableProperty] private string _displayName = string.Empty;
    [ObservableProperty] private string _description = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDirectionHint))]
    private string _directionHint = string.Empty;
    [ObservableProperty] private string _defaultLabel = string.Empty;
    public bool HasDirectionHint => !string.IsNullOrWhiteSpace(DirectionHint);

    public ConfigFieldItemViewModel(
        ConfigFieldSchema schema,
        string initialValue,
        bool isPresentInFile,
        bool isMultiValue,
        int repeatedCount,
        bool isUnknownKey,
        Action<ConfigFieldItemViewModel> onChanged)
    {
        Schema = schema;
        _value = initialValue;
        _loadedValue = initialValue;
        _isPresentInFile = isPresentInFile;
        _isMultiValue = isMultiValue;
        _repeatedCount = repeatedCount;
        IsUnknownKey = isUnknownKey;
        _onChanged = onChanged;
        _validationMessage = isMultiValue ? null : ConfigValidationHelper.ValidateFieldValue(schema, initialValue);
        RefreshLocalization(Loc.CurrentLanguageCode);
    }

    public void RefreshLocalization(string languageCode)
    {
        if (IsUnknownKey)
        {
            DisplayName = Schema.DisplayName;
            Description = IsMultiValue
                ? Loc.Format("Config_RepeatedIniDesc", Schema.Section ?? "Root")
                : string.IsNullOrWhiteSpace(Schema.Section)
                    ? Loc.Get("Config_UnknownKeyRootDesc")
                    : Loc.Format("Config_UnknownKeySectionDesc", Schema.Section);
            DirectionHint = string.Empty;
        }
        else
        {
            var localized = ConfigSchemaLocalizer.LocalizeField(Schema, languageCode);
            DisplayName = localized.DisplayName;
            Description = localized.Description;
            DirectionHint = localized.DirectionHint;
        }

        DefaultLabel = ConfigSchemaLocalizer.FormatDefaultLabel(Schema.DefaultValue, languageCode);
    }

    public void SetSilently(string newValue, bool presentInFile)
    {
        _value = newValue;
        IsPresentInFile = presentInFile;
        if (IsMultiValue)
            RepeatedCount = GetMultiValues().Count;
        ValidationMessage = IsMultiValue ? null : ConfigValidationHelper.ValidateFieldValue(Schema, newValue);

        OnPropertyChanged(nameof(Value));
        OnPropertyChanged(nameof(MultiLineText));
        OnPropertyChanged(nameof(BoolValue));
        OnPropertyChanged(nameof(NumericValue));
        OnPropertyChanged(nameof(IsModifiedFromDefault));
        OnPropertyChanged(nameof(IsModifiedFromLoaded));
        OnPropertyChanged(nameof(IsDefaultUnset));
    }

    public void MarkAsSavedSnapshot()
    {
        LoadedValue = _value;
        OnPropertyChanged(nameof(IsModifiedFromLoaded));
    }

    [RelayCommand]
    public void ResetToDefault()
    {
        Value = Schema.DefaultValue;
    }
}

public sealed partial class ConfigEditorViewModel : ObservableObject
{
    private readonly ServerProfile _profile;
    private readonly IGameDefinition _game;
    private readonly ConfigFileService _configService;
    private readonly ProfileConfigSyncService? _syncService;
    private readonly Func<bool> _isServerRunning;
    private readonly Func<Task> _stopServer;
    private readonly Func<Task> _startServer;
    private readonly Func<Task> _restartServer;
    private readonly Action? _onProfileSynced;
    private readonly Action? _onSaveAsBlueprintRequested;
    private bool _suppressSync;
    private bool _suppressFileSwitch;
    private CancellationTokenSource? _searchDebounceCts;
    private string _loadedRawText = string.Empty;

    public ObservableCollection<ConfigFileDefinition> AvailableFiles { get; } = [];
    public ObservableCollection<ConfigCategoryItemViewModel> Categories { get; } = [];
    public ObservableCollection<ConfigFieldItemViewModel> FilteredFields { get; } = [];
    public ObservableCollection<ConfigDiffEntry> DiffEntries { get; } = [];
    private readonly List<ConfigFieldItemViewModel> _allFields = [];

    [ObservableProperty] private ConfigFileDefinition? _selectedFile;
    [ObservableProperty] private string _selectedCategory = ConfigSchemaLocalizer.AllCategoryKey;
    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private bool _showModifiedOnly;
    [ObservableProperty] private ConfigViewMode _viewMode = ConfigViewMode.Gui;
    [ObservableProperty] private string _rawText = string.Empty;
    [ObservableProperty] private string _syntaxMode = "INI";
    [ObservableProperty] private string _statusBanner = string.Empty;
    [ObservableProperty] private string? _validationError;
    [ObservableProperty] private string _currentFilePath = string.Empty;
    [ObservableProperty] private bool _hasUnsavedChanges;
    [ObservableProperty] private bool _isDiffPanelVisible;
    [ObservableProperty] private string _diffTitle = string.Empty;
    [ObservableProperty] private bool _hasBackupFile;
    private string _statusBannerKey = string.Empty;
    private string[] _statusBannerArgs = [];
    private bool _isShowingBackupDiff;

    public bool HasConfigFiles => AvailableFiles.Count > 0;
    public bool HasNoConfigFiles => AvailableFiles.Count == 0;
    public bool IsGuiMode => ViewMode == ConfigViewMode.Gui;
    public bool IsRawMode => ViewMode == ConfigViewMode.Raw;
    public bool IsSplitMode => ViewMode == ConfigViewMode.Split;
    public bool IsGuiVisible => ViewMode is ConfigViewMode.Gui or ConfigViewMode.Split;
    public bool IsRawVisible => ViewMode is ConfigViewMode.Raw or ConfigViewMode.Split;
    public bool IsServerRunning => _isServerRunning();
    public string StatusBannerTooltip => string.IsNullOrWhiteSpace(CurrentFilePath)
        ? StatusBanner
        : $"{StatusBanner}\n{Loc.Format("Config_FullPathTooltip", CurrentFilePath)}";

    partial void OnStatusBannerChanged(string value) => OnPropertyChanged(nameof(StatusBannerTooltip));
    partial void OnCurrentFilePathChanged(string value) => OnPropertyChanged(nameof(StatusBannerTooltip));

    public GridLength GuiColumnWidth => IsSplitMode ? new GridLength(1.2, GridUnitType.Star) : new GridLength(1, GridUnitType.Star);
    public GridLength SplitterColumnWidth => IsSplitMode ? new GridLength(6, GridUnitType.Pixel) : new GridLength(0);
    public GridLength RawColumnWidth => IsSplitMode ? new GridLength(1, GridUnitType.Star) : IsRawMode ? new GridLength(1, GridUnitType.Star) : new GridLength(0);

    public ConfigEditorViewModel(
        ServerProfile profile,
        IGameDefinition game,
        ConfigFileService configService,
        ProfileConfigSyncService? syncService = null,
        Func<bool>? isServerRunning = null,
        Func<Task>? stopServer = null,
        Func<Task>? startServer = null,
        Func<Task>? restartServer = null,
        Action? onProfileSynced = null,
        Action? onSaveAsBlueprintRequested = null)
    {
        _profile = profile;
        _game = game;
        _configService = configService;
        _syncService = syncService;
        _isServerRunning = isServerRunning ?? (() => false);
        _stopServer = stopServer ?? (() => Task.CompletedTask);
        _startServer = startServer ?? (() => Task.CompletedTask);
        _restartServer = restartServer ?? (() => Task.CompletedTask);
        _onProfileSynced = onProfileSynced;
        _onSaveAsBlueprintRequested = onSaveAsBlueprintRequested;

        foreach (var file in game.ConfigFiles)
            AvailableFiles.Add(file);

        SelectedFile = AvailableFiles.FirstOrDefault();
        if (SelectedFile is null)
            SetStatusBanner("Cfg_NoConfigFilesHint");
    }

    public void NotifyServerStateChanged()
    {
        OnPropertyChanged(nameof(IsServerRunning));
    }

    public void NotifyLanguageChanged()
    {
        ConfigSchemaLocalizer.InvalidateCache();
        var lang = Loc.CurrentLanguageCode;

        foreach (var field in _allFields)
            field.RefreshLocalization(lang);

        RebuildCategories();
        RebuildFilteredFields();
        RefreshStatusBannerText();

        if (_isShowingBackupDiff)
            DiffTitle = Loc.Get("Config_DiffBakTitle");
        else
            RefreshDiffEntries();

        OnPropertyChanged(nameof(StatusBannerTooltip));
    }

    private void SetStatusBanner(string resourceKey, params string[] args)
    {
        _statusBannerKey = resourceKey;
        _statusBannerArgs = args;
        RefreshStatusBannerText();
    }

    private void RefreshStatusBannerText()
    {
        if (string.IsNullOrEmpty(_statusBannerKey))
            return;

        StatusBanner = _statusBannerArgs.Length > 0
            ? Loc.Format(_statusBannerKey, [.. _statusBannerArgs])
            : Loc.Get(_statusBannerKey);
    }

    partial void OnSelectedFileChanged(ConfigFileDefinition? oldValue, ConfigFileDefinition? newValue)
    {
        if (_suppressFileSwitch)
            return;

        if (oldValue is not null && HasUnsavedChanges && !ReferenceEquals(oldValue, newValue))
        {
            var res = DarkMessageDialog.Show(
                Loc.Format("Config_UnsavedSwitchMsg", oldValue.DisplayName),
                Loc.Get("Config_UnsavedSwitchTitle"),
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Warning);

            if (res == MessageBoxResult.Cancel)
            {
                Application.Current?.Dispatcher?.BeginInvoke(() =>
                {
                    _suppressFileSwitch = true;
                    SelectedFile = oldValue;
                    _suppressFileSwitch = false;
                });
                return;
            }

            if (res == MessageBoxResult.Yes)
            {
                _suppressFileSwitch = true;
                var targetFile = newValue;
                SelectedFile = oldValue;
                var saved = SaveConfigInternal();
                if (!saved)
                {
                    _suppressFileSwitch = false;
                    return;
                }
                SelectedFile = targetFile;
                _suppressFileSwitch = false;
            }
        }

        LoadSelectedFile();
    }

    partial void OnSelectedCategoryChanged(string value) => RebuildFilteredFields();

    partial void OnSearchTextChanged(string value)
    {
        _searchDebounceCts?.Cancel();
        _searchDebounceCts?.Dispose();
        _searchDebounceCts = null;

        if (string.IsNullOrWhiteSpace(value))
        {
            RebuildFilteredFields();
            return;
        }

        var cts = new CancellationTokenSource();
        _searchDebounceCts = cts;
        _ = DebounceSearchAsync(cts.Token);
    }

    private async Task DebounceSearchAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(180, ct);
            if (!ct.IsCancellationRequested)
                RebuildFilteredFields();
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer keystroke
        }
    }

    partial void OnShowModifiedOnlyChanged(bool value) => RebuildFilteredFields();

    [RelayCommand]
    public void ClearSearch() => SearchText = string.Empty;

    partial void OnViewModeChanged(ConfigViewMode value)
    {
        OnPropertyChanged(nameof(IsGuiMode));
        OnPropertyChanged(nameof(IsRawMode));
        OnPropertyChanged(nameof(IsSplitMode));
        OnPropertyChanged(nameof(IsGuiVisible));
        OnPropertyChanged(nameof(IsRawVisible));
        OnPropertyChanged(nameof(GuiColumnWidth));
        OnPropertyChanged(nameof(SplitterColumnWidth));
        OnPropertyChanged(nameof(RawColumnWidth));
    }

    partial void OnRawTextChanged(string value)
    {
        if (_suppressSync || SelectedFile is null)
            return;

        HasUnsavedChanges = !string.Equals(value, _loadedRawText, StringComparison.Ordinal);
        var syntaxErr = ConfigValidationHelper.ValidateRawDocument(SelectedFile.Format, value);
        if (!string.IsNullOrWhiteSpace(syntaxErr))
        {
            ValidationError = syntaxErr;
            return;
        }

        var adapter = ConfigFileService.GetAdapter(SelectedFile.Format);
        if (!adapter.TryValidate(value, out var error))
        {
            ValidationError = error;
            return;
        }

        ValidationError = null;
        try
        {
            _suppressSync = true;
            if (SelectedFile.Format == ConfigFormat.Ini && adapter is IniConfigAdapter ini)
            {
                var detailed = ini.ParseDetailed(value);
                foreach (var field in _allFields)
                {
                    if (field.IsMultiValue && detailed.MultiValues.TryGetValue(field.Schema.Key, out var list))
                    {
                        field.SetSilently(string.Join("\n", list), presentInFile: true);
                    }
                    else if (detailed.SingleValues.TryGetValue(field.Schema.Key, out var val))
                    {
                        field.SetSilently(val, presentInFile: true);
                    }
                }
            }
            else
            {
                var parsed = adapter.Parse(value);
                foreach (var field in _allFields)
                {
                    if (parsed.TryGetValue(field.Schema.Key, out var val))
                        field.SetSilently(val, presentInFile: true);
                }
            }

            RefreshDiffEntries();
        }
        finally
        {
            _suppressSync = false;
        }
    }

    [RelayCommand] public void SetViewModeGui() => ViewMode = ConfigViewMode.Gui;
    [RelayCommand] public void SetViewModeRaw() => ViewMode = ConfigViewMode.Raw;
    [RelayCommand] public void SetViewModeSplit() => ViewMode = ConfigViewMode.Split;

    [RelayCommand]
    public void SelectCategory(ConfigCategoryItemViewModel? category)
    {
        if (category is null) return;
        foreach (var c in Categories)
            c.IsSelected = ReferenceEquals(c, category);
        SelectedCategory = category.Key;
    }

    [RelayCommand]
    public void LoadSelectedFile()
    {
        if (SelectedFile is null)
        {
            CurrentFilePath = string.Empty;
            RawText = string.Empty;
            _loadedRawText = string.Empty;
            SyntaxMode = "INI";
            ValidationError = null;
            HasUnsavedChanges = false;
            HasBackupFile = false;
            IsDiffPanelVisible = false;
            _allFields.Clear();
            Categories.Clear();
            FilteredFields.Clear();
            DiffEntries.Clear();
            SetStatusBanner("Cfg_NoConfigFilesHint");
            return;
        }

        _suppressSync = true;
        try
        {
            var loaded = _configService.Load(_profile, SelectedFile);
            CurrentFilePath = loaded.FullPath;
            SyntaxMode = SelectedFile.SyntaxName;
            RawText = loaded.RawContent;
            _loadedRawText = loaded.RawContent;
            HasBackupFile = loaded.BackupFilePath is not null;
            ValidationError = null;
            HasUnsavedChanges = false;
            IsDiffPanelVisible = false;

            if (loaded.LoadedFromTemplate)
                SetStatusBanner("Config_StatusTemplate");
            else if (loaded.FileExists)
                SetStatusBanner("Config_StatusLoaded", loaded.FullPath);
            else
                SetStatusBanner("Config_StatusMissing");

            _allFields.Clear();
            var schema = _game.GetConfigSchema(SelectedFile.Key);
            var knownKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var item in schema)
            {
                knownKeys.Add(item.Key);
                var present = loaded.ParsedValues.TryGetValue(item.Key, out var found);
                var defaultVal = loaded.DefaultTemplateValues.TryGetValue(item.Key, out var tplVal)
                    ? tplVal
                    : item.DefaultValue;
                var initial = present ? found! : defaultVal;

                var effectiveSchema = present || string.Equals(defaultVal, item.DefaultValue, StringComparison.Ordinal)
                    ? item
                    : new ConfigFieldSchema
                    {
                        Key = item.Key,
                        DisplayName = item.DisplayName,
                        Category = item.Category,
                        Description = item.Description,
                        FieldType = item.FieldType,
                        DefaultValue = defaultVal,
                        Options = item.Options,
                        Section = item.Section,
                        Min = item.Min,
                        Max = item.Max,
                        Step = item.Step,
                        DirectionHint = item.DirectionHint
                    };

                _allFields.Add(new ConfigFieldItemViewModel(
                    effectiveSchema,
                    initial,
                    present,
                    isMultiValue: false,
                    repeatedCount: present ? 1 : 0,
                    isUnknownKey: false,
                    OnGuiFieldChanged));
            }

            // Surface repeated keys & unknown/mod keys in INI or Palworld configs so nothing is hidden or overwritten.
            foreach (var multi in loaded.MultiValues)
            {
                if (knownKeys.Contains(multi.Key))
                    continue;

                knownKeys.Add(multi.Key);
                var (sec, keyName) = IniConfigAdapter.SplitCompositeKey(multi.Key);
                _allFields.Add(new ConfigFieldItemViewModel(
                    new ConfigFieldSchema
                    {
                        Key = multi.Key,
                        Section = sec,
                        DisplayName = $"{keyName} ({multi.Value.Count}×)",
                        Category = ConfigSchemaLocalizer.UnknownCategoryKey,
                        Description = Loc.Format("Config_RepeatedIniDesc", sec ?? "Root"),
                        FieldType = ConfigFieldType.Multiline,
                        DefaultValue = string.Join("\n", multi.Value)
                    },
                    string.Join("\n", multi.Value),
                    isPresentInFile: true,
                    isMultiValue: true,
                    repeatedCount: multi.Value.Count,
                    isUnknownKey: true,
                    OnGuiFieldChanged));
            }

            foreach (var single in loaded.ParsedValues)
            {
                if (knownKeys.Contains(single.Key))
                    continue;

                var (sec, keyName) = IniConfigAdapter.SplitCompositeKey(single.Key);
                var guessedType = bool.TryParse(single.Value, out _) ? ConfigFieldType.Bool : ConfigFieldType.String;
                _allFields.Add(new ConfigFieldItemViewModel(
                    new ConfigFieldSchema
                    {
                        Key = single.Key,
                        Section = sec,
                        DisplayName = keyName,
                        Category = ConfigSchemaLocalizer.UnknownCategoryKey,
                        Description = string.IsNullOrWhiteSpace(sec)
                            ? Loc.Get("Config_UnknownKeyRootDesc")
                            : Loc.Format("Config_UnknownKeySectionDesc", sec),
                        FieldType = guessedType,
                        DefaultValue = loaded.DefaultTemplateValues.TryGetValue(single.Key, out var tpl) ? tpl : single.Value
                    },
                    single.Value,
                    isPresentInFile: true,
                    isMultiValue: false,
                    repeatedCount: 1,
                    isUnknownKey: true,
                    OnGuiFieldChanged));
            }

            RebuildCategories();
            RebuildFilteredFields();
            RefreshDiffEntries();
        }
        finally
        {
            _suppressSync = false;
        }
    }

    private void OnGuiFieldChanged(ConfigFieldItemViewModel changedField)
    {
        if (_suppressSync || SelectedFile is null)
            return;

        _suppressSync = true;
        try
        {
            var adapter = ConfigFileService.GetAdapter(SelectedFile.Format);

            // Round-trip safety: only write fields that are either already present in the file or modified by the user.
            var singleChanges = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var multiChanges = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);

            foreach (var f in _allFields)
            {
                if (!f.IsPresentInFile && !f.IsModifiedFromLoaded)
                    continue;

                if (f.IsMultiValue)
                    multiChanges[f.Schema.Key] = f.GetMultiValues();
                else
                    singleChanges[f.Schema.Key] = f.Value;
            }

            RawText = adapter is IniConfigAdapter ini
                ? ini.ApplyChanges(RawText, singleChanges, multiChanges)
                : adapter.ApplyChanges(RawText, singleChanges);

            var fieldError = _allFields.FirstOrDefault(f => f.HasValidationError);
            ValidationError = fieldError is not null
                ? $"{fieldError.DisplayName}: {fieldError.ValidationMessage}"
                : null;
            HasUnsavedChanges = !string.Equals(RawText, _loadedRawText, StringComparison.Ordinal);
            RefreshDiffEntries();
        }
        catch (Exception ex)
        {
            ValidationError = ex.Message;
        }
        finally
        {
            _suppressSync = false;
        }
    }

    private void RebuildCategories()
    {
        var lang = Loc.CurrentLanguageCode;
        Categories.Clear();
        Categories.Add(new ConfigCategoryItemViewModel(
            ConfigSchemaLocalizer.AllCategoryKey,
            ConfigSchemaLocalizer.LocalizeCategory(ConfigSchemaLocalizer.AllCategoryKey, lang),
            _allFields.Count,
            string.Equals(SelectedCategory, ConfigSchemaLocalizer.AllCategoryKey, StringComparison.OrdinalIgnoreCase)));

        foreach (var group in _allFields.GroupBy(f => f.Schema.Category, StringComparer.OrdinalIgnoreCase))
        {
            Categories.Add(new ConfigCategoryItemViewModel(
                group.Key,
                ConfigSchemaLocalizer.LocalizeCategory(group.Key, lang),
                group.Count(),
                string.Equals(SelectedCategory, group.Key, StringComparison.OrdinalIgnoreCase)));
        }

        if (!Categories.Any(c => c.IsSelected) && Categories.Count > 0)
        {
            Categories[0].IsSelected = true;
            SelectedCategory = ConfigSchemaLocalizer.AllCategoryKey;
        }
    }

    private void RebuildFilteredFields()
    {
        FilteredFields.Clear();
        foreach (var field in _allFields)
        {
            if (!string.Equals(SelectedCategory, ConfigSchemaLocalizer.AllCategoryKey, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(field.Schema.Category, SelectedCategory, StringComparison.OrdinalIgnoreCase))
                continue;

            if (ShowModifiedOnly && !field.IsModifiedFromLoaded)
                continue;

            if (!string.IsNullOrWhiteSpace(SearchText) &&
                !field.DisplayName.Contains(SearchText, StringComparison.OrdinalIgnoreCase) &&
                !field.Schema.Key.Contains(SearchText, StringComparison.OrdinalIgnoreCase) &&
                !field.Description.Contains(SearchText, StringComparison.OrdinalIgnoreCase))
                continue;

            FilteredFields.Add(field);
        }
    }

    private void RefreshDiffEntries()
    {
        _isShowingBackupDiff = false;
        DiffEntries.Clear();
        DiffTitle = Loc.Get("Config_DiffUnsavedTitle");
        var emptyLabel = Loc.Get("Config_ValueEmpty");
        var unsetLabel = Loc.Get("Config_ValueUnset");
        foreach (var field in _allFields.Where(f => f.IsModifiedFromLoaded))
        {
            DiffEntries.Add(new ConfigDiffEntry
            {
                Key = field.Schema.Key,
                DisplayName = field.DisplayName,
                OldValue = field.IsPresentInFile && string.IsNullOrEmpty(field.LoadedValue) ? emptyLabel : (!field.IsPresentInFile ? unsetLabel : field.LoadedValue),
                NewValue = string.IsNullOrEmpty(field.Value) ? emptyLabel : field.Value
            });
        }
    }

    [RelayCommand]
    public void ToggleDiffPreview()
    {
        if (SelectedFile is null) return;
        RefreshDiffEntries();
        IsDiffPanelVisible = !IsDiffPanelVisible;
    }

    [RelayCommand]
    public void ShowBackupDiff()
    {
        if (SelectedFile is null || string.IsNullOrWhiteSpace(CurrentFilePath))
            return;

        var bakRaw = _configService.ReadBackupContent(CurrentFilePath);
        if (bakRaw is null)
        {
            DarkMessageDialog.Show(Loc.Get("Config_NoBackupMsg"), "OttenHost", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var adapter = ConfigFileService.GetAdapter(SelectedFile.Format);
        var bakParsed = adapter.Parse(bakRaw);
        var currentParsed = adapter.Parse(RawText);

        _isShowingBackupDiff = true;
        DiffEntries.Clear();
        DiffTitle = Loc.Get("Config_DiffBakTitle");
        var unsetLabel = Loc.Get("Config_ValueUnset");
        var removedLabel = Loc.Get("Config_ValueRemoved");

        var allKeys = bakParsed.Keys.Union(currentParsed.Keys, StringComparer.OrdinalIgnoreCase);
        foreach (var k in allKeys)
        {
            bakParsed.TryGetValue(k, out var oldV);
            currentParsed.TryGetValue(k, out var newV);
            if (!string.Equals(oldV, newV, StringComparison.Ordinal))
            {
                var label = _allFields.FirstOrDefault(f => string.Equals(f.Schema.Key, k, StringComparison.OrdinalIgnoreCase))?.DisplayName ?? k;
                DiffEntries.Add(new ConfigDiffEntry
                {
                    Key = k,
                    DisplayName = label,
                    OldValue = oldV ?? unsetLabel,
                    NewValue = newV ?? removedLabel
                });
            }
        }

        IsDiffPanelVisible = true;
    }

    [RelayCommand]
    public void DiscardChanges()
    {
        if (SelectedFile is null) return;
        if (HasUnsavedChanges)
        {
            var confirm = DarkMessageDialog.Show(Loc.Get("Config_DiscardConfirmMsg"), Loc.Get("Config_DiscardConfirmTitle"), MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes) return;
        }

        LoadSelectedFile();
    }

    [RelayCommand]
    public void ResetAllToDefault()
    {
        if (SelectedFile is null) return;
        var confirm = DarkMessageDialog.Show(Loc.Get("Config_ResetConfirmMsg"), Loc.Get("Config_ResetConfirmTitle"), MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        foreach (var f in _allFields.Where(x => !x.IsUnknownKey))
            f.SetSilently(f.Schema.DefaultValue, presentInFile: true);

        if (_allFields.FirstOrDefault() is { } first)
            OnGuiFieldChanged(first);
        RebuildFilteredFields();
    }

    [RelayCommand]
    public void SaveAsBlueprint()
    {
        _onSaveAsBlueprintRequested?.Invoke();
    }

    [RelayCommand]
    public async Task SaveConfigAsync()
    {
        if (SelectedFile is null) return;

        if (IsServerRunning)
        {
            var dlg = new OnlineSaveConfirmDialog(
                _profile.Name,
                Loc.Get("Detail_RunningBanner"))
            {
                Owner = Application.Current.MainWindow
            };
            dlg.ShowDialog();

            if (dlg.SelectedAction == OnlineSaveAction.Cancel)
                return;

            if (dlg.SelectedAction == OnlineSaveAction.StopSaveRestart)
            {
                await _stopServer();
                if (SaveConfigInternal())
                    await _startServer();
                return;
            }
        }

        SaveConfigInternal();
    }

    public bool TrySaveConfigDirect() => SaveConfigInternal();

    private bool SaveConfigInternal()
    {
        if (SelectedFile is null) return false;

        var rawErr = ConfigValidationHelper.ValidateRawDocument(SelectedFile.Format, RawText);
        if (!string.IsNullOrWhiteSpace(rawErr))
        {
            ValidationError = rawErr;
            DarkMessageDialog.Show(Loc.Format("Config_SyntaxErrorMsg", SelectedFile.DisplayName, rawErr), Loc.Get("Config_ValidationFailedTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        var invalidField = _allFields.FirstOrDefault(f => f.HasValidationError);
        if (invalidField is not null)
        {
            var confirm = DarkMessageDialog.Show(
                Loc.Format("Config_InvalidFieldConfirmMsg", invalidField.DisplayName, invalidField.ValidationMessage ?? string.Empty),
                Loc.Get("Config_ValidationHintTitle"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes)
                return false;
        }

        try
        {
            var bak = _configService.SaveWithBackup(CurrentFilePath, RawText, SelectedFile.Format);
            _loadedRawText = RawText;
            HasUnsavedChanges = false;
            HasBackupFile = bak is not null || File.Exists(CurrentFilePath + ".bak");
            ValidationError = null;
            foreach (var f in _allFields)
                f.MarkAsSavedSnapshot();
            RefreshDiffEntries();
            IsDiffPanelVisible = false;

            // Bidirectional sync: mirror edited config values back into ServerProfile
            var syncedFields = new List<string>();
            if (_syncService is not null)
            {
                var adapter = ConfigFileService.GetAdapter(SelectedFile.Format);
                var parsed = adapter.Parse(RawText);
                syncedFields = _syncService.SyncConfigToProfile(_profile, _game, SelectedFile.Key, parsed);
                if (syncedFields.Count > 0)
                    _onProfileSynced?.Invoke();
            }

            var syncNote = syncedFields.Count > 0 ? Loc.Format("Config_StatusSyncedSuffix", syncedFields.Count) : string.Empty;
            if (bak is not null)
                SetStatusBanner("Config_StatusSavedWithBak", DateTime.Now.ToString("HH:mm:ss"), Path.GetFileName(bak), syncNote);
            else
                SetStatusBanner("Config_StatusSaved", DateTime.Now.ToString("HH:mm:ss"), syncNote);
            return true;
        }
        catch (Exception ex)
        {
            ValidationError = ex.Message;
            DarkMessageDialog.Show(Loc.Format("Config_SaveErrorMsg", ex.Message), "OttenHost", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    [RelayCommand]
    public async Task SaveAndRestartAsync()
    {
        if (SelectedFile is null) return;
        if (IsServerRunning)
        {
            await _stopServer();
            if (SaveConfigInternal())
                await _startServer();
            return;
        }

        if (SaveConfigInternal())
            await _restartServer();
    }
}
