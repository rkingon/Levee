using System.Runtime.CompilerServices;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.Identity;

/// <summary>
/// What the identity provider's side (Levee.Identity.Host) answers an account's ending with: the proof that it reaches the store
/// the app's transaction does, and the finisher that erases the rest of the account once the ending has committed.
/// </summary>
internal interface IProviderEndings
{
    /// <summary>
    /// A fresh nonce for <paramref name="subject"/>'s ending, written and committed on the provider's own connection, for that
    /// ending to spend in the app's transaction within <see cref="IdentityModuleSchema.ProofLifetime"/>.
    /// </summary>
    Task<Guid> ProveAsync(string subject, CancellationToken ct);

    /// <summary>
    /// The rest of <paramref name="subject"/>'s ended account erased (its user, authorizations, tokens, consent requests, and the
    /// codes and verifications sent before it ended), once; nothing where it isn't ended. Safe to run again, and beside the sweep.
    /// </summary>
    Task FinishAsync(string subject, CancellationToken ct);

    /// <summary>
    /// What the provider's login lacks of what an ending's proof, its finisher and its sweep need, said as privileges on tables;
    /// null where it lacks nothing. Asked before anything is ended, so an ending that couldn't be finished changes nothing.
    /// </summary>
    Task<string?> MissingAsync(CancellationToken ct);
}

/// <summary>
/// The calling person's account ended in their own write (<see cref="ICallerAccount"/>): the caller judged a person ending their own,
/// then their memberships ended (core's, judged as the write commits), then the account (<see cref="PostgresAccountEndings"/>), and
/// once the write has committed the rest erased (<see cref="IProviderEndings.FinishAsync"/>; the sweep where that fails or never runs).
/// Whatever fails refuses the operation, so a handler that catches it commits nothing of it, a partition it ended first included.
/// </summary>
internal sealed class IdentityCallerAccount(DbContext db, CurrentOperation current, LeveeOptions options, PostgresAccountEndings endings,
    IUnitOfWorkFactory factory, IServiceProvider services) : ICallerAccount
{
    private static readonly TimeSpan FinishWait = TimeSpan.FromSeconds(30);

    private string Schema => db.LeveeSchemaName();

    public async Task JudgeAsync(CancellationToken ct)
    {
        var context = Running();
        try
        {
            await JudgedAsync(context, ct);
        }
        catch (Exception e)
        {
            Hold(context, e);
            throw;
        }
    }

    public async Task EndAsync(CancellationToken ct)
    {
        var context = Running();
        try
        {
            var provider = await JudgedAsync(context, ct);
            var subject = context.Principal.Subject;
            // Core's first: it takes each partition's and parent's turn before the subject's lock, the order every way a membership is
            // made takes them in; the identity provider's ending takes the subject's lock again, already held.
            await SubjectEndings.EndAsync(db, options.Roles.Top, ct);
            await endings.EndAsync(subject, ct);
            context.EndsAccount = true;
            SubjectEndings.AfterCommit(db, async () =>
            {
                // On the response's path, bounded: past it the sweep finishes what's left.
                using var bounded = new CancellationTokenSource(FinishWait);
                await provider.FinishAsync(subject, bounded.Token);
            });
        }
        catch (Exception e)
        {
            Hold(context, e);
            throw;
        }
    }

    private OperationContext Running() => AmbientOperation.Current is OperationContext running && ReferenceEquals(running, current.Context)
        ? running
        : throw new InvalidOperationException(AccountChecks.OutsideHandler.Format());

    private void Hold(OperationContext context, Exception e) =>
        context.Refuse(e is OperationRefusedException refused ? refused.Refusal
            : factory.Classify(e) ?? Error.Internal(System.Diagnostics.Activity.Current?.TraceId.ToHexString() ?? System.Diagnostics.ActivityTraceId.CreateRandom().ToHexString()));

    /// <summary>Everything about the caller and the deployment an ending can judge before it changes anything: reads alone, no lock.</summary>
    private async Task<IProviderEndings> JudgedAsync(OperationContext context, CancellationToken ct)
    {
        if (!context.DeclaresWrite)
        {
            throw new InvalidOperationException(AccountChecks.NotWrite.Format(context.Descriptor.Name));
        }
        if (NotThePerson(context) is { } who)
        {
            throw new OperationRefusedException(Error.Forbidden(LeveeErrors.AccountPersonOnly,
                $"An account is ended by its own person, signed in with their own token and sending the write themselves; {context.Descriptor.Name} was sent {who}, so nothing was ended."));
        }
        if (services.GetService<IProviderEndings>() is not { } provider)
        {
            throw new InvalidOperationException(AccountEndingChecks.NoProvider.Format(context.Descriptor.Name));
        }
        if (!await SubjectEndings.ExecutableAsync(db, LeveeSchema.AccountEndingFunctions(Schema)[0], ct))
        {
            throw new InvalidOperationException(PostgresChecks.AccountEndNotInstalled.Format(context.Descriptor.Name, Schema));
        }
        if (!await SubjectEndings.ExecutableAsync(db, IdentityModuleSchema.EndFunction(Schema), ct))
        {
            throw new InvalidOperationException(AccountEndingChecks.Older.Format(IdentityModuleSchema.Name, Schema, IdentityModuleSchema.Version));
        }
        if (await provider.MissingAsync(ct) is { } missing)
        {
            throw new InvalidOperationException(AccountEndingChecks.ProviderUngranted.Format(context.Descriptor.Name, missing));
        }
        return provider;
    }

    /// <summary>How the call was sent, where it isn't by the person themselves with their own token; null where it is.</summary>
    private static string? NotThePerson(OperationContext context)
    {
        var principal = context.Principal;
        return context switch
        {
            { PartOf: not null } => "from inside another operation",
            { Job: not null } => "as a job's or a process's run",
            _ when Dispatcher.Restored(principal) || Dispatcher.ConfinedTo(principal) is not null => "as a job's or a process's run",
            { Scope.Platform: true } => "across every scope (Platform = true)",
            _ when principal is JobPrincipal or SystemPrincipal or AnonymousPrincipal => $"as {principal.GetType().Name}, no person",
            _ when principal is IDelegatePrincipal or IParentDelegatePrincipal or IStaffDelegatePrincipal => "by a third-party client acting for them",
            _ when principal is IGuestPrincipal => "by a guest",
            _ when principal is IScopedPrincipal or IParentScopedPrincipal or IAccessLimitedPrincipal => "with a key or a client's credential",
            _ when Dispatcher.KindOf(principal) != SubjectKind.User => "by the platform's staff",
            _ when context.Proven is not { } proven || proven != principal.Subject => "without the person's own token, validated by Levee's sign-in for this very request",
            _ => null,
        };
    }
}

/// <summary>
/// A person's account ended in the operation's own transaction (decision 12 of the account's deletion): refused at every entry
/// point of the identity provider from its commit, rolled back with it. The person's own write alone; what judges that it is
/// theirs, and what else the write ends, is its caller's.
/// </summary>
internal sealed class PostgresAccountEndings(DbContext db, CurrentOperation current, IServiceProvider services)
{
    private string Schema => db.LeveeSchemaName();

    /// <summary>
    /// <paramref name="subject"/>'s account ended, in the running write's transaction, once the provider proves it reaches the
    /// store that transaction does; ended already, nothing more. Throws <see cref="InvalidOperationException"/>, nothing
    /// changed, outside a write's handler, without the provider's side, or where the store isn't the provider's, is older than
    /// this release, or holds no such account.
    /// </summary>
    public async Task EndAsync(string subject, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(subject);
        var context = AmbientOperation.Current is OperationContext running && ReferenceEquals(running, current.Context)
            ? running
            : throw new InvalidOperationException(AccountEndingChecks.OutsideHandler.Format());
        if (!context.DeclaresWrite)
        {
            throw new InvalidOperationException(AccountEndingChecks.NotWrite.Format(context.Descriptor.Name));
        }
        if (services.GetService<IProviderEndings>() is not { } provider)
        {
            throw new InvalidOperationException(AccountEndingChecks.NoProvider.Format(context.Descriptor.Name));
        }
        var function = IdentityModuleSchema.EndFunction(Schema);
        if (await db.Database.SqlQuery<string?>(FormattableStringFactory.Create($"select to_regprocedure('{function}')::text as \"Value\"")).SingleAsync(ct) is null)
        {
            throw new InvalidOperationException(AccountEndingChecks.Older.Format(IdentityModuleSchema.Name, Schema, IdentityModuleSchema.Version));
        }
        Guid proof;
        try
        {
            proof = await provider.ProveAsync(subject, ct);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UndefinedTable)
        {
            throw new InvalidOperationException(AccountEndingChecks.StoreOlder.Format(e.MessageText), e);
        }
        try
        {
            await db.Database.ExecuteSqlAsync(FormattableStringFactory.Create($"select {Schema}.levee_identity_account_end({{0}}, {{1}})", subject, proof), ct);
        }
        catch (PostgresException e) when (e.SqlState == IdentityModuleSchema.EndRefused)
        {
            throw new InvalidOperationException(e.Hint switch
            {
                IdentityModuleSchema.EndHint.StoreOlder => AccountEndingChecks.StoreOlder.Format(e.MessageText),
                IdentityModuleSchema.EndHint.NoAccount => AccountEndingChecks.NoAccount.Format(context.Descriptor.Name, subject),
                _ => AccountEndingChecks.Unproved.Format(subject),
            }, e);
        }
    }
}

internal static class AccountEndingChecks
{
    private const string Area = "Security";

    public static readonly RunTimeCheck OutsideHandler = new(Area,
        "An account's ending was asked for outside an operation's handler, where no unit of work holds it to a write. "
        + "Fix: end the account in the handler of the person's own write, awaited before it returns.");

    public static readonly RunTimeCheck NotWrite = new(Area,
        "{0} asked for an account's ending without declaring a write, and an ending commits with the write it's part of. "
        + "Fix: end the account from the person's own write (Effects = Effects.Write).");

    public static readonly RunTimeCheck NoProvider = new(Area,
        "{0} asked for an account's ending in a process without Levee.Identity's provider, which alone proves the app's transaction reaches its store. "
        + "Fix: end the account from an operation of the Host that composes Levee.Identity's sign-in.");

    public static readonly RunTimeCheck Older = new(Area,
        "An account's ending needs module {0}'s schema at version {2} in {1}, which hasn't been installed there. "
        + "Fix: run the Tool's migrations as the owner (ModuleSchemas installs the module's schema), then LeveeSchema.Grants(<YourAppRole>).");

    public static readonly RunTimeCheck StoreOlder = new(Area,
        "An account's ending found the identity provider's store older than this release ({0}). "
        + "Fix: run LeveeIdentitySetup.MigrateAsync(owner, ct) and LeveeIdentitySetup.Grants(\"identity\") in the Tool, then end the account again.");

    public static readonly RunTimeCheck NoAccount = new(Area,
        "{0} asked for the ending of {1}, which is no account of the identity provider's, so nothing was ended. "
        + "Fix: end the account of the person whose own write it is, context.Principal.Subject.");

    public static readonly RunTimeCheck ProviderUngranted = new(Area,
        "{0} ends its caller's account, and the identity login lacks {1}, which the ending's proof, its finisher or its sweep needs, so nothing was ended. "
        + "Fix: as the owner, run LeveeIdentitySetup.Grants(\"identity\") (the Tool's grants) after sign-in's store is migrated.");

    public static readonly RunTimeCheck Unproved = new(Area,
        "The account {0} wasn't ended, and nothing changed: the identity provider's proof wasn't in the store the app's transaction reaches. Either the app's "
        + "login (Postgres:Logins:app) and the identity login (Postgres:Logins:identity) reach different databases or servers, or the write held the proof past its five minutes. "
        + "Fix: point both logins at the one database that holds Levee's schema and the identity schema; where they already do, end the account in a write that doesn't wait that long before it.");
}
