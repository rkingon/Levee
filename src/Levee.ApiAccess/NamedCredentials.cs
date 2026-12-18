using System.Runtime.CompilerServices;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.ApiAccess;

/// <summary>What every call naming a credential's target holds to before any SQL: the platform's operation, a write to change anything.</summary>
internal static class NamedCredential
{
    public static OperationContext Open(CurrentOperation current, string service, string what, CredentialTarget target, bool write)
    {
        var context = AmbientOperation.Current is OperationContext running && ReferenceEquals(running, current.Context)
            ? running
            : throw new InvalidOperationException(ApiKeyChecks.OutsideHandler.Format(what));
        if (!context.Scope.Platform || (write && !context.DeclaresWrite))
        {
            throw new InvalidOperationException(CredentialTargetChecks.OutsidePlatform.Format(context.Descriptor.Name, service, what, target, write ? " that writes" : "",
                write ? "name the target from a platform write, [Operation(..., Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]; "
                        + "a scope's own credentials are issued in its write, without naming it"
                    : "name the target from a platform operation, [Operation(..., Platform = true)]; a scope lists its own from its operation"));
        }
        return context;
    }

    /// <summary>
    /// The words a credential named by the platform is issued, as one issued in its scope is held: and never by a caller bound to a
    /// scope key, whose credential reaches nowhere else.
    /// </summary>
    public static Result<string[]> Issuable(IReadOnlyCollection<string> access, OperationContext context, OperationCatalog catalog, LeveeOptions options, string what) =>
        CredentialLimits.BoundTo(context.Principal).Any()
            ? Error.Forbidden(LeveeErrors.AccessBeyondIssuer, "The caller's credential is bound to one scope key, and names no credential anywhere.")
            : CredentialLimits.Issuable(access, context, catalog, options, what);

    /// <summary>Why a credential of <paramref name="kind"/> can't be bound at <paramref name="target"/>, or expire as asked; null where it can.</summary>
    public static Error? Unfit(ReceiptKind kind, CredentialTarget target, DateTimeOffset? expiresAt, DateTimeOffset now) => kind switch
    {
        ReceiptKind.ApiKey when target.ScopeKey is null => Error.Validation(LeveeErrors.InvalidInput, "A key is issued at a scope key, or a holder in one: a parent's credential is a registered client."),
        ReceiptKind.ApiKey when expiresAt is { } at && at <= now => Error.Validation(LeveeErrors.InvalidInput, "A key's expiry is in the future."),
        ReceiptKind.RegisteredClient when target.Holder is not null => Error.Validation(LeveeErrors.InvalidInput, "A registered client holds no holder: name its scope key or its parent."),
        ReceiptKind.RegisteredClient when expiresAt is not null => Error.Validation(LeveeErrors.InvalidInput, "A registered client doesn't expire: revoke it."),
        _ => null,
    };

    public static OperationContext Listing(OperationContext context, RunTimeCheck cached)
    {
        if (context.Descriptor.Cached is not null)
        {
            throw new InvalidOperationException(cached.Format(context.Descriptor.Name));
        }
        context.ReadsBeyondEveryPartition();
        return context;
    }
}

/// <summary>
/// Receipts through API access' functions, in the operation's own transaction: a platform write takes one for the staff person's
/// request, and that person, in their own session, redeems it into the credential, its secret made then and answered once.
/// </summary>
internal sealed class PostgresCredentialReceipts(DbContext db, CurrentOperation current, LeveeOptions options, OperationCatalog catalog, IServiceProvider services)
    : ICredentialReceipts
{
    /// <summary>How long a receipt waits for its redemption.</summary>
    internal static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    private string Schema => db.LeveeSchemaName();

    public async Task<Result<CredentialReceipt>> IssueAsync(ReceiptKind kind, CredentialTarget target, Guid request, IReadOnlyCollection<string> access,
        DateTimeOffset? expiresAt, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(access);
        var context = NamedCredential.Open(current, nameof(ICredentialReceipts), "take a receipt for a credential", target, write: true);
        if (NamedCredential.Unfit(kind, target, expiresAt, context.Now) is { } unfit)
        {
            return unfit;
        }
        var issuable = NamedCredential.Issuable(access, context, catalog, options, kind == ReceiptKind.ApiKey ? "A key" : "A client");
        if (!issuable.IsSuccess)
        {
            return issuable.Error;
        }
        var delegated = StaffDelegation.Of(context.Principal);
        // A connection its token didn't bind holds no consent a receipt could be held to.
        if (context.Principal is IStaffDelegatePrincipal && delegated is null)
        {
            return Error.Forbidden(LeveeErrors.AccessNotGranted, "The staff connection isn't bound to the consent its token carried.");
        }
        // Asked through a staff connection: its consent and grant held to the call's commit, so a revocation commits before (nothing
        // issued) or after the receipt is, never between.
        var connection = delegated is null ? null : services.GetService<IStaffStanding>();
        if (delegated is not null && (connection is null || !await connection.HoldsAsync(context.Principal.Subject, delegated, ct)))
        {
            return Ended(context.Descriptor.Name);
        }
        var row = await db.Database.SqlQuery<IssuedRow>(FormattableStringFactory.Create(
            $"select o_id as \"Id\", o_parent as \"Parent\", o_redeem_by as \"RedeemBy\" from {Schema}.levee_credential_receipt_issue({{0}}, {{1}}, {{2}}, {{3}}, {{4}}, {{5}}, {{6}}, {{7}}, {{8}}, {{9}}, {{10}}, {{11}}, {{12}})",
            context.NewId(), request, KindText(kind), target.ScopeKey, target.Holder, target.Parent, issuable.Value, expiresAt?.ToUniversalTime(), delegated?.Client,
            delegated?.Consent, delegated?.Grant, delegated?.Resource, Window)).SingleAsync(ct);
        // Its clock read again once issued: the issue may have waited on another of the same request past the connection's deadline.
        if (delegated is not null && !connection!.Still(context.Principal.Subject, delegated))
        {
            return context.RefuseOwn(Ended(context.Descriptor.Name));
        }
        return new CredentialReceipt(row.Id, kind, row.Parent is { } parent ? CredentialTarget.AtParent(parent) : target, issuable.Value, expiresAt, row.RedeemBy) { Client = delegated?.Client };
    }

    public async Task<IReadOnlyList<CredentialReceipt>> PendingAsync(CancellationToken ct)
    {
        var context = Own("list its receipts", write: false);
        if (!OnTheirPage(context.Principal))
        {
            return [];
        }
        context.ReadsBeyondEveryPartition();
        var rows = await db.Database.SqlQuery<ReceiptRow>(FormattableStringFactory.Create(
            $"select id as \"Id\", kind as \"Kind\", scope_key as \"ScopeKey\", holder as \"Holder\", parent as \"Parent\", access as \"Access\", "
            + $"expires_at as \"ExpiresAt\", client as \"Client\", redeem_by as \"RedeemBy\" from {Schema}.levee_credential_receipt_pending()")).ToListAsync(ct);
        return [.. rows.Select(r => new CredentialReceipt(r.Id, KindOf(r.Kind), TargetOf(r.ScopeKey, r.Holder, r.Parent), r.Access, r.ExpiresAt, r.RedeemBy) { Client = r.Client })];
    }

    public async Task<Result<RedeemedCredential>> RedeemAsync(Guid receipt, CancellationToken ct)
    {
        var context = Own("redeem a receipt", write: true);
        var unavailable = Error.NotFound(LeveeErrors.ReceiptUnavailable, "There's no receipt here the caller may redeem.");
        if (!OnTheirPage(context.Principal))
        {
            return unavailable;
        }
        var taken = await db.Database.SqlQuery<TakenRow>(FormattableStringFactory.Create(
            $"select kind as \"Kind\", scope_key as \"ScopeKey\", holder as \"Holder\", parent as \"Parent\", access as \"Access\", expires_at as \"ExpiresAt\", "
            + $"client as \"Client\", consent as \"Consent\", consent_grant as \"Grant\", consent_resource as \"Resource\" from {Schema}.levee_credential_receipt_take({{0}})", receipt)).ToListAsync(ct);
        if (taken is not [var row])
        {
            return unavailable;
        }
        // Asked through a staff connection: the consent it was asked under, and the staff grant behind it, still hold now.
        var asked = row.Consent is not null && row.Grant is { } grant && row.Resource is not null && row.Client is not null
            ? new StaffConsent(row.Consent, grant, row.Resource, row.Client) : null;
        var standing = row.Consent is null ? null : services.GetService<IStaffStanding>();
        if (row.Consent is not null && (standing is null || asked is null || !await standing.HoldsAsync(context.Principal.Subject, asked, ct)))
        {
            return unavailable;
        }
        // Its words were the delegate's to ask for as it asked: one an operation no longer declares, or now Levee's own, is no one's.
        var issuable = CredentialLimits.Issuable(row.Access, context, catalog, options, row.Kind == "key" ? "A key" : "A client");
        if (!issuable.IsSuccess)
        {
            return issuable.Error;
        }
        var kind = KindOf(row.Kind);
        var id = context.NewId();
        var (lead, publicId, secret, hash) = Minted(kind);
        var redeemed = await db.Database.SqlQuery<bool>(FormattableStringFactory.Create(
            $"select {Schema}.levee_credential_receipt_redeem({{0}}, {{1}}, {{2}}, {{3}}, {{4}}) as \"Value\"", receipt, id, lead, publicId, hash)).SingleAsync(ct);
        if (!redeemed)
        {
            return unavailable;
        }
        // Its clock read again once minted: the mint may have waited on its lead past the connection's deadline.
        return asked is not null && !standing!.Still(context.Principal.Subject, asked) ? context.RefuseOwn(unavailable) : new RedeemedCredential(kind, id, publicId, secret);
    }

    public async Task<bool> CancelAsync(Guid receipt, CancellationToken ct)
    {
        if (!OnTheirPage(Own("cancel a receipt", write: true).Principal))
        {
            return false;
        }
        return await db.Database.SqlQuery<bool>(FormattableStringFactory.Create($"select {Schema}.levee_credential_receipt_cancel({{0}}) as \"Value\"", receipt)).SingleAsync(ct);
    }

    private (string Lead, string PublicId, string Secret, byte[] Hash) Minted(ReceiptKind kind)
    {
        if (kind == ReceiptKind.ApiKey)
        {
            var lead = options.Leads.ApiKeys?.Current
                ?? throw new InvalidOperationException(CredentialLeadChecks.Undeclared.Format(nameof(ICredentialReceipts), CredentialLeads.ApiKey, nameof(CredentialLeads.ApiKeys)));
            var (prefix, key, hash) = ApiKeyText.Make(lead);
            return (lead, prefix, key, hash);
        }
        var clients = options.Leads.RegisteredClients?.Current
            ?? throw new InvalidOperationException(CredentialLeadChecks.Undeclared.Format(nameof(ICredentialReceipts), CredentialLeads.RegisteredClient, nameof(CredentialLeads.RegisteredClients)));
        var (clientId, clientSecret, clientHash) = ClientText.Make(clients);
        return (clients, clientId, clientSecret, clientHash);
    }

    /// <summary>
    /// A receipt is the person's own, on the Host's Credentials page alone, which sends for them only as they stand there now
    /// (freshly signed in, their account able to sign in, under a live staff grant): no other caller, staff or a credential or
    /// work restored from either, sees, takes or declines one.
    /// </summary>
    private static bool OnTheirPage(Principal principal) => principal is StaffSignedIn;

    private OperationContext Own(string what, bool write)
    {
        var context = AmbientOperation.Current is OperationContext running && ReferenceEquals(running, current.Context)
            ? running
            : throw new InvalidOperationException(ApiKeyChecks.OutsideHandler.Format(what));
        if (!context.Scope.Platform || (write && !context.DeclaresWrite))
        {
            throw new InvalidOperationException(CredentialTargetChecks.OutsidePlatform.Format(context.Descriptor.Name, nameof(ICredentialReceipts), what, "its own receipts",
                write ? " that writes" : "", "send Levee's own credential operations, from the Host's page"));
        }
        return context;
    }

    // As a revoked credential is answered.
    private static Error Ended(string operation) =>
        Error.Unauthenticated($"{operation} was sent through a staff connection that no longer holds (its consent or the grant behind it was revoked, or it ended): no receipt was taken.");

    private static string KindText(ReceiptKind kind) => kind == ReceiptKind.ApiKey ? "key" : "client";

    private static ReceiptKind KindOf(string kind) => kind == "key" ? ReceiptKind.ApiKey : ReceiptKind.RegisteredClient;

    private static CredentialTarget TargetOf(string? scopeKey, string? holder, string? parent) =>
        parent is not null ? CredentialTarget.AtParent(parent) : holder is not null ? CredentialTarget.HolderIn(scopeKey!, holder) : CredentialTarget.Scope(scopeKey!);

    private sealed class IssuedRow
    {
        public Guid Id { get; init; }
        public string? Parent { get; init; }
        public DateTimeOffset RedeemBy { get; init; }
    }

    private sealed class ReceiptRow
    {
        public Guid Id { get; init; }
        public string Kind { get; init; } = "";
        public string? ScopeKey { get; init; }
        public string? Holder { get; init; }
        public string? Parent { get; init; }
        public string[] Access { get; init; } = [];
        public DateTimeOffset? ExpiresAt { get; init; }
        public string? Client { get; init; }
        public DateTimeOffset RedeemBy { get; init; }
    }

    private sealed class TakenRow
    {
        public string Kind { get; init; } = "";
        public string? ScopeKey { get; init; }
        public string? Holder { get; init; }
        public string? Parent { get; init; }
        public string[] Access { get; init; } = [];
        public DateTimeOffset? ExpiresAt { get; init; }
        public string? Client { get; init; }
        public string? Consent { get; init; }
        public Guid? Grant { get; init; }
        public string? Resource { get; init; }
    }
}
