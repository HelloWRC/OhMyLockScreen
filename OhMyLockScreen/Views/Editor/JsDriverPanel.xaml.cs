using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using FluentIcons.Common;
using Microsoft.Web.WebView2.Core;
using OhMyLockScreen.Core;
using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Helpers.UI;
using OhMyLockScreen.Services.Scripting.Drivers;
using OhMyLockScreen.Shared.Abstractions.Controls;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Attributes;
using OhMyLockScreen.Shared.Models;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Shared.Models.Scripting;
using OhMyLockScreen.Shared.Services.Scene;
using OhMyLockScreen.ViewModels;
using Windows.ApplicationModel;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using WebView2 = Microsoft.UI.Xaml.Controls.WebView2;

namespace OhMyLockScreen.Views.Editor;

[EditorPanelInfo(PanelId, "JS 驱动器", Icon.FStop, EditorDockGroup.BottomLeft)]
public sealed partial class JsDriverPanel : EditorPanelPageBase
{
    internal const string PanelId = "omls.jsDrivers";
    private const string Host = "js-driver-editor.invalid";
    private const string Address = "https://" + Host + "/index.html";

    private readonly JsDriverCatalog _catalog = IAppHost.GetRequiredService<JsDriverCatalog>();
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(220) };
    private readonly CancellationTokenSource _lifetime = new();
    private ManagedObject? _owner;
    private ManagedProperty? _property;
    private WebView2? _view;
    private CoreWebView2? _core;
    private int _revision;
    private bool _ready;
    private bool _updating;
    private bool _disposed;
    private string? _pending;
    private string? _script;
    private JsDriverError? _navigation;
    private INode? _selection;
    private INotifyPropertyChanged? _nameSource;
    private string _label = "";

    public JsDriverPanel()
    {
        InitializeComponent();
        _debounce.Tick += OnTimer;
    }

    internal void Attach(SceneEditorViewModel editor)
    {
        editor.SettingsGraphChanged += OnSettingsGraphChanged;
        Context.PropertyChanged += OnContextChanged;
    }

    private void OnSettingsGraphChanged(IReadOnlySet<object> objects)
    {
        // 跨容器移动会先移除再插入整个节点。节点本身的变更由选择事件处理。
        if (_owner != null && !objects.Contains(_owner) && (_selection == null || objects.Contains(_selection)))
        {
            _pending = null;
            ResetTarget();
        }
    }

    internal void Edit(ManagedObject owner, ManagedProperty property, string label, JsDriverError? error = null)
    {
        if (_disposed)
        {
            return;
        }

        if (!ReferenceEquals(_owner, owner) || _property != property)
        {
            ResetTarget();
            _owner = owner;
            _property = property;
            _selection = Context.SelectedNode;
            _nameSource = _selection switch
            {
                ComponentSettings component => component.BaseValues,
                LayerSettings layer => layer.BaseValues,
                _ => _selection
            };
            if (_nameSource != null)
            {
                _nameSource.PropertyChanged += OnNameChanged;
            }
            owner.PropertyChanged += OnModelChanged;
            owner.JsDriverErrorChanged += OnErrorChanged;
            _script = owner.GetJsDriver(property)?.Script ?? JsDriverDefinition.DefaultScript;
            var type = _catalog.TypeName(property);
            TypeText.Text = $"返回 {type}";
            ToolTipService.SetToolTip(TypeText, TypeText.Text);
            Placeholder.Visibility = Visibility.Collapsed;
            EnabledSwitch.Visibility = StatusBar.Visibility = Visibility.Visible;
            RefreshStatus();
        }

        _navigation = error;
        _label = label;
        UpdateHeader();
        if (IsLoaded)
        {
            ShowEditor();
        }
    }

    private void OnNameChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(SceneSettings.Name) or null or "")
        {
            UpdateHeader();
        }
    }

    private void UpdateHeader()
    {
        var name = ManagedPropertiesViewModel.GetObjectName(_selection, IAppHost.GetRequiredService<ComponentRegistryService>());
        Header = $"JS 驱动器/{name}/{_label}";
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        if (_owner != null)
        {
            ShowEditor();
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        if (_disposed || IsLoaded)
        {
            return;
        }

        Commit();
    }

    private void OnContextChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (_owner != null && args.PropertyName == nameof(Context.SelectedNode) && !ReferenceEquals(_selection, Context.SelectedNode))
        {
            ResetTarget();
        }
        else if (!Context.IsActive)
        {
            Commit();
        }
    }

    private void ResetTarget()
    {
        Commit();
        _revision++;
        if (_owner != null)
        {
            _owner.PropertyChanged -= OnModelChanged;
            _owner.JsDriverErrorChanged -= OnErrorChanged;
        }
        _owner = null;
        _property = null;
        if (_nameSource != null)
        {
            _nameSource.PropertyChanged -= OnNameChanged;
            _nameSource = null;
        }
        _selection = null;
        _script = null;
        _navigation = null;
        Header = "JS 驱动器";
        if (_view != null)
        {
            _view.Visibility = Visibility.Collapsed;
        }

        Placeholder.Text = "点击属性旁的驱动器按钮开始编辑";
        Placeholder.Visibility = Visibility.Visible;
        EnabledSwitch.Visibility = StatusBar.Visibility = Visibility.Collapsed;
        SetLoading(false);
    }

    private void ShowEditor()
    {
        if (_ready)
        {
            OpenDocument();
            return;
        }

        if (_view != null)
        {
            return;
        }

        Placeholder.Visibility = Visibility.Collapsed;
        SetLoading(true);
        _view = (WebView2)FindName(nameof(Browser));
        // 隐藏的 WebView2 会推迟浏览器布局，必须在加载 Monaco 前进入可见状态。
        _view.Opacity = 0;
        _view.Visibility = Visibility.Visible;
        _ = InitializeBrowserAsync(_view, _lifetime.Token);
    }

    private async Task InitializeBrowserAsync(WebView2 view, CancellationToken cancellationToken)
    {
        var dispatcher = view.Dispatcher;
        var initialized = false;
        try
        {
            await WebView2Initialization.EnsureAsync(view, transparent: true, cancellationToken).ConfigureAwait(false);
            initialized = true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception error)
        {
            Debug.WriteLine($"无法启动驱动器编辑器。{error.Message}");
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        try
        {
            await dispatcher.TryRunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
            {
                if (_disposed || !ReferenceEquals(view, _view))
                {
                    return;
                }

                if (!initialized)
                {
                    ShowFailure();
                    return;
                }
                try
                {
                    var core = _core = view.CoreWebView2;
                    var root = Path.Combine(Package.Current.InstalledLocation.Path, "Assets", "JsDriverEditor");
                    core.SetVirtualHostNameToFolderMapping(Host, root, CoreWebView2HostResourceAccessKind.Deny);
                    core.Settings.AreHostObjectsAllowed = false;
                    core.Settings.IsWebMessageEnabled = true;
                    core.Settings.AreDefaultScriptDialogsEnabled = false;
                    core.NavigationStarting += (_, e) => e.Cancel = e.Uri != Address;
                    core.NewWindowRequested += (_, e) => e.Handled = true;
                    core.NavigationCompleted += (_, e) =>
                    {
                        if (!e.IsSuccess && ReferenceEquals(view, _view))
                        {
                            ShowFailure();
                        }
                    };
                    core.WebMessageReceived += OnMessage;
                    core.Navigate(Address);
                }
                catch (Exception error)
                {
                    Debug.WriteLine($"无法加载驱动器编辑器。{error.Message}");
                    ShowFailure();
                }
            });
        }
        catch (Exception error)
        {
            Debug.WriteLine($"驱动器编辑器的视图已不可用。{error.Message}");
        }
    }

    private void OnMessage(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (_disposed || _core == null || args.Source != Address)
        {
            return;
        }

        using var document = JsonDocument.Parse(args.WebMessageAsJson);
        var message = document.RootElement;
        if (!message.TryGetProperty("kind", out var kind))
        {
            return;
        }

        switch (kind.GetString())
        {
            case "ready":
                _ready = true;
                SetLoading(false);
                if (IsLoaded)
                {
                    OpenDocument();
                }

                break;
            case "failed":
                ShowFailure();
                break;
            case "change":
            case "commit":
                if (_owner == null || message.GetProperty("revision").GetInt32() != _revision)
                {
                    return;
                }

                _pending = message.GetProperty("script").GetString();
                _debounce.Stop();
                if (kind.GetString() == "commit")
                {
                    Commit();
                }
                else
                {
                    _debounce.Start();
                }

                break;
        }
    }

    private string Theme => ActualTheme == ElementTheme.Dark ? "vs-dark" : "vs";

    private void OnThemeChanged(FrameworkElement sender, object args)
    {
        if (_ready)
        {
            _core?.PostWebMessageAsJson(JsonSerializer.Serialize(new
            {
                theme = Theme
            }));
        }
    }

    private void OpenDocument()
    {
        if (_property == null || _view == null || _core == null)
        {
            return;
        }

        _view.Opacity = 1;
        _view.Visibility = Visibility.Visible;
        var target = _owner?.GetJsDriverDiagnostic(_property) == _navigation ? _navigation : null;
        _core.PostWebMessageAsJson(JsonSerializer.Serialize(new
        {
            kind = "open",
            revision = _revision,
            theme = Theme,
            script = _script,
            line = target?.Line,
            column = target?.Column,
            declarations = _catalog.GetDeclarations(_property)
        }));
        _navigation = null;
    }

    private void OnTimer(object? sender, object args) => Commit();

    private void Commit()
    {
        _debounce.Stop();
        if (_pending is not { } script || _owner == null || _property == null)
        {
            return;
        }

        _pending = null;
        if (script == _script)
        {
            return;
        }

        _script = script;
        var current = _owner.GetJsDriver(_property) ?? new JsDriverDefinition { Enabled = false };
        _owner.SetJsDriver(_property, current with
        {
            Script = script
        });
    }

    private void OnToggled(object sender, RoutedEventArgs args)
    {
        if (_updating || _owner == null || _property == null)
        {
            return;
        }

        var enabled = EnabledSwitch.IsOn;
        Commit();
        var current = _owner.GetJsDriver(_property) ?? new JsDriverDefinition();
        _owner.SetJsDriver(_property, current with
        {
            Enabled = enabled
        });
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(ManagedObject.JsDrivers) || _property == null || _owner == null)
        {
            return;
        }

        RefreshStatus();
        var script = _owner.GetJsDriver(_property)?.Script ?? JsDriverDefinition.DefaultScript;
        if (_script == script)
        {
            return;
        }

        _pending = null;
        _script = script;
        _navigation = null;
        _revision++;
        if (_ready && IsLoaded)
        {
            OpenDocument();
        }
    }

    private void OnErrorChanged(ManagedProperty property)
    {
        if (property == _property)
        {
            RefreshStatus();
        }
    }

    private void RefreshStatus()
    {
        if (_owner == null || _property == null)
        {
            return;
        }

        _updating = true;
        EnabledSwitch.IsOn = _owner.GetJsDriver(_property)?.Enabled == true;
        _updating = false;
        ErrorText.Text = _owner.GetJsDriverError(_property) ?? "";
        ToolTipService.SetToolTip(ErrorText, ErrorText.Text.Length == 0 ? null : ErrorText.Text);
    }

    private void SetLoading(bool loading)
    {
        Progress.IsActive = loading;
        Progress.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowFailure()
    {
        if (_disposed)
        {
            return;
        }

        SetLoading(false);
        CloseBrowser();
        Placeholder.Text = "无法加载脚本编辑器。请检查 WebView2 运行时，再点属性旁的编辑按钮重试。";
        Placeholder.Visibility = Visibility.Visible;
    }

    private void CloseBrowser()
    {
        if (_core != null)
        {
            _core.WebMessageReceived -= OnMessage;
        }

        _core = null;
        _ready = false;
        if (_view is not { } view)
        {
            return;
        }

        _view = null;
        try
        {
            view.Close();
        }
        catch (Exception error)
        {
            Debug.WriteLine($"关闭驱动器编辑器时浏览器已不可用。{error.Message}");
        }
        finally
        {
            UnloadObject(view);
        }
    }

    internal void Detach(SceneEditorViewModel editor)
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        editor.SettingsGraphChanged -= OnSettingsGraphChanged;
        Context.PropertyChanged -= OnContextChanged;
        _lifetime.Cancel();
        _lifetime.Dispose();
        ResetTarget();
        _debounce.Tick -= OnTimer;
        CloseBrowser();
    }
}
