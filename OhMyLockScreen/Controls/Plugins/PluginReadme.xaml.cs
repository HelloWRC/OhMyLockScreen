using Markdig;
using Markdig.Renderers;
using Microsoft.Web.WebView2.Core;
using OhMyLockScreen.Core.Plugins.Market;
using OhMyLockScreen.Helpers.UI;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using WebView2 = Microsoft.UI.Xaml.Controls.WebView2;

namespace OhMyLockScreen.Controls.Plugins;

public sealed partial class PluginReadme : UserControl
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .DisableHtml()
        .UseAutoLinks()
        .UsePipeTables()
        .UseEmphasisExtras()
        .Build();

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(PluginReadme), new PropertyMetadata("", OnDocumentChanged));

    public static readonly DependencyProperty DocumentUriProperty = DependencyProperty.Register(
        nameof(DocumentUri), typeof(Uri), typeof(PluginReadme), new PropertyMetadata(null, OnDocumentChanged));

    public static readonly DependencyProperty IsLoadingProperty = DependencyProperty.Register(
        nameof(IsLoading), typeof(bool), typeof(PluginReadme), new PropertyMetadata(false, OnDocumentChanged));

    private WebView2? _view;

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public Uri? DocumentUri
    {
        get => (Uri?)GetValue(DocumentUriProperty);
        set => SetValue(DocumentUriProperty, value);
    }

    public bool IsLoading
    {
        get => (bool)GetValue(IsLoadingProperty);
        set => SetValue(IsLoadingProperty, value);
    }

    public PluginReadme()
    {
        InitializeComponent();
        Loaded += (_, _) => Refresh();
        Unloaded += (_, _) =>
        {
            if (!IsLoaded) CloseView();
        };
        ActualThemeChanged += (_, _) => Refresh();
        RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => Refresh());
    }

    private static void OnDocumentChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args) =>
        ((PluginReadme)sender).Refresh();

    private void Refresh()
    {
        if (!IsLoaded) return;

        CloseView();
        PlainText.Visibility = Visibility.Collapsed;
        Skeleton.Visibility = Visibility.Visible;
        if (Visibility != Visibility.Visible || IsLoading || string.IsNullOrEmpty(Text)) return;

        // 单行纯文本沿用 TextBlock，避免为短说明启动浏览器。
        if (Text.IndexOfAny(['\n', '\r', '#', '[', '*', '_', '`', '~', '>', ':', '|']) < 0)
        {
            ShowPlainText();
            return;
        }

        try
        {
            var source = DocumentUri is { IsAbsoluteUri: true } uri && PluginMarketClient.IsWebAddress(uri.AbsoluteUri)
                ? uri : null;
            _view = (WebView2)FindName(nameof(Browser));
            _ = DisplayAsync(_view, Dispatcher, Text, source, GetStyles());
        }
        catch (Exception)
        {
            ShowPlainText();
        }
    }

    private void ShowPlainText()
    {
        CloseView();
        Skeleton.Visibility = Visibility.Collapsed;
        PlainText.Visibility = Visibility.Visible;
    }

    private async Task DisplayAsync(WebView2 view, CoreDispatcher dispatcher, string text, Uri? source, string styles)
    {
        try
        {
            await WebView2Initialization.EnsureAsync(view, transparent: true);
            var html = await Task.Run(() => Render(text, source, styles)).ConfigureAwait(false);
            await OnViewAsync(view, dispatcher, () =>
            {
                try
                {
                    ConfigureReader(view.CoreWebView2);
                    view.NavigationCompleted += OnNavigationCompleted;
                    view.NavigateToString(html);
                }
                catch (Exception)
                {
                    ShowPlainText();
                }
            });
        }
        catch (Exception)
        {
            await OnViewAsync(view, dispatcher, ShowPlainText);
        }
    }

    private void OnNavigationCompleted(WebView2 view, CoreWebView2NavigationCompletedEventArgs args)
    {
        if (!ReferenceEquals(_view, view)) return;
        view.NavigationCompleted -= OnNavigationCompleted;
        if (!args.IsSuccess)
        {
            ShowPlainText();
            return;
        }
        view.Visibility = Visibility.Visible;
        Skeleton.Visibility = Visibility.Collapsed;
    }

    private async Task OnViewAsync(WebView2 view, CoreDispatcher dispatcher, Action action)
    {
        try
        {
            await dispatcher.TryRunAsync(CoreDispatcherPriority.Normal, () =>
            {
                if (IsLoaded && ReferenceEquals(_view, view)) action();
            });
        }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine($"无法更新插件说明视图。{exception.Message}");
        }
    }

    private void CloseView()
    {
        if (_view is not { } view) return;
        _view = null;
        view.Visibility = Visibility.Collapsed;
        view.NavigationCompleted -= OnNavigationCompleted;
        try
        {
            view.Close();
        }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine($"关闭插件说明时浏览器已不可用。{exception.Message}");
        }
        finally
        {
            UnloadObject(view);
        }
    }

    private static void ConfigureReader(CoreWebView2 core)
    {
        core.Settings.IsScriptEnabled = false;
        core.Settings.IsWebMessageEnabled = false;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.NewWindowRequested += (_, args) => args.Handled = true;
        core.LaunchingExternalUriScheme += (_, args) => args.Cancel = true;
        core.DownloadStarting += (_, args) => args.Cancel = true;
        core.PermissionRequested += (_, args) => args.State = CoreWebView2PermissionState.Deny;
        core.BasicAuthenticationRequested += (_, args) => args.Cancel = true;
        core.ClientCertificateRequested += (_, args) =>
        {
            args.Cancel = true;
            args.Handled = true;
        };

        // 每个视图只允许宿主首次 NavigateToString，后续链接一律留在外部浏览器。
        var initialDocument = true;
        core.NavigationStarting += async (_, args) =>
        {
            if (initialDocument && !args.IsUserInitiated)
            {
                initialDocument = false;
                return;
            }

            args.Cancel = true;
            if (!args.IsUserInitiated || !PluginMarketClient.IsWebAddress(args.Uri)) return;
            try
            {
                await Launcher.LaunchUriAsync(new Uri(args.Uri), new LauncherOptions { TreatAsUntrusted = true });
            }
            catch (Exception)
            {
                // 用户取消或系统无法启动浏览器时，保留当前说明。
            }
        };
    }

    private string GetStyles()
    {
        static string Color(object brush, string fallback) => brush is SolidColorBrush { Color: var c }
            ? $"#{c.R:X2}{c.G:X2}{c.B:X2}{c.A:X2}" : fallback;

        static string ThemeColor(string key, string fallback) =>
            Application.Current.Resources.TryGetValue(key, out var brush) ? Color(brush, fallback) : fallback;

        var scheme = ActualTheme == ElementTheme.Dark ? "dark" : "light";
        return $$"""
            :root {
                color: {{Color(Foreground, "CanvasText")}};
                --accent: {{ThemeColor("AccentTextFillColorPrimaryBrush", "LinkText")}};
                --secondary: {{ThemeColor("TextFillColorSecondaryBrush", "GrayText")}};
                --divider: {{ThemeColor("DividerStrokeColorDefaultBrush", "GrayText")}};
                --fill: {{ThemeColor("ControlFillColorTertiaryBrush", "ButtonFace")}};
            }
            body { color-scheme: {{scheme}}; }
            {{Resources["ReadmeCss"]}}
            """;
    }

    private static string Render(string text, Uri? source, string styles)
    {
        using var writer = new StringWriter();
        var renderer = new HtmlRenderer(writer)
        {
            LinkRewriter = url => Uri.TryCreate(source, url, out var target) && PluginMarketClient.IsWebAddress(target.AbsoluteUri)
                ? target.AbsoluteUri : ""
        };
        Pipeline.Setup(renderer);
        renderer.Render(Markdown.Parse(text, Pipeline));

        var images = source == null ? "'none'" : "https: http:";
        return $$"""
            <!doctype html>
            <html><head>
            <meta charset="utf-8">
            <meta name="referrer" content="no-referrer">
            <meta http-equiv="x-dns-prefetch-control" content="off">
            <meta http-equiv="Content-Security-Policy"
                  content="default-src 'none'; img-src {{images}}; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'">
            <style>{{styles}}</style>
            </head><body>{{writer}}</body></html>
            """;
    }
}
