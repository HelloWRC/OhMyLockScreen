using System;
using System.Diagnostics;
using System.Threading.Tasks;
using OhMyLockScreen.Services;
using OhMyLockScreen.Core;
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
    private readonly string? _nativeStack;

    public UnhandledExceptionToastContent(Window window, Exception exception, string? nativeStack = null)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(exception);
        _window = window;
        _exception = exception;
        _nativeStack = nativeStack;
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
            var diagnostics = IAppHost.TryGetService<DiagnosticService>()?.GetDiagnosticInfo();
            var uri = DiagnosticService.BuildBugReportUri(_exception.ToString(), diagnostics, _nativeStack);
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
            var diagnostics = IAppHost.TryGetService<DiagnosticService>()?.GetDiagnosticInfo();
            var details = DiagnosticService.FormatExceptionDetails(_exception, diagnostics, _nativeStack);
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
