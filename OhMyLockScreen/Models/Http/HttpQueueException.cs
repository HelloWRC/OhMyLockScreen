namespace OhMyLockScreen.Models.Http;

public sealed class HttpQueueException : Exception
{
    public int? Win32Error { get; }

    public HttpQueueException(string message, int? win32Error = null, Exception? innerException = null)
        : base(message, innerException)
    {
        Win32Error = win32Error;
    }
}
