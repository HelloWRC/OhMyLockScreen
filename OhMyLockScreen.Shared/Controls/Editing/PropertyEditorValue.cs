using DescriptionAttribute = System.ComponentModel.DescriptionAttribute;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Core;
using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Abstractions.Controls;
using OhMyLockScreen.Shared.Attributes.Editing;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Data;
using Windows.UI.Xaml.Media;

namespace OhMyLockScreen.Shared.Controls.Editing;

[Bindable]
public sealed record FontEditorOption(string Name) : EditorOption(Name == "" ? "继承" : Name, Name)
{
    public FontFamily Font => Name == "" ? FontFamily.XamlAutoFontFamily : new FontFamily(Name);
}

[Bindable]
public sealed class PropertyEditorValue : ObservableObject
{
    private readonly EditorField _field;
    private IEnumerable<EditorOption>? _options;
    private bool _rebinding;
    private EditorComponent[]? _components;

    internal PropertyEditorValue(IManagedObject source, EditorField field, FeatureSettingsControlBase? host)
    {
        Source = source;
        _field = field;
        Host = host;
        var numeric = field.Numeric;
        var integer = !Property.ValueType.IsEnum &&
            Type.GetTypeCode(Property.ValueType) is >= TypeCode.SByte and <= TypeCode.UInt64;
        Step = numeric?.Step ?? 1;
        Multiplier = numeric?.Multiplier ?? 1;
        Precision = integer && Multiplier == 1 ? 0 : numeric?.Precision ?? 3;
        DragPrecision = numeric?.DragPrecision ?? -1;
        Sensitivity = numeric?.Sensitivity ?? double.NaN;
        Unit = numeric?.Unit ?? field.Schema?.Unit ?? "";
        Minimum = numeric != null && double.IsFinite(numeric.Minimum) ? numeric.Minimum : field.Schema?.Minimum ?? double.NaN;
        Maximum = numeric != null && double.IsFinite(numeric.Maximum) ? numeric.Maximum : field.Schema?.Maximum ?? double.NaN;
    }

    public IManagedObject Source { get; private set; }
    public FeatureSettingsControlBase? Host { get; }
    public ManagedProperty Property => _field.Property;
    public EditorPropertyAttribute Metadata => _field.Metadata;
    public string Label => Metadata.Name ?? Property.Name;
    public double Minimum { get; }
    public double Maximum { get; }
    public double SliderMinimum => _field.Numeric?.SliderMinimum ?? double.NaN;
    public double SliderMaximum => _field.Numeric?.SliderMaximum ?? double.NaN;
    public double Step { get; }
    public double Sensitivity { get; }
    public int Precision { get; }
    public int DragPrecision { get; }
    public double Multiplier { get; }
    public string Unit { get; }
    public IEnumerable<EditorOption> Options => _options ??= CreateOptions();

    public object? Value
    {
        get => Property.GetBaseValue(Source);
        set
        {
            if (_rebinding || Equals(value, Value)) return;
            Property.PropertyInfo.SetValue(Source, value);
            if (!Equals(value, Value)) Refresh();
        }
    }

    internal bool IsRebinding => _rebinding;

    public double Number
    {
        get => Convert.ToDouble(Value);
        set
        {
            if (!double.IsFinite(value) || value == Number) return;
            try
            {
                Value = Convert.ChangeType(value, Property.ValueType, CultureInfo.InvariantCulture);
            }
            catch (OverflowException)
            {
                Refresh();
            }
        }
    }

    public string Text
    {
        get => Value as string ?? "";
        set
        {
            if (value != Text) Value = value;
        }
    }

    public bool Boolean
    {
        get => Value is true;
        set => Value = value;
    }

    public EditorOption? SelectedOption
    {
        get => Options.FirstOrDefault(item => Equals(item.Value, Value));
        set
        {
            if (value != null) Value = value.Value;
        }
    }

    public IReadOnlyList<string> FileTypes => Metadata.FileTypes is { Length: > 0 } types ? types : ["*"];

    public IReadOnlyList<EditorComponent> Components => _components ??= EditorComponent.Create(this);

    internal void Rebind(IManagedObject source)
    {
        // 重设选项时 Selector 可能同步回写旧的选中项。
        _rebinding = true;
        try
        {
            Source = source;
            if (_options != null && Metadata.OptionsProvider != null)
            {
                var options = CreateOptions();
                if (options is not EditorOption[] || _options is not EditorOption[] || !_options.SequenceEqual(options))
                    _options = options;
            }
            else if (_options != null && Metadata.Template == PropertyEditorTemplates.Font &&
                     !_options.Any(option => Equals(option.Value, Text)))
            {
                _options = CreateOptions();
            }
            Refresh();
        }
        finally
        {
            _rebinding = false;
        }
    }

    internal void Refresh()
    {
        OnPropertyChanged(string.Empty);
        if (_components == null) return;
        foreach (var component in _components) component.Refresh();
    }

    private IEnumerable<EditorOption> CreateOptions()
    {
        if (Metadata.OptionsProvider is { } providerType)
        {
            var instance = IAppHost.Host?.Services.GetService(providerType) ?? Activator.CreateInstance(providerType);
            var options = ((IEditorOptionsProvider)instance!).GetOptions(Source, Property);
            return options is System.Collections.Specialized.INotifyCollectionChanged ? options : options.ToArray();
        }
        if (Property.ValueType == typeof(bool)) return [new("关", false), new("开", true)];
        if (Property.ValueType.IsEnum)
        {
            return Property.ValueType.GetFields(BindingFlags.Public | BindingFlags.Static)
                .Select(field => new EditorOption(field.GetCustomAttribute<DescriptionAttribute>()?.Description
                    ?? field.Name, field.GetValue(null)!)).ToArray();
        }

        var names = IAppHost.TryGetService<IEditorFontCatalog>()?.FontFamilies ?? [];
        return names.Prepend("").Append(Text).Distinct().Select(name =>
            new FontEditorOption(name)).ToArray();
    }
}

[Bindable]
public sealed class EditorComponent : ObservableObject
{
    private readonly Func<double> _get;
    private readonly Action<double> _set;

    private EditorComponent(PropertyEditorValue owner, string label, Func<double> get, Action<double> set)
    {
        Owner = owner;
        Label = label;
        _get = get;
        _set = set;
    }

    public PropertyEditorValue Owner { get; }
    public string Label { get; }
    public string AccessibleName => Label + Owner.Label;
    public double Number
    {
        get => _get();
        set
        {
            if (double.IsFinite(value) && Number != value) _set(value);
        }
    }

    internal void Refresh() => OnPropertyChanged(nameof(Number));

    internal static EditorComponent[] Create(PropertyEditorValue owner)
    {
        // 每次从最新基础值合并单个分量，保留其余分量的外部编辑。
        EditorComponent[] Parts<T>(string[] labels, Func<T, double[]> read, Func<double[], T> write)
        {
            double[] Current() => read((T)owner.Value!);
            return labels.Select((label, index) => new EditorComponent(owner, label,
                () => Current()[index], number =>
                {
                    var values = Current();
                    values[index] = number;
                    owner.Value = write(values);
                })).ToArray();
        }

        return owner.Value switch
        {
            Thickness => Parts<Thickness>(["左", "上", "右", "下"],
                t => [t.Left, t.Top, t.Right, t.Bottom], a => new(a[0], a[1], a[2], a[3])),
            CornerRadius => Parts<CornerRadius>(["左上", "右上", "右下", "左下"],
                t => [t.TopLeft, t.TopRight, t.BottomRight, t.BottomLeft], a => new(a[0], a[1], a[2], a[3])),
            Vector2 => Parts<Vector2>(["X", "Y"], t => [t.X, t.Y], a => new((float)a[0], (float)a[1])),
            Vector3 => Parts<Vector3>(["X", "Y", "Z"], t => [t.X, t.Y, t.Z],
                a => new((float)a[0], (float)a[1], (float)a[2])),
            Vector4 => Parts<Vector4>(["X", "Y", "Z", "W"], t => [t.X, t.Y, t.Z, t.W],
                a => new((float)a[0], (float)a[1], (float)a[2], (float)a[3])),
            _ => []
        };
    }
}
