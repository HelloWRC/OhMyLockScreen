using System.ComponentModel;
using System.Reactive.Linq;
using OhMyLockScreen.Models.Features.Layout;
using OhMyLockScreen.Services.Scene;
using OhMyLockScreen.Shared.Abstractions.FeatureHost;
using OhMyLockScreen.Shared.Attributes.FeatureHost;
using OhMyLockScreen.Shared.Helpers;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media.Media3D;

namespace OhMyLockScreen.Services.Features.Layout;

[FeatureInfo(Transform3DFeatureSettings.FeatureId, "三维变换")]
public sealed class Transform3DFeature : FeatureBase<FrameworkElement, Transform3DFeatureSettings>
{
    private readonly CompositeTransform3D _transform = new();
    private Transform3DFeatureSettings? _settings;
    private IDisposable? _binding;

    public override void Attach(FrameworkElement target)
    {
        ArgumentNullException.ThrowIfNull(target);
        Detach();
        _settings = Settings;
        Target = target;
        try
        {
            UpdateTransform();
            _binding = DependencyPropertyBindingHelper.Bind(
                Observable.Return(_transform), target, UIElement.Transform3DProperty);
            target.SizeChanged += OnSizeChanged;
            _settings.PropertyChanged += OnPropertyChanged;
        }
        catch
        {
            Detach();
            throw;
        }
    }

    public override void Detach()
    {
        if (_settings != null)
        {
            _settings.PropertyChanged -= OnPropertyChanged;
            _settings = null;
        }

        if (Target != null)
        {
            Target.SizeChanged -= OnSizeChanged;
            Target = null;
        }

        _binding?.Dispose();
        _binding = null;
    }

    protected override void OnSettingsChanged()
    {
        if (Target is { } target)
        {
            Attach(target);
        }
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs args) => UpdateTransform();

    private void OnPropertyChanged(object? sender, PropertyChangedEventArgs args) => UpdateTransform();

    private void UpdateTransform()
    {
        if (Target is not { } target || _settings == null)
        {
            return;
        }

        SceneProjection.FromSettings(_settings, target.ActualWidth, target.ActualHeight).Apply(_transform);
    }
}
