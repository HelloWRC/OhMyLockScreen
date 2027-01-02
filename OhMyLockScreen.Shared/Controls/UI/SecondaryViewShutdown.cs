using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using CommunityToolkit.WinUI;
using Microsoft.UI.Xaml.Controls;
using OhMyLockScreen.Shared.FeatureHost;
using Windows.ApplicationModel.Core;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using WinRT;
using WinRT.Interop;

namespace OhMyLockScreen.Shared.Controls.UI;

/// <summary>在 UWP 次视图销毁前解除需要在原 UI 线程上释放的 XAML 引用。</summary>
public static class SecondaryViewShutdown
{
    [ThreadStatic]
    private static ViewState? _view;

    internal static bool TryAttach(FeatureAttacher attacher) => _view?.TryAttach(attacher) ?? true;
    internal static void Detach(FeatureAttacher attacher) => _view?.Features.Remove(attacher);

    public static readonly DependencyProperty TrackProperty = DependencyProperty.RegisterAttached(
        "Track", typeof(bool), typeof(SecondaryViewShutdown), new PropertyMetadata(false, OnTrackChanged));

    public static bool GetTrack(DependencyObject target) => (bool)target.GetValue(TrackProperty);
    public static void SetTrack(DependencyObject target, bool value) => target.SetValue(TrackProperty, value);

    /// <summary>只在次视图永久关闭时执行清理，不延长控件的生命周期。</summary>
    internal static void RegisterCleanup(FrameworkElement owner, Action cleanup) =>
        GetView()?.RegisterCleanup(owner, cleanup);

    private static void OnTrackChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (args.NewValue is true) GetView()?.Track(target);
    }

    private static ViewState? GetView()
    {
        if (_view != null) return _view;
        if (Window.Current == null || CoreApplication.GetCurrentView().IsMain) return null;
        return _view = new ViewState(DispatcherQueue.GetForCurrentThread());
    }

    private sealed class ViewState
    {
        private static readonly Guid IidUnknown = new("00000000-0000-0000-C000-000000000046");
        private readonly List<IWeakReference> _pivots = [];
        private readonly List<IWeakReference> _repeaters = [];
        private readonly List<IObjectReference> _pendingRelease = [];
        private readonly ConditionalWeakTable<FrameworkElement, Action> _cleanup = new();
        internal HashSet<FeatureAttacher> Features { get; } = [];
        private bool _closing;

        internal ViewState(DispatcherQueue queue)
        {
            queue.ShutdownStarting += OnShutdownStarting;
            Window.Current.Closed += OnWindowClosed;
        }

        internal void RegisterCleanup(FrameworkElement owner, Action cleanup)
        {
            if (!_closing) _cleanup.Add(owner, cleanup);
        }

        private static void OnWindowClosed(object sender, Windows.UI.Core.CoreWindowEventArgs args)
        {
            if (sender is not Window window) return;
            window.Closed -= OnWindowClosed;
            try
            {
                window.Content = null;
            }
            catch (Exception error) when (error is COMException or ObjectDisposedException)
            {
                Debug.WriteLine(error);
            }
        }

        internal bool TryAttach(FeatureAttacher attacher)
        {
            if (_closing) return false;
            Features.Add(attacher);
            return true;
        }

        internal void Track(DependencyObject target)
        {
            if (_closing) return;
            var entries = target switch
            {
                Pivot => _pivots,
                ItemsRepeater => _repeaters,
                _ => null
            };
            if (entries == null) return;

            // 原生控件可能比托管投影更长寿。平时只保留 WinRT 弱引用。
            entries.RemoveAll(entry =>
            {
                using var reference = entry.Resolve(IidUnknown);
                return reference == null;
            });
            entries.Add(target.As<IWeakReferenceSource>().GetWeakReference());
        }

        private void OnShutdownStarting(DispatcherQueue sender, DispatcherQueueShutdownStartingEventArgs args)
        {
            sender.ShutdownStarting -= OnShutdownStarting;
            sender.ShutdownCompleted += OnShutdownCompleted;
            _closing = true;

            // 关闭窗口时未必收到 Unloaded，且销毁期间仍可能收到迟到的 Loaded。
            // 在原视图还原依赖属性，不能等根容器在另一条线程释放瞬态特性。
            foreach (var attacher in Features.ToArray())
            {
                if (Features.Contains(attacher)) attacher.Detach();
            }

            // 不能让 WinUI 在终结器线程撤销集合订阅。
            foreach (var entry in _repeaters)
            {
                using var reference = entry.Resolve(IidUnknown);
                if (reference != null)
                {
                    MarshalInspectable<ItemsRepeater>.FromAbi(reference.ThisPtr).ItemsSource = null;
                }
            }

            foreach (var entry in _pivots)
            {
                if (entry.Resolve(IidUnknown) is { } reference) _pendingRelease.Add(reference);
            }

            _repeaters.Clear();
            _pivots.Clear();

            var pages = new List<WeakReference>();
            foreach (var entry in _cleanup)
            {
                if (entry.Key is Page page) pages.Add(new WeakReference(page));
                try
                {
                    entry.Value();
                }
                catch (Exception error) when (error is COMException or ObjectDisposedException)
                {
                    Debug.WriteLine(error);
                }
            }
            _cleanup.Clear();

            // 不要从后台并发触发回收。XAML 在销毁绑定时持有引用跟踪锁，也可能等待 GC 结束。
            // 终结器可能需要调度到本视图完成 COM 释放，只能在后台等待。
            var deferral = args.GetDeferral();
            if (!sender.TryEnqueue(DispatcherQueuePriority.Low, () => _ = DrainFinalizersAsync(sender, deferral, pages)))
            {
                deferral.Complete();
            }
        }

        private async Task DrainFinalizersAsync(DispatcherQueue queue, Deferral deferral, List<WeakReference> pages)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try
            {
                var hasPivots = _pendingRelease.Count != 0;
                await CollectAsync().ConfigureAwait(false);
                await CollectAsync().ConfigureAwait(false);
                if (hasPivots)
                {
                    // 托管投影释放后，原生 Pivot 才能在所属线程安全析构。
                    await queue.EnqueueAsync(ReleasePivots, DispatcherQueuePriority.Low)
                        .WaitAsync(timeout.Token).ConfigureAwait(false);
                }

                // 原生控件释放后，仍可能有异步回调持有页面。仅对仍存活的页面补做清理。
                for (var retry = 0; retry < 2 && pages.Any(page => page.IsAlive); retry++)
                {
                    await Task.Delay(50, timeout.Token).ConfigureAwait(false);
                    await CollectAsync().ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                Debug.WriteLine("等待次视图 XAML 终结器超时。");
            }
            catch (Exception error) when (error is COMException or InvalidOperationException)
            {
                Debug.WriteLine(error);
            }
            finally
            {
                deferral.Complete();
            }

            async Task CollectAsync()
            {
                await queue.EnqueueAsync(GC.Collect, DispatcherQueuePriority.Low)
                    .WaitAsync(timeout.Token).ConfigureAwait(false);
                await Task.Run(GC.WaitForPendingFinalizers, timeout.Token)
                    .WaitAsync(timeout.Token).ConfigureAwait(false);
            }
        }

        private void OnShutdownCompleted(DispatcherQueue sender, object args)
        {
            sender.ShutdownCompleted -= OnShutdownCompleted;
            _view = null;
            ReleasePivots();
        }

        private void ReleasePivots()
        {
            // Pivot 析构时会访问当前视图的 DisplayInformation，最后一个引用必须在所属线程释放。
            foreach (var reference in _pendingRelease) reference.Dispose();
            _pendingRelease.Clear();
        }
    }
}
