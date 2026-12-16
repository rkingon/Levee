using System.Text.Json;
using System.Text.Json.Serialization;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Sample.Adapters;

namespace Levee.IntegrationTests;

/// <summary>A quota declared on its operation, counted as the runtime role, never the owner.</summary>
public sealed class QuotaTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<IHost> BuildAsync()
    {
        if (await postgres.CountAsync("select count(*) from pg_class where relname = 'stamps'") == 0)
        {
            await postgres.ExecuteAsync($"""
                create table stamps (id uuid primary key, tenant text not null);
                {LeveeSchema.Isolation("stamps", "tenant")}
                """);
        }
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<StampsDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<StampsDb>();
        builder.Services.AddLeveeOxbow(postgres.JobsSource);
        builder.Services.AddSingleton<IAccessPolicy, QuotaAccess>();
        // Every probe here counts in an hour's window.
        await postgres.InOneQuotaWindowAsync(TimeSpan.FromHours(1));
        return builder.Build();
    }

    private static (string Tenant, Member Member) NewTenant()
    {
        var tenant = $"t{Guid.CreateVersion7():N}";
        return (tenant, new Member($"ada@{tenant}", tenant));
    }

    [Fact]
    public async Task A_write_past_its_limit_is_refused_until_the_window_ends_and_a_rolled_back_one_gives_its_call_back()
    {
        using var host = await BuildAsync();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();

        // A call that fails after its count rolls back with it: the count too.
        Assert.Equal("stamp.refused", (await dispatcher.SendAsync(new PutStamp(tenant, Guid.CreateVersion7(), Fail: true), ada, Ct)).Error?.Code);
        Assert.True((await dispatcher.SendAsync(new PutStamp(tenant, Guid.CreateVersion7()), ada, Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new PutStamp(tenant, Guid.CreateVersion7()), ada, Ct)).IsSuccess);
        var third = await dispatcher.SendAsync(new PutStamp(tenant, Guid.CreateVersion7()), ada, Ct);

        Assert.Equal(LeveeErrors.QuotaExceeded, third.Error?.Code);
        Assert.Equal(ErrorKind.Unavailable, third.Error?.Kind);
        Assert.InRange(third.Error!.RetryAfter!.Value, TimeSpan.FromSeconds(1), TimeSpan.FromHours(1));
        Assert.Equal(2, await postgres.CountAsync("select count(*) from stamps where tenant = $1", tenant));
    }

    [Fact]
    public async Task A_repeat_its_key_answers_is_not_counted()
    {
        using var host = await BuildAsync();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var stamp = new PutStamp(tenant, Guid.CreateVersion7());

        Assert.True((await dispatcher.SendAsync(stamp, ada, "key-1", Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new PutStamp(tenant, Guid.CreateVersion7()), ada, Ct)).IsSuccess);

        Assert.True((await dispatcher.SendAsync(stamp, ada, "key-1", Ct)).IsSuccess);
        Assert.Equal(LeveeErrors.QuotaExceeded, (await dispatcher.SendAsync(new PutStamp(tenant, Guid.CreateVersion7()), ada, Ct)).Error?.Code);
    }

    [Fact]
    public async Task Two_callers_at_the_last_slot_are_counted_once_each()
    {
        using var host = await BuildAsync();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        Assert.True((await dispatcher.SendAsync(new PutStamp(tenant, Guid.CreateVersion7()), ada, Ct)).IsSuccess);

        var both = await Task.WhenAll(
            dispatcher.SendAsync(new PutStamp(tenant, Guid.CreateVersion7()), ada, Ct),
            dispatcher.SendAsync(new PutStamp(tenant, Guid.CreateVersion7()), ada, Ct));

        Assert.Single(both, r => r.IsSuccess);
        Assert.Single(both, r => r.Error?.Code == LeveeErrors.QuotaExceeded);
    }

    [Fact]
    public async Task A_read_counts_its_kept_answer_too_and_by_scope_whoever_calls()
    {
        using var host = await BuildAsync();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var grace = new Member($"grace@{tenant}", tenant);

        Assert.True((await dispatcher.SendAsync(new CountStamps(tenant), ada, Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new CountStamps(tenant), ada, Ct)).IsSuccess);
        var third = await dispatcher.SendAsync(new CountStamps(tenant), grace, Ct);

        Assert.Equal(LeveeErrors.QuotaExceeded, third.Error?.Code);
        // Another tenant's scope has its own count.
        var (other, alan) = NewTenant();
        Assert.True((await dispatcher.SendAsync(new CountStamps(other), alan, Ct)).IsSuccess);
    }

    [Fact]
    public async Task A_read_whose_count_cant_be_taken_is_refused_unless_it_declares_it_may_run_uncounted()
    {
        using var host = await BuildAsync();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        using var traced = new Traced();
        using var root = Traced.Root();
        // Checked at its first operation, which the store passes; the count is lost after.
        Assert.True((await dispatcher.SendAsync(new CountStampsUncounted(tenant), ada, Ct)).IsSuccess);
        await postgres.ExecuteAsync("revoke execute on function levee_quota_take(text, text, text, integer, integer) from app");
        try
        {
            var refused = await dispatcher.SendAsync(new CountStamps(tenant), ada, Ct);
            var allowed = await dispatcher.SendAsync(new CountStampsUncounted(tenant), ada, Ct);

            Assert.False(refused.IsSuccess);
            Assert.NotEqual(LeveeErrors.QuotaExceeded, refused.Error?.Code);
            Assert.True(allowed.IsSuccess);
        }
        finally
        {
            await postgres.ExecuteAsync("grant execute on function levee_quota_take(text, text, text, integer, integer) to app");
        }
        Assert.True((await dispatcher.SendAsync(new CountStamps(tenant), ada, Ct)).IsSuccess);

        // As an operator watches it: the store failing to count, a read let through uncounted, and the count recovered.
        Assert.Equal(["counted", "failed", "uncounted", "counted"],
            traced.MeasuredIn(root.TraceId, "levee.quota.calls").Select(m => m.Tags["levee.quota.outcome"]));
    }

    [Fact]
    public async Task A_call_of_the_same_quota_inside_one_that_holds_its_count_is_contention_not_a_wait_forever()
    {
        using var host = await BuildAsync();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();

        var nested = await dispatcher.SendAsync(new PutStampTwice(tenant, Guid.CreateVersion7(), Guid.CreateVersion7()), ada, Ct);

        Assert.Equal(LeveeErrors.Contention, nested.Error?.Code);
    }
    private static string NewAddress() => $"ada.{Guid.CreateVersion7():N}@example.com";

    private static SystemPrincipal Caller() => new($"caller-{Guid.CreateVersion7():N}");

    [Fact]
    public async Task A_member_is_counted_by_its_value_whoever_sends_it_and_another_value_has_its_own_count()
    {
        using var host = await BuildAsync();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var address = NewAddress();

        Assert.True((await dispatcher.SendAsync(new SignUpProbe(new ProbeAddress(address)), Caller(), Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new SignUpProbe(new ProbeAddress(address)), Caller(), Ct)).IsSuccess);
        var third = await dispatcher.SendAsync(new SignUpProbe(new ProbeAddress(address)), Caller(), Ct);

        Assert.Equal(LeveeErrors.QuotaExceeded, third.Error?.Code);
        Assert.DoesNotContain(address, third.Error!.Message, StringComparison.OrdinalIgnoreCase);
        Assert.True((await dispatcher.SendAsync(new SignUpProbe(new ProbeAddress(NewAddress())), Caller(), Ct)).IsSuccess);
    }

    [Fact]
    public async Task Wire_values_that_read_as_one_value_share_its_count()
    {
        using var host = await BuildAsync();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var address = NewAddress();
        // Escaped on the wire, and upper case where the value object's parse lower-cases it: the same address each time.
        var escaped = JsonDocument.Parse($$"""{"address":"\u0061{{address[1..]}}"}""").RootElement;
        var shouted = JsonDocument.Parse($$"""{"address":"{{address.ToUpperInvariant()}}"}""").RootElement;

        Assert.True((await dispatcher.SendJsonAsync(Entry.App, "probe.sign_up", escaped, Caller(), Ct)).IsSuccess);
        Assert.True((await dispatcher.SendJsonAsync(Entry.App, "probe.sign_up", shouted, Caller(), Ct)).IsSuccess);

        Assert.Equal(LeveeErrors.QuotaExceeded, (await dispatcher.SendAsync(new SignUpProbe(new ProbeAddress(address)), Caller(), Ct)).Error?.Code);
    }

    [Fact]
    public async Task A_member_left_out_is_refused_before_anything_is_counted()
    {
        using var host = await BuildAsync();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();

        var missing = await dispatcher.SendJsonAsync(Entry.App, "probe.sign_up", JsonDocument.Parse("{}").RootElement, Caller(), Ct);
        var unset = await dispatcher.SendAsync(new SignUpProbe(null!), Caller(), Ct);

        Assert.Equal(LeveeErrors.InvalidInput, missing.Error?.Code);
        Assert.Equal(LeveeErrors.InvalidInput, unset.Error?.Code);
    }

    [Fact]
    public async Task Two_Hosts_count_one_value_together_and_at_its_last_slot_one_call_passes()
    {
        using var one = await BuildAsync();
        using var other = await BuildAsync();
        var address = NewAddress();
        Assert.True((await one.Services.GetRequiredService<Dispatcher>().SendAsync(new SignUpProbe(new ProbeAddress(address)), Caller(), Ct)).IsSuccess);

        var both = await Task.WhenAll(
            one.Services.GetRequiredService<Dispatcher>().SendAsync(new SignUpProbe(new ProbeAddress(address)), Caller(), Ct),
            other.Services.GetRequiredService<Dispatcher>().SendAsync(new SignUpProbe(new ProbeAddress(address)), Caller(), Ct));

        Assert.Single(both, r => r.IsSuccess);
        Assert.Single(both, r => r.Error?.Code == LeveeErrors.QuotaExceeded);
    }

    [Fact]
    public async Task A_rolled_back_write_gives_its_value_back_and_a_repeat_its_key_answers_is_not_counted()
    {
        using var host = await BuildAsync();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var address = new ProbeAddress(NewAddress());
        var caller = Caller();

        Assert.Equal("sign_up.refused", (await dispatcher.SendAsync(new SignUpProbe(address, Fail: true), caller, Ct)).Error?.Code);
        Assert.True((await dispatcher.SendAsync(new SignUpProbe(address), caller, "key-1", Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new SignUpProbe(address), caller, "key-1", Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new SignUpProbe(address), Caller(), Ct)).IsSuccess);

        Assert.Equal(LeveeErrors.QuotaExceeded, (await dispatcher.SendAsync(new SignUpProbe(address), Caller(), Ct)).Error?.Code);
    }

    [Fact]
    public async Task A_scoped_member_is_counted_in_each_scope_apart_and_a_kept_answer_is_counted_too()
    {
        using var host = await BuildAsync();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        var (other, alan) = NewTenant();
        var invitee = NewAddress();
        var before = LookupRuns.Of(tenant);

        Assert.True((await dispatcher.SendAsync(new LookUpInvitee(tenant, invitee), ada, Ct)).IsSuccess);
        Assert.True((await dispatcher.SendAsync(new LookUpInvitee(tenant, invitee), ada, Ct)).IsSuccess);
        var third = await dispatcher.SendAsync(new LookUpInvitee(tenant, invitee), ada, Ct);

        // The second was the kept answer, its handler not run, and still counted.
        Assert.Equal(1, LookupRuns.Of(tenant) - before);
        Assert.Equal(LeveeErrors.QuotaExceeded, third.Error?.Code);
        Assert.True((await dispatcher.SendAsync(new LookUpInvitee(other, invitee), alan, Ct)).IsSuccess);
    }

    [Fact]
    public async Task The_value_is_kept_only_under_a_keyed_digest_whose_secret_the_runtime_role_cant_read_and_an_upgrade_keeps()
    {
        using var host = await BuildAsync();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var address = NewAddress();
        Assert.True((await dispatcher.SendAsync(new SignUpProbe(new ProbeAddress(address)), Caller(), Ct)).IsSuccess);
        var rows = await postgres.CountAsync("select count(*) from levee_quota where name = 'probe.sign_ups'");
        await postgres.ExecuteAsync(LeveeSchema.Upgrade() + LeveeSchema.Grants("app"));
        Assert.True((await dispatcher.SendAsync(new SignUpProbe(new ProbeAddress(address)), Caller(), Ct)).IsSuccess);

        Assert.Equal(LeveeErrors.QuotaExceeded, (await dispatcher.SendAsync(new SignUpProbe(new ProbeAddress(address)), Caller(), Ct)).Error?.Code);
        Assert.Equal(rows, await postgres.CountAsync("select count(*) from levee_quota where name = 'probe.sign_ups' and key ~ '^v:[0-9a-f]{64}$'"));
        Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_quota where position($1 in key) > 0", address.Split('@')[0]));
        await using var app = new NpgsqlConnection(postgres.App);
        await app.OpenAsync(Ct);
        await using var read = new NpgsqlCommand("select secret from levee_quota_secret", app);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => read.ExecuteScalarAsync(Ct))).SqlState);
    }

    [Fact]
    public async Task Before_its_upgrade_a_Host_counting_by_a_member_doesnt_start_and_a_count_by_subject_spent_before_it_stays_spent()
    {
        using var host = await BuildAsync();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        // A schema from before 0.10.0: no count by a member's value.
        await postgres.ExecuteAsync("drop function levee_quota_take_value(text, text, bytea, integer, integer)");
        try
        {
            var before = await ProblemsAsync(host);
            Assert.True((await dispatcher.SendAsync(new PutStamp(tenant, Guid.CreateVersion7()), ada, Ct)).IsSuccess);

            Assert.Contains(before, p => p.StartsWith("probe.invitee_lookup, probe.sign_up are counted by a member of its input", StringComparison.Ordinal));
        }
        finally
        {
            await postgres.ExecuteAsync(LeveeSchema.Upgrade() + LeveeSchema.Grants("app"));
        }

        Assert.DoesNotContain(await ProblemsAsync(host), p => p.Contains("QuotaBy.Member", StringComparison.Ordinal));
        Assert.True((await dispatcher.SendAsync(new PutStamp(tenant, Guid.CreateVersion7()), ada, Ct)).IsSuccess);
        Assert.Equal(LeveeErrors.QuotaExceeded, (await dispatcher.SendAsync(new PutStamp(tenant, Guid.CreateVersion7()), ada, Ct)).Error?.Code);
    }

    [Fact]
    public async Task A_count_0_9_0_kept_is_read_by_the_upgraded_schema_as_it_kept_it()
    {
        using var host = await BuildAsync();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var (tenant, ada) = NewTenant();
        // As 0.9.0's levee_quota_take wrote it: s:<subject>, in the window on the epoch's multiples of its length.
        await postgres.ExecuteAsync($"""
            insert into levee_quota (name, key, window_start, expires_at, count)
            select n, k, w, w + interval '3600 seconds', 1
            from (select to_timestamp(floor(extract(epoch from clock_timestamp()) / 3600) * 3600) as w) s,
              (values ('probe.stamps', 's:{ada.Subject}'), ('probe.lookups', 'c:{tenant}')) as kept(n, k);
            {LeveeSchema.Upgrade()}
            {LeveeSchema.Grants("app")}
            """);

        Assert.True((await dispatcher.SendAsync(new PutStamp(tenant, Guid.CreateVersion7()), ada, Ct)).IsSuccess);
        Assert.Equal(LeveeErrors.QuotaExceeded, (await dispatcher.SendAsync(new PutStamp(tenant, Guid.CreateVersion7()), ada, Ct)).Error?.Code);
        Assert.True((await dispatcher.SendAsync(new CountStamps(tenant), ada, Ct)).IsSuccess);
        Assert.Equal(LeveeErrors.QuotaExceeded, (await dispatcher.SendAsync(new CountStamps(tenant), ada, Ct)).Error?.Code);
    }

    [Fact]
    public async Task A_members_key_is_the_HMAC_of_its_name_place_scope_and_digest_by_the_schemas_secret()
    {
        var name = $"probe.known_{Guid.CreateVersion7():N}";
        var digest = System.Security.Cryptography.SHA256.HashData("ada@example.com"u8);
        var secret = Convert.FromHexString(await postgres.TextAsync("select encode(secret, 'hex') from levee_quota_secret"));

        await TakeValueAsync([], name, "unscoped", digest);
        await TakeValueAsync([("levee.platform", "on")], name, "platform", digest);
        await TakeValueAsync([("levee.scope", "t-one")], name, "scope", digest);
        await TakeValueAsync([("levee.scope", "t-two")], name, "scope", digest);

        string Expected(string where, string scope) => "v:" + Convert.ToHexStringLower(System.Security.Cryptography.HMACSHA256.HashData(secret,
            (byte[])[.. System.Text.Encoding.UTF8.GetBytes(name), 0, .. System.Text.Encoding.UTF8.GetBytes(where), 0, .. System.Text.Encoding.UTF8.GetBytes(scope), 0, .. digest]));
        Assert.Equal(
            new[] { Expected("unscoped", ""), Expected("platform", ""), Expected("scope", "t-one"), Expected("scope", "t-two") }.Order(StringComparer.Ordinal),
            (await postgres.TextAsync("select string_agg(key, ',' order by key collate \"C\") from levee_quota where name = $1", name)).Split(','));
    }

    [Theory]
    [InlineData("", "scope", 32)]
    [InlineData("", "platform", 32)]
    [InlineData("levee.platform", "unscoped", 32)]
    [InlineData("levee.scope", "unscoped", 32)]
    [InlineData("levee.scope", "platform", 32)]
    [InlineData("", "unscoped", 31)]
    [InlineData("", "unscoped", 0)]
    public async Task A_members_count_taken_elsewhere_than_it_says_or_of_no_digest_is_refused_and_counts_nothing(string setting, string where, int length)
    {
        var name = $"probe.refused_{Guid.CreateVersion7():N}";
        (string, string)[] settings = setting switch { "levee.platform" => [(setting, "on")], "levee.scope" => [(setting, "t-one")], _ => [] };

        await Assert.ThrowsAsync<PostgresException>(() => TakeValueAsync(settings, name, where, length == 0 ? null : new byte[length]));

        Assert.Equal(0, await postgres.CountAsync("select count(*) from levee_quota where name = $1", name));
    }

    /// <summary>levee_quota_take_value as the runtime role, in a transaction with <paramref name="settings"/> as a unit of work sets them.</summary>
    private async Task TakeValueAsync((string Name, string Value)[] settings, string name, string where, byte[]? digest)
    {
        await using var app = new NpgsqlConnection(postgres.App);
        await app.OpenAsync(Ct);
        await using var tx = await app.BeginTransactionAsync(Ct);
        foreach (var (setting, value) in settings)
        {
            await using var set = new NpgsqlCommand("select set_config($1, $2, true)", app, tx) { Parameters = { new() { Value = setting }, new() { Value = value } } };
            await set.ExecuteNonQueryAsync(Ct);
        }
        await using var take = new NpgsqlCommand("select levee_quota_take_value($1, $2, $3, 5, 3600)", app, tx)
        {
            Parameters = { new() { Value = name }, new() { Value = where }, new() { Value = (object?)digest ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Bytea } },
        };
        await take.ExecuteScalarAsync(Ct);
        await tx.CommitAsync(Ct);
    }

    private static async Task<IReadOnlyList<string>> ProblemsAsync(IHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await new IsolationAtStart<StampsDb>().ProblemsAsync(scope.ServiceProvider, Ct);
    }
}

public sealed class Stamp(Guid id, string tenant) : IAggregateRoot
{
    public Guid Id { get; private set; } = id;

    public string Tenant { get; private set; } = tenant;
}

internal sealed class StampsDb(DbContextOptions<StampsDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<Stamp>(e =>
        {
            e.ToTable("stamps");
            e.Property(s => s.Id).HasColumnName("id");
            e.Property(s => s.Tenant).HasColumnName("tenant");
        });
    }
}

public interface IStamps : IRepository<Stamp>
{
    void Add(Stamp stamp);

    Task<int> CountAsync(CancellationToken ct);
}

[Adapter]
internal sealed class EfStamps(StampsDb db) : IStamps
{
    public void Add(Stamp stamp) => db.Add(stamp);

    public Task<int> CountAsync(CancellationToken ct) => db.Set<Stamp>().CountAsync(ct);
}

[Operation("probe.stamp_put", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts, Errors = ["stamp.refused"])]
[Quota("probe.stamps", By = QuotaBy.Subject, Limit = 2, WindowSeconds = 3600)]
public sealed record PutStamp(string Tenant, Guid Stamp, bool Fail = false) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>Puts a stamp, then sends another of the same quota while its own count is held.</summary>
[Operation("probe.stamp_put_twice", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
[Quota("probe.stamps", By = QuotaBy.Subject, Limit = 2, WindowSeconds = 3600)]
public sealed record PutStampTwice(string Tenant, Guid First, Guid Second) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.stamp_count", "member", Summary = "Counts the stamps.")]
[Cached(Seconds = 60)]
[Quota("probe.lookups", By = QuotaBy.Scope, Limit = 2, WindowSeconds = 3600)]
public sealed record CountStamps(string Tenant) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("probe.stamp_count_uncounted", "member", Summary = "Counts the stamps, counted when it can be.")]
[Quota("probe.lookups_allowed", By = QuotaBy.Subject, Limit = 5, WindowSeconds = 3600, WhenUncounted = Uncounted.Allow)]
public sealed record CountStampsUncounted(string Tenant) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class PutStampHandler(IStamps stamps) : IOperationHandler<PutStamp, Unit>
{
    public Task<Result<Unit>> HandleAsync(PutStamp operation, OperationContext context, CancellationToken ct)
    {
        stamps.Add(new Stamp(operation.Stamp, operation.Tenant));
        return Task.FromResult(operation.Fail ? Error.Conflict("stamp.refused", "Refused after its count.") : Result<Unit>.Success(Unit.Value));
    }
}

internal sealed class PutStampTwiceHandler(IStamps stamps, Dispatcher dispatcher) : IOperationHandler<PutStampTwice, Unit>
{
    public async Task<Result<Unit>> HandleAsync(PutStampTwice operation, OperationContext context, CancellationToken ct)
    {
        stamps.Add(new Stamp(operation.First, operation.Tenant));
        return await dispatcher.SendAsync(new PutStamp(operation.Tenant, operation.Second), context.Principal, ct);
    }
}

internal sealed class CountStampsHandler(IStamps stamps) : IOperationHandler<CountStamps, int>
{
    public async Task<Result<int>> HandleAsync(CountStamps operation, OperationContext context, CancellationToken ct) => await stamps.CountAsync(ct);
}

internal sealed class CountStampsUncountedHandler(IStamps stamps) : IOperationHandler<CountStampsUncounted, int>
{
    public async Task<Result<int>> HandleAsync(CountStampsUncounted operation, OperationContext context, CancellationToken ct) => await stamps.CountAsync(ct);
}

/// <summary>Anyone signs up, in no scope; everything else is the tenant's.</summary>
internal sealed class QuotaAccess : IAccessPolicy
{
    private readonly TenantAccess _tenants = new();

    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
        request.Operation.Access == "anyone" && request.Scope.Unscoped ? ValueTask.FromResult<Error?>(null) : _tenants.AuthorizeAsync(request, ct);
}

/// <summary>An address, lower-cased by its parse: the value its quota counts is the one the app normalized.</summary>
[JsonConverter(typeof(ProbeAddressJson))]
[ValueObject(typeof(string), Format = "email")]
public sealed record ProbeAddress
{
    public ProbeAddress(string value) => Value = value.ToLowerInvariant();

    public string Value { get; }
}

public sealed class ProbeAddressJson : JsonConverter<ProbeAddress>
{
    public override ProbeAddress Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => new(reader.GetString()!);

    public override void Write(Utf8JsonWriter writer, ProbeAddress value, JsonSerializerOptions options) => writer.WriteStringValue(value.Value);
}

[Operation("probe.sign_up", "anyone", Unscoped = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Errors = ["sign_up.refused"])]
[Quota("probe.sign_ups", By = QuotaBy.Member, Member = nameof(Address), Limit = 2, WindowSeconds = 3600)]
public sealed record SignUpProbe([property: Personal] ProbeAddress Address, bool Fail = false) : IOperation<Unit>;

[Operation("probe.invitee_lookup", "member", Summary = "Looks up an invitee.")]
[Cached(Seconds = 60)]
[Quota("probe.invitee_lookups", By = QuotaBy.Member, Member = nameof(Invitee), Limit = 2, WindowSeconds = 3600)]
public sealed record LookUpInvitee(string Tenant, [property: Personal] string Invitee) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal static class LookupRuns
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> Runs = new(StringComparer.Ordinal);

    public static int Of(string tenant) => Runs.GetValueOrDefault(tenant);

    public static int Next(string tenant) => Runs.AddOrUpdate(tenant, 1, (_, n) => n + 1);
}

internal sealed class SignUpProbeHandler : IOperationHandler<SignUpProbe, Unit>
{
    public Task<Result<Unit>> HandleAsync(SignUpProbe operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult(operation.Fail ? Error.Conflict("sign_up.refused", "Refused after its count.") : Result<Unit>.Success(Unit.Value));
}

internal sealed class LookUpInviteeHandler : IOperationHandler<LookUpInvitee, int>
{
    public Task<Result<int>> HandleAsync(LookUpInvitee operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<int>>(LookupRuns.Next(operation.Tenant));
}
