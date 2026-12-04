using Microsoft.Extensions.Logging;

namespace BackupPlatform.Agent.Host;

internal sealed class AgentUpdateDeferralLog(TextWriter output) : ILoggerProvider
{
    private static readonly string Category = typeof(AgentUpdateHostedService).FullName!;

    public ILogger CreateLogger(string categoryName) => categoryName == Category ? new DeferralLogger(output) : Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

    public void Dispose() { }

    private sealed class DeferralLogger(TextWriter output) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel)) output.WriteLine(formatter(state, null));
        }
    }
}
