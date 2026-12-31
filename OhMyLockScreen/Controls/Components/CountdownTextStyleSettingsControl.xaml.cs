using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace OhMyLockScreen.Controls.Components;

public sealed partial class CountdownTextStyleSettingsControl : UserControl
{
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label), typeof(string), typeof(CountdownTextStyleSettingsControl), new PropertyMetadata(""));

    public static readonly DependencyProperty IsCustomizingProperty = DependencyProperty.Register(
        nameof(IsCustomizing), typeof(bool), typeof(CountdownTextStyleSettingsControl), new PropertyMetadata(false));

    public static readonly DependencyProperty FontSizeValueProperty = DependencyProperty.Register(
        nameof(FontSizeValue), typeof(double), typeof(CountdownTextStyleSettingsControl), new PropertyMetadata(16d));

    public static readonly DependencyProperty IsBoldProperty = DependencyProperty.Register(
        nameof(IsBold), typeof(bool), typeof(CountdownTextStyleSettingsControl), new PropertyMetadata(false));

    public static readonly DependencyProperty IsEmphasizedProperty = DependencyProperty.Register(
        nameof(IsEmphasized), typeof(bool), typeof(CountdownTextStyleSettingsControl), new PropertyMetadata(false));

    public CountdownTextStyleSettingsControl() => InitializeComponent();

    public string FieldPrefix { get; set; } = "";

    private string CustomizeField => $"Customize{FieldPrefix}Text";
    private string FontSizeField => $"{FieldPrefix}FontSize";
    private string BoldField => $"Is{FieldPrefix}Bold";
    private string EmphasizeField => $"Emphasize{FieldPrefix}";

    public string Label
    {
        get => (string)GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    public bool IsCustomizing
    {
        get => (bool)GetValue(IsCustomizingProperty);
        set => SetValue(IsCustomizingProperty, value);
    }

    public double FontSizeValue
    {
        get => (double)GetValue(FontSizeValueProperty);
        set => SetValue(FontSizeValueProperty, value);
    }

    public bool IsBold
    {
        get => (bool)GetValue(IsBoldProperty);
        set => SetValue(IsBoldProperty, value);
    }

    public bool IsEmphasized
    {
        get => (bool)GetValue(IsEmphasizedProperty);
        set => SetValue(IsEmphasizedProperty, value);
    }

    private bool IsNotCustomizing(bool value) => !value;
    private bool? ToNullable(bool value) => value;
    private void SetIsCustomizing(bool? value) => IsCustomizing = value == true;
    private void SetIsBold(bool? value) => IsBold = value == true;
    private void SetIsEmphasized(bool? value) => IsEmphasized = value == true;

    private string CustomizeAutomationName(string label) => $"自定义{label}文本样式";
    private string FontSizeAutomationName(string label) => $"{label}字号";
    private string BoldAutomationName(string label) => $"{label}加粗";
    private string EmphasizeAutomationName(string label) => $"{label}使用强调色";
}
