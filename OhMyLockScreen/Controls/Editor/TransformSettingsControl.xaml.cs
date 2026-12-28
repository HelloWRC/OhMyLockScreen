using OhMyLockScreen.Services.Scene;
using OhMyLockScreen.ViewModels;
using Windows.Globalization.NumberFormatting;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;

namespace OhMyLockScreen.Controls.Editor;

public sealed partial class TransformSettingsControl : TransformSettingsControlBase
{
    private bool _loaded;

    public TransformSettingsViewModel? Values { get; private set; }

    public bool IsScaleFieldFocused { get; private set; }

    internal TransformHandleMode HandleMode { get; private set; }

    internal event EventHandler? HandleFocusChanged;

    public TransformSettingsControl()
    {
        InitializeComponent();

        // NumberBox supplies a local default formatter, so a style setter cannot replace it.
        var degreeFormatter = new DegreeNumberFormatter();
        RotationInput.NumberFormatter = degreeFormatter;
        RotationXInput.NumberFormatter = degreeFormatter;
        RotationYInput.NumberFormatter = degreeFormatter;
        SkewXInput.NumberFormatter = degreeFormatter;
        SkewYInput.NumberFormatter = degreeFormatter;

        var percentFormatter = new PercentFormatter
        {
            FractionDigits = 0,
            NumberRounder = new IncrementNumberRounder
            {
                Increment = 0.001,
                RoundingAlgorithm = RoundingAlgorithm.RoundHalfAwayFromZero
            }
        };
        ScaleXInput.NumberFormatter = percentFormatter;
        ScaleYInput.NumberFormatter = percentFormatter;
        ScaleZInput.NumberFormatter = percentFormatter;
        OriginXInput.NumberFormatter = percentFormatter;
        OriginYInput.NumberFormatter = percentFormatter;
    }

    protected override void OnSettingsChanged()
    {
        SetFocusedField(null);
        Values?.Dispose();
        Values = SettingsInternal == null ? null : new TransformSettingsViewModel(Settings);
        if (_loaded)
        {
            Values?.Attach();
        }

        OnPropertyChanged(nameof(Values));
        Bindings.Update();
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        _loaded = true;
        Values?.Attach();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        _loaded = false;
        SetFocusedField(null);
        Values?.Dispose();
    }

    private void OnFieldGotFocus(object sender, RoutedEventArgs args)
    {
        if (_loaded)
        {
            SetFocusedField(args.OriginalSource as DependencyObject);
        }
    }

    private void OnFieldLostFocus(object sender, RoutedEventArgs args)
    {
        _ = Dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
        {
            if (!_loaded)
            {
                return;
            }

            var focused = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362) && XamlRoot != null
                ? FocusManager.GetFocusedElement(XamlRoot) as DependencyObject
                : FocusManager.GetFocusedElement() as DependencyObject;
            SetFocusedField(focused);
        });
    }

    private void SetFocusedField(DependencyObject? focused)
    {
        var mode = TransformHandleMode.None;
        var scaleXY = false;
        for (var current = focused; current != null && current != this; current = VisualTreeHelper.GetParent(current))
        {
            if (current == ScaleXInput || current == ScaleYInput || current == ScaleZInput)
            {
                scaleXY = current != ScaleZInput;
                mode = TransformHandleMode.Scale;
                break;
            }

            if (current == RotationXInput || current == RotationYInput || current == RotationInput)
            {
                mode = TransformHandleMode.Rotate;
                break;
            }

            if (current == TranslateXInput || current == TranslateYInput || current == TranslateZInput)
            {
                mode = TransformHandleMode.Translate;
                break;
            }
        }

        if (Values?.Is3D != true)
        {
            mode = TransformHandleMode.None;
        }

        if (IsScaleFieldFocused == scaleXY && HandleMode == mode)
        {
            return;
        }

        IsScaleFieldFocused = scaleXY;
        HandleMode = mode;
        HandleFocusChanged?.Invoke(this, EventArgs.Empty);
    }

    private sealed class DegreeNumberFormatter : INumberFormatter2, INumberParser
    {
        private readonly DecimalFormatter _inner = new()
        {
            FractionDigits = 0,
            IsGrouped = false,
            NumberRounder = new IncrementNumberRounder
            {
                Increment = 0.01,
                RoundingAlgorithm = RoundingAlgorithm.RoundHalfAwayFromZero
            }
        };

        public string FormatInt(long value) => $"{_inner.FormatInt(value)}°";
        public string FormatUInt(ulong value) => $"{_inner.FormatUInt(value)}°";
        public string FormatDouble(double value) => $"{_inner.FormatDouble(value)}°";

        public long? ParseInt(string text) => _inner.ParseInt(StripSuffix(text));
        public ulong? ParseUInt(string text) => _inner.ParseUInt(StripSuffix(text));
        public double? ParseDouble(string text) => _inner.ParseDouble(StripSuffix(text));

        private static string StripSuffix(string text) => text.Trim().TrimEnd('°', ' ');
    }
}
