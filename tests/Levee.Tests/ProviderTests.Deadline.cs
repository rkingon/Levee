using System.Net;
using Levee.Generated;
using Levee.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Levee.Tests;

/// <summary>
/// A job's deadline is the latest time Levee hands an action that changes the vendor to the transport: checked before its
/// billed record is opened, and again before every attempt is handed over, after any backoff and on a resend.
/// </summary>
public sealed partial class ProviderTests
{
    private static readonly DateTimeOffset Due = DateTimeOffset.UnixEpoch.AddHours(1);

    /// <summary>In a job's handler whose deadline is <see cref="Due"/>, as the dispatcher carries it.</summary>
    private static async Task<T> InAJobDue<T>(Func<Task<T>> send, bool discarding = false)
    {
        using (AmbientOperation.Enter(new OperationContext(new Member("ada", "acme"), LeveeComposition.Catalog.Find("probe.charge")!,
            new WorkScope("acme", ReadOnly: false), DateTimeOffset.UnixEpoch) { Deadline = Due, Discarding = discarding }))
        {
            return await send();
        }
    }

    [Fact]
    public async Task A_vendor_changing_send_past_its_jobs_deadline_is_neither_recorded_nor_sent()
    {
        var clock = new FakeTimeProvider(Due.AddSeconds(1));
        var ledger = new Ledger(_transport);
        _transport.Then(HttpStatusCode.OK, """{"id":"o-1","email":"ada@example.com","eta":null}""");
        var vendor = Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger).AddSingleton<TimeProvider>(clock));

        var reserved = await InAJobDue(() => vendor.ReserveAsync(Ordered, "k1", Ct));

        Assert.Equal((LeveeErrors.JobDeadlinePassed, false), (reserved.Error!.Code, reserved.Error.Transient));
        Assert.Empty(ledger.Started);
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task A_read_past_its_jobs_deadline_is_sent()
    {
        var clock = new FakeTimeProvider(Due.AddSeconds(1));
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");
        var vendor = Vendor(more: s => s.AddSingleton<TimeProvider>(clock));

        var quote = await InAJobDue(() => vendor.LookupAsync("p", Ct));

        Assert.True(quote.IsSuccess);
    }

    /// <summary>Its record committed, the deadline passes before the handoff: the record stays, as a send that never reached the wire.</summary>
    [Fact]
    public async Task A_send_whose_deadline_passes_after_its_record_is_kept_as_never_reaching_the_wire()
    {
        var clock = new FakeTimeProvider(Due.AddSeconds(-1));
        var ledger = new Ledger(_transport);
        _transport.Then(HttpStatusCode.OK, """{"id":"o-1","email":"ada@example.com","eta":null}""");
        var vendor = Vendor(more: s => s.AddSingleton<IBilledSendLedger>(new Advancing(ledger, clock)).AddSingleton<TimeProvider>(clock));

        var reserved = await InAJobDue(() => vendor.ReserveAsync(Ordered, "k1", Ct));

        Assert.Equal(LeveeErrors.JobDeadlinePassed, reserved.Error!.Code);
        Assert.Single(ledger.Started);
        Assert.Equal(new BilledSendEnd(BilledOutcome.Failed, null, LeveeErrors.JobDeadlinePassed, MayHaveReached: false, Attempts: 1), Assert.Single(ledger.Ended).End);
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task A_retry_whose_backoff_outlasts_its_jobs_deadline_isnt_handed_over()
    {
        var clock = new FakeTimeProvider(Due.AddSeconds(-1));
        _transport.Then((_, _) =>
        {
            clock.Advance(TimeSpan.FromSeconds(2));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway));
        }).Then(HttpStatusCode.OK, """{"id":"o-1","email":"ada@example.com","eta":null}""");
        var vendor = Vendor(o => o.Retries = 2, more: s => s.AddSingleton<TimeProvider>(clock));

        var ordered = await InAJobDue(() => vendor.OrderAsync(Ordered, "k1", Ct));

        Assert.Equal(LeveeErrors.JobDeadlinePassed, ordered.Error!.Code);
        Assert.Single(_transport.Sent);
    }

    /// <summary>Refused its credential, then past its deadline: the first send's record stays, and the resend is neither recorded nor sent.</summary>
    [Fact]
    public async Task A_resend_after_a_refused_credential_past_its_jobs_deadline_isnt_recorded_or_sent()
    {
        var clock = new FakeTimeProvider(Due.AddSeconds(-1));
        var ledger = new Ledger(_transport);
        _transport.Then(HttpStatusCode.Unauthorized).Then(HttpStatusCode.OK, """{"id":"o-1","email":"ada@example.com","eta":null}""");
        var vendor = Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger).AddSingleton<TimeProvider>(clock));

        var reserved = await InAJobDue(() => vendor.ReserveExchangedAsync(Ordered, "k1", (refused, _) =>
        {
            if (refused is not null)
            {
                clock.Advance(TimeSpan.FromSeconds(2));
            }
            return Task.FromResult(Result<ProviderCredential>.Success(ProviderCredential.Bearer("conn-acme", refused is null ? "stale" : "fresh")));
        }, Ct));

        Assert.Equal(LeveeErrors.JobDeadlinePassed, reserved.Error!.Code);
        Assert.Single(_transport.Sent);
        var (_, end) = Assert.Single(ledger.Ended);
        Assert.Equal((401, LeveeErrors.ProviderCredentialRefused), (end.Status, end.Failure));
    }

    [Fact]
    public async Task A_discard_sends_nothing_billed_and_nothing_that_changes_the_vendor()
    {
        var ledger = new Ledger(_transport);
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");
        var vendor = Vendor(more: s => s.AddSingleton<IBilledSendLedger>(ledger));

        var billed = await Record.ExceptionAsync(() => InAJobDue(() => vendor.PriceAsync("p", Ct), discarding: true));
        var changes = await Record.ExceptionAsync(() => InAJobDue(() => vendor.OrderAsync(Ordered, "k1", Ct), discarding: true));
        var read = await InAJobDue(() => vendor.LookupAsync("p", Ct), discarding: true);

        Assert.Contains("is billed, and is sent from a job's discard (probe.charge)", billed?.Message, StringComparison.Ordinal);
        Assert.Contains("changes the vendor's state (Acts.ByKey), and is sent from a job's discard", changes?.Message, StringComparison.Ordinal);
        Assert.True(read.IsSuccess);
        Assert.Empty(ledger.Started);
    }

    /// <summary>A ledger whose record takes long enough for the deadline to pass before the send is handed over.</summary>
    private sealed class Advancing(Ledger ledger, FakeTimeProvider clock) : IBilledSendLedger
    {
        public bool RecordsOutsideOperations => ledger.RecordsOutsideOperations;

        public async Task<Error?> SendingAsync(BilledSendStart send, ICallContext? call, CancellationToken ct)
        {
            var recorded = await ledger.SendingAsync(send, call, ct);
            clock.Advance(TimeSpan.FromSeconds(2));
            return recorded;
        }

        public Task SentAsync(Guid id, BilledSendEnd end, ICallContext? call) => ledger.SentAsync(id, end, call);
    }
}
