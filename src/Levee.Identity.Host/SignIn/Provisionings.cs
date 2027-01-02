using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;

namespace Levee.Identity;

/// <summary>
/// The app's provisioning of each account's login of a scheme provisioned in a partition (<see cref="SignInMethods.Provisions{TOperation}"/>),
/// handed from Identity's attachment to the app's write: two transactions, the first leaving a row in
/// <c>identity.levee_provisionings</c> that the second's send answers. The send is done once for good under a claim of
/// Levee's own (<see cref="Dispatcher.SendOnceAsync"/>), so whichever path sends it (the sign-in, a link, the sweep),
/// however often, it makes one effect, and the row only says whether it still has to be sent.
/// </summary>
internal sealed partial class Provisionings(SignInMethods methods, Dispatcher dispatcher, LeveeUsersDb db, ExternalSchemes schemes, LoginEvidence answers, TimeProvider time,
    ILogger<Provisionings> log)
{
    /// <summary>The claim one account's login is provisioned under, whatever partition and operation it's sent with.</summary>
    public static string Once(string subject, string provider, string key) =>
        "provisioned:" + Base64Url(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{subject}\0{provider}\0{key}")));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>Whether <paramref name="scheme"/>'s logins are provisioned: the app provisions, and the scheme is bound to a partition.</summary>
    public bool Provisioned(OfferedScheme scheme) => methods.Provisioning is not null && scheme.Supplied?.Partition is not null;

    /// <summary>
    /// The account's login waiting on its provisioning, unless it was recorded before: in the caller's transaction where it
    /// has one (the attachment's), so the row is there exactly when the login is. <paramref name="address"/> is the email
    /// the provider's own answer said (<see cref="LoginEvidence.Said(string, System.Security.Claims.ClaimsPrincipal)"/>), the one
    /// the tenant's trust is asked about before the write.
    /// </summary>
    public Task HoldAsync(string subject, OfferedScheme scheme, string key, string? evidence, string? address, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"""
            insert into identity.levee_provisionings (subject, provider, provider_key, partition, evidence, address, attached_at)
            values ({subject}, {scheme.Name}, {key}, {scheme.Supplied!.Partition!}, {evidence}, {address}, {time.GetUtcNow()})
            on conflict do nothing
            """, ct);

    /// <summary>
    /// Whether the account's login is a way in as far as its provisioning goes: nothing waits for it, and a login of a scheme
    /// provisioned now was provisioned, since its next sign-in would wait on that first.
    /// </summary>
    public async Task<bool> SatisfiedAsync(string subject, OfferedScheme scheme, string key, CancellationToken ct)
    {
        if (methods.Provisioning is null)
        {
            return true;
        }
        var done = await db.Database.SqlQuery<bool>($"""
            select done_at is not null as "Value" from identity.levee_provisionings
            where subject = {subject} and provider = {scheme.Name} and provider_key = {key}
            """).ToListAsync(ct);
        return done is [var recorded] ? recorded : !Provisioned(scheme);
    }

    /// <summary>Whether the account's login has its row: a login attached before its scheme was provisioned has none yet.</summary>
    public async Task<bool> RecordedAsync(string subject, string provider, string key, CancellationToken ct) =>
        await db.Database.SqlQuery<bool>($"""
            select exists (select from identity.levee_provisionings where subject = {subject} and provider = {provider} and provider_key = {key}) as "Value"
            """).SingleAsync(ct);

    /// <summary>
    /// Sends the account's login's provisioning if it's waiting, as the system, in the partition and with the evidence its row
    /// first recorded: true when nothing waits now. Ordered against the login's removal: its row in Identity's store is held
    /// from the read that finds it the account's until what the send came to is recorded, so a login removed first is
    /// provisioned for no one, and one removed after waits for the record. A guest is provisioned only once it's promoted
    /// into itself, never while another's promotion could still take its credential. Nothing is written for an address
    /// the scheme's tenant doesn't vouch for now (<see cref="JudgedAsync"/>), though a write committed before is acknowledged.
    /// </summary>
    public async Task<ProvisionSent> SendAsync(string subject, string provider, string key, CancellationToken ct)
    {
        if (methods.Provisioning is not { } provisioner)
        {
            return ProvisionSent.Done;
        }
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var waiting = await db.Database.SqlQuery<Waiting>($"""
            select partition as "Partition", evidence as "Evidence", address as "Address" from identity.levee_provisionings
            where subject = {subject} and provider = {provider} and provider_key = {key} and done_at is null
            """).ToListAsync(ct);
        if (waiting is not [var row])
        {
            return ProvisionSent.Done;
        }
        var held = await db.Database.SqlQuery<string>($"""
            select l."UserId" as "Value" from identity."AspNetUserLogins" l
            where l."LoginProvider" = {provider} and l."ProviderKey" = {key} and l."UserId" = {subject}
            for key share
            """).ToListAsync(ct);
        if (held.Count == 0 || !await EstablishedAsync(subject, ct))
        {
            return ProvisionSent.Waiting;
        }
        var once = Once(subject, provider, key);
        var judged = await JudgedAsync(subject, provider, row, ct);
        if ((judged == ProvisionSent.Done ? Made(provisioner, subject, provider, key, row) : null) is not { } operation)
        {
            return await UnsentAsync(transaction, provisioner, subject, provider, key, row.Partition, once,
                judged == ProvisionSent.Done ? ProvisionSent.Waiting : judged, ct);
        }
        OnceSent sent;
        try
        {
            sent = await dispatcher.SendOnceAsync(operation, SignInCaller.Principal, row.Partition, once, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Refused before its claim was read, and the claim couldn't be read after: whether one committed is unknown.
            LogUnclaimed(log, e, subject, provider);
            return ProvisionSent.Waiting;
        }
        // Never burned: a provisioning's claim is sent until it commits.
        if (sent is OnceSent.Burned)
        {
            return ProvisionSent.Waiting;
        }
        if (sent is OnceSent.Failed failed)
        {
            LogFailed(log, provisioner.Operation.Name, subject, provider, failed.Error.Code, failed.Error.Message);
            // The app's own judgment of this sign-in (an address outside its tenant's domains): it waits, sent again at the next.
            return failed.Error.Kind == ErrorKind.Forbidden ? ProvisionSent.Refused : ProvisionSent.Waiting;
        }
        return await RecordedDoneAsync(transaction, provisioner, subject, provider, key, ct);
    }

    /// <summary>The app's write made from the login's first sign-in, or null where it threw or isn't the declared write in the row's partition.</summary>
    private IOperation<Unit>? Made(SignInMethods.Provisioner provisioner, string subject, string provider, string key, Waiting row)
    {
        try
        {
            var operation = provisioner.Make(new FirstSignIn(row.Partition, subject, key, SignInEvidence.Read(row.Evidence) ?? new ExternalSignIn(provider, [])));
            if (operation.GetType() == provisioner.Operation && ((IScopedOperation)operation).ScopeKey == row.Partition)
            {
                return operation;
            }
            LogMisplaced(log, provisioner.Operation.Name, provider, row.Partition);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // The app's own code, of one login: the rest of a sweep's still go.
            LogUnmade(log, e, provisioner.Operation.Name, subject, provider);
        }
        return null;
    }

    /// <summary>
    /// Nothing sent now: <paramref name="answer"/>, unless a send under the login's claim committed before and its
    /// acknowledgement was lost, which is recorded done whatever stopped this one.
    /// </summary>
    private async Task<ProvisionSent> UnsentAsync(IDbContextTransaction transaction, SignInMethods.Provisioner provisioner,
        string subject, string provider, string key, string partition, string once, ProvisionSent answer, CancellationToken ct)
    {
        bool claimed;
        try
        {
            claimed = await dispatcher.SentOnceAsync(SignInCaller.Principal, partition, once, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            LogUnclaimed(log, e, subject, provider);
            return ProvisionSent.Waiting;
        }
        return claimed ? await RecordedDoneAsync(transaction, provisioner, subject, provider, key, ct) : answer;
    }

    private async Task<ProvisionSent> RecordedDoneAsync(IDbContextTransaction transaction, SignInMethods.Provisioner provisioner,
        string subject, string provider, string key, CancellationToken ct)
    {
        try
        {
            // Done: what the provider said isn't kept past its one use.
            await db.Database.ExecuteSqlAsync($"""
                update identity.levee_provisionings set done_at = {time.GetUtcNow()}, evidence = null, address = null
                where subject = {subject} and provider = {provider} and provider_key = {key} and done_at is null
                """, ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbException e)
        {
            // Committed in the app and not recorded here: sent again, it's answered as done.
            LogUnrecorded(log, e, provisioner.Operation.Name, subject, provider);
            return ProvisionSent.Waiting;
        }
        return ProvisionSent.Done;
    }

    /// <summary>
    /// Whether the write may run: the scheme still resolves to its bound provider in the partition the login was recorded
    /// in, and where the app trusts its schemes to vouch for an email (<see cref="SignInMethods.EmailVouchedBy{TOperation}"/>),
    /// its trust read vouches now for the address that provider said at the login's attachment. A write that grants without
    /// asking would otherwise make an out-of-domain login a member, which a decision admitting members then signs in.
    /// </summary>
    private async Task<ProvisionSent> JudgedAsync(string subject, string provider, Waiting row, CancellationToken ct)
    {
        if (await PlacedAsync(subject, provider, row, ct) is not ProvisionSent.Done and var unplaced)
        {
            return unplaced;
        }
        if (methods.SuppliedVouches is not { } supplied)
        {
            // No trust declared: the app's write is the only judge of whom it provisions.
            return ProvisionSent.Done;
        }
        if (row.Address is not { } address)
        {
            LogUnjudged(log, subject, provider, "its provider said no email when it was attached");
            return ProvisionSent.Refused;
        }
        switch (await answers.TrustsAsync(supplied, provider, address, ct))
        {
            case true:
                // Read again after: a scheme of no partition's name has its trust read name the scheme alone, so the approval
                // is the recorded partition's tenant's only while the scheme was that tenant's on both sides of it. One named
                // by its partition is held there throughout: its trust read runs in it, and it's provisioned nowhere else.
                return await PlacedAsync(subject, provider, row, ct);
            case false:
                LogUnjudged(log, subject, provider, "its tenant doesn't vouch for the email its provider said");
                return ProvisionSent.Refused;
            default:
                return ProvisionSent.Waiting;
        }
    }

    /// <summary>Whether the scheme resolves now to its bound provider, provisioned in the partition the login was recorded in.</summary>
    private async Task<ProvisionSent> PlacedAsync(string subject, string provider, Waiting row, CancellationToken ct)
    {
        OfferedScheme? scheme;
        try
        {
            scheme = await schemes.SuppliedNowAsync(provider, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            LogUnresolved(log, e, subject, provider);
            return ProvisionSent.Waiting;
        }
        if (scheme is null)
        {
            LogUnjudged(log, subject, provider, "its scheme doesn't resolve now");
            return ProvisionSent.Waiting;
        }
        if (scheme.Supplied?.Partition != row.Partition)
        {
            LogUnjudged(log, subject, provider, $"its scheme isn't provisioned in {row.Partition} now");
            return ProvisionSent.Refused;
        }
        return ProvisionSent.Done;
    }

    /// <summary>
    /// No guest, or one promoted into itself and not removed: a live guest's credentials are its promotion's to keep or take. And
    /// no account ended, whose provisioning goes with its user as its finisher erases it.
    /// </summary>
    private async Task<bool> EstablishedAsync(string subject, CancellationToken ct) =>
        await db.Database.SqlQuery<bool>($"""
            select not exists (select from identity.levee_guests g
              where g.subject = {subject} and not (g.promoted_at is not null and g.member = g.subject and g.deleted_at is null))
              and not exists (select from identity.levee_account_endings e where e.subject = {subject}) as "Value"
            """).SingleAsync(ct);

    /// <summary>
    /// Each provisioning waiting past <see cref="SignInCaller.Settle"/> whose login its account still holds (a failed send, a
    /// stop between the attachment and the send, a refusal), sent again as <see cref="SendAsync"/> judges it; each visited
    /// once a sweep, one that fails waiting for the next. A login removed waits unvisited until it's attached again.
    /// </summary>
    public async Task RetryAsync(CancellationToken ct, int page = 100)
    {
        if (methods.Provisioning is null)
        {
            return;
        }
        var settled = time.GetUtcNow() - SignInCaller.Settle;
        await SweepPages.VisitAsync<Pending>(async (after, size, token) => await db.Database.SqlQuery<Pending>($"""
                select p.subject as "Subject", p.provider as "Provider", p.provider_key as "Key", p.attached_at as "AttachedAt"
                from identity.levee_provisionings p
                join identity."AspNetUserLogins" l on l."LoginProvider" = p.provider and l."ProviderKey" = p.provider_key and l."UserId" = p.subject
                where p.done_at is null and p.attached_at < {settled}
                  and (p.attached_at, p.subject, p.provider, p.provider_key)
                    > ({after?.AttachedAt ?? DateTimeOffset.UnixEpoch}, {after?.Subject ?? ""}, {after?.Provider ?? ""}, {after?.Key ?? ""})
                order by p.attached_at, p.subject, p.provider, p.provider_key limit {size}
                """).ToListAsync(token),
            // Even where its scheme no longer resolves: nothing's written then, but a write committed before is acknowledged.
            async (row, token) => await SendAsync(row.Subject, row.Provider, row.Key, token), page, ct);
    }

    private sealed record Waiting(string Partition, string? Evidence, string? Address);

    private sealed class Pending
    {
        public required string Subject { get; init; }

        public required string Provider { get; init; }

        public required string Key { get; init; }

        public required DateTimeOffset AttachedAt { get; init; }
    }

    [LoggerMessage(LogLevel.Error, "{Operation}, made for a {Provider} login's provisioning, isn't the declared operation in its partition {Partition}, so it isn't sent: "
        + "no one with that login is signed in until it is. Fix: make the declared operation, its ScopeKey first.Partition, o.SignIn.Provisions(first => new <YourProvision>(first.Partition, first.Subject)).")]
    private static partial void LogMisplaced(ILogger logger, string operation, string provider, string partition);

    [LoggerMessage(LogLevel.Error, "{Operation} for {Subject}'s {Provider} login couldn't be made from its first sign-in: o.SignIn.Provisions threw, so it isn't sent "
        + "and no one with that login is signed in until it is. Fix: make it from what every first sign-in carries, reading a claim the provider may leave out as optional.")]
    private static partial void LogUnmade(ILogger logger, Exception e, string operation, string subject, string provider);

    [LoggerMessage(LogLevel.Warning, "{Operation} for {Subject}'s {Provider} login answered {Code}: {Message}; it's sent again at their next sign-in and by the provider's sweep.")]
    private static partial void LogFailed(ILogger logger, string operation, string subject, string provider, string code, string message);

    [LoggerMessage(LogLevel.Warning, "{Subject}'s {Provider} login isn't provisioned, nothing written: {Why}. It's judged again at their next sign-in and by the provider's sweep.")]
    private static partial void LogUnjudged(ILogger logger, string subject, string provider, string why);

    [LoggerMessage(LogLevel.Warning, "{Subject}'s {Provider} login isn't provisioned, nothing written: its scheme couldn't be read. It's judged again at their next sign-in and by the provider's sweep.")]
    private static partial void LogUnresolved(ILogger logger, Exception e, string subject, string provider);

    [LoggerMessage(LogLevel.Warning, "Whether {Subject}'s {Provider} login was provisioned before couldn't be read; it's read again at their next sign-in and by the provider's sweep.")]
    private static partial void LogUnclaimed(ILogger logger, Exception e, string subject, string provider);

    [LoggerMessage(LogLevel.Warning, "{Operation} for {Subject}'s {Provider} login committed and wasn't recorded here; sent again, it's answered as done.")]
    private static partial void LogUnrecorded(ILogger logger, Exception e, string operation, string subject, string provider);
}

/// <summary>What sending an account's login's provisioning came to.</summary>
internal enum ProvisionSent
{
    /// <summary>Nothing waits: it's done, now or before, or the login isn't provisioned.</summary>
    Done,

    /// <summary>It waits: not sent, or not committed, or committed and not recorded here.</summary>
    Waiting,

    /// <summary>The app's write refused it (<see cref="ErrorKind.Forbidden"/>): nothing granted, and it waits for the next sign-in.</summary>
    Refused,
}
