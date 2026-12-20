using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Oscar.Sla.Api.Tests;

internal sealed class JournalCapture : ILoggerProvider
{
    public ConcurrentQueue<Entry> Entries { get; } = new();

    public ILogger CreateLogger(string categoryName) => new CaptureLogger(Entries);

    public void Dispose() { }

    internal sealed record Entry(DateTimeOffset Timestamp, LogLevel Level, string Text, Exception? Exception,
        IReadOnlyDictionary<string, object?> Fields)
    {
        public string? Get(string name) => Fields.GetValueOrDefault(name)?.ToString();
    }

    private sealed class CaptureLogger(ConcurrentQueue<Entry> entries) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            var fields = state is IEnumerable<KeyValuePair<string, object?>> properties
                ? properties.ToDictionary() : new Dictionary<string, object?>();
            entries.Enqueue(new Entry(DateTimeOffset.UtcNow, logLevel, formatter(state, exception), exception, fields));
        }
    }
}
