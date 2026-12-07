using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Levee;

/// <summary>How a sealed credential Levee tried to open came out.</summary>
public enum CredentialOpened
{
    Opened,

    /// <summary>It didn't open under its own row, or opened without what its use needs: <c>provider.credential_unreadable</c> at a send.</summary>
    Unreadable,

    /// <summary>The key ring couldn't reach its key now: <c>provider.credential_unavailable</c> at a send.</summary>
    Unavailable,
}

/// <summary>
/// A sealed credential Levee opened, or tried to: the row and column it's kept in, how it came out, and what for, a send
/// (<see cref="Provider"/>, <see cref="Action"/>, in <see cref="Operation"/>), a vendor's delivery being accepted
/// (<see cref="Source"/>), before its signature is verified, or an adapter it's handed to (<see cref="Adapter"/>, in
/// <see cref="Operation"/> or <see cref="Step"/>). Never the credential.
/// </summary>
/// <param name="Root">The entity it's kept on.</param>
/// <param name="Schema">The schema its table resolved to.</param>
/// <param name="Table">Its table.</param>
/// <param name="Key">Its row's key.</param>
/// <param name="Column">The column it's kept in.</param>
/// <param name="Outcome">How it came out, judged as what opened it uses it.</param>
/// <param name="At">When it was judged.</param>
public sealed record CredentialOpening(Type Root, string Schema, string Table, Guid Key, string Column, CredentialOpened Outcome, DateTimeOffset At)
{
    /// <summary>The connection, as a billed send's record names it: <c>schema.table/key</c>.</summary>
    public string Connection => $"{Schema}.{Table}/{Key:D}";

    /// <summary>The operation whose send opened it, or whose handler it was handed in; null for a delivery's or a long step's.</summary>
    public OperationDescriptor? Operation { get; init; }

    /// <summary>The operation's scope, or the long step's (null for the platform's); null for a delivery's.</summary>
    public WorkScope? Scope { get; init; }

    /// <summary>Who the operation or the long step runs as, or, for a delivery, the connection's own caller the row makes.</summary>
    public Principal? Caller { get; init; }

    /// <summary>The provider the send is to; null for a delivery's.</summary>
    public string? Provider { get; init; }

    /// <summary>The provider's action the send is; null for a delivery's.</summary>
    public string? Action { get; init; }

    /// <summary>The inbound source whose delivery opened its webhook key; null for a send's.</summary>
    public string? Source { get; init; }

    /// <summary>The adapter it was handed to (<see cref="ICredentialHandover"/>); null for a send's or a delivery's.</summary>
    public Type? Adapter { get; init; }

    /// <summary>The process's long step it was handed in; null outside one.</summary>
    public string? Step { get; init; }
}

/// <summary>
/// Told of every sealed credential Levee opens or tries to (at a send, and as a vendor's delivery is accepted), after it's
/// judged, and never awaited by what opened it: every hook in turn, in one DI scope per opening, within
/// <see cref="LeveeOptions.CredentialOpeningTimeout"/> together. A hook that throws or overruns is logged, and the send
/// stands; an opening told as a process stops may be lost.
/// </summary>
public interface ICredentialOpenings
{
    Task OpenedAsync(CredentialOpening opening, CancellationToken ct);
}

/// <summary>
/// Tells the app's <see cref="ICredentialOpenings"/> of an opening, on the pool with none of the opener's context, never
/// awaited by it.
/// </summary>
internal sealed partial class CredentialOpeningsTold(IServiceScopeFactory scopes, IServiceProviderIsService? registered, LeveeOptions options,
    TimeProvider time, ILogger<CredentialOpeningsTold> log)
{
    private readonly bool _listening = registered?.IsService(typeof(ICredentialOpenings)) == true;

    public TimeProvider Time => time;

    public void Tell(CredentialOpening opening)
    {
        if (!_listening)
        {
            return;
        }
        // Suppressed, so a hook runs as no call's, with no request's logging scope or baggage to carry or keep.
        using (ExecutionContext.SuppressFlow())
        {
            _ = Task.Run(() => ObserveAsync(opening), CancellationToken.None);
        }
    }

    // The deadline is observed from outside the hooks' own task, so one that blocks before it returns a task, or a
    // constructor that never returns, is still logged.
    private async Task ObserveAsync(CredentialOpening opening)
    {
        var bounded = new CancellationTokenSource(options.CredentialOpeningTimeout, time);
        try
        {
            await Task.Run(() => TellAllAsync(opening, bounded.Token), CancellationToken.None).WaitAsync(options.CredentialOpeningTimeout, time);
            bounded.Dispose();
        }
        catch (TimeoutException)
        {
            // Left undisposed: the hooks still running hold its token.
            LogOverran(log, opening.Connection, options.CredentialOpeningTimeout);
        }
    }

    private async Task TellAllAsync(CredentialOpening opening, CancellationToken ct)
    {
        var hook = "the openings' scope";
        try
        {
            await using var services = OwnedScope.Of(scopes, log, "a credential's opening");
            foreach (var each in services.ServiceProvider.GetServices<ICredentialOpenings>())
            {
                hook = each.GetType().Name;
                try
                {
                    await each.OpenedAsync(opening, ct);
                }
                catch (Exception e)
                {
                    LogFailed(log, e, opening.Connection, hook);
                }
            }
        }
        catch (Exception e)
        {
            LogFailed(log, e, opening.Connection, hook);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Telling {Hook} of {Connection}'s credential opening failed; the send stands")]
    private static partial void LogFailed(ILogger logger, Exception exception, string connection, string hook);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The credential openings weren't told of {Connection}'s within {Timeout}: cancelled, and left running")]
    private static partial void LogOverran(ILogger logger, string connection, TimeSpan timeout);
}
