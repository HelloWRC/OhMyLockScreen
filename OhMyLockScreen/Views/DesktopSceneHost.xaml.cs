using OhMyLockScreen.Core;
using OhMyLockScreen.Services.Plugins;
using OhMyLockScreen.Services.Scene;
using OhMyLockScreen.Shared.Controls.Scene;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace OhMyLockScreen.Views;

public sealed partial class DesktopSceneHost : UserControl, IDisposable
{
    private readonly CancellationTokenSource _closed = new();
    private readonly SceneService _scenes = IAppHost.GetRequiredService<SceneService>();
    private ContentPresenter _current;
    private FileStream? _lease;
    private bool _visible;

    public DesktopSceneHost()
    {
        InitializeComponent();
        PluginXamlResources.AttachToView(this);
        _current = First;
    }

    internal Guid? SceneId => (_current.Content as ScenePresenter)?.Scene?.SceneId;
    internal string? SceneName => (_current.Content as ScenePresenter)?.Scene?.Name;
    internal event Action? CloseRequested;

    internal void SetVisible(bool visible)
    {
        _visible = visible;
        if (_current.Content is ScenePresenter presenter) presenter.SetDesktopVisibility(visible);
    }

    internal async Task ShowAsync(Guid id, CancellationToken token)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(_closed.Token, token);
        lifetime.CancelAfter(TimeSpan.FromSeconds(12));
        var pending = _current == First ? Second : First;
        var lease = SceneUsage.Acquire(_scenes.ScenesPath, id);
        try
        {
            var scene = _scenes.Load(id);
            var presenter = (ScenePresenter)((DataTemplate)Resources["SceneTemplate"]).LoadContent();
            presenter.SetDesktopVisibility(false);
            presenter.Scene = scene;
            var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            string? failure = null;
            void OnFailure(object? sender, string message) => failure = message;
            void OnLoaded(object sender, RoutedEventArgs args) => loaded.TrySetResult();

            // 让候选场景在窗口中完成布局和首帧加载，失败时原场景仍持有资源。
            pending.Opacity = 0;
            pending.IsHitTestVisible = false;
            presenter.BackgroundFailed += OnFailure;
            presenter.Loaded += OnLoaded;
            try
            {
                pending.Content = presenter;
                await loaded.Task.WaitAsync(lifetime.Token);
                await presenter.WaitForBackgroundReadyAsync().WaitAsync(lifetime.Token);
                lifetime.Token.ThrowIfCancellationRequested();
                if (failure != null) throw new InvalidDataException(failure);
            }
            finally
            {
                presenter.Loaded -= OnLoaded;
                presenter.BackgroundFailed -= OnFailure;
            }

            ReleaseCurrent();
            _current = pending;
            _lease = lease;
            presenter.DismissalRequested += OnDismissal;
            presenter.SetDesktopVisibility(_visible);
            pending.Opacity = 1;
            pending.IsHitTestVisible = true;
        }
        catch
        {
            pending.Content = null;
            lease.Dispose();
            throw;
        }
    }

    private void OnDismissal(object? sender, EventArgs args) => CloseRequested?.Invoke();

    private void ReleaseCurrent()
    {
        if (_current.Content is ScenePresenter presenter)
        {
            presenter.DismissalRequested -= OnDismissal;
            presenter.SetDesktopVisibility(false);
            _current.Content = null;
        }
        _lease?.Dispose();
        _lease = null;
    }

    public void Dispose()
    {
        _closed.Cancel();
        ReleaseCurrent();
        _closed.Dispose();
    }
}
