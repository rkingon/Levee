using System.Net;
using Levee.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sample.Adapters;

namespace Levee.IntegrationTests;

/// <summary>
/// A guest's write the platform admitted, ordered against the move of the guest's work: it commits before the move reads the
/// work, or it's refused, even under a promotion that moves the records present as it runs rather than the whole partition.
/// </summary>
public sealed partial class IdentityHostTests
{
    private static void MovesNotes(SignInMethods m) => Codes(m.Guests(p => new MoveGuestNotes(p.Partition, p.Member)));

    private static async Task<(HttpStatusCode Status, string Body)> NoteAsync(HttpClient api, string guest, string token, Guid id)
    {
        var (status, body) = await SendAsync(api, "notes.create", new { id, tenant = guest, text = "kept" }, token);
        return (status, body.ToString());
    }

    private static async Task<HashSet<Guid>> NotesInAsync(Database db, string partition)
    {
        await using var owner = new Npgsql.NpgsqlConnection(db.Owner);
        await owner.OpenAsync(Ct);
        await using var read = new Npgsql.NpgsqlCommand("select id from notes where tenant = $1", owner) { Parameters = { new() { Value = partition } } };
        await using var reader = await read.ExecuteReaderAsync(Ct);
        var ids = new HashSet<Guid>();
        while (await reader.ReadAsync(Ct))
        {
            ids.Add(reader.GetGuid(0));
        }
        return ids;
    }

    [Fact]
    public async Task A_guests_write_that_passed_its_authentication_before_the_move_and_reached_the_database_after_it_is_refused()
    {
        var db = await DatabaseAsync();
        var gate = new Outbox.Gate();
        await using var host = await HostAsync(db, MovesNotes, services: s => s.AddSingleton<IAccessPolicy>(new GatedNotes(new IdentityAccess(), gate)));
        using var api = Client(host);
        var (guest, guestToken) = await WebGuestTokenAsync(api, host);
        var since = Now();
        var person = Access(await CodeSignInAsync(Client(host), Address(), client: "funnel"));
        var first = Guid.CreateVersion7();
        Assert.Equal(HttpStatusCode.OK, (await NoteAsync(api, guest, guestToken, first)).Status);

        GatedNotes.Armed = guest;
        var late = NoteAsync(Client(host), guest, guestToken, Guid.CreateVersion7());
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        var merged = await MergeAsync(api, person, guestToken, guest, NewTransfer(), since);
        gate.Released.SetResult();
        var refused = await late;

        Assert.Equal((HttpStatusCode.OK, "True"), merged);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.Status);
        Assert.Equal([first], await NotesInAsync(db, guest));
        Assert.Equal([first], Outbox.MovedNotes[guest]);
        Assert.Equal(1L, await PromotionsCommittedAsync(db, guest));
    }

    [Fact]
    public async Task A_guests_write_in_its_transaction_as_the_move_begins_commits_first_and_the_move_takes_it()
    {
        var db = await DatabaseAsync();
        var gate = new Outbox.Gate();
        await using var host = await HostAsync(db, MovesNotes, services: s => s.AddScoped<IAdmission>(_ => new GatedNoteAdmission(gate)));
        using var api = Client(host);
        var (guest, guestToken) = await WebGuestTokenAsync(api, host);
        var since = Now();
        var person = Access(await CodeSignInAsync(Client(host), Address(), client: "funnel"));
        var (first, second) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        Assert.Equal(HttpStatusCode.OK, (await NoteAsync(api, guest, guestToken, first)).Status);

        GatedNoteAdmission.Armed = guest;
        var writing = NoteAsync(Client(host), guest, guestToken, second);
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        var merging = MergeAsync(Client(host), person, guestToken, guest, NewTransfer(), since);
        // The move waits on the write's turn, its lock asked for and not granted: nothing of it reads the guest's work meanwhile.
        for (var tries = 0; tries < 300 && await WaitingLocksAsync(db) == 0; tries++)
        {
            await Task.Delay(50, Ct);
        }
        var waited = (await WaitingLocksAsync(db), merging.IsCompleted);
        gate.Released.SetResult();
        var wrote = await writing;

        Assert.Equal((1L, false), waited);
        Assert.Equal(HttpStatusCode.OK, wrote.Status);
        Assert.Equal((HttpStatusCode.OK, "True"), await merging);
        Assert.Equal(new HashSet<Guid> { first, second }, await NotesInAsync(db, guest));
        Assert.Equal(new HashSet<Guid> { first, second }, Outbox.MovedNotes[guest]);
        Assert.Equal(1L, await PromotionsCommittedAsync(db, guest));
    }

    [Fact]
    public async Task A_guests_write_in_no_ones_scope_that_reached_the_database_after_the_move_is_refused_as_well()
    {
        var db = await DatabaseAsync();
        var gate = new Outbox.Gate();
        await using var host = await HostAsync(db, MovesNotes,
            services: s => s.AddSingleton<IAccessPolicy>(new GatedNotes(new IdentityAccess(), gate, "identity.guest_unscoped_write")));
        using var api = Client(host);
        var (guest, guestToken) = await WebGuestTokenAsync(api, host);
        var since = Now();
        var person = Access(await CodeSignInAsync(Client(host), Address(), client: "funnel"));

        GatedNotes.Armed = guest;
        var late = SendAsync(Client(host), "identity.guest_unscoped_write", new { }, guestToken);
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        var merged = await MergeAsync(api, person, guestToken, guest, NewTransfer(), since);
        gate.Released.SetResult();

        Assert.Equal((HttpStatusCode.OK, "True"), merged);
        Assert.Equal(HttpStatusCode.Unauthorized, (await late).Status);
    }

    [Fact]
    public async Task A_guests_write_sent_by_its_own_writes_handler_goes_in_its_senders_turn_while_the_move_waits()
    {
        var db = await DatabaseAsync();
        var gate = new Outbox.Gate();
        await using var host = await HostAsync(db, MovesNotes, services: s => s.AddScoped<IAdmission>(_ => new GatedNoteAdmission(gate, typeof(GuestNoteSent))));
        using var api = Client(host);
        var (guest, guestToken) = await WebGuestTokenAsync(api, host);
        var since = Now();
        var person = Access(await CodeSignInAsync(Client(host), Address(), client: "funnel"));
        var note = Guid.CreateVersion7();

        GatedNoteAdmission.Armed = guest;
        var writing = SendAsync(Client(host), "identity.guest_note_sent", new { tenant = guest, note }, guestToken);
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        var merging = MergeAsync(Client(host), person, guestToken, guest, NewTransfer(), since);
        for (var tries = 0; tries < 300 && await WaitingLocksAsync(db) == 0; tries++)
        {
            await Task.Delay(50, Ct);
        }
        Assert.Equal(1L, await WaitingLocksAsync(db));
        gate.Released.SetResult();
        // Its note, sent as a write of its own, never queues behind the move that waits on its sender.
        var wrote = await writing.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.Equal(HttpStatusCode.OK, wrote.Status);
        Assert.Equal((HttpStatusCode.OK, "True"), await merging);
        Assert.Equal([note], Outbox.MovedNotes[guest]);
    }

    /// <summary>The advisory locks asked for in the test's database and not granted: a move waiting on a guest's write.</summary>
    private static async Task<long> WaitingLocksAsync(Database db) =>
        (long)(await OwnerScalarAsync(db, $"select count(*) from pg_locks l join pg_database d on d.oid = l.database where l.locktype = 'advisory' and not l.granted and d.datname = '{db.Name}'"))!;

    /// <summary>How many of a guest's promotions committed, as the audit written in their transactions counts them.</summary>
    private static async Task<long> PromotionsCommittedAsync(Database db, string guest) =>
        (long)(await OwnerScalarAsync(db, $"select count(*) from levee_audit where operation = 'identity.move_guest_notes' and scope = '{guest}'"))!;
}

/// <summary>A guest's write in no one's scope: its turn against its move is its own, all the same.</summary>
[Operation("identity.guest_unscoped_write", "guest", Unscoped = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record GuestUnscopedWrite : IOperation<Unit>;

internal sealed class GuestUnscopedWriteHandler : IOperationHandler<GuestUnscopedWrite, Unit>
{
    public Task<Result<Unit>> HandleAsync(GuestUnscopedWrite operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

/// <summary>A guest's write whose handler sends its note as a write of its own, which commits on its own, in the sender's turn.</summary>
[Operation("identity.guest_note_sent", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record GuestNoteSent(string Tenant, Guid Note) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class GuestNoteSentHandler(Dispatcher dispatcher) : IOperationHandler<GuestNoteSent, Unit>
{
    public async Task<Result<Unit>> HandleAsync(GuestNoteSent operation, OperationContext context, CancellationToken ct)
    {
        var sent = await dispatcher.SendAsync(new Sample.Contracts.CreateNote(operation.Note, operation.Tenant, "sent"), context.Principal, ct);
        return sent.IsSuccess ? Unit.Value : sent.Error!;
    }
}

/// <summary>A guest's work moved as the records present when it runs: each note's id taken, then the member granted the partition.</summary>
[Operation("identity.move_guest_notes", "sign-in", Internal = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Errors = ["probe.work_refused"])]
public sealed record MoveGuestNotes(string Partition, string Member) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Partition;
}

internal sealed class MoveGuestNotesHandler(SampleDbContext db, IMemberships memberships) : IOperationHandler<MoveGuestNotes, Unit>
{
    public async Task<Result<Unit>> HandleAsync(MoveGuestNotes operation, OperationContext context, CancellationToken ct)
    {
        if (Outbox.RefusingMembers.ContainsKey(operation.Member))
        {
            return Error.Forbidden("probe.work_refused", "The app keeps none of a guest's work for this member.");
        }
        var present = await db.Database.SqlQuery<Guid>($"select id as \"Value\" from notes").ToListAsync(ct);
        await memberships.GrantAsync(operation.Member, ["owner"], ct);
        Outbox.MovedNotes[operation.Partition] = [.. present];
        Outbox.Promotions.AddOrUpdate($"{operation.Partition}->{operation.Member}", 1, (_, n) => n + 1);
        return Unit.Value;
    }
}

/// <summary>The app's policy, a guest's armed write held after it's authorized and before its transaction begins, until released.</summary>
internal sealed class GatedNotes(IAccessPolicy inner, Outbox.Gate gate, string operation = "notes.create") : IAccessPolicy
{
    public static volatile string? Armed;

    public async ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct)
    {
        if (request.Operation.Name == operation && request.Principal is Visitor { Subject: var guest } && Interlocked.CompareExchange(ref Armed, null, guest) == guest)
        {
            gate.Entered.TrySetResult();
            await gate.Released.Task.WaitAsync(ct);
        }
        return await inner.AuthorizeAsync(request, ct);
    }

    public ValueTask<bool> ListsAsync(Principal principal, OperationDescriptor operation, CancellationToken ct) => inner.ListsAsync(principal, operation, ct);
}

/// <summary>A guest's armed write held inside its transaction, as an admission reads, until released.</summary>
internal sealed class GatedNoteAdmission(Outbox.Gate gate, Type? held = null) : IAdmission
{
    public static volatile string? Armed;

    public async Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct)
    {
        if (operation.GetType() == (held ?? typeof(Sample.Contracts.CreateNote)) && context.Principal is Visitor { Subject: var guest }
            && Interlocked.CompareExchange(ref Armed, null, guest) == guest)
        {
            gate.Entered.TrySetResult();
            await gate.Released.Task.WaitAsync(ct);
        }
        return null;
    }
}
