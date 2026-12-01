using Microsoft.Extensions.Logging;

namespace Bbt.OpenTui.Runtime;

internal sealed class ConsoleLoggerProvider(ConsoleHistory history, LogLevel minimumLevel) : ILoggerProvider
{
    private const int CategoryLimit = 256;
    private ConsoleHistory? sink = history;

    public ILogger CreateLogger(string categoryName)
    {
        ArgumentNullException.ThrowIfNull(categoryName);
        if (categoryName.Length > CategoryLimit)
        {
            int length = CategoryLimit;
            if (char.IsSurrogatePair(categoryName[length - 1], categoryName[length])) length--;
            categoryName = categoryName[..length];
        }
        return new Logger(this, categoryName);
    }

    public void Dispose() => Interlocked.Exchange(ref sink, null);

    private ConsoleHistory? EnabledSink(LogLevel level) => level >= minimumLevel && level < LogLevel.None &&
        Volatile.Read(ref sink) is { Active: true } active ? active : null;

    private sealed class Logger(ConsoleLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => provider.EnabledSink(logLevel) is not null;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (provider.EnabledSink(logLevel) is not { } history) return;
            ArgumentNullException.ThrowIfNull(formatter);
            string text = formatter(state, exception);
            string? detail = exception?.ToString();
            // Formatters may be arbitrary code, including disposing this provider or logging again.
            if (ReferenceEquals(provider.EnabledSink(logLevel), history)) history.Log(logLevel, category, text, detail);
        }
    }
}
