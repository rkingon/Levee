using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Levee.Identity;

/// <summary>
/// The app's provisioning of each account's login of a scheme provisioned in a partition (<see cref="SignInMethods.Provisions{TOperation}"/>),
/// handed from Identity's attachment to the app's write: two transactions, the first leaving a row in
/// <c>identity.levee_provisionings</c> that the second's send answers. The send is done once for good under a claim of
/// Levee's own (<see cref="Dispatcher.SendOnceAsync"/>), so whichever path sends it (the sign-in, a link, the sweep),
/// however often, it makes one effect, and the row only says whether it still has to be sent.
/// </summary>
internal sealed partial class Provisionings(SignInMethods methods, Dispatcher dispatcher, LeveeUsersDb db, TimeProvider time, ILogger<Provisionings> log)
{
    /// <summary>The claim one account's login is provisioned under, whatever partition and operation it's sent with.</summary>
    public static string Once(string subject, string provider, string key) =>
        "provisioned:" + Base64Url(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{subject}\0{provider}\0{key}")));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>Whether <paramref name="scheme"/>'s logins are provisioned: the app provisions, and the scheme is bound to a partition.</summary>
    public bool Provisioned(OfferedScheme scheme) => methods.Provisioning is not null && scheme.Supplied?.Partition is not null;

    /// <summary>
    /// The account's login waiting on its provisioning, unless it was recorded before: in the caller's transaction where it
    /// has one (the attachment's), so the row is there exactly when the login is.
    /// </summary>
    public Task HoldAsync(string subject, OfferedScheme scheme, string key, string? evidence, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"""
            insert into identity.levee_provisionings (subject, provider, provider_key, partition, evidence, attached_at)
            values ({subject}, {scheme.Name}, {key}, {scheme.Supplied!.Partition!}, {evidence}, {time.GetUtcNow()})
            on conflict do nothing
            """, ct);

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
    /// into itself, never while another's promotion could still take its credential.
    /// </summary>
    public async Task<ProvisionSent> SendAsync(string subject, string provider, string key, CancellationToken ct)
    {
        if (methods.Provisioning is not { } provisioner)
        {
            return ProvisionSent.Done;
        }
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var waiting = await db.Database.SqlQuery<Waiting>($"""
            select partition as "Partition", evidence as "Evidence" from identity.levee_provisionings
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
        var first = new FirstSignIn(row.Partition, subject, key, SignInEvidence.Read(row.Evidence) ?? new ExternalSignIn(provider, []));
        IOperation<Unit> operation;
        try
        {
            operation = provisioner.Make(first);
            if (operation.GetType() != provisioner.Operation || ((IScopedOperation)operation).ScopeKey != row.Partition)
            {
                LogMisplaced(log, provisioner.Operation.Name, provider, row.Partition);
                return ProvisionSent.Waiting;
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // The app's own code, of one login: the rest of a sweep's still go.
            LogUnmade(log, e, provisioner.Operation.Name, subject, provider);
            return ProvisionSent.Waiting;
        }
        var sent = await dispatcher.SendOnceAsync(operation, SignInCaller.Principal, row.Partition, Once(subject, provider, key), ct);
        if (sent is OnceSent.Failed failed)
        {
            LogFailed(log, provisioner.Operation.Name, subject, provider, failed.Error.Code, failed.Error.Message);
            // The app's own judgment of this sign-in (an address outside its tenant's domains): it waits, sent again at the next.
            return failed.Error.Kind == ErrorKind.Forbidden ? ProvisionSent.Refused : ProvisionSent.Waiting;
        }
        try
        {
            // Done: what the provider said isn't kept past its one use.
            await db.Database.ExecuteSqlAsync($"""
                update identity.levee_provisionings set done_at = {time.GetUtcNow()}, evidence = null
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

    /// <summary>No guest, or one promoted into itself and not removed: a live guest's credentials are its promotion's to keep or take.</summary>
    private async Task<bool> EstablishedAsync(string subject, CancellationToken ct) =>
        await db.Database.SqlQuery<bool>($"""
            select not exists (select from identity.levee_guests g
              where g.subject = {subject} and not (g.promoted_at is not null and g.member = g.subject and g.deleted_at is null)) as "Value"
            """).SingleAsync(ct);

    /// <summary>
    /// Each provisioning waiting past <see cref="SignInCaller.Settle"/> whose login its account still holds (a failed send, a
    /// stop between the attachment and the send), sent now if its scheme still resolves to the one that holds it; each
    /// visited once a sweep, one that fails waiting for the next. A login removed waits unvisited until it's attached again.
    /// </summary>
    public async Task RetryAsync(ExternalSchemes schemes, CancellationToken ct, int page = 100)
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
            async (row, token) =>
            {
                if (await schemes.FindAsync(row.Provider, token) is { } scheme && await schemes.HolderAsync(scheme, row.Key, token) == row.Subject)
                {
                    await SendAsync(row.Subject, row.Provider, row.Key, token);
                }
            }, page, ct);
    }

    private sealed record Waiting(string Partition, string? Evidence);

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
