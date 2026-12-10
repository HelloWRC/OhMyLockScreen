using System.ComponentModel;
using Microsoft.UI.Xaml.Controls;
using OhMyLockScreen.Models;
using OhMyLockScreen.Services;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace OhMyLockScreen.Helpers.UI;

/// <summary>管理桌面会话下窗口与页面背景的 Mica 材质开关与回退样式。</summary>
internal static class DesktopBackdrop
{
    internal const string DesktopRootFrameStyleKey = "DesktopRootFrameStyle";

    internal static IDisposable Attach(Control target, SettingsService settingsService)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(settingsService);
        return new BackdropSubscription(target, settingsService);
    }

    internal static void Apply(Control target, bool enableMica)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (enableMica)
        {
            BackdropMaterial.SetApplyToRootOrPageBackground(target, true);
        }
        else
        {
            BackdropMaterial.SetApplyToRootOrPageBackground(target, false);
            target.ClearValue(Control.BackgroundProperty);
        }
    }

    internal static void DisableForLockScreen(Control target)
    {
        ArgumentNullException.ThrowIfNull(target);
        BackdropMaterial.SetApplyToRootOrPageBackground(target, false);
        target.Background = new SolidColorBrush(Colors.Transparent);
    }

    internal static void ApplyRootFrameStyle(Frame rootFrame)
    {
        ArgumentNullException.ThrowIfNull(rootFrame);
        if (Application.Current?.Resources is { } resources &&
            resources.TryGetValue(DesktopRootFrameStyleKey, out var value) &&
            value is Style style)
        {
            rootFrame.Style = style;
        }
    }

    private sealed class BackdropSubscription : IDisposable
    {
        private readonly object _sync = new();
        private readonly Control _target;
        private readonly CoreDispatcher _dispatcher;
        private readonly SettingsService _settingsService;
        private Settings _settings;
        private bool _disposed;

        internal BackdropSubscription(Control target, SettingsService settingsService)
        {
            _target = target;
            _dispatcher = target.Dispatcher;
            _settingsService = settingsService;
            _settings = settingsService.Settings;
            _settingsService.PropertyChanged += OnSettingsServicePropertyChanged;
            _settings.PropertyChanged += OnSettingsPropertyChanged;
            Apply(_target, _settings.EnableMicaBackdrop);
        }

        private void OnSettingsServicePropertyChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (!string.IsNullOrEmpty(args.PropertyName) &&
                !string.Equals(args.PropertyName, nameof(SettingsService.Settings), StringComparison.Ordinal))
            {
                return;
            }

            bool enableMica;
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                var next = _settingsService.Settings;
                if (!ReferenceEquals(_settings, next))
                {
                    _settings.PropertyChanged -= OnSettingsPropertyChanged;
                    _settings = next;
                    _settings.PropertyChanged += OnSettingsPropertyChanged;
                }

                enableMica = _settings.EnableMicaBackdrop;
            }

            DispatchApply(enableMica);
        }

        private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (!string.IsNullOrEmpty(args.PropertyName) &&
                !string.Equals(args.PropertyName, nameof(Settings.EnableMicaBackdrop), StringComparison.Ordinal))
            {
                return;
            }

            bool enableMica;
            lock (_sync)
            {
                if (_disposed || !ReferenceEquals(sender, _settings))
                {
                    return;
                }

                enableMica = _settings.EnableMicaBackdrop;
            }

            DispatchApply(enableMica);
        }

        private void DispatchApply(bool enableMica)
        {
            if (_dispatcher.HasThreadAccess)
            {
                ApplyIfActive(enableMica);
                return;
            }

            _ = _dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => ApplyIfActive(enableMica));
        }

        private void ApplyIfActive(bool enableMica)
        {
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }
            }

            Apply(_target, enableMica);
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                _settingsService.PropertyChanged -= OnSettingsServicePropertyChanged;
                _settings.PropertyChanged -= OnSettingsPropertyChanged;
            }
        }
    }
}
