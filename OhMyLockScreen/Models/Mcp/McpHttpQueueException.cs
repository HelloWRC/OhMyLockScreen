namespace OhMyLockScreen.Models.Mcp;

public sealed class McpHttpQueueException : Exception
{
    public int? Win32Error { get; }

    public McpHttpQueueException(string message, int? win32Error = null, Exception? innerException = null)
        : base(message, innerException)
    {
        Win32Error = win32Error;
    }
}
