using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Services.WebView;
using OhMyLockScreen.Shared.Controls.Scene;
using Windows.UI;
using Windows.UI.Xaml.Data;

namespace OhMyLockScreen.ViewModels;

[Bindable]
public sealed partial class WallpaperEngineComboOptionItem : ObservableObject
{
    public WallpaperEngineComboOptionItem(string rawLabel, string value, JsonElement rawValue, string localizedLabel)
    {
        RawLabel = rawLabel;
        Value = value;
        RawValue = rawValue.Clone();
        _label = localizedLabel;
    }

    public string RawLabel { get; }

    public string Value { get; }

    public JsonElement RawValue { get; }

    [ObservableProperty]
    private string _label;
}

[Bindable]
public sealed partial class WallpaperEnginePropertyItem : ObservableObject
{
    private static readonly IReadOnlyList<string> ImageFileTypes =
        [".jpg", ".jpeg", ".jfif", ".png", ".bmp", ".gif", ".svg", ".webp"];

    private static readonly IReadOnlyList<string> VideoFileTypes =
        [".webm", ".ogg", ".ogv", ".mp4"];

    private static readonly IReadOnlyList<string> AllMediaFileTypes =
        [".jpg", ".jpeg", ".jfif", ".png", ".bmp", ".gif", ".svg", ".webp", ".webm", ".ogg", ".ogv", ".mp4"];

    private readonly Action<WallpaperEnginePropertyItem, JsonElement> _onValueCommitted;
    private readonly Action<WallpaperEnginePropertyItem, string?, string?> _onFileCommitted;
    private bool _syncing;

    public WallpaperEnginePropertyItem(
        WallpaperEnginePropertyDefinition definition,
        string localizedLabel,
        Action<WallpaperEnginePropertyItem, JsonElement> onValueCommitted,
        Action<WallpaperEnginePropertyItem, string?, string?> onFileCommitted)
    {
        Definition = definition;
        _label = localizedLabel;
        _onValueCommitted = onValueCommitted;
        _onFileCommitted = onFileCommitted;

        if (definition.Kind == WallpaperEnginePropertyKind.Slider)
        {
            var min = definition.Min ?? 0d;
            var max = definition.Max ?? Math.Max(100d, min + 100d);
            if (max < min)
            {
                (min, max) = (max, min);
            }

            SliderMin = min;
            SliderMax = max;
            var isFractional = definition.Fraction == true;
            SliderDecimals = isFractional
                ? Math.Clamp((definition.Precision ?? 2) - 1, 0, 3)
                : 0;
            SliderStep = definition.Step is > 0 and var explicitStep && double.IsFinite(explicitStep)
                ? explicitStep
                : Math.Pow(10, -SliderDecimals);
        }

        if (definition.Kind == WallpaperEnginePropertyKind.File)
        {
            AcceptedFileTypes = definition.FileType?.Trim().ToLowerInvariant() switch
            {
                "video" => VideoFileTypes,
                "image" => ImageFileTypes,
                _ => AllMediaFileTypes
            };
        }
        else
        {
            AcceptedFileTypes = [];
        }

        ClearFileCommand = new RelayCommand(ClearFile);
    }

    public WallpaperEnginePropertyDefinition Definition { get; }

    public WallpaperEnginePropertyKind Kind => Definition.Kind;

    public string Key => Definition.Key;

    public ObservableCollection<WallpaperEnginePropertyItem> Children { get; } = [];

    public ObservableCollection<WallpaperEngineComboOptionItem> ComboOptions { get; } = [];

    public double SliderMin { get; }

    public double SliderMax { get; } = 100;

    public double SliderStep { get; } = 1;

    public int SliderDecimals { get; }

    public IReadOnlyList<string> AcceptedFileTypes { get; }

    public IRelayCommand ClearFileCommand { get; }

    [ObservableProperty]
    private string _label;

    [ObservableProperty]
    private bool _isConditionVisible = true;

    private bool _boolValue;
    public bool BoolValue
    {
        get => _boolValue;
        set
        {
            if (SetProperty(ref _boolValue, value) && !_syncing)
            {
                CommitJson(value ? "true" : "false");
            }
        }
    }

    private double _sliderValue;
    public double SliderValue
    {
        get => _sliderValue;
        set
        {
            if (!double.IsFinite(value))
            {
                return;
            }

            var clamped = Math.Clamp(value, SliderMin, SliderMax);
            var rounded = Math.Round(clamped, SliderDecimals, MidpointRounding.AwayFromZero);
            if (SetProperty(ref _sliderValue, rounded) && !_syncing)
            {
                CommitJson(rounded.ToString(CultureInfo.InvariantCulture));
            }
        }
    }

    private Color _colorValue = Colors.White;
    public Color ColorValue
    {
        get => _colorValue;
        set
        {
            if (SetProperty(ref _colorValue, value))
            {
                OnPropertyChanged(nameof(ColorHex));
                if (!_syncing)
                {
                    var formatted = WallpaperEngineColorHelper.FormatWallpaperColor(value);
                    CommitJson(JsonSerializer.Serialize(formatted));
                }
            }
        }
    }

    public string ColorHex => WallpaperEngineColorHelper.FormatHex(_colorValue);

    private WallpaperEngineComboOptionItem? _selectedComboOption;
    public WallpaperEngineComboOptionItem? SelectedComboOption
    {
        get => _selectedComboOption;
        set
        {
            if (SetProperty(ref _selectedComboOption, value) && !_syncing && value != null)
            {
                _onValueCommitted(this, value.RawValue.Clone());
            }
        }
    }

    private string _textValue = string.Empty;
    public string TextValue
    {
        get => _textValue;
        set
        {
            var next = value ?? string.Empty;
            if (SetProperty(ref _textValue, next) && !_syncing)
            {
                CommitJson(JsonSerializer.Serialize(next));
            }
        }
    }

    [ObservableProperty]
    private SceneBlobUriConverter? _blobUriConverter;

    [ObservableProperty]
    private string? _fileBlobId;

    [ObservableProperty]
    private string _fileStatusText = "未选择文件";

    [ObservableProperty]
    private bool _hasFile;

    private string? _fileErrorText;
    public string? FileErrorText
    {
        get => _fileErrorText;
        set
        {
            if (SetProperty(ref _fileErrorText, value))
            {
                OnPropertyChanged(nameof(HasFileError));
            }
        }
    }

    public bool HasFileError => !string.IsNullOrWhiteSpace(_fileErrorText);

    public void SetFile(string blobId, string? fileName)
    {
        FileErrorText = null;
        _syncing = true;
        try
        {
            FileBlobId = blobId;
            HasFile = !string.IsNullOrWhiteSpace(blobId);
            FileStatusText = HasFile
                ? (string.IsNullOrWhiteSpace(fileName)
                    ? $"已选资产（{blobId[..Math.Min(8, blobId.Length)]}）"
                    : fileName.Trim())
                : "未选择文件";
        }
        finally
        {
            _syncing = false;
        }

        _onFileCommitted(this, blobId, fileName);
    }

    public void ClearFile()
    {
        FileErrorText = null;
        if (!HasFile && string.IsNullOrEmpty(FileBlobId))
        {
            return;
        }

        _syncing = true;
        try
        {
            FileBlobId = null;
            HasFile = false;
            FileStatusText = "未选择文件";
        }
        finally
        {
            _syncing = false;
        }

        _onFileCommitted(this, null, null);
    }

    internal void SyncValueFromSettings(WebView2ComponentSettings.BaseValueView settings)
    {
        _syncing = true;
        try
        {
            if (Kind == WallpaperEnginePropertyKind.File)
            {
                if (settings.WallpaperEngineFileProperties != null
                    && settings.WallpaperEngineFileProperties.TryGetValue(Key, out var asset)
                    && !string.IsNullOrWhiteSpace(asset.BlobId))
                {
                    FileBlobId = asset.BlobId;
                    HasFile = true;
                    FileStatusText = string.IsNullOrWhiteSpace(asset.FileName)
                        ? $"已选资产（{asset.BlobId[..Math.Min(8, asset.BlobId.Length)]}）"
                        : asset.FileName;
                }
                else
                {
                    FileBlobId = null;
                    HasFile = false;
                    FileStatusText = "未选择文件";
                }

                return;
            }

            JsonElement? element = null;
            if (settings.WallpaperEngineProperties != null
                && settings.WallpaperEngineProperties.TryGetValue(Key, out var overridden))
            {
                element = overridden;
            }
            else if (Definition.DefaultValue is { } def)
            {
                element = def;
            }

            switch (Kind)
            {
                case WallpaperEnginePropertyKind.Bool:
                    BoolValue = element is { ValueKind: JsonValueKind.True };
                    break;
                case WallpaperEnginePropertyKind.Slider:
                    var numeric = element is { ValueKind: JsonValueKind.Number } num && num.TryGetDouble(out var d)
                        ? d
                        : SliderMin;
                    SliderValue = numeric;
                    break;
                case WallpaperEnginePropertyKind.Color:
                    var rawColor = element is { ValueKind: JsonValueKind.String } str ? str.GetString() : null;
                    ColorValue = WallpaperEngineColorHelper.ParseOrDefault(rawColor, Colors.White);
                    break;
                case WallpaperEnginePropertyKind.Combo:
                    var comboVal = element is { } ce
                        ? (ce.ValueKind == JsonValueKind.String ? ce.GetString() ?? string.Empty : ce.GetRawText())
                        : string.Empty;
                    SelectedComboOption = ComboOptions.FirstOrDefault(o => string.Equals(o.Value, comboVal, StringComparison.Ordinal))
                        ?? ComboOptions.FirstOrDefault();
                    break;
                case WallpaperEnginePropertyKind.TextInput:
                    TextValue = element is { } te
                        ? (te.ValueKind == JsonValueKind.String ? te.GetString() ?? string.Empty : te.GetRawText())
                        : string.Empty;
                    break;
            }
        }
        finally
        {
            _syncing = false;
        }
    }

    internal void UpdateLocalization(WallpaperEngineProjectInfo project, string languageCode)
    {
        Label = WallpaperEngineLanguageMapper.ResolveLocalizedText(project, languageCode, Definition.Text, Definition.Key);
        foreach (var option in ComboOptions)
        {
            option.Label = WallpaperEngineLanguageMapper.ResolveLocalizedText(project, languageCode, option.RawLabel, option.Value);
        }

        foreach (var child in Children)
        {
            child.UpdateLocalization(project, languageCode);
        }
    }

    private void CommitJson(string rawJson)
    {
        using var doc = JsonDocument.Parse(rawJson);
        _onValueCommitted(this, doc.RootElement.Clone());
    }
}

[Bindable]
public sealed partial class WallpaperEngineSettingsViewModel : ObservableObject
{
    private WebView2ComponentSettings? _settings;
    private WallpaperEngineProjectInfo? _project;
    private SceneBlobUriConverter? _blobUriConverter;
    private bool _syncing;

    public WallpaperEngineSettingsViewModel()
    {
        ResetCustomPropertiesCommand = new RelayCommand(ResetCustomProperties, () => HasCustomProperties);
    }

    public ObservableCollection<WallpaperEnginePropertyItem> Items { get; } = [];

    public IReadOnlyList<WallpaperEngineLanguageOption> LanguageOptions => WallpaperEngineLanguageMapper.SupportedOptions;

    public IRelayCommand ResetCustomPropertiesCommand { get; }

    [ObservableProperty]
    private bool _isActive;

    private bool _hasCustomProperties;
    public bool HasCustomProperties
    {
        get => _hasCustomProperties;
        private set
        {
            if (SetProperty(ref _hasCustomProperties, value))
            {
                ((RelayCommand)ResetCustomPropertiesCommand).NotifyCanExecuteChanged();
            }
        }
    }

    private int _lifecycleModeIndex;
    public int LifecycleModeIndex
    {
        get => _lifecycleModeIndex;
        set
        {
            var clamped = value == 1 ? 1 : 0;
            if (SetProperty(ref _lifecycleModeIndex, clamped) && !_syncing && _settings != null)
            {
                _settings.BaseValues.WallpaperEngineLifecycleMode = clamped == 1
                    ? WallpaperEngineLifecycleMode.Wallpaper
                    : WallpaperEngineLifecycleMode.Screensaver;
            }
        }
    }

    private double _fpsLimit = WebView2ComponentSettings.DefaultWallpaperEngineFpsLimit;
    public double FpsLimit
    {
        get => _fpsLimit;
        set
        {
            if (!double.IsFinite(value))
            {
                return;
            }

            var normalized = WebView2ComponentSettings.NormalizeFpsLimit((int)Math.Round(value, MidpointRounding.AwayFromZero));
            if (SetProperty(ref _fpsLimit, normalized) && !_syncing && _settings != null)
            {
                _settings.BaseValues.WallpaperEngineFpsLimit = normalized;
            }
        }
    }

    private WallpaperEngineLanguageOption _selectedLanguageOption = WallpaperEngineLanguageMapper.SupportedOptions[0];
    public WallpaperEngineLanguageOption SelectedLanguageOption
    {
        get => _selectedLanguageOption;
        set
        {
            var next = value ?? WallpaperEngineLanguageMapper.SupportedOptions[0];
            if (SetProperty(ref _selectedLanguageOption, next) && !_syncing && _settings != null)
            {
                _settings.BaseValues.WallpaperEngineLanguage = next.Code;
                RefreshLocalizations();
            }
        }
    }

    public string EffectiveLanguageCode =>
        WallpaperEngineLanguageMapper.ResolveLanguageCode(_settings?.BaseValues.WallpaperEngineLanguage);

    public void Configure(
        WebView2ComponentSettings settings,
        WallpaperEngineProjectInfo project,
        SceneBlobUriConverter? blobUriConverter)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(project);

        var sameContext = ReferenceEquals(_settings, settings) && ReferenceEquals(_project, project);
        _settings = settings;
        _project = project;
        _blobUriConverter = blobUriConverter;

        if (!sameContext)
        {
            BuildItems(project);
        }
        else
        {
            UpdateBlobConverterOnItems(blobUriConverter);
        }

        IsActive = true;
        SyncFromSettings();
    }

    public void UpdateBlobUriConverter(SceneBlobUriConverter? blobUriConverter)
    {
        _blobUriConverter = blobUriConverter;
        UpdateBlobConverterOnItems(blobUriConverter);
    }

    public void Clear()
    {
        _settings = null;
        _project = null;
        IsActive = false;
        HasCustomProperties = false;
        Items.Clear();
    }

    public void SyncFromSettings()
    {
        if (_settings is not { BaseValues: var settings } || _project is not { } project)
        {
            return;
        }

        _syncing = true;
        try
        {
            LifecycleModeIndex = settings.WallpaperEngineLifecycleMode == WallpaperEngineLifecycleMode.Wallpaper ? 1 : 0;
            FpsLimit = WebView2ComponentSettings.NormalizeFpsLimit(settings.WallpaperEngineFpsLimit);

            var normalizedLang = WallpaperEngineLanguageMapper.NormalizeConfiguredLanguage(settings.WallpaperEngineLanguage);
            SelectedLanguageOption = LanguageOptions.FirstOrDefault(o => string.Equals(o.Code, normalizedLang, StringComparison.OrdinalIgnoreCase))
                ?? LanguageOptions[0];

            foreach (var item in EnumerateAllItems())
            {
                item.SyncValueFromSettings(settings);
            }
        }
        finally
        {
            _syncing = false;
        }

        RefreshLocalizations();
        RefreshConditionVisibility();
    }

    private void BuildItems(WallpaperEngineProjectInfo project)
    {
        Items.Clear();
        var lang = EffectiveLanguageCode;
        WallpaperEnginePropertyItem? activeGroup = null;

        foreach (var def in project.PropertyDefinitions)
        {
            if (def.Kind == WallpaperEnginePropertyKind.GroupEnd)
            {
                activeGroup = null;
                continue;
            }

            if (def.Kind is WallpaperEnginePropertyKind.Unknown or WallpaperEnginePropertyKind.Image)
            {
                continue;
            }

            var label = WallpaperEngineLanguageMapper.ResolveLocalizedText(project, lang, def.Text, def.Key);
            var item = new WallpaperEnginePropertyItem(def, label, OnPropertyValueCommitted, OnPropertyFileCommitted)
            {
                BlobUriConverter = _blobUriConverter
            };

            if (def.Kind == WallpaperEnginePropertyKind.Combo)
            {
                foreach (var opt in def.Options)
                {
                    var optLabel = WallpaperEngineLanguageMapper.ResolveLocalizedText(project, lang, opt.Label, opt.Value);
                    item.ComboOptions.Add(new WallpaperEngineComboOptionItem(opt.Label, opt.Value, opt.RawValue, optLabel));
                }
            }

            if (def.Kind == WallpaperEnginePropertyKind.Group)
            {
                Items.Add(item);
                activeGroup = item;
            }
            else if (activeGroup != null)
            {
                activeGroup.Children.Add(item);
            }
            else
            {
                Items.Add(item);
            }
        }

        HasCustomProperties = EnumerateAllItems().Any(i => i.Definition.IsValueProperty);
    }

    private void OnPropertyValueCommitted(WallpaperEnginePropertyItem item, JsonElement value)
    {
        if (_syncing || _settings == null)
        {
            return;
        }

        _settings.SetWallpaperEngineProperty(item.Key, value);
        RefreshConditionVisibility();
    }

    private void OnPropertyFileCommitted(WallpaperEnginePropertyItem item, string? blobId, string? fileName)
    {
        if (_syncing || _settings == null)
        {
            return;
        }

        _settings.SetWallpaperEngineFileProperty(item.Key, blobId, fileName);
        RefreshConditionVisibility();
    }

    private void ResetCustomProperties()
    {
        if (_settings == null)
        {
            return;
        }

        _settings.ClearWallpaperEngineProperties();
        SyncFromSettings();
    }

    private void RefreshLocalizations()
    {
        if (_project is not { } project)
        {
            return;
        }

        var lang = EffectiveLanguageCode;
        foreach (var item in Items)
        {
            item.UpdateLocalization(project, lang);
        }
    }

    private void RefreshConditionVisibility()
    {
        if (_project is not { } project)
        {
            return;
        }

        var valueMap = WallpaperEnginePropertySerializer.BuildBaseValueMap(project, _settings?.BaseValues);
        foreach (var item in Items)
        {
            var ownVisible = WallpaperEngineConditionEvaluator.Evaluate(item.Definition.Condition, valueMap);
            if (item.Kind == WallpaperEnginePropertyKind.Group)
            {
                var anyChildVisible = false;
                foreach (var child in item.Children)
                {
                    var childVisible = WallpaperEngineConditionEvaluator.Evaluate(child.Definition.Condition, valueMap);
                    child.IsConditionVisible = childVisible;
                    if (childVisible)
                    {
                        anyChildVisible = true;
                    }
                }

                item.IsConditionVisible = ownVisible && (item.Children.Count == 0 || anyChildVisible);
            }
            else
            {
                item.IsConditionVisible = ownVisible;
            }
        }
    }

    private void UpdateBlobConverterOnItems(SceneBlobUriConverter? converter)
    {
        foreach (var item in EnumerateAllItems())
        {
            item.BlobUriConverter = converter;
        }
    }

    private IEnumerable<WallpaperEnginePropertyItem> EnumerateAllItems()
    {
        foreach (var item in Items)
        {
            yield return item;
            foreach (var child in item.Children)
            {
                yield return child;
            }
        }
    }
}
