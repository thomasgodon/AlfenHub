using Microsoft.Extensions.Logging;

namespace AlfenHub.Tests.TestData;

internal sealed record LogEntry(LogLevel Level, string Message);

/// <summary>Collects log lines, so a test can assert on what was (and was not) logged.</summary>
internal sealed class LogSink
{
    private readonly object _lock = new();
    private readonly List<LogEntry> _entries = [];

    public IReadOnlyList<LogEntry> Entries
    {
        get { lock (_lock) { return _entries.ToArray(); } }
    }

    public IReadOnlyList<LogEntry> At(LogLevel level) => Entries.Where(entry => entry.Level == level).ToArray();

    public void Add(LogEntry entry)
    {
        lock (_lock) { _entries.Add(entry); }
    }
}

/// <summary>A hand-written <see cref="ILogger{T}"/> that writes into a <see cref="LogSink"/>.</summary>
internal sealed class ListLogger<T>(LogSink sink) : ILogger<T>
{
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        var message = formatter(state, exception);
        sink.Add(new LogEntry(logLevel, exception is null ? message : $"{message} {exception}"));
    }
}
