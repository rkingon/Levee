using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Levee.Web;

/// <summary>
/// A sign-out's tokens the provider hasn't acknowledged revoking, asked again by every replica until it does, from the store
/// (<see cref="IWebSessionStore.RevokingAsync"/>): never left to the browser coming back. Over Levee.Identity there are none,
/// its sign-in ended with the sign-out's write. First, this replica's refreshed tokens the store didn't take
/// (<see cref="WebSessions.Unpublished"/>), each kept until it does.
/// </summary>
internal sealed partial class PendingRevocations(IWebSessionStore store, WebSessions sessions, IOptionsMonitor<OpenIdConnectOptions> oidc, ILoggerFactory logs,
    IHostEnvironment environment, TimeProvider time, LeveeSignInOptions options) : BackgroundService
{
    /// <summary>How often the store is asked.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(1);

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        if (store is not IdentitySessionStore && !options.ProviderRevokesRotatedTokens)
        {
            throw new InvalidOperationException(WebChecks.RotationUndeclared.Format(store.GetType().Name));
        }
        return base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every, time);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await timer.WaitForNextTickAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            try
            {
                await RevokeAsync(stoppingToken);
            }
            catch (Exception e) when (e is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                LogFailed(logs.CreateLogger<PendingRevocations>(), e);
            }
        }
    }

    /// <summary>Each record's tokens asked, each bounded alone; the acknowledged ones forgotten, the rest kept for the next pass.</summary>
    internal async Task RevokeAsync(CancellationToken ct)
    {
        var provider = new Provider(oidc.Get(OpenIdConnectDefaults.AuthenticationScheme), logs.CreateLogger(typeof(LeveeSignIn)), environment.IsDevelopment());
        foreach (var (key, successor) in sessions.Unpublished)
        {
            // Each alone, bounded: one the store doesn't answer never keeps the rest, or the store's own queue, waiting.
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(ct);
            bounded.CancelAfter(WebSessions.ClaimFor);
            try
            {
                await LeveeSignIn.PublishAsync(sessions, provider, successor, bounded.Token);
                sessions.Unpublished.TryRemove(KeyValuePair.Create(key, successor));
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                LogUnpublished(logs.CreateLogger<PendingRevocations>(), e);
            }
        }
        foreach (var key in await store.RevokingAsync(ct))
        {
            // Each record alone: one the store can't read or write just now never keeps the others waiting.
            try
            {
                await sessions.AbandonedAsync(key, ct);
                List<string> acknowledged = [];
                foreach (var refresh in (await sessions.UnrevokedAsync(key, ct)).Reverse())
                {
                    using var bounded = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    bounded.CancelAfter(LeveeSignIn.RevokeFor);
                    if (await provider.RevokeAsync(refresh, bounded.Token))
                    {
                        acknowledged.Add(refresh);
                    }
                }
                if (acknowledged.Count > 0)
                {
                    await sessions.RevokedAsync(key, acknowledged, ct);
                }
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                LogFailed(logs.CreateLogger<PendingRevocations>(), e);
            }
        }
    }

    [LoggerMessage(LogLevel.Warning, "A sign-out's tokens couldn't be asked about just now (the web's session store didn't answer); they're asked again shortly.")]
    private static partial void LogFailed(ILogger logger, Exception exception);

    [LoggerMessage(LogLevel.Warning, "A refreshed session's token couldn't be published just now (the web's session store didn't answer); this replica holds it and publishes it, or queues it for revoking, shortly.")]
    private static partial void LogUnpublished(ILogger logger, Exception exception);
}
