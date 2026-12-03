using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

// Its keyed answers are counted by KeptJson, which ApiTests counts too.
[Collection(nameof(KeptJson))]
public sealed class IdempotencyTests
{
    private static readonly Member Ada = new("ada", "acme");
    private readonly Store _store = new();
    private readonly Dispatcher _dispatcher;

    public IdempotencyTests() => _dispatcher = DispatcherTests.Services(_store, new Outcomes()).GetRequiredService<Dispatcher>();

    private static string Name() => $"n{Guid.NewGuid():N}";

    [Fact]
    public async Task A_write_sent_again_with_its_key_answers_the_first_result_without_running_again()
    {
        var name = Name();

        var first = await _dispatcher.SendAsync(new Count("acme", name), Ada, "key-1", CancellationToken.None);
        var again = await _dispatcher.SendAsync(new Count("acme", name), Ada, "key-1", CancellationToken.None);
        var other = await _dispatcher.SendAsync(new Count("acme", name), Ada, "key-2", CancellationToken.None);

        Assert.Equal((1, 1, 2), (first.Value, again.Value, other.Value));
        Assert.Equal(2, Counted.Runs[name]);
        Assert.Equal(2, _store.Audited.Count);
    }

    [Fact]
    public async Task A_key_sent_again_with_other_input_is_refused()
    {
        var name = Name();
        await _dispatcher.SendAsync(new Count("acme", name), Ada, "key-1", CancellationToken.None);

        var reused = await _dispatcher.SendAsync(new Count("acme", Name()), Ada, "key-1", CancellationToken.None);

        Assert.Equal((ErrorKind.Conflict, LeveeErrors.IdempotencyMismatch), (reused.Error!.Kind, reused.Error.Code));
    }

    [Fact]
    public async Task A_result_carrying_a_secret_is_never_shown_again()
    {
        var first = await _dispatcher.SendAsync(new IssueToken("acme", "ci"), Ada, "key-1", CancellationToken.None);
        var again = await _dispatcher.SendAsync(new IssueToken("acme", "ci"), Ada, "key-1", CancellationToken.None);

        Assert.Equal("token-ci", first.Value.Token);
        Assert.Equal((ErrorKind.Conflict, LeveeErrors.IdempotencyReplayed), (again.Error!.Kind, again.Error.Code));
    }

    [Fact]
    public async Task A_value_written_whole_whose_base_holds_a_secret_is_never_kept_as_its_contract_says()
    {
        var first = await _dispatcher.SendAsync(new SealIt("acme", "shown"), Ada, "key-1", CancellationToken.None);
        var again = await _dispatcher.SendAsync(new SealIt("acme", "shown"), Ada, "key-1", CancellationToken.None);

        Assert.Equal("shown", first.Value.Shown);
        Assert.Equal((ErrorKind.Conflict, LeveeErrors.IdempotencyReplayed), (again.Error!.Kind, again.Error.Code));
        // What the catalog promises a keyed retry is what the dispatcher kept: one rule, on either side.
        var contract = typeof(SealIt).Assembly.GetCustomAttributes(typeof(LeveeContractAttribute), inherit: false).Cast<LeveeContractAttribute>()
            .Single(c => c.Operation == typeof(SealIt)).Contract;
        using var shape = System.Text.Json.JsonDocument.Parse(contract);
        Assert.False(shape.RootElement.GetProperty("replayable").GetBoolean());
    }

    [Fact]
    public async Task A_result_kept_before_its_contract_marked_a_secret_is_never_shown_again()
    {
        await _dispatcher.SendAsync(new IssueToken("acme", "ci"), Ada, "key-1", CancellationToken.None);
        // What a key kept before the token was marked [Secret]: the result, in plain.
        var kept = _store.Keys.Single(k => k.Key.EndsWith("/key-1", StringComparison.Ordinal));
        _store.Keys[kept.Key] = (kept.Value.Hash, """{"name":"ci","token":"token-ci"}""");

        var again = await _dispatcher.SendAsync(new IssueToken("acme", "ci"), Ada, "key-1", CancellationToken.None);

        Assert.Equal(LeveeErrors.IdempotencyReplayed, again.Error!.Code);
    }

    [Fact]
    public async Task A_kept_result_its_contract_now_marks_a_secret_is_refused_before_it_is_read()
    {
        await _dispatcher.SendAsync(new IssueToken("acme", "ci"), Ada, "key-1", CancellationToken.None);
        // Kept by an earlier contract, in a shape the current one doesn't read.
        var kept = _store.Keys.Single(k => k.Key.EndsWith("/key-1", StringComparison.Ordinal));
        _store.Keys[kept.Key] = (kept.Value.Hash, """{"name":"ci","secret":"token-ci"}""");

        var again = await _dispatcher.SendAsync(new IssueToken("acme", "ci"), Ada, "key-1", CancellationToken.None);

        Assert.Equal(LeveeErrors.IdempotencyReplayed, again.Error!.Code);
    }

    /// <summary>A key's kept answer, as a result written before a deploy that changed the contract would have kept it.</summary>
    private async Task<Result<Placed>> ReplayKept(string kept)
    {
        await _dispatcher.SendAsync(new Place("acme", "ci"), Ada, "key-1", CancellationToken.None);
        var key = _store.Keys.Single(k => k.Key.EndsWith("/key-1", StringComparison.Ordinal));
        _store.Keys[key.Key] = (key.Value.Hash, kept);
        return await _dispatcher.SendAsync(new Place("acme", "ci"), Ada, "key-1", CancellationToken.None);
    }

    [Fact]
    public async Task A_kept_answer_without_a_member_added_since_with_a_default_replays_it_as_its_default()
    {
        var again = await ReplayKept("""{"name":"ci","ref":"r-ci"}""");

        Assert.Equal(new Placed("ci", "r-ci", 1), again.Value);
    }

    [Fact]
    public async Task A_kept_answer_without_a_member_added_since_without_a_default_cant_be_replayed()
    {
        var again = await ReplayKept("""{"name":"ci","copies":2}""");

        Assert.Equal(ErrorKind.Internal, again.Error!.Kind);
    }

    /// <summary>Why a result member's nullability tightened is breaking: what was kept with null is read back by the new type.</summary>
    [Fact]
    public async Task A_kept_answer_with_null_where_the_member_no_longer_takes_it_cant_be_replayed()
    {
        var again = await ReplayKept("""{"name":"ci","ref":null,"copies":2}""");

        Assert.Equal(ErrorKind.Internal, again.Error!.Kind);
    }

    [Fact]
    public async Task A_kept_answer_its_contract_cant_read_now_is_refused_on_the_wire_as_it_is_typed()
    {
        await ReplayKept("""{"name":"ci","copies":2}""");
        var input = System.Text.Json.JsonSerializer.SerializeToElement(new Place("acme", "ci"), LeveeJson.Options);

        var again = await _dispatcher.SendFromClientAsync(Entry.Http, "probe.place", input, Ada, "key-1", CancellationToken.None);

        Assert.Equal(ErrorKind.Internal, again.Error!.Kind);
    }

    [Fact]
    public async Task A_kept_answer_with_a_member_removed_since_replays()
    {
        var again = await ReplayKept("""{"name":"ci","ref":"r-ci","copies":2,"rush":true}""");

        Assert.Equal(new Placed("ci", "r-ci", 2), again.Value);
    }

    [Fact]
    public async Task A_keyed_result_is_written_once()
    {
        var before = KeptJson.Count;

        await _dispatcher.SendAsync(new WriteOnce("acme"), Ada, "key-1", CancellationToken.None);

        Assert.Equal(1, KeptJson.Count - before);
    }

    [Fact]
    public void A_platform_request_and_an_unscoped_one_are_two_requests()
    {
        var input = System.Text.Json.JsonDocument.Parse("""{"name":"x"}""").RootElement;

        Assert.NotEqual(Dispatcher.Hash(new WorkScope(null, false), input), Dispatcher.Hash(new WorkScope(null, false) { Unscoped = true }, input));
    }

    [Fact]
    public async Task A_key_is_each_callers_own()
    {
        var name = Name();

        await _dispatcher.SendAsync(new Count("acme", name), Ada, "key-1", CancellationToken.None);
        var theirs = await _dispatcher.SendAsync(new Count("acme", name), new Member("bob", "acme"), "key-1", CancellationToken.None);

        Assert.Equal(2, theirs.Value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("tab\there")]
    public async Task A_key_that_isnt_one_is_refused_before_anything_runs(string key)
    {
        var refused = await _dispatcher.SendAsync(new Count("acme", Name()), Ada, key, CancellationToken.None);

        Assert.Equal((ErrorKind.Validation, LeveeErrors.InvalidIdempotencyKey), (refused.Error!.Kind, refused.Error.Code));
        Assert.Empty(_store.Begun);
    }

    [Fact]
    public async Task No_one_holds_a_key_for_whoever_else_is_no_one()
    {
        var refused = await _dispatcher.SendAsync(new Count("acme", Name()), new AnonymousPrincipal(), "key-1", CancellationToken.None);

        Assert.Equal(LeveeErrors.InvalidIdempotencyKey, refused.Error!.Code);
        Assert.Empty(_store.Begun);
    }

    [Fact]
    public async Task A_dictionarys_entries_in_another_order_are_the_same_input()
    {
        var name = Name();

        var first = await _dispatcher.SendAsync(new Tag("acme", name, new Dictionary<string, int> { ["a"] = 1, ["b"] = 2 }), Ada, "key-1", CancellationToken.None);
        var again = await _dispatcher.SendAsync(new Tag("acme", name, new Dictionary<string, int> { ["b"] = 2, ["a"] = 1 }), Ada, "key-1", CancellationToken.None);
        var other = await _dispatcher.SendAsync(new Tag("acme", name, new Dictionary<string, int> { ["a"] = 2, ["b"] = 1 }), Ada, "key-1", CancellationToken.None);

        Assert.Equal(first.Value, again.Value);
        Assert.Equal(LeveeErrors.IdempotencyMismatch, other.Error!.Code);
    }

    [Fact]
    public async Task Entries_that_differ_only_in_case_are_entries_of_their_own()
    {
        var name = Name();
        var cased = new Dictionary<string, int> { ["ABC"] = 1, ["abc"] = 2 };

        var first = await _dispatcher.SendAsync(new Tag("acme", name, cased), Ada, "key-1", CancellationToken.None);
        var again = await _dispatcher.SendAsync(new Tag("acme", name, new Dictionary<string, int> { ["abc"] = 2, ["ABC"] = 1 }), Ada, "key-1", CancellationToken.None);

        Assert.True(first.IsSuccess, first.Error?.Message);
        Assert.Equal(first.Value, again.Value);
    }

    [Fact]
    public async Task A_keyed_write_answers_what_it_keeps_however_its_result_enumerates()
    {
        var first = await _dispatcher.SendAsync(new Mint("acme"), Ada, "key-1", CancellationToken.None);
        var again = await _dispatcher.SendAsync(new Mint("acme"), Ada, "key-1", CancellationToken.None);

        Assert.Equal(first.Value.ToList(), first.Value.ToList());
        Assert.Equal(first.Value, again.Value);
    }

    [Fact]
    public async Task A_read_ignores_its_key()
    {
        var said = await _dispatcher.SendAsync(new Echo("hi"), Ada, "", CancellationToken.None);

        Assert.Equal("hi", said.Value.Said);
    }
}

internal static class Counted
{
    public static ConcurrentDictionary<string, int> Runs { get; } = new();
}

[Operation("probe.count", "member", Effects = Effects.Write, Idempotency = Idempotency.None)]
public sealed record Count(string Tenant, string Name) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class CountHandler : IOperationHandler<Count, int>
{
    public Task<Result<int>> HandleAsync(Count operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<int>>(Counted.Runs.AddOrUpdate(operation.Name, 1, (_, n) => n + 1));
}

public sealed record IssuedToken(string Name, [property: Secret] string Token);

[Operation("probe.issue_token", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record IssueToken(string Tenant, string Name) : IOperation<IssuedToken>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class IssueTokenHandler : IOperationHandler<IssueToken, IssuedToken>
{
    public Task<Result<IssuedToken>> HandleAsync(IssueToken operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<IssuedToken>>(new IssuedToken(operation.Name, $"token-{operation.Name}"));
}

/// <summary>A value its converter writes whole, whose base holds a secret no getter shows: what the wire's redaction can't see.</summary>
public abstract record SealBase
{
    [Secret, System.Text.Json.Serialization.JsonInclude]
    private string Hidden { get; init; } = "kept";
}

[System.Text.Json.Serialization.JsonConverter(typeof(SealJson))]
[ValueObject(typeof(string))]
public sealed record Seal(string Shown) : SealBase;

public sealed class SealJson : System.Text.Json.Serialization.JsonConverter<Seal>
{
    public override Seal Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options) => new(reader.GetString()!);

    public override void Write(System.Text.Json.Utf8JsonWriter writer, Seal value, System.Text.Json.JsonSerializerOptions options) => writer.WriteStringValue(value.Shown);
}

[Operation("probe.seal", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record SealIt(string Tenant, string Shown) : IOperation<Seal>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class SealItHandler : IOperationHandler<SealIt, Seal>
{
    public Task<Result<Seal>> HandleAsync(SealIt operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Seal>>(new Seal(operation.Shown));
}

public sealed record Placed(string Name, string Ref, int Copies = 1);

[Operation("probe.place", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record Place(string Tenant, string Name) : IOperation<Placed>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class PlaceHandler : IOperationHandler<Place, Placed>
{
    public Task<Result<Placed>> HandleAsync(Place operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<Placed>>(new Placed(operation.Name, $"r-{operation.Name}", 3));
}

[Operation("probe.write_once", "member", Effects = Effects.Write, Idempotency = Idempotency.None)]
public sealed record WriteOnce(string Tenant) : IOperation<Kept>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class WriteOnceHandler : IOperationHandler<WriteOnce, Kept>
{
    public Task<Result<Kept>> HandleAsync(WriteOnce operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Kept>>(new Kept(1));
}

/// <summary>Counts every time it's written, as <see cref="Written"/> does, for a keyed result alone.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(KeptJson))]
[ValueObject(typeof(int))]
public sealed record Kept(int Value);

public sealed class KeptJson : System.Text.Json.Serialization.JsonConverter<Kept>
{
    private static int _count;

    public static int Count => Volatile.Read(ref _count);

    public override Kept Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options) => new(reader.GetInt32());

    public override void Write(System.Text.Json.Utf8JsonWriter writer, Kept value, System.Text.Json.JsonSerializerOptions options)
    {
        Interlocked.Increment(ref _count);
        writer.WriteNumberValue(value.Value);
    }
}

[Operation("probe.tag", "member", Effects = Effects.Write, Idempotency = Idempotency.None)]
public sealed record Tag(string Tenant, string Name, Dictionary<string, int> Tags) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class TagHandler : IOperationHandler<Tag, int>
{
    public Task<Result<int>> HandleAsync(Tag operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<int>>(Counted.Runs.AddOrUpdate(operation.Name, 1, (_, n) => n + 1));
}

/// <summary>Its result made anew each time it's enumerated: a generator, not a list.</summary>
[Operation("probe.mint", "member", Effects = Effects.Write, Idempotency = Idempotency.None)]
public sealed record Mint(string Tenant) : IOperation<IEnumerable<Guid>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class MintHandler : IOperationHandler<Mint, IEnumerable<Guid>>
{
    public Task<Result<IEnumerable<Guid>>> HandleAsync(Mint operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult(Result<IEnumerable<Guid>>.Success(Minted()));

    private static IEnumerable<Guid> Minted()
    {
        yield return Guid.NewGuid();
        yield return Guid.NewGuid();
    }
}
