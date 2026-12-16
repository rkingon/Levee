using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Oxbow;

namespace Levee.Webhooks;

/// <summary>Levee's webhooks job: every delivery due, sent.</summary>
[JobKind("levee_webhooks_send")]
internal sealed record SendWebhooks : IJobArgs;

/// <summary>The delivery a dispatch of the app's delivery operation was made for, and its claim: what the port opens, and nothing else.</summary>
internal sealed record WebhookClaim(Guid Delivery, Guid Claim)
{
    private static readonly AsyncLocal<WebhookClaim?> Held = new();

    public static WebhookClaim? Current => Held.Value;

    public static IDisposable Enter(WebhookClaim claim)
    {
        Held.Value = claim;
        return new Left();
    }

    private sealed class Left : IDisposable
    {
        public void Dispose() => Held.Value = null;
    }
}

/// <summary>How a claimed attempt's send ended, as the provider call answered it: kept for the job to record, once, whatever the handler then returned.</summary>
internal sealed record WebhookOutcome(bool Ok, string Outcome, bool Receiver)
{
    /// <summary>Not attempted: its endpoint was turned off, or its claim lapsed, after it was claimed. Given back, its budget untouched.</summary>
    public bool Skipped { get; init; }

    public static WebhookOutcome Unopened { get; } = new(false, "webhooks.unopened", Receiver: false) { Skipped = true };
}

internal sealed class WebhookOutcomes
{
    private readonly ConcurrentDictionary<Guid, WebhookOutcome> _sent = new();

    public void Record(Guid claim, WebhookOutcome outcome) => _sent[claim] = outcome;

    public WebhookOutcome? Take(Guid claim) => _sent.TryRemove(claim, out var outcome) ? outcome : null;

    /// <summary>
    /// What a send's answer says of its endpoint: answered 2xx, or failed by it (an answer other than 2xx, no answer, an address
    /// refused); anything else is the platform's own (a key ring, a credential that didn't open, a cancel), never the endpoint's.
    /// </summary>
    public static WebhookOutcome Of(Result<Unit> sent) => sent.IsSuccess
        ? new(true, "ok", Receiver: false)
        : new(false, sent.Error!.Code, sent.Error.Code is LeveeErrors.ProviderUnexpectedResponse or LeveeErrors.ProviderUnavailable or LeveeErrors.ProviderRateLimited
            or LeveeErrors.ProviderDestinationRefused or LeveeErrors.ProviderCredentialRefused);
}

/// <summary>
/// Oxbow works the queue as the jobs login; each delivery due is claimed as the platform's sender in a unit of Levee's own,
/// sent through the app's delivery operation in the scope it was recorded in, and its attempt recorded in a unit of its own,
/// so an endpoint's refusal is kept whatever the operation answered.
/// </summary>
internal sealed partial class SendWebhooksWorker(Dispatcher dispatcher, WebhookOptions options, WebhookOutcomes outcomes, ILogger<SendWebhooksWorker> log)
    : IWorker<SendWebhooks>
{
    /// <summary>
    /// How long a claim holds its delivery: past a send's every attempt and its waits (Levee.Http's whole call, 30 seconds unless
    /// configured), so a delivery is claimed again only once its sender is surely done with it.
    /// </summary>
    internal static readonly TimeSpan Lease = TimeSpan.FromMinutes(5);

    /// <summary>How long one run claims more: within Oxbow's timeout for a job, so a run never outlives its own.</summary>
    internal static readonly TimeSpan Run = TimeSpan.FromSeconds(45);

    public Task WorkAsync(Job<SendWebhooks> job, CancellationToken cancellationToken) => RunAsync(cancellationToken);

    /// <summary>
    /// Every delivery due, one claimed as it's about to be sent, until none is due or the run's time is up: how many it sent or
    /// tried. A claim is taken one at a time so none waits out its lease behind the sends ahead of it.
    /// </summary>
    internal async Task<int> RunAsync(CancellationToken ct)
    {
        // Without a delivery nothing is subscribed, so nothing is ever due.
        if (options.Delivery is not { } delivery)
        {
            return 0;
        }
        var started = TimeProvider.System.GetTimestamp();
        var done = 0;
        while (!ct.IsCancellationRequested && TimeProvider.System.GetElapsedTime(started) < Run)
        {
            var due = await dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: false), WebhookSender.Principal, "webhooks' claim", (services, t) =>
                Database(services).SqlQuery<Due>(FormattableStringFactory.Create(
                    $"select o_id as \"Id\", o_scope as \"Scope\", o_claim as \"Claim\" from {Schema(services)}.levee_webhook_due(1, {{0}})", Lease)).SingleOrDefaultAsync(t), ct);
            if (due is null)
            {
                break;
            }
            await ProcessAsync(delivery, due, ct);
            done++;
        }
        return done;
    }

    /// <summary>One claimed delivery sent through the app's operation, and its attempt recorded, or its claim given back unattempted.</summary>
    internal async Task ProcessAsync(WebhookDeliverer delivery, Due due, CancellationToken ct)
    {
        (string Code, string Why)? sent;
        WebhookOutcome? recorded;
        try
        {
            sent = await SendAsync(delivery, due, ct);
        }
        finally
        {
            recorded = outcomes.Take(due.Claim);
        }
        if (recorded is { Skipped: true })
        {
            await dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: false), WebhookSender.Principal, "webhooks' release", (services, t) =>
                Database(services).SqlQuery<bool>(FormattableStringFactory.Create(
                    $"select {Schema(services)}.levee_webhook_release({{0}}, {{1}}) as \"Value\"", due.Id, due.Claim)).SingleAsync(t), ct);
            return;
        }
        var outcome = recorded ?? new WebhookOutcome(false, sent?.Code ?? Unsent, Receiver: false);
        if (!outcome.Ok && !outcome.Receiver)
        {
            LogUnsent(log, due.Id, outcome.Outcome, sent?.Why ?? "the delivery operation sent nothing");
        }
        await dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: false), WebhookSender.Principal, "webhooks' attempt", (services, t) =>
            Database(services).SqlQuery<bool>(FormattableStringFactory.Create(
                $"select {Schema(services)}.levee_webhook_attempted({{0}}, {{1}}, {{2}}, {{3}}, {{4}}, {{5}}, {{6}}, {{7}}) as \"Value\"",
                due.Id, due.Claim, outcome.Outcome, outcome.Ok, outcome.Receiver, options.Attempts, options.RetryAfter, options.TurnOffAfter)).SingleAsync(t), ct);
    }

    /// <summary>What an attempt the delivery operation never sent is recorded as.</summary>
    internal const string Unsent = "webhooks.unsent";

    /// <summary>The app's operation for <paramref name="due"/>, run in its scope exactly as its sender, holding its claim; why it failed, or null.</summary>
    private async Task<(string Code, string Why)?> SendAsync(WebhookDeliverer delivery, Due due, CancellationToken ct)
    {
        var owed = new WebhookDue(due.Id, due.Scope);
        IOperation<Unit> operation;
        try
        {
            operation = delivery.Make(owed);
        }
        // The start checked the factory on a probe alone: one that throws for this delivery is an attempt never sent, counted
        // toward its budget, and the run goes on to the next.
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return (Unsent, WebhookChecks.WebhookDeliveryUnmade.Format(delivery.Operation.Name, $"threw {e.GetType().Name} for it: {e.Message}"));
        }
        if (WebhooksCheck.Unmade(delivery, operation, owed) is { } unmade)
        {
            return (Unsent, WebhookChecks.WebhookDeliveryUnmade.Format(delivery.Operation.Name, unmade));
        }
        using var claimed = WebhookClaim.Enter(new WebhookClaim(due.Id, due.Claim));
        var sent = await dispatcher.SendScopedAsync(operation, WebhookSender.Principal, ct, within: due.Scope, whole: true);
        return sent.IsSuccess ? null : (sent.Error!.Code, sent.Error.Message);
    }

    private static Microsoft.EntityFrameworkCore.Infrastructure.DatabaseFacade Database(IServiceProvider services) => services.GetRequiredService<DbContext>().Database;

    private static string Schema(IServiceProvider services) => services.GetRequiredService<DbContext>().LeveeSchemaName();

    internal sealed class Due
    {
        public Guid Id { get; init; }
        public string Scope { get; init; } = "";
        public Guid Claim { get; init; }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The webhook delivery {Delivery} wasn't sent ({Outcome}): {Why}")]
    private static partial void LogUnsent(ILogger logger, Guid delivery, string outcome, string why);
}
