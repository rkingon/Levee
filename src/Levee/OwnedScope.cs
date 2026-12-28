using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Levee;

/// <summary>
/// A DI scope Levee makes for a call or a run, whose disposal never decides how it ended: what's decided (a result, a
/// refusal, a superseded attempt, a job's cancellation) was decided before it's disposed, and a scoped service that throws
/// as it's disposed is logged, never thrown over it.
/// </summary>
internal readonly partial struct OwnedScope : IAsyncDisposable
{
    private readonly AsyncServiceScope _scope;
    private readonly ILogger _log;
    private readonly string _of;

    private OwnedScope(AsyncServiceScope scope, ILogger log, string of)
    {
        _scope = scope;
        _log = log;
        _of = of;
    }

    /// <summary>A scope for <paramref name="of"/> (an operation's name, a process's), named so in the log.</summary>
    public static OwnedScope Of(IServiceScopeFactory scopes, ILogger log, string of) => new(scopes.CreateAsyncScope(), log, of);

    public IServiceProvider ServiceProvider => _scope.ServiceProvider;

    public async ValueTask DisposeAsync()
    {
        try
        {
            await _scope.DisposeAsync();
        }
        catch (Exception e) when (AmbientOperation.Filtering is not null)
        {
            // A source's filter's: its delivery isn't kept, and what a service says as it fails may be of it.
            Log.CleanupFailedFiltering(_log, _of, e.GetType().Name);
        }
        catch (Exception e)
        {
            Log.CleanupFailed(_log, e, _of);
        }
    }

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Error, Message = "Disposing the services of {Of} failed; how it ended stands")]
        public static partial void CleanupFailed(ILogger logger, Exception exception, string of);

        [LoggerMessage(Level = LogLevel.Error, Message = "Disposing the services of {Of}, in a source's filter, failed throwing {Exception}; how it ended stands")]
        public static partial void CleanupFailedFiltering(ILogger logger, string of, string exception);
    }
}
