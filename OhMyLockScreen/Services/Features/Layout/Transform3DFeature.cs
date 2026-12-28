using System.ComponentModel;
using System.Reactive.Linq;
using OhMyLockScreen.Models.Features.Layout;
using OhMyLockScreen.Services.Scene;
using OhMyLockScreen.Shared.Abstractions.FeatureHost;
using OhMyLockScreen.Shared.Attributes.FeatureHost;
using OhMyLockScreen.Shared.Helpers;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Media3D;

namespace OhMyLockScreen.Services.Features.Layout;

[FeatureInfo(Transform3DFeatureSettings.FeatureId, "三维变换")]
public sealed class Transform3DFeature : FeatureBase<FrameworkElement, Transform3DFeatureSettings>
{
    private readonly Matrix3DProjection _projection = new();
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
            UpdateProjection();
            _binding = DependencyPropertyBindingHelper.Bind(
                Observable.Return<Projection>(_projection), target, UIElement.ProjectionProperty);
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

    private void OnSizeChanged(object sender, SizeChangedEventArgs args) => UpdateProjection();

    private void OnPropertyChanged(object? sender, PropertyChangedEventArgs args) => UpdateProjection();

    private void UpdateProjection()
    {
        if (Target is not { } target || _settings == null)
        {
            return;
        }

        var m = SceneProjection.Create(_settings, target.ActualWidth, target.ActualHeight);
        _projection.ProjectionMatrix = new Matrix3D(
            m.M11, m.M12, m.M13, m.M14,
            m.M21, m.M22, m.M23, m.M24,
            m.M31, m.M32, m.M33, m.M34,
            m.M41, m.M42, m.M43, m.M44);
    }
}
