using System.Diagnostics;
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

    private static void OnTrackChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (args.NewValue is not true || Window.Current == null || CoreApplication.GetCurrentView().IsMain)
        {
            return;
        }

        _view ??= new ViewState(DispatcherQueue.GetForCurrentThread());
        _view.Track(target);
    }

    private sealed class ViewState
    {
        private static readonly Guid IidUnknown = new("00000000-0000-0000-C000-000000000046");
        private readonly List<IWeakReference> _pivots = [];
        private readonly List<IWeakReference> _repeaters = [];
        private readonly List<IObjectReference> _pendingRelease = [];
        internal HashSet<FeatureAttacher> Features { get; } = [];
        private bool _closing;

        internal ViewState(DispatcherQueue queue) => queue.ShutdownStarting += OnShutdownStarting;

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

            // 仅在线程真正退出时执行。关闭回调须先返回，UI 线程仍需处理跨单元的 COM 释放。
            var deferral = args.GetDeferral();
            if (!sender.TryEnqueue(() => _ = DrainFinalizersAsync(deferral)))
            {
                deferral.Complete();
            }
        }

        private static async Task DrainFinalizersAsync(Deferral deferral)
        {
            try
            {
                await Task.Run(() =>
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                }).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                Debug.WriteLine("等待次视图 XAML 终结器超时。");
            }
            finally
            {
                deferral.Complete();
            }
        }

        private void OnShutdownCompleted(DispatcherQueue sender, object args)
        {
            sender.ShutdownCompleted -= OnShutdownCompleted;
            _view = null;
            // Pivot 析构时会访问当前视图的 DisplayInformation，最后一个引用必须在所属线程释放。
            foreach (var reference in _pendingRelease) reference.Dispose();
            _pendingRelease.Clear();
        }
    }
}
