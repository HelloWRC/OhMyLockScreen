using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Shared.Abstractions.Controls;
using OhMyLockScreen.Shared.Abstractions.Controls.Scene;
using OhMyLockScreen.Shared.Controls.Scene;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;

namespace OhMyLockScreen.Controls.Components;
// UWP XAML roots require concrete, non-generic type names.
public abstract class TextComponentBase : ComponentBase<TextComponentSettings>;
public abstract class ClockComponentBase : ComponentBase<ClockComponentSettings>;
public abstract class DateComponentBase : ComponentBase<DateComponentSettings>;
public abstract class ContainerComponentBase : ComponentBase<ContainerComponentSettings>;
public abstract class ViewboxComponentBase : ComponentBase<ViewboxComponentSettings>;
public abstract class VideoComponentBase : ComponentBase<VideoComponentSettings>;
public abstract class TextSettingsControlBase : ControlWithSettingsBase<TextComponentSettings>;
public abstract class ClockSettingsControlBase : ControlWithSettingsBase<ClockComponentSettings>;
public abstract class DateSettingsControlBase : ControlWithSettingsBase<DateComponentSettings>;
public abstract class ContainerSettingsControlBase : ControlWithSettingsBase<ContainerComponentSettings>;
public abstract class ViewboxSettingsControlBase : ControlWithSettingsBase<ViewboxComponentSettings>;

public abstract class CountdownComponentBase : ComponentBase<CountdownComponentSettings>
{
    public static readonly DependencyProperty ThemeAccentProperty = DependencyProperty.Register(
        nameof(ThemeAccent), typeof(Brush), typeof(CountdownComponentBase),
        new PropertyMetadata(null, (sender, _) => ((CountdownComponentBase)sender).OnThemeAccentChanged()));

    protected abstract void OnThemeAccentChanged();

    public Brush? ThemeAccent
    {
        get => (Brush?)GetValue(ThemeAccentProperty);
        set => SetValue(ThemeAccentProperty, value);
    }
}

public abstract class CountdownSettingsControlBase : ControlWithSettingsBase<CountdownComponentSettings>, ISceneBlobContextTarget
{
    public SceneBlobUriConverter? BlobUriConverter
    {
        get;
        set
        {
            field = value;
            OnPropertyChanged(nameof(BlobUriConverter));
        }
    }
}

public abstract class WebView2SettingsControlBase : ControlWithSettingsBase<WebView2ComponentSettings>, ISceneBlobContextTarget
{
    public static readonly DependencyProperty BlobUriConverterProperty = DependencyProperty.Register(
        nameof(BlobUriConverter), typeof(SceneBlobUriConverter), typeof(WebView2SettingsControlBase),
        new PropertyMetadata(null, OnBlobUriConverterPropertyChanged));

    public SceneBlobUriConverter? BlobUriConverter
    {
        get => (SceneBlobUriConverter?)GetValue(BlobUriConverterProperty);
        set => SetValue(BlobUriConverterProperty, value);
    }

    private static void OnBlobUriConverterPropertyChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var control = (WebView2SettingsControlBase)sender;
        control.OnPropertyChanged(nameof(BlobUriConverter));
        control.OnBlobUriConverterChanged();
    }

    protected virtual void OnBlobUriConverterChanged()
    {
    }
}

public abstract class VideoSettingsControlBase : ControlWithSettingsBase<VideoComponentSettings>, ISceneBlobContextTarget
{
    public static readonly DependencyProperty BlobUriConverterProperty = DependencyProperty.Register(
        nameof(BlobUriConverter), typeof(SceneBlobUriConverter), typeof(VideoSettingsControlBase),
        new PropertyMetadata(null, OnBlobUriConverterPropertyChanged));

    public SceneBlobUriConverter? BlobUriConverter
    {
        get => (SceneBlobUriConverter?)GetValue(BlobUriConverterProperty);
        set => SetValue(BlobUriConverterProperty, value);
    }

    private static void OnBlobUriConverterPropertyChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var control = (VideoSettingsControlBase)sender;
        control.OnPropertyChanged(nameof(BlobUriConverter));
        control.OnBlobUriConverterChanged();
    }

    protected virtual void OnBlobUriConverterChanged()
    {
    }
}
