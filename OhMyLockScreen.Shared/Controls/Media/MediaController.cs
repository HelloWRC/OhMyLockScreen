using FluentIcons.Common;
using OhMyLockScreen.Shared.Controls.UI;
using OhMyLockScreen.Shared.Abstractions.Services.Media;
using OhMyLockScreen.Shared.Helpers.UI;
using OhMyLockScreen.Shared.Models.Media;
using System.Diagnostics;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Data;
using Windows.UI.Xaml.Media;

namespace OhMyLockScreen.Shared.Controls.MediaControls;

public sealed class MediaController : MediaPartControl
{
    public static readonly DependencyProperty ActionProperty = DependencyProperty.Register(
        nameof(Action), typeof(MediaAction), typeof(MediaController),
        new PropertyMetadata(MediaAction.PlayPause, (sender, _) => ((MediaController)sender).UpdateState()));

    private readonly ViewFluentIcon _icon = new();
    private readonly Button _button = new() { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
    private Brush? _foregroundSource;
    private bool _busy;
    private bool _active;
    private int _operationVersion;
    public IMediaStateService? Service { get; set; }
    public bool IsPlaceholder { get; set; }
    public MediaAction Action
    {
        get => (MediaAction)GetValue(ActionProperty);
        set => SetValue(ActionProperty, value);
    }

    public MediaController()
    {
        _button.Content = _icon;
        _button.Click += OnClick;
        _button.SetBinding(Control.FontSizeProperty, new Binding { Source = this, Path = new PropertyPath(nameof(FontSize)), Mode = BindingMode.OneWay });
        _icon.SetBinding(FontIcon.FontSizeProperty, new Binding { Source = this, Path = new PropertyPath(nameof(FontSize)), Mode = BindingMode.OneWay });
        // 继承的 Foreground 变化不会可靠触发 Source=this 绑定，显式同步到内部 Button。
        RegisterPropertyChangedCallback(ForegroundProperty, (_, _) => SyncForeground());
        ActualThemeChanged += (_, _) => SyncForeground(force: true);
        Content = _button;
        Loaded += (_, _) =>
        {
            if (!_active)
            {
                _active = true;
                LayoutUpdated += OnForegroundLayoutUpdated;
            }

            SyncForeground(force: true);
            UpdateState();
        };
        Unloaded += (_, _) =>
        {
            if (IsLoaded)
            {
                return;
            }

            _active = false;
            _busy = false;
            ++_operationVersion;
            LayoutUpdated -= OnForegroundLayoutUpdated;
            ClearForeground();
        };
        UpdateState();
    }

    private void OnForegroundLayoutUpdated(object? sender, object args) => SyncForeground();

    private void SyncForeground(bool force = false)
    {
        var foreground = Foreground;
        if (!force && ReferenceEquals(_foregroundSource, foreground))
        {
            return;
        }

        _foregroundSource = foreground;
        if (foreground == null)
        {
            _button.ClearValue(Control.ForegroundProperty);
            return;
        }

        _button.Foreground = foreground is XamlCompositionBrushBase brush
            && BrushEditorOperations.Kind(brush) != BrushEditorKind.Unsupported
            ? BrushEditorOperations.Copy(brush)
            : foreground;
    }

    private void ClearForeground()
    {
        _foregroundSource = null;
        _button.ClearValue(Control.ForegroundProperty);
    }

    /// <summary>组合控件显式提供设计样式，独立控件保留系统默认按钮。</summary>
    public void SetButtonStyle(Style style) => _button.Style = style;

    protected override void UpdateState()
    {
        var (icon, label, enabled) = Action switch
        {
            MediaAction.Previous => (Icon.Previous, "上一首", State.CanPrevious),
            MediaAction.Next => (Icon.Next, "下一首", State.CanNext),
            _ => (State.IsPlaying ? Icon.Pause : Icon.Play, State.IsPlaying ? "暂停" : "播放", State.CanPlayPause)
        };
        _icon.Icon = icon;
        _button.IsEnabled = _active && !_busy && !IsPlaceholder && State.HasSession && enabled;
        ToolTipService.SetToolTip(_button, label);
        AutomationProperties.SetName(_button, label);
    }

    private async void OnClick(object sender, RoutedEventArgs args)
    {
        if (!_active || _busy || IsPlaceholder || Service == null)
        {
            return;
        }

        _busy = true;
        var version = ++_operationVersion;
        UpdateState();
        try
        {
            try
            {
                await Service.ExecuteAsync(Action).ConfigureAwait(false);
            }
            finally
            {
                await RunOnViewAsync(() =>
                {
                    if (version != _operationVersion)
                    {
                        return;
                    }

                    _busy = false;
                    if (_active)
                    {
                        UpdateState();
                    }
                }).ConfigureAwait(false);
            }
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"无法完成媒体控制：{exception}");
        }
    }
}
