using System;
using System.Diagnostics;
using System.Threading.Tasks;
using OhMyLockScreen.Services;
using OhMyLockScreen.Shared;
using OhMyLockScreen.Shared.Controls.UI;
using OhMyLockScreen.Shared.Helpers.UI;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace OhMyLockScreen.Controls.UI;

public sealed partial class UnhandledExceptionToastContent : UserControl
{
    private readonly Window _window;
    private readonly Exception _exception;

    public UnhandledExceptionToastContent(Window window, Exception exception)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(exception);
        _window = window;
        _exception = exception;
        InitializeComponent();
    }

    private async void OnCreateIssueClick(object sender, RoutedEventArgs args) =>
        await CreateIssueAsync();

    private async void OnCopyDetailsClick(object sender, RoutedEventArgs args) =>
        await CopyDetailsAsync();

    internal async Task CreateIssueAsync()
    {
        try
        {
            var stacktrace = _exception.ToString();
            var uri = IAppHost.TryGetService<DiagnosticService>()?.BuildBugReportUri(stacktrace)
                ?? DiagnosticService.BuildBugReportUri(stacktrace, diagnostics: null);
            await Launcher.LaunchUriAsync(uri);
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"打开 GitHub Issue 模板失败: {exception}");
        }
    }

    internal async Task CopyDetailsAsync()
    {
        try
        {
            var details = IAppHost.TryGetService<DiagnosticService>()?.FormatExceptionDetails(_exception)
                ?? DiagnosticService.FormatExceptionDetails(_exception, diagnostics: null);
            await ClipboardHelper.CopyTextAsync(_window.Dispatcher, details);
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"复制异常详细信息失败: {exception}");
            DispatchToast(() => _window.ShowErrorToast("复制详细信息失败", exception));
            return;
        }

        DispatchToast(() => _window.ShowSuccessToast("已复制详细信息"));
    }

    private void DispatchToast(Action showToast)
    {
        var dispatcher = _window.Dispatcher;
        if (dispatcher.HasThreadAccess)
        {
            if (_window.Content is WindowToastHost)
            {
                showToast();
            }

            return;
        }

        _ = dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
        {
            if (_window.Content is WindowToastHost)
            {
                showToast();
            }
        });
    }
}
