using Microsoft.Extensions.Logging;

namespace Levee.Testing;

/// <summary>
/// A Host's logs in the output of the test whose call wrote them. A pipeline test sees a failure as a client does,
/// <c>internal</c> and a trace to quote, so the exception behind it is in the Host's logs alone: the scaffold's fixture adds
/// this to the Host it composes, and a failing test's output holds them.
/// </summary>
public sealed class TestOutputLogs : ILoggerProvider
{
    private readonly Action<string> _write;

    /// <summary>
    /// Each line the Host logs, to <paramref name="write"/>: the running test's output, as its framework names it (xunit's
    /// <c>line => TestContext.Current.TestOutputHelper?.WriteLine(line)</c>), and nowhere outside a test. Work the test
    /// didn't start (a job the Host's worker runs) has no test to write to.
    /// </summary>
    public TestOutputLogs(Action<string> write)
    {
        ArgumentNullException.ThrowIfNull(write);
        _write = write;
    }

    public ILogger CreateLogger(string categoryName) => new Logger(categoryName, _write);

    public void Dispose()
    {
    }

    private sealed class Logger(string category, Action<string> write) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }
            var line = $"{Short(logLevel)}: {category}: {formatter(state, exception)}";
            try
            {
                write(exception is null ? line : $"{line}\n{exception}");
            }
            // A framework refuses a line once its test has ended (xunit throws this), and work a test started may log after
            // it: a log line never fails the Host's work.
            catch (InvalidOperationException)
            {
            }
        }

        private static string Short(LogLevel level) => level switch
        {
            LogLevel.Trace => "trce",
            LogLevel.Debug => "dbug",
            LogLevel.Information => "info",
            LogLevel.Warning => "warn",
            LogLevel.Error => "fail",
            _ => "crit",
        };
    }
}
