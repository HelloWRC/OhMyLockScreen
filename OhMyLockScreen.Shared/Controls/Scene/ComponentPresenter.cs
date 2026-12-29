using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Core;
using OhMyLockScreen.Shared.Abstractions.Controls;
using OhMyLockScreen.Shared.Abstractions.Controls.Scene;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Controls.UI;
using OhMyLockScreen.Shared.FeatureHost;
using OhMyLockScreen.Shared.Models.Scene;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace OhMyLockScreen.Shared.Controls.Scene;

/// <summary>根据组件配置创建并显示组件。每个 Presenter 拥有独立控件。</summary>
public sealed partial class ComponentPresenter : ContentPresenter, ISceneBlobContext, IDecoratorHost, INotifyPropertyChanged
{
    public static readonly DependencyProperty BlobUriConverterProperty = DependencyProperty.Register(
        nameof(BlobUriConverter), typeof(SceneBlobUriConverter), typeof(ComponentPresenter),
        new PropertyMetadata(null, OnBlobContextChanged));

    public SceneBlobUriConverter? BlobUriConverter
    {
        get => (SceneBlobUriConverter?)GetValue(BlobUriConverterProperty);
        set => SetValue(BlobUriConverterProperty, value);
    }

    private static void OnBlobContextChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var presenter = (ComponentPresenter)sender;
        if (presenter.Content is ComponentBase component)
        {
            component.BlobUriConverter = presenter.BlobUriConverter;
        }

        presenter._featureAttacher?.Reload();
    }

    public static readonly DependencyProperty SettingsProperty = DependencyProperty.Register(
        nameof(Settings), typeof(ComponentSettings), typeof(ComponentPresenter),
        new PropertyMetadata(null, OnSettingsChanged));

    private ComponentSettings? _subscribedSettings;
    private FeatureAttacher? _featureAttacher;
    private bool _isLoaded;
    private bool _isUpdating;
    private bool _preserveContentOnUnload;
    private bool? _hitTestVisibilityBeforePassiveContent;
    private ComponentBase? _hitTestContent;
    private long _hitTestCallback;

    public event PropertyChangedEventHandler? PropertyChanged;

    public DecoratorChain Decorators { get; } = new();

    public ComponentSettings? Settings
    {
        get => (ComponentSettings?)GetValue(SettingsProperty);
        set => SetValue(SettingsProperty, value);
    }

    public bool IsContentHitTestVisible => Content is not ComponentBase { IsHitTestVisible: false };

    public ComponentPresenter()
    {
        InitializeComponent();
        RegisterPropertyChangedCallback(ContentProperty, (_, _) =>
        {
            ResetEntrance();
            if (_isLoaded && Content is ComponentBase component)
            {
                PrepareEntrance(component);
            }

            ObserveContentHitTesting();
            if (!_isUpdating)
            {
                UpdateContentVisibility();
            }
        });
        RegisterPropertyChangedCallback(ForegroundProperty, OnForegroundChanged);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void ObserveContentHitTesting()
    {
        if (_hitTestContent != null)
        {
            _hitTestContent.UnregisterPropertyChangedCallback(IsHitTestVisibleProperty, _hitTestCallback);
        }

        _hitTestContent = Content as ComponentBase;
        if (_hitTestContent != null)
        {
            _hitTestCallback = _hitTestContent.RegisterPropertyChangedCallback(
                IsHitTestVisibleProperty, (_, _) => UpdateContentHitTesting());
        }

        UpdateContentHitTesting();
    }

    private void UpdateContentHitTesting()
    {
        if (_pendingEntrance != null || !IsContentHitTestVisible)
        {
            _hitTestVisibilityBeforePassiveContent ??= IsHitTestVisible;
            IsHitTestVisible = false;
        }
        else if (_hitTestVisibilityBeforePassiveContent is { } previous)
        {
            _hitTestVisibilityBeforePassiveContent = null;
            IsHitTestVisible = previous;
        }
    }

    private static void OnSettingsChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var presenter = (ComponentPresenter)sender;
        if (!presenter._isLoaded)
        {
            return;
        }

        presenter.UpdateSubscription(presenter.Settings);
        presenter.UpdateContent();
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        Activate();
    }

    internal void ActivateFromLayout() => Activate();
    internal void PreserveContentForItemsPanelChange() => _preserveContentOnUnload = true;

    private void Activate()
    {
        if (_isLoaded)
        {
            return;
        }

        _preserveContentOnUnload = false;
        _isLoaded = true;
        LayoutUpdated += OnForegroundLayoutUpdated;
        UpdateStripeMask();
        UpdateSubscription(Settings);
        UpdateContent();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        if (IsLoaded)
        {
            return;
        }

        _isLoaded = false;
        ResetEntrance();
        _decoratorRoot = null;
        using var _ = Decorators.DeferUpdates();
        ClearContentVisibility();
        UpdateStripeMask();
        LayoutUpdated -= OnForegroundLayoutUpdated;
        UpdateSubscription(null);
        var attacher = _featureAttacher;
        _featureAttacher = null;
        attacher?.Dispose();
        if (!_preserveContentOnUnload)
        {
            Content = null;
        }

        ClearContentForeground();
    }

    private void AttachFeatures()
    {
        if (!_isLoaded)
        {
            return;
        }

        _featureAttacher ??= new FeatureAttacher(this);
        _featureAttacher.FeatureContainer = Settings;
        _featureAttacher.Attach();
    }

    private void UpdateSubscription(ComponentSettings? settings)
    {
        if (_subscribedSettings != null)
        {
            _subscribedSettings.PropertyChanged -= OnSettingsPropertyChanged;
        }

        _subscribedSettings = settings;
        if (settings != null)
        {
            settings.PropertyChanged += OnSettingsPropertyChanged;
        }
    }

    private async void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (!string.IsNullOrEmpty(args.PropertyName)
            && args.PropertyName is not nameof(ComponentSettings.Id) and not nameof(ComponentSettings.Settings))
        {
            return;
        }

        try
        {
            if (Dispatcher.HasThreadAccess)
            {
                UpdateContent();
            }
            else
            {
                await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    // A queued change may belong to a model that has since been detached.
                    if (ReferenceEquals(sender, _subscribedSettings))
                    {
                        UpdateContent();
                    }
                });
            }
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"无法调度组件更新：{exception}");
            IAppHost.TryGetService<ILogger<ComponentPresenter>>()?
                .LogError(exception, "无法调度组件更新");
        }
    }

    private void UpdateContent()
    {
        if (!_isLoaded || _isUpdating)
        {
            return;
        }

        using var _ = Decorators.DeferUpdates();
        _isUpdating = true;
        try
        {
            _featureAttacher?.Detach();
            if (!_isLoaded)
            {
                return;
            }

            Content = null;
            _loadErrorMessage = null;
            if (Settings != null)
            {
                var component = IAppHost.GetRequiredService<IComponentsService>().CreateComponent(Settings);
                if (component != null)
                {
                    component.ComponentNodeId = Settings.NodeId;
                    component.BlobUriConverter = BlobUriConverter;
                }
                else
                {
                    _loadErrorMessage = Settings.HasMissingSettings
                        ? $"无法加载组件配置：{Settings.Id}"
                        : $"找不到组件：{Settings.Id}";
                }
                Content = component;
            }
        }
        catch (Exception exception)
        {
            _loadErrorMessage = $"无法创建组件：{Settings?.Id}";
            Debug.WriteLine($"无法创建组件 {Settings?.Id}：{exception}");
            IAppHost.TryGetService<ILogger<ComponentPresenter>>()?
                .LogError(exception, "无法创建组件：{ComponentId}", Settings?.Id);
        }
        finally
        {
            _isUpdating = false;
        }

        AttachFeatures();
        UpdateContentVisibility();
        RefreshContentForeground(force: true);
    }
}
