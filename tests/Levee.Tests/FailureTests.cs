using System.Runtime.CompilerServices;
using Levee;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

[Operation("probe.crash", "member", Platform = true)]
public sealed record Crash : IOperation<Unit>;

internal sealed class CrashHandler : IOperationHandler<Crash, Unit>
{
    public Task<Result<Unit>> HandleAsync(Crash operation, OperationContext context, CancellationToken ct) =>
        throw new InvalidOperationException("the handler's own bug");
}

[Operation("probe.busy", "member", Platform = true, Errors = ["probe.busy"])]
public sealed record Busy : IOperation<Unit>;

internal sealed class BusyHandler : IOperationHandler<Busy, Unit>
{
    public Task<Result<Unit>> HandleAsync(Busy operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<Unit>>(Error.Unavailable("probe.busy", "Busy.", TimeSpan.FromSeconds(30)));
}

[Operation("probe.crashing_ticks", "member", Platform = true)]
public sealed record CrashingTicks : ISubscription<Tick>;

internal sealed class CrashingTicksHandler : ISubscriptionHandler<CrashingTicks, Tick>
{
    public async IAsyncEnumerable<Tick> SubscribeAsync(CrashingTicks subscription, SubscriptionContext context, [EnumeratorCancellation] CancellationToken ct)
    {
        await Task.Yield();
        yield return new Tick(1);
        throw new InvalidOperationException("the stream's own bug");
    }
}

/// <summary>A handler reading a vendor's stream that broke off as it read it, the failure thrown where no result could carry it.</summary>
[Operation("probe.stream_broke", "member", Platform = true)]
public sealed record StreamBroke(string Code) : IOperation<Unit>;

internal sealed class StreamBrokeHandler : IOperationHandler<StreamBroke, Unit>
{
    public Task<Result<Unit>> HandleAsync(StreamBroke operation, OperationContext context, CancellationToken ct) =>
        throw new OperationFailedException(Error.Unavailable(operation.Code, "The vendor's stream broke off."), new IOException("reset"));
}

[Operation("probe.broken_ticks", "member", Platform = true)]
public sealed record BrokenTicks(string Code) : ISubscription<Tick>;

internal sealed class BrokenTicksHandler : ISubscriptionHandler<BrokenTicks, Tick>
{
    public async IAsyncEnumerable<Tick> SubscribeAsync(BrokenTicks subscription, SubscriptionContext context, [EnumeratorCancellation] CancellationToken ct)
    {
        await Task.Yield();
        yield return new Tick(1);
        throw new OperationFailedException(Error.Unavailable(subscription.Code, "The vendor's stream broke off."), new IOException("reset"));
    }
}

public sealed class FailureTests
{
    private static readonly Member Ada = new("ada", "acme");
    private static readonly Member Admin = new("ada", "acme", Admin: true);
    private readonly Store _store = new();
    private readonly Outcomes _outcomes = new();

    private Dispatcher Build() => DispatcherTests.Services(_store, _outcomes).GetRequiredService<Dispatcher>();

    private static System.Text.Json.JsonElement Json(string json) => System.Text.Json.JsonDocument.Parse(json).RootElement.Clone();

    [Fact]
    public async Task A_handler_that_throws_is_internal_rolled_back_traced_and_told()
    {
        var result = await Build().SendAsync(new Crash(), Ada, CancellationToken.None);

        Assert.Equal((ErrorKind.Internal, LeveeErrors.Internal, true), (result.Error!.Kind, result.Error.Code, result.Error.Transient));
        Assert.Matches("^[0-9a-f]{32}$", result.Error.Trace);
        Assert.Contains(result.Error.Trace!, result.Error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("bug", result.Error.Message, StringComparison.Ordinal);
        Assert.Equal((0, 1), (_store.Commits, _store.Disposed));
        Assert.Equal(result.Error, Assert.Single(_outcomes.Seen).Error);
    }

    [Fact]
    public async Task A_cancelled_call_stays_cancelled()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Build().SendAsync(new Wait(), Ada, cancelled.Token));
    }

    [Fact]
    public async Task A_subscription_that_throws_mid_stream_ends_with_an_internal_error()
    {
        var opened = await Build().SubscribeAsync(new CrashingTicks(), Ada, CancellationToken.None);
        var seen = new List<Tick>();

        var failed = await Assert.ThrowsAsync<OperationFailedException>(async () =>
        {
            await foreach (var tick in opened.Value)
            {
                seen.Add(tick);
            }
        });

        Assert.Equal([new Tick(1)], seen);
        Assert.Equal(ErrorKind.Internal, failed.Error.Kind);
        Assert.IsType<InvalidOperationException>(failed.InnerException);
    }

    [Theory]
    [InlineData(false, LeveeErrors.ProviderUnavailable, LeveeErrors.ProviderUnavailable)]
    [InlineData(true, "probe.stream_odd", LeveeErrors.Internal)]
    public async Task A_failure_thrown_where_no_result_could_carry_it_is_the_handlers_result_rolled_back(bool refuse, string thrown, string answered)
    {
        var dispatcher = DispatcherTests.Services(_store, _outcomes, more: s => s.AddSingleton(new LeveeOptions { RefuseUndeclaredErrors = refuse }))
            .GetRequiredService<Dispatcher>();

        var result = await dispatcher.SendAsync(new StreamBroke(thrown), Ada, CancellationToken.None);

        Assert.Equal(answered, result.Error!.Code);
        Assert.Equal((0, 1), (_store.Commits, _store.Disposed));
        Assert.Equal(result.Error, Assert.Single(_outcomes.Seen).Error);
    }

    [Theory]
    [InlineData(true, LeveeErrors.ProviderUnavailable, LeveeErrors.ProviderUnavailable)]
    [InlineData(false, "probe.stream_odd", "probe.stream_odd")]
    [InlineData(true, "probe.stream_odd", LeveeErrors.Internal)]
    public async Task A_subscription_whose_vendor_stream_broke_off_ends_with_that_failure_held_to_its_contract(bool refuse, string thrown, string ended)
    {
        var dispatcher = DispatcherTests.Services(_store, _outcomes, more: s => s.AddSingleton(new LeveeOptions { RefuseUndeclaredErrors = refuse }))
            .GetRequiredService<Dispatcher>();
        var opened = await dispatcher.SubscribeAsync(new BrokenTicks(thrown), Ada, CancellationToken.None);
        var seen = new List<Tick>();

        var failed = await Assert.ThrowsAsync<OperationFailedException>(async () =>
        {
            await foreach (var tick in opened.Value)
            {
                seen.Add(tick);
            }
        });

        Assert.Equal([new Tick(1)], seen);
        Assert.Equal(ended, failed.Error.Code);
    }

    /// <summary>Declaring it would publish another platform's code as the app's own, so the fix is the adapter's.</summary>
    [Fact]
    public async Task Another_platforms_code_handed_on_is_refused_with_its_adapters_fix()
    {
        var dispatcher = DispatcherTests.Services(_store, _outcomes, more: s => s.AddSingleton(new LeveeOptions { RefuseUndeclaredErrors = true }))
            .GetRequiredService<Dispatcher>();

        var result = await dispatcher.SendAsync(new Odd("sister notes.find"), Ada, CancellationToken.None);

        Assert.Equal(LeveeErrors.Internal, result.Error!.Code);
        Assert.Contains("failed with 'probe.odd', which sister notes.find answered", result.Error.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: answer it in the app's own words where its adapter calls it, .MapRefusals(", result.Error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Errors = [", result.Error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, "probe.odd")]
    [InlineData(true, "internal")]
    public async Task An_undeclared_code_is_logged_or_in_tests_refused(bool refuse, string code)
    {
        var dispatcher = DispatcherTests.Services(_store, _outcomes, more: s => s.AddSingleton(new LeveeOptions { RefuseUndeclaredErrors = refuse }))
            .GetRequiredService<Dispatcher>();

        var result = await dispatcher.SendAsync(new Odd(), Ada, CancellationToken.None);

        Assert.Equal(code, result.Error!.Code);
        Assert.Contains(refuse ? "failed with 'probe.odd', which it doesn't declare" : "Odd.", result.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Operations_declare_what_they_fail_with_and_Levees_own_come_on_top()
    {
        var busy = Levee.Generated.LeveeComposition.Catalog.Find("probe.busy")!;

        Assert.Equal(["probe.busy"], busy.Errors);
        Assert.True(busy.Declares("probe.busy") && busy.Declares(LeveeErrors.Conflict));
        Assert.False(busy.Declares("probe.refused"));
    }

    [Fact]
    public void A_default_result_is_no_success_and_no_one_makes_an_internal_error()
    {
        Result<int> unset = default;

        Assert.False(unset.IsSuccess);
        Assert.Equal((ErrorKind.Internal, LeveeErrors.Internal), (unset.Error.Kind, unset.Error.Code));
        Assert.Throws<ArgumentException>(() => Error.Of(ErrorKind.Internal, "internal", "Forged."));
        Assert.Equal(ErrorKind.Conflict, Error.Of(ErrorKind.Conflict, "notes.taken", "Taken.").Kind);
    }

    [Fact]
    public async Task An_operation_cancelled_after_it_commits_answers_its_result()
    {
        var store = new Store();
        var dispatcher = DispatcherTests.Services(store, new Outcomes()).GetRequiredService<Dispatcher>();
        CancelSelfHandler.Caller = new CancellationTokenSource();

        var result = await dispatcher.SendAsync(new CancelSelf(), Admin, CancelSelfHandler.Caller.Token);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, store.Commits);
    }

    [Fact]
    public async Task A_policy_that_throws_is_a_bug_when_a_subscription_opens_or_is_rechecked()
    {
        var dispatcher = DispatcherTests.Services(new Store(), new Outcomes(), more: s => s.AddSingleton<IAccessPolicy, ThrowingAccess>()).GetRequiredService<Dispatcher>();

        var opened = await dispatcher.SubscribeFromClientAsync(Entry.Http, "probe.ticks", Json("""{"count":1}"""), Admin, CancellationToken.None);
        var rechecked = await dispatcher.AuthorizeFromClientAsync("probe.ticks", Json("""{"count":1}"""), Admin, CancellationToken.None);

        Assert.Equal(ErrorKind.Internal, opened.Error!.Kind);
        Assert.Equal(ErrorKind.Internal, rechecked?.Kind);
    }

    [Fact]
    public async Task A_result_that_cant_be_serialized_rolls_the_write_back()
    {
        var store = new Store();
        var dispatcher = DispatcherTests.Services(store, new Outcomes()).GetRequiredService<Dispatcher>();

        var result = await dispatcher.SendFromClientAsync(Entry.Http, "probe.unserializable", Json("{}"), Admin, CancellationToken.None);

        Assert.Equal(ErrorKind.Internal, result.Error!.Kind);
        Assert.Equal(0, store.Commits);
    }

    [Fact]
    public async Task A_scope_key_that_throws_is_a_bug_answered_as_one()
    {
        var dispatcher = DispatcherTests.Services(new Store(), new Outcomes()).GetRequiredService<Dispatcher>();

        var result = await dispatcher.SendAsync(new ParsedScope("not-a-guid"), Admin, CancellationToken.None);

        Assert.Equal(ErrorKind.Internal, result.Error!.Kind);
    }
}

[Operation("probe.odd", "member", Platform = true)]
public sealed record Odd(string? SaidBy = null) : IOperation<Unit>;

internal sealed class OddHandler : IOperationHandler<Odd, Unit>
{
    // Built at run time, as a code from a domain method or a port is: the build can't see it.
    public Task<Result<Unit>> HandleAsync(Odd operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<Unit>>(Error.Conflict(string.Join('.', "probe", "odd"), "Odd.") with { SaidBy = operation.SaidBy });
}

[Operation("probe.wait", "member", Platform = true)]
public sealed record Wait : IOperation<Unit>;

internal sealed class WaitHandler : IOperationHandler<Wait, Unit>
{
    public async Task<Result<Unit>> HandleAsync(Wait operation, OperationContext context, CancellationToken ct)
    {
        await Task.Delay(Timeout.Infinite, ct);
        return Unit.Value;
    }
}

[Operation("probe.cancel_self", "member", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record CancelSelf : IOperation<Unit>;

internal sealed class CancelSelfHandler : IOperationHandler<CancelSelf, Unit>
{
    public static CancellationTokenSource Caller { get; set; } = new();

    public async Task<Result<Unit>> HandleAsync(CancelSelf operation, OperationContext context, CancellationToken ct)
    {
        // The caller gives up as the work finishes: what's done is done.
        await Caller.CancelAsync();
        return Unit.Value;
    }
}

[Refuses]
internal sealed class ThrowingAccess : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) => throw new InvalidOperationException("The policy's own bug.");
}

/// <summary>A value object whose own rules refuse, or fail, as a bug writing it.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(BrokenJson))]
[ValueObject(typeof(string))]
public sealed record Broken(string Value);

public sealed class BrokenJson : System.Text.Json.Serialization.JsonConverter<Broken>
{
    public override Broken Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options) =>
        new(reader.GetString()!);

    public override void Write(System.Text.Json.Utf8JsonWriter writer, Broken value, System.Text.Json.JsonSerializerOptions options) =>
        throw new InvalidOperationException("A getter's bug.");
}

public sealed record Unserializable(Broken Value);

[Operation("probe.unserializable", "member", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record AnswerUnserializable : IOperation<Unserializable>;

internal sealed class AnswerUnserializableHandler : IOperationHandler<AnswerUnserializable, Unserializable>
{
    public Task<Result<Unserializable>> HandleAsync(AnswerUnserializable operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<Unserializable>>(new Unserializable(new Broken("x")));
}

[Operation("probe.parsed_scope", "member")]
public sealed record ParsedScope(string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Guid.Parse(Tenant).ToString();
}

internal sealed class ParsedScopeHandler : IOperationHandler<ParsedScope, Unit>
{
    public Task<Result<Unit>> HandleAsync(ParsedScope operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}
