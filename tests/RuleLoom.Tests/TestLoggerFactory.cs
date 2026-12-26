using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace RuleLoom.Tests;

/// <summary>Keeps what is logged, in every category.</summary>
internal sealed class TestLoggerFactory : ILoggerFactory, ILogger
{
    public ConcurrentQueue<(LogLevel Level, string Message)> Entries { get; } = new();
    public ConcurrentQueue<IReadOnlyDictionary<string, object?>> Values { get; } = new();
    public ConcurrentQueue<(LogLevel Level, Exception Exception)> Exceptions { get; } = new();
    public LogLevel MinimumLevel { get; set; } = LogLevel.Debug;

    public ILogger CreateLogger(string categoryName) => this;
    public void AddProvider(ILoggerProvider provider) { }
    public void Dispose() { }

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => logLevel >= MinimumLevel;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel))
            return;

        Entries.Enqueue((logLevel, formatter(state, exception)));
        if (exception is not null)
            Exceptions.Enqueue((logLevel, exception));
        if (state is IEnumerable<KeyValuePair<string, object?>> values)
            Values.Enqueue(values.ToDictionary(v => v.Key, v => v.Value));
    }
}
