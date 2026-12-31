using OhMyLockScreen.ViewModels;
using Windows.UI.Xaml;

namespace OhMyLockScreen.Controls.Editor;

public sealed partial class StrokeSettingsControl : StrokeSettingsControlBase
{
    private bool _loaded;

    public StrokeSettingsViewModel? Values { get; private set; }

    public StrokeSettingsControl()
    {
        InitializeComponent();
    }

    protected override void OnSettingsChanged()
    {
        Values?.Dispose();
        Values = SettingsInternal == null ? null : new StrokeSettingsViewModel(Settings);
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
        Values?.Dispose();
    }
}
