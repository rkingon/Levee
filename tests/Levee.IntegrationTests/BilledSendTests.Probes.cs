using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Levee.Generated;
using Levee.Http;
using Levee.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Sample.Adapters;
using Sample.Application;
using Sample.Domain;

namespace Levee.IntegrationTests;

/// <summary>An admission that reads the billed sends of the operation it's admitting: in its transaction and scope.</summary>
internal sealed class CountsBilledSends(IBilledSends sends) : IAdmission
{
    public static System.Collections.Concurrent.ConcurrentDictionary<string, int> Seen { get; } = new();

    public async Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct)
    {
        if (operation is ListBilledSends listed)
        {
            Seen[listed.Tenant] = (await sends.ListAsync(DateTimeOffset.UnixEpoch, DateTimeOffset.MaxValue, ct)).Count;
        }
        return null;
    }
}

/// <summary>A log sink that throws as Levee.Http warns.</summary>
internal sealed class ThrowingLogs : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new Logger(categoryName);

    public void Dispose()
    {
    }

    private sealed class Logger(string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (category == "Levee.Http" && logLevel >= LogLevel.Warning)
            {
                throw new InvalidOperationException("The log sink broke.");
            }
        }
    }
}

/// <summary>Every query the app's context sends, as it sends it.</summary>
internal sealed class Commands : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
{
    public ConcurrentQueue<(string Text, IReadOnlyList<(string Name, object? Value)> Parameters)> Read { get; } = new();

    public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader>> ReaderExecutingAsync(System.Data.Common.DbCommand command,
        Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData, Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        Read.Enqueue((command.CommandText, [.. command.Parameters.Cast<System.Data.Common.DbParameter>().Select(p => (p.ParameterName, (object?)p.Value))]));
        return ValueTask.FromResult(result);
    }
}

/// <summary>Suppresses every command that names Levee's billed-send writers, as a command interceptor of an app's could.</summary>
internal sealed class SuppressesBilledSends : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
{
    public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> NonQueryExecutingAsync(System.Data.Common.DbCommand command,
        Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData, Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(command.CommandText.Contains("levee_billed_send", StringComparison.Ordinal)
            ? Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>.SuppressWithResult(1) : result);
}

/// <summary>A vendor that bills each reading it answers, and answers an echo for free.</summary>
[Provider("meter")]
internal sealed class MeterApi(ProviderClient<MeterApi> meter)
{
    [ProviderAction("reading", Acts.Reads, Billed = true, SendIdHeader = "X-Request-Id")]
    public Task<Result<MeterReading>> ReadAsync(string point, CancellationToken ct, string? connection = null, string? keyHeader = null) =>
        meter.SendAsync<MeterReading>((connection, keyHeader) switch
        {
            (null, _) => ProviderRequest.Get($"readings/{Uri.EscapeDataString(point)}"),
            ({ }, null) => ProviderRequest.Get($"readings/{Uri.EscapeDataString(point)}").WithCredential(ProviderCredential.Header(connection, "X-Meter-Key", $"key-of-{connection}")),
            ({ }, { }) => ProviderRequest.Get($"readings/{Uri.EscapeDataString(point)}")
                .WithCredential(ProviderCredential.Headers(connection, ("X-Meter-Account", $"account-of-{connection}"), (keyHeader, $"key-of-{connection}"))),
        }, ct);

    [ProviderAction("reading.exchanged", Acts.Reads, Billed = true)]
    public Task<Result<MeterReading>> ReadExchangedAsync(string point, ProviderCredentialExchange key, CancellationToken ct) =>
        meter.SendAsync(ProviderRequest.Get($"readings/{Uri.EscapeDataString(point)}").WithCredential(key), reply => reply.Status switch
        {
            HttpStatusCode.OK => reply.Read<MeterReading>(),
            HttpStatusCode.Unauthorized => reply.CredentialRefused(),
            _ => reply.Unexpected(),
        }, ct);

    /// <summary>A point pinned at the meter under the send's key: unbilled, and it changes the meter's state.</summary>
    [ProviderAction("pin", Acts.ByKey)]
    public Task<Result<MeterReading>> PinAsync(string point, [SendId] string sendId, CancellationToken ct) =>
        meter.SendAsync<MeterReading>(ProviderRequest.Post($"pins/{Uri.EscapeDataString(point)}", new MeterPin(point)).WithIdempotencyKey(sendId), ct);

    [ProviderAction("echo", Acts.Reads)]
    public Task<Result<MeterReading>> EchoAsync(string point, CancellationToken ct) =>
        meter.SendAsync<MeterReading>(ProviderRequest.Get($"echo/{Uri.EscapeDataString(point)}"), ct);
}

internal sealed record MeterReading(string Point, decimal Value);

internal sealed record MeterPin(string Point);

/// <summary>The meter's wire, faked: each answer in turn, and the send id each request carried.</summary>
internal sealed class MeterWire : HttpMessageHandler
{
    private readonly ConcurrentQueue<Func<CancellationToken, Task<HttpResponseMessage>>> _answers = new();

    public ConcurrentQueue<(string Path, string? SendId)> Sent { get; } = new();

    /// <summary>A meter account and key each request carried, where its credential is in several headers.</summary>
    public ConcurrentQueue<(string? Account, string? Key)> Accounts { get; } = new();

    /// <summary>Each request's Authorization, where its credential is a bearer token or HTTP Basic.</summary>
    public ConcurrentQueue<string?> Authorizations { get; } = new();

    /// <summary>Each request's idempotency key, where it's keyed.</summary>
    public ConcurrentQueue<string?> Keys { get; } = new();

    public MeterWire Answers(string point, decimal value) => Then(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
    {
        Content = new StringContent($$"""{"point":"{{point}}","value":{{value}}}""", Encoding.UTF8, "application/json"),
    }));

    public MeterWire Then(Func<CancellationToken, Task<HttpResponseMessage>> answer)
    {
        _answers.Enqueue(answer);
        return this;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Sent.Enqueue((request.RequestUri!.AbsolutePath, request.Headers.TryGetValues("X-Request-Id", out var ids) ? ids.Single() : null));
        Accounts.Enqueue((request.Headers.TryGetValues("X-Meter-Account", out var accounts) ? accounts.Single() : null,
            request.Headers.TryGetValues("X-Meter-Key", out var keys) ? keys.Single() : null));
        Authorizations.Enqueue(request.Headers.TryGetValues("Authorization", out var authorizations) ? authorizations.Single() : null);
        Keys.Enqueue(request.Headers.TryGetValues("Idempotency-Key", out var keyed) ? keyed.Single() : null);
        return _answers.TryDequeue(out var answer) ? answer(cancellationToken) : throw new InvalidOperationException("No answer.");
    }
}

[Operation("probe.meter_read", "member")]
/// <param name="KeyHeader">With a connection, its key's header beside its account's, one credential of the two.</param>
public sealed record ReadMeter(string Tenant, string Point, string? Connection = null, string? KeyHeader = null) : IOperation<decimal>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>Reads the meter, writes a note, then refuses: the note goes, the billed reading's record stays.</summary>
[Operation("probe.meter_then_refuse", "member", Effects = Effects.Write, Idempotency = Idempotency.None, Errors = ["probe.refused"])]
public sealed record ReadMeterThenRefuse(string Tenant, string Point, Guid Note) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.meter_read_exchanged", "member")]
public sealed record ReadMeterExchanged(string Tenant, string Point) : IOperation<decimal>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>Pins a point at the meter, unbilled, under the key the caller made: a process's step that changes a vendor.</summary>
[Operation("probe.meter_pin", "member", Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record PinMeter(string Tenant, string Point, [SendId] string SendId) : IOperation<decimal>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class PinMeterHandler(MeterApi meter) : IOperationHandler<PinMeter, decimal>
{
    public async Task<Result<decimal>> HandleAsync(PinMeter operation, OperationContext context, CancellationToken ct) =>
        (await meter.PinAsync(operation.Point, operation.SendId, ct)).Map(r => r.Value);
}

[Operation("probe.meter_echo", "member")]
public sealed record EchoMeter(string Tenant, string Point) : IOperation<decimal>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.billed_sends", "member")]
public sealed record ListBilledSends(string Tenant) : IOperation<IReadOnlyList<BilledSendView>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>A tenant's billed reading, kept: what it paid for, answered again until a write in the tenant commits.</summary>
[Operation("probe.meter_read_cached", "member")]
[Cached(Seconds = 60)]
public sealed record ReadMeterCached(string Tenant, string Point) : IOperation<decimal>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>A tenant's billed sends, asked as a kept read: answered, never kept, since a send's record commits apart from any write.</summary>
[Operation("probe.billed_sends_kept", "member")]
[Cached(Seconds = 60)]
public sealed record ListBilledSendsKept(string Tenant) : IOperation<IReadOnlyList<BilledSendView>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.meter_read_unscoped", "system", Unscoped = true)]
public sealed record ReadMeterUnscoped(string Point) : IOperation<decimal>;

[Operation("probe.meter_read_across", "system", Platform = true)]
public sealed record ReadMeterAcross(string Point) : IOperation<decimal>;

[Operation("probe.billed_sends_unscoped", "system", Unscoped = true)]
public sealed record ListUnscopedBilledSends : IOperation<IReadOnlyList<BilledSendView>>;

[Operation("probe.billed_sends_across", "system", Platform = true)]
public sealed record ListEveryBilledSend : IOperation<IReadOnlyList<BilledSendView>>;

public sealed record BilledSendView(Guid Id, string Provider, string Action, string Operation, string Subject, string Outcome, int? Status, string? Failure,
    bool MayHaveReached, string? Connection = null, Guid? RetryOf = null, string? Origin = null);

internal sealed class ReadMeterHandler(MeterApi meter) : IOperationHandler<ReadMeter, decimal>
{
    public async Task<Result<decimal>> HandleAsync(ReadMeter operation, OperationContext context, CancellationToken ct) =>
        (await meter.ReadAsync(operation.Point, ct, operation.Connection, operation.KeyHeader)).Map(r => r.Value);
}

/// <summary>The app's own exchange of its connection's token: a stale one first, the vendor refusing it, then a fresh one.</summary>
internal sealed class ReadMeterExchangedHandler(MeterApi meter) : IOperationHandler<ReadMeterExchanged, decimal>
{
    public async Task<Result<decimal>> HandleAsync(ReadMeterExchanged operation, OperationContext context, CancellationToken ct) =>
        (await meter.ReadExchangedAsync(operation.Point, (refused, _) =>
            Task.FromResult(Result<ProviderCredential>.Success(ProviderCredential.Bearer("conn-exchanged", refused is null ? "stale-token" : "fresh-token"))), ct))
        .Map(r => r.Value);
}

internal sealed class ReadMeterThenRefuseHandler(MeterApi meter, INotes notes) : IOperationHandler<ReadMeterThenRefuse, Unit>
{
    public async Task<Result<Unit>> HandleAsync(ReadMeterThenRefuse operation, OperationContext context, CancellationToken ct)
    {
        var reading = await meter.ReadAsync(operation.Point, ct);
        notes.Add(Note.Create(operation.Note, operation.Tenant, NoteText.From(reading.IsSuccess ? $"read {reading.Value.Value}" : "unread").Value, context.Now));
        return Error.Validation("probe.refused", "No.");
    }
}

internal sealed class EchoMeterHandler(MeterApi meter) : IOperationHandler<EchoMeter, decimal>
{
    public async Task<Result<decimal>> HandleAsync(EchoMeter operation, OperationContext context, CancellationToken ct) =>
        (await meter.EchoAsync(operation.Point, ct)).Map(r => r.Value);
}

internal sealed class ReadMeterUnscopedHandler(MeterApi meter) : IOperationHandler<ReadMeterUnscoped, decimal>
{
    public async Task<Result<decimal>> HandleAsync(ReadMeterUnscoped operation, OperationContext context, CancellationToken ct) =>
        (await meter.ReadAsync(operation.Point, ct)).Map(r => r.Value);
}

internal sealed class ReadMeterAcrossHandler(MeterApi meter) : IOperationHandler<ReadMeterAcross, decimal>
{
    public async Task<Result<decimal>> HandleAsync(ReadMeterAcross operation, OperationContext context, CancellationToken ct) =>
        (await meter.ReadAsync(operation.Point, ct)).Map(r => r.Value);
}

internal sealed class ListUnscopedBilledSendsHandler(IBilledSends sends) : IOperationHandler<ListUnscopedBilledSends, IReadOnlyList<BilledSendView>>
{
    public async Task<Result<IReadOnlyList<BilledSendView>>> HandleAsync(ListUnscopedBilledSends operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<BilledSendView>>.Success(ListBilledSendsHandler.Views(await sends.ListAsync(DateTimeOffset.UnixEpoch, DateTimeOffset.MaxValue, ct)));
}

internal sealed class ListEveryBilledSendHandler(IBilledSends sends) : IOperationHandler<ListEveryBilledSend, IReadOnlyList<BilledSendView>>
{
    public async Task<Result<IReadOnlyList<BilledSendView>>> HandleAsync(ListEveryBilledSend operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<BilledSendView>>.Success(ListBilledSendsHandler.Views(await sends.ListAsync(DateTimeOffset.UnixEpoch, DateTimeOffset.MaxValue, ct)));
}

internal sealed class ReadMeterCachedHandler(MeterApi meter) : IOperationHandler<ReadMeterCached, decimal>
{
    public async Task<Result<decimal>> HandleAsync(ReadMeterCached operation, OperationContext context, CancellationToken ct) =>
        (await meter.ReadAsync(operation.Point, ct)).Map(r => r.Value);
}

internal sealed class ListBilledSendsKeptHandler(IBilledSends sends) : IOperationHandler<ListBilledSendsKept, IReadOnlyList<BilledSendView>>
{
    public async Task<Result<IReadOnlyList<BilledSendView>>> HandleAsync(ListBilledSendsKept operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<BilledSendView>>.Success(ListBilledSendsHandler.Views(await sends.ListAsync(DateTimeOffset.UnixEpoch, DateTimeOffset.MaxValue, ct)));
}

internal sealed class ListBilledSendsHandler(IBilledSends sends) : IOperationHandler<ListBilledSends, IReadOnlyList<BilledSendView>>
{
    public async Task<Result<IReadOnlyList<BilledSendView>>> HandleAsync(ListBilledSends operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<BilledSendView>>.Success(Views(await sends.ListAsync(DateTimeOffset.UnixEpoch, DateTimeOffset.MaxValue, ct)));

    public static IReadOnlyList<BilledSendView> Views(IReadOnlyList<BilledSend> sends) =>
        [.. sends.Select(s => new BilledSendView(s.Id, s.Provider, s.Action, s.Operation, s.Subject, s.Outcome.ToString(), s.Status, s.Failure, s.MayHaveReached,
            s.Connection, s.RetryOf, s.Origin))];
}
