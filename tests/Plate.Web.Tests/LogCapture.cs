using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Plate.Web.Tests;

internal record LogLine(string Category, LogLevel Level, string Text, Exception? Exception);

/// <summary>Keeps every line logged through it, as the console would show it.</summary>
internal sealed class LogCapture : ILoggerProvider
{
    private readonly ConcurrentQueue<LogLine> lines = new();

    public IReadOnlyList<LogLine> Lines => lines.ToArray();

    /// <summary>The lines starting with <paramref name="start"/>, so a test reads only the line it is about.</summary>
    public IReadOnlyList<LogLine> Starting(string start) => Lines.Where(l => l.Text.StartsWith(start, StringComparison.Ordinal)).ToList();

    /// <summary>A factory for code built by hand; an app gets the capture with AddSingleton&lt;ILoggerProvider&gt;.</summary>
    public ILoggerFactory Factory() => LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Information).AddProvider(this));

    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

    public void Dispose()
    {
    }

    private sealed class Logger(LogCapture owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            owner.lines.Enqueue(new LogLine(category, logLevel, formatter(state, exception), exception));
    }
}
