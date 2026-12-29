using System.Diagnostics;
using CommunityToolkit.WinUI;
using OhMyLockScreen.Shared.Abstractions.Controls.Scene;
using Windows.UI.Composition;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Hosting;

namespace OhMyLockScreen.Shared.Controls.Scene;

public sealed partial class ComponentPresenter
{
    private FrameworkElement? _decoratorRoot;
    private Visual? _entranceVisual;
    private ComponentBase? _pendingEntrance;

    private void OnDecoratorLoading(FrameworkElement sender, object args)
    {
        _decoratorRoot = sender;
        if (_pendingEntrance != null)
        {
            PrepareEntranceVisual(sender);
        }
    }

    private void PrepareEntranceVisual(FrameworkElement root)
    {
        // 装饰器可能比组件先显示一帧，提前隐藏模板根节点并保留呈现器自身的不透明度。
        _entranceVisual = ElementCompositionPreview.GetElementVisual(root);
        _entranceVisual.Opacity = 0f;
    }

    private void PrepareEntrance(ComponentBase component)
    {
        if (IsEditing
            || this.FindAscendant<ScenePresenter>() is not { SkipVideoPlayback: false, IsDismissing: false }
            || !new UISettings().AnimationsEnabled)
        {
            return;
        }

        _pendingEntrance = component;
        if (_decoratorRoot != null)
        {
            PrepareEntranceVisual(_decoratorRoot);
        }

        component.Loaded += OnComponentLoaded;
    }

    private void OnComponentLoaded(object sender, RoutedEventArgs args)
    {
        var component = (ComponentBase)sender;
        component.Loaded -= OnComponentLoaded;
        if (!ReferenceEquals(component, _pendingEntrance))
        {
            return;
        }

        if (component is IComponentLoadState state)
        {
            _ = WaitForEntranceAsync(component, state);
            return;
        }

        PlayEntrance();
    }

    private async Task WaitForEntranceAsync(ComponentBase component, IComponentLoadState state)
    {
        var dispatcher = Dispatcher;
        var succeeded = false;
        try
        {
            succeeded = await state.LoadCompletion.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"等待组件入场失败：{exception.Message}");
        }

        await dispatcher.TryRunAsync(CoreDispatcherPriority.Normal, () =>
        {
            if (!ReferenceEquals(_pendingEntrance, component))
            {
                return;
            }

            if (succeeded && new UISettings().AnimationsEnabled)
            {
                PlayEntrance();
            }
            else
            {
                ResetEntrance();
            }
        });
    }

    private void PlayEntrance()
    {
        if (_entranceVisual is not { } visual)
        {
            ResetEntrance();
            return;
        }

        using var fade = visual.Compositor.CreateScalarKeyFrameAnimation();
        using var linear = visual.Compositor.CreateLinearEasingFunction();
        fade.Duration = TimeSpan.FromMilliseconds(200);
        fade.InsertKeyFrame(0f, 0f);
        fade.InsertKeyFrame(1f, 1f, linear);
        visual.StartAnimation(nameof(Visual.Opacity), fade);
        _pendingEntrance = null;
        UpdateContentHitTesting();
    }

    private void ResetEntrance()
    {
        if (_entranceVisual != null)
        {
            _entranceVisual.StopAnimation(nameof(Visual.Opacity));
            _entranceVisual.Opacity = 1f;
            _entranceVisual = null;
        }

        if (_pendingEntrance != null)
        {
            _pendingEntrance.Loaded -= OnComponentLoaded;
            _pendingEntrance = null;
            UpdateContentHitTesting();
        }
    }
}
