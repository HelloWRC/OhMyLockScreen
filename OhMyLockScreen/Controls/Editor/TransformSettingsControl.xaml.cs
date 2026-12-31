using OhMyLockScreen.Services.Scene;
using OhMyLockScreen.ViewModels;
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
}
