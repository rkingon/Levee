using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Levee.EntityFrameworkCore;
using Levee.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.IntegrationTests;

/// <summary>
/// A person's write that judges the caller first (<see cref="ICallerAccount.JudgeAsync"/>) and only then acts at a vendor: every
/// refused caller and every deployment from before refused there, the vendor never reached and nothing changed, a handler that
/// catches it included; the person passing with nothing taken or written, so the ending is still theirs to send or not.
/// </summary>
public sealed partial class IdentityHostTests
{
    [Fact]
    public async Task Every_caller_but_the_person_is_refused_by_the_judgment_before_the_vendor_and_the_person_passes()
    {
        var db = await ClosingDatabaseAsync();
        await using var app = await HostAsync(db, m => { m.Passwords(); Guests(m); });
        using var http = Client(app);
        var (hal, token) = await CloserAsync(app, db, http, "hal.judged@example.test");
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();
        var client = (await TokenAsync(http, ("grant_type", "client_credentials"), ("client_id", "acme-live"), ("client_secret", "acme-live-secret")))
            .GetProperty("access_token").GetString();
        var platform = (await TokenAsync(http, ("grant_type", "client_credentials"), ("client_id", "backoffice"), ("client_secret", "backoffice-secret")))
            .GetProperty("access_token").GetString();
        using var visitor = Client(app);
        var guest = Access(await GuestAsync(visitor));
        var restored = new Person(hal);
        Dispatcher.Credit(restored, CredentialKind.Token);
        var confined = new Person(hal);
        Dispatcher.Confine(confined, new WorkScope(hal, ReadOnly: false));
        var vendor = Guid.CreateVersion7().ToString("N");

        var answers = new (string Who, HttpStatusCode Status, string? Code, string? Message)[]
        {
            Of("client", await SendAsync(http, "accounts.judge_mine", new { vendor }, client)),
            Of("platform", await SendAsync(http, "accounts.judge_mine", new { vendor }, platform)),
            Of("guest", await SendAsync(http, "accounts.judge_mine", new { vendor }, guest)),
            Of("sent", await SendAsync(http, "accounts.judge_mine_sent", new { vendor }, token)),
            Of("assistant", await AssistedAsync(http, token, "accounts.judge_mine", new { vendor })),
            Of("app-made", await dispatcher.SendAsync(new JudgeMine(vendor), new Person(hal), Ct)),
            Of("delegate", await dispatcher.SendAsync(new JudgeMineIn(hal, vendor), new Connector(hal, hal, "a-client", new HashSet<string> { "integration" }), Ct)),
            Of("staff", await dispatcher.SendAsync(new JudgeMine(vendor), new StaffMember(hal, "a-session"), Ct)),
            Of("key", await dispatcher.SendAsync(new JudgeMineIn("acme:live", vendor), new Integration("a-key", "acme:live", new HashSet<string> { "integration" }), Ct)),
            Of("job", await dispatcher.SendAsync(new JudgeMine(vendor), restored, Ct)),
            Of("process", await dispatcher.SendAsync(new JudgeMineIn(hal, vendor), confined, Ct)),
        };

        Assert.All(answers, a => Assert.Equal((a.Who, HttpStatusCode.Forbidden, LeveeErrors.AccountPersonOnly), (a.Who, a.Status, a.Code)));
        Assert.Contains("third-party client", answers.Single(a => a.Who == "delegate").Message, StringComparison.Ordinal);
        Assert.Contains("from inside another operation", answers.Single(a => a.Who == "sent").Message, StringComparison.Ordinal);
        Assert.DoesNotContain(vendor, ClosedVendors.Disconnected);
        Assert.Equal(Unchanged($"{hal}:owner"), await ClosedStateAsync(db, hal, hal));

        var passed = await SendAsync(http, "accounts.judge_mine", new { vendor }, token);

        Assert.True(passed.Status == HttpStatusCode.OK, passed.Body.ToString());
        Assert.Contains(vendor, ClosedVendors.Disconnected);
        Assert.Equal(Unchanged($"{hal}:owner"), await ClosedStateAsync(db, hal, hal));
    }

    [Fact]
    public async Task A_passed_judgment_takes_no_lock_and_writes_no_proof_and_the_account_goes_on()
    {
        var db = await ClosingDatabaseAsync();
        await using var app = await HostAsync(db);
        using var http = Client(app);
        var (ona, token) = await CloserAsync(app, db, http, "ona.judged@example.test");
        var name = Guid.CreateVersion7().ToString("N");
        var gate = ClosingGate.For(name);

        var judging = SendAsync(http, "accounts.judge_mine", new { vendor = name, gate = name }, token);
        await gate.Reached.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        bool free;
        await using (var owner = new Npgsql.NpgsqlConnection(db.Owner))
        {
            await owner.OpenAsync(Ct);
            await using var held = await owner.BeginTransactionAsync(Ct);
            // The lock an ending takes exclusively, polled: held shared by the judgment, it couldn't be taken here.
            await using var take = new Npgsql.NpgsqlCommand("select pg_try_advisory_xact_lock(hashtextextended('levee_account:' || $1, 0))", owner, held)
            {
                Parameters = { new() { Value = ona } },
            };
            free = (bool)(await take.ExecuteScalarAsync(Ct))!;
        }
        var proofs = await OwnerScalarAsync(db, $"select count(*) from identity.levee_store_proofs where subject = '{ona}'");
        gate.Released.TrySetResult();
        var judged = await judging;

        Assert.True(free);
        Assert.Equal(0L, proofs);
        Assert.True(judged.Status == HttpStatusCode.OK, judged.Body.ToString());
        Assert.Equal(Unchanged($"{ona}:owner"), await ClosedStateAsync(db, ona, ona));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(http, "identity.whoami", new { }, token)).Status);
        // The ending, sent after, is the person's as ever.
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(http, "accounts.close_all", new { account = ona }, token)).Status);
    }

    [Fact]
    public async Task A_judgment_refused_and_caught_commits_nothing_the_handler_did_before_it()
    {
        var db = await ClosingDatabaseAsync();
        await using var app = await HostAsync(db);
        using var http = Client(app);
        var (pia, token) = await CloserAsync(app, db, http, "pia.judged@example.test");
        var vendor = Guid.CreateVersion7().ToString("N");

        var assisted = await AssistedAsync(http, token, "accounts.judge_then", new { account = pia, vendor, @catch = true });
        await OwnerAsync(db, "revoke delete on identity.levee_consent_requests from identity");
        var ungranted = await SendAsync(http, "accounts.judge_then", new { account = pia, vendor, @catch = true }, token);
        await OwnerAsync(db, LeveeIdentitySetup.Grants("identity"));

        Assert.Equal((HttpStatusCode.Forbidden, LeveeErrors.AccountPersonOnly), (assisted.Item1, CodeOf(assisted)));
        Assert.True(ungranted.Status == HttpStatusCode.InternalServerError, ungranted.Body.ToString());
        Assert.DoesNotContain(vendor, ClosedVendors.Disconnected);
        // The rows the handler removed before judging are still there: the write committed nothing.
        Assert.Equal(Unchanged($"{pia}:owner"), await ClosedStateAsync(db, pia, pia));
    }

    [Fact]
    public async Task A_schema_or_grants_from_before_are_refused_by_the_judgment_before_the_vendor()
    {
        var db = await ClosingDatabaseAsync();
        await using var app = await HostAsync(db);
        using var http = Client(app);
        var (ray, token) = await CloserAsync(app, db, http, "ray.judged@example.test");
        var vendor = Guid.CreateVersion7().ToString("N");

        await OwnerAsync(db, "revoke execute on function levee_subject_end(text) from app");
        var ungranted = await SendAsync(http, "accounts.judge_then", new { account = ray, vendor }, token);
        await OwnerAsync(db, LeveeSchema.Grants("app"));
        await OwnerAsync(db, "revoke execute on function levee_identity_account_end(text, uuid) from app");
        var identityUngranted = await SendAsync(http, "accounts.judge_then", new { account = ray, vendor }, token);
        await OwnerAsync(db, LeveeSchema.Grants("app"));
        await OwnerAsync(db, "revoke delete on identity.levee_consent_requests from identity");
        var providerUngranted = await SendAsync(http, "accounts.judge_then", new { account = ray, vendor }, token);
        await OwnerAsync(db, LeveeIdentitySetup.Grants("identity"));
        await OwnerAsync(db, "drop function levee_subject_end(text)");
        var older = await SendAsync(http, "accounts.judge_then", new { account = ray, vendor }, token);

        Assert.True(ungranted.Status == HttpStatusCode.InternalServerError, ungranted.Body.ToString());
        Assert.True(identityUngranted.Status == HttpStatusCode.InternalServerError, identityUngranted.Body.ToString());
        Assert.True(providerUngranted.Status == HttpStatusCode.InternalServerError, providerUngranted.Body.ToString());
        Assert.True(older.Status == HttpStatusCode.InternalServerError, older.Body.ToString());
        Assert.DoesNotContain(vendor, ClosedVendors.Disconnected);
        Assert.Equal(Unchanged($"{ray}:owner"), await ClosedStateAsync(db, ray, ray));
    }

    [Fact]
    public async Task A_judgment_from_a_read_or_outside_a_handler_is_refused()
    {
        var db = await ClosingDatabaseAsync();
        await using var app = await HostAsync(db);
        using var http = Client(app);
        var (sol, token) = await CloserAsync(app, db, http, "sol.judged@example.test");
        var vendor = Guid.CreateVersion7().ToString("N");

        var read = await SendAsync(http, "accounts.judge_read", new { vendor }, token);
        using var scope = app.Services.CreateScope();
        var outside = await Assert.ThrowsAsync<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<ICallerAccount>().JudgeAsync(Ct));

        Assert.True(read.Status == HttpStatusCode.InternalServerError, read.Body.ToString());
        Assert.Equal(AccountChecks.OutsideHandler.Format(), outside.Message);
        Assert.DoesNotContain(vendor, ClosedVendors.Disconnected);
        Assert.Equal(Unchanged($"{sol}:owner"), await ClosedStateAsync(db, sol, sol));
    }

    [Fact]
    public async Task Where_no_one_is_signed_in_the_judgment_and_the_ending_are_refused_and_held_for_the_write()
    {
        foreach (var call in new Func<ICallerAccount, Task>[] { a => a.JudgeAsync(Ct), a => a.EndAsync(Ct) })
        {
            var current = new CurrentOperation();
            var context = new OperationContext(new Person("ada"),
                OperationDescriptor.Create<JudgeMine, Unit>("accounts.judge_mine", "Judges.", "signed-in", Levee.Effects.Write, Idempotency.Idempotent, platform: false, unscoped: true),
                new WorkScope(null, ReadOnly: false), DateTimeOffset.UtcNow);
            current.Context = context;

            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => call(new UnservedCallerAccount(current)));

            Assert.Equal(AccountChecks.Unserved.Format("accounts.judge_mine"), refused.Message);
            Assert.NotNull(context.Refused);
        }
    }
}

/// <summary>
/// A person's write that judges its caller, then acts at a vendor (<see cref="Vendor"/> recorded), held at a gate after where
/// asked.
/// </summary>
[Operation("accounts.judge_mine", "signed-in", Unscoped = true, Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record JudgeMine(string Vendor, string? Gate = null) : IOperation<Unit>;

internal sealed class JudgeMineHandler(ICallerAccount account) : IOperationHandler<JudgeMine, Unit>
{
    public async Task<Result<Unit>> HandleAsync(JudgeMine operation, OperationContext context, CancellationToken ct)
    {
        await account.JudgeAsync(ct);
        ClosedVendors.Disconnected.Add(operation.Vendor);
        await ClosingGate.PassAsync(operation.Gate, ct);
        return Unit.Value;
    }
}

/// <summary>The same, in a partition, by whoever its key lets in (a client, a delegate, a process).</summary>
[Operation("accounts.judge_mine_in", "integration", Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record JudgeMineIn(string Scope, string Vendor) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

internal sealed class JudgeMineInHandler(ICallerAccount account) : IOperationHandler<JudgeMineIn, Unit>
{
    public async Task<Result<Unit>> HandleAsync(JudgeMineIn operation, OperationContext context, CancellationToken ct)
    {
        await account.JudgeAsync(ct);
        ClosedVendors.Disconnected.Add(operation.Vendor);
        return Unit.Value;
    }
}

/// <summary>A person's write that sends the judging write from inside it; External, so what it sends is within what it declares.</summary>
[Operation("accounts.judge_mine_sent", "signed-in", Unscoped = true, Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record JudgeMineSent(string Vendor) : IOperation<Unit>;

internal sealed class JudgeMineSentHandler(Dispatcher dispatcher) : IOperationHandler<JudgeMineSent, Unit>
{
    public async Task<Result<Unit>> HandleAsync(JudgeMineSent operation, OperationContext context, CancellationToken ct)
    {
        var sent = await dispatcher.SendAsync(new JudgeMine(operation.Vendor), context.Principal, ct);
        return sent.IsSuccess ? Unit.Value : sent.Error;
    }
}

/// <summary>A read that asks for the judgment, which only a write may.</summary>
[Operation("accounts.judge_read", "signed-in", Unscoped = true)]
public sealed record JudgeRead(string Vendor) : IOperation<Unit>;

internal sealed class JudgeReadHandler(ICallerAccount account) : IOperationHandler<JudgeRead, Unit>
{
    public async Task<Result<Unit>> HandleAsync(JudgeRead operation, OperationContext context, CancellationToken ct)
    {
        await account.JudgeAsync(ct);
        ClosedVendors.Disconnected.Add(operation.Vendor);
        return Unit.Value;
    }
}

/// <summary>
/// The person's own tenant's write that removes its rows, then judges its caller, then acts at a vendor: a refusal caught where
/// asked, as a handler that swallows it would.
/// </summary>
[Operation("accounts.judge_then", "integration", Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record JudgeThen(string Account, string Vendor, bool Catch = false) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Account;
}

internal sealed class JudgeThenHandler(ICallerAccount account, Sample.Adapters.SampleDbContext db) : IOperationHandler<JudgeThen, Unit>
{
    public async Task<Result<Unit>> HandleAsync(JudgeThen operation, OperationContext context, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"delete from close_rows", ct);
        try
        {
            await account.JudgeAsync(ct);
        }
        catch (Exception) when (operation.Catch)
        {
            return Unit.Value;
        }
        ClosedVendors.Disconnected.Add(operation.Vendor);
        return Unit.Value;
    }
}
