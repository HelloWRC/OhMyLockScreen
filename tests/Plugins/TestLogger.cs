using Microsoft.Extensions.Logging;

internal sealed class TestLogger : ILogger
{
    private readonly List<(LogLevel Level, string Message)> _records = [];

    public string Text => string.Join(Environment.NewLine, _records.Select(record => record.Message));

    public bool Contains(LogLevel level, string fragment) =>
        _records.Any(record => record.Level == level && record.Message.Contains(fragment, StringComparison.Ordinal));

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        _records.Add((logLevel, formatter(state, exception)));
    }
}
