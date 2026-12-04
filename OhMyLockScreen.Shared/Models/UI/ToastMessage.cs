using System.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;

namespace OhMyLockScreen.Shared.Models.UI;

/// <summary>一条窗口内 Toast。通过返回的引用可提前结束显示。</summary>
public sealed class ToastMessage : ObservableObject
{
    private int _closed;
    private object? _owner;
    private string _title = "";
    private string _message = "";
    private InfoBarSeverity _severity = InfoBarSeverity.Informational;
    private object? _content;

    public ToastMessage() : this("")
    {
    }

    public ToastMessage(string message) : this("", message)
    {
    }

    public ToastMessage(string title, string message)
    {
        _title = title;
        _message = message;
    }

    public string Title
    {
        get => _title;
        set => SetProperty(ref _title, value);
    }

    public string Message
    {
        get => _message;
        set => SetProperty(ref _message, value);
    }

    public InfoBarSeverity Severity
    {
        get => _severity;
        set => SetProperty(ref _severity, value);
    }

    public object? Content
    {
        get => _content;
        set => SetProperty(ref _content, value);
    }

    public ButtonBase? ActionContent { get; init; }
    public TimeSpan Duration { get; init; } = TimeSpan.FromSeconds(5);
    public bool AutoClose { get; init; } = true;
    public bool CanUserClose { get; init; } = true;
    public bool IsOpen => Volatile.Read(ref _closed) == 0;

    internal event EventHandler? Closed;

    internal bool TryClaim(object owner) => Interlocked.CompareExchange(ref _owner, owner, null) == null;

    /// <summary>结束消息显示。可重复调用，也可用于不可由用户关闭的消息。</summary>
    public void Close()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
        {
            return;
        }

        OnPropertyChanged(nameof(IsOpen));
        Closed?.Invoke(this, EventArgs.Empty);
    }
}
