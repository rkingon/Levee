using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Levee.Identity;

/// <summary>
/// A person's confirmed email and phone, as Identity keeps them, and each email a login's provider vouches for where the app
/// trusts that provider to (<see cref="SignInMethods.EmailVouchedBy"/>): never one given and not proved.
/// </summary>
internal sealed class IdentityVerifiedAddresses(UserManager<IdentityUser> users, LoginEvidence evidence) : IVerifiedAddresses
{
    public async Task<IReadOnlyList<VerifiedAddress>> OfAsync(VerifiedAddressRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await users.FindByIdAsync(request.Subject) is not { } user)
        {
            return [];
        }
        List<VerifiedAddress> verified = [];
        if (user is { EmailConfirmed: true, Email: { Length: > 0 } email })
        {
            verified.Add(new(email, AddressVerification.Confirmed));
        }
        if (user is { PhoneNumberConfirmed: true, PhoneNumber: { Length: > 0 } phone })
        {
            verified.Add(new(phone, AddressVerification.Confirmed));
        }
        verified.AddRange((await evidence.VouchedAsync(user.Id, ct)).Select(e => new VerifiedAddress(e, AddressVerification.Vouched)));
        return verified;
    }
}

/// <summary>
/// Who holds an address confirmed, as sign-in finds the account a code signs into: for the platform's own caller, from an
/// internal platform operation, never by an address only vouched for.
/// </summary>
internal sealed class IdentityAddressHolders(CurrentOperation current, UserManager<IdentityUser> users, AccountEndings endings) : IAddressHolders
{
    public async Task<string?> HolderAsync(string address, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(address);
        var context = AddressReads.Running(current, "IAddressHolders.HolderAsync");
        if (!context.Descriptor.Platform || !context.Descriptor.Internal || !AddressReads.Platforms(context.Principal))
        {
            throw new InvalidOperationException(AddressChecks.NotThePlatform.Format(context.Descriptor.Name,
                context.Descriptor is { Platform: true, Internal: true } ? $"as {context.Principal.GetType().Name}" : "from an operation not declared Platform = true, Internal = true"));
        }
        return Addresses.Classify(address) is var (channel, held) && await Accounts.HolderAsync(users, endings, channel, held, ct) is { } holder
            && Accounts.HeldAs(holder, channel, held)
            ? holder.Id
            : null;
    }
}

/// <summary>
/// A provider's answer for a login: each identity of its principal as its handler made it, claims and their issuers kept,
/// so the app's delegate reads it as it would have at the callback; null where its scheme vouches for nothing or it's too
/// large to keep. <see cref="IssuedAt"/> is when the provider's ticket was issued, which orders one answer against another.
/// </summary>
internal sealed record LoginAnswer(LoginAnswer.Identity[]? Identities, DateTimeOffset IssuedAt)
{
    /// <summary>Past this, serialized, an answer isn't kept (and vouches for nothing), so it never outgrows its cookie or its row.</summary>
    public const int Limit = 8 * 1024;

    internal sealed record Identity(string? AuthenticationType, string NameType, string RoleType, Held[] Claims);

    internal sealed record Held(string Type, string Value, string ValueType, string Issuer, string OriginalIssuer);

    public static Identity[]? Of(ClaimsPrincipal principal)
    {
        Identity[] identities = [.. principal.Identities.Select(i => new Identity(i.AuthenticationType, i.NameClaimType, i.RoleClaimType,
            [.. i.Claims.Select(c => new Held(c.Type, c.Value, c.ValueType, c.Issuer, c.OriginalIssuer))]))];
        return JsonSerializer.SerializeToUtf8Bytes(identities).Length <= Limit ? identities : null;
    }

    public static ClaimsPrincipal Principal(Identity[] identities) =>
        new(identities.Select(i => new ClaimsIdentity(
            i.Claims.Select(c => new Claim(c.Type, c.Value, c.ValueType, c.Issuer, c.OriginalIssuer)), i.AuthenticationType, i.NameType, i.RoleType)));
}

/// <summary>
/// The provider's last answer for each login, in <c>identity.levee_login_evidence</c>, and when the login was attached: kept
/// with the login row, so it ends with it, ordered by when the provider issued it, and judged by the app's delegate only
/// when an address is asked for, so what's vouched is the app's current trust applied to the provider's latest word.
/// </summary>
internal sealed partial class LoginEvidence(LeveeUsersDb db, SignInMethods methods, ExternalSchemes schemes, Dispatcher dispatcher, TimeProvider time,
    ILogger<LoginEvidence> log)
{
    /// <summary>
    /// The provider's answer for <paramref name="info"/>'s login: its claims where its scheme vouches and they fit, stamped
    /// with when the provider's ticket was issued; one whose issue isn't known keeps no claims, so it vouches for nothing.
    /// </summary>
    public LoginAnswer Answer(ExternalLoginInfo info) =>
        info.AuthenticationProperties?.IssuedUtc is { } issued
            ? new(Vouches(info) ? LoginAnswer.Of(info.Principal) : null, issued)
            : new(null, time.GetUtcNow());

    // A supplied scheme's proof carries the authority it was sent to; one added at start's carries none.
    private bool Vouches(ExternalLoginInfo info) =>
        methods.Vouches.ContainsKey(info.LoginProvider) || methods.SuppliedVouches is not null && ExternalSchemes.SentTo(info) is not null;

    /// <summary>
    /// <paramref name="login"/> just attached to <paramref name="subject"/>, in the caller's transaction: the answer it came with
    /// is its first, and only an answer issued after this moment refreshes it. The moment is kept even where no provider
    /// vouches (with no claims), so trust given later never takes an answer issued before this attachment as the login's.
    /// </summary>
    public Task AttachedAsync(string subject, UserLoginInfo login, LoginAnswer? answer, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        return db.Database.ExecuteSqlAsync($"""
            insert into identity.levee_login_evidence as e (login_provider, provider_key, claims, answered_at, attached_at)
            select l."LoginProvider", l."ProviderKey", {(answer is null ? null : Json(answer))}::jsonb, {answer?.IssuedAt ?? now}, {now}
            from identity."AspNetUserLogins" l
            where l."LoginProvider" = {login.LoginProvider} and l."ProviderKey" = {login.ProviderKey} and l."UserId" = {subject}
            on conflict (login_provider, provider_key) do update
            set claims = excluded.claims, answered_at = excluded.answered_at, attached_at = excluded.attached_at
            """, ct);
    }

    /// <summary>
    /// A sign-in with a login <paramref name="subject"/> holds: the provider's word kept if it's the latest, issued after
    /// the login was attached, while the login is still theirs. A ticket's issue time is whole seconds, so one in the same
    /// second as the answer kept or as the attachment can't be ordered against it: if they disagree, neither vouches until
    /// a later one. Where no provider vouches now, an answer already kept is still replaced, so trust given again starts
    /// from the provider's latest word.
    /// </summary>
    public async Task AnsweredAsync(string subject, ExternalLoginInfo info, CancellationToken ct)
    {
        var answer = Answer(info);
        var claims = Json(answer);
        try
        {
            if (methods.Vouching)
            {
                // A login attached before Levee kept attachments has no row: this answer makes one, and is its first.
                var made = await db.Database.ExecuteSqlAsync($"""
                    insert into identity.levee_login_evidence (login_provider, provider_key, claims, answered_at, attached_at)
                    select l."LoginProvider", l."ProviderKey", {claims}::jsonb, {answer.IssuedAt}, {time.GetUtcNow()} from identity."AspNetUserLogins" l
                    where l."LoginProvider" = {info.LoginProvider} and l."ProviderKey" = {info.ProviderKey} and l."UserId" = {subject}
                    on conflict (login_provider, provider_key) do nothing
                    """, ct);
                if (made > 0)
                {
                    return;
                }
            }
            await db.Database.ExecuteSqlAsync($"""
                update identity.levee_login_evidence e
                set claims = case
                      when {answer.IssuedAt} > e.answered_at and {answer.IssuedAt} > e.attached_at then {claims}::jsonb
                      when {claims}::jsonb is not distinct from e.claims then e.claims
                    end,
                    answered_at = {answer.IssuedAt}
                from identity."AspNetUserLogins" l
                where e.login_provider = {info.LoginProvider} and e.provider_key = {info.ProviderKey}
                  and l."LoginProvider" = e.login_provider and l."ProviderKey" = e.provider_key and l."UserId" = {subject}
                  and {answer.IssuedAt} >= e.answered_at and {answer.IssuedAt} >= date_trunc('second', e.attached_at)
                """, ct);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation)
        {
            // The login was removed meanwhile, and its answer with it.
        }
    }

    private static string? Json(LoginAnswer answer) => answer.Identities is null ? null : JsonSerializer.Serialize(answer.Identities);

    /// <summary>
    /// The emails <paramref name="subject"/>'s logins are vouched for, each judged now: a supplied scheme's (its name bound to
    /// an issuer) by the app's read for them all, while the source still answers that issuer; one added at start's by its own delegate.
    /// </summary>
    public async Task<IReadOnlyList<string>> VouchedAsync(string subject, CancellationToken ct)
    {
        if (!methods.Vouching)
        {
            return [];
        }
        var kept = await db.Database.SqlQuery<Kept>($"""
            select e.login_provider as "Provider", e.claims::text as "Claims",
              exists (select 1 from identity.levee_external_schemes s where s.name = e.login_provider) as "Supplied"
            from identity.levee_login_evidence e
            join identity."AspNetUserLogins" l on l."LoginProvider" = e.login_provider and l."ProviderKey" = e.provider_key
            where l."UserId" = {subject} and e.claims is not null
            """).ToListAsync(ct);
        List<string> vouched = [];
        foreach (var row in kept)
        {
            var email = row.Supplied
                ? methods.SuppliedVouches is { } supplied ? await SuppliedAsync(supplied, row, ct) : null
                : methods.Vouches.TryGetValue(row.Provider, out var vouch) ? Said(vouch, row) : null;
            if (email is not null)
            {
                vouched.Add(email);
            }
        }
        return vouched;
    }

    /// <summary>
    /// The email a supplied scheme's login says, as <see cref="SignInMethods.EmailVouchedBy{TOperation}"/> reads it from the
    /// provider's own principal and sign-in keeps it; null where it says none or the delegate threw.
    /// </summary>
    /// <summary>
    /// The email <paramref name="provider"/>, a scheme added at start, vouches for in <paramref name="principal"/>, its answer, by the
    /// app's trust as it is now; null where it trusts none, says none, or the delegate threw.
    /// </summary>
    public string? Vouched(string provider, ClaimsPrincipal principal)
    {
        if (!methods.Vouches.TryGetValue(provider, out var vouch))
        {
            return null;
        }
        try
        {
            return Addresses.Normalize(CodeChannel.Email, vouch(principal));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            LogVouchFailed(log, e, provider);
            return null;
        }
    }

    public string? Said(string provider, ClaimsPrincipal principal)
    {
        if (methods.SuppliedVouches is not { } supplied)
        {
            return null;
        }
        try
        {
            return Addresses.Normalize(CodeChannel.Email, supplied.Email(provider, principal));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            LogVouchFailed(log, e, provider);
            return null;
        }
    }

    private string? Said(Func<ClaimsPrincipal, string?> email, Kept row)
    {
        try
        {
            return Addresses.Normalize(CodeChannel.Email, email(LoginAnswer.Principal(JsonSerializer.Deserialize<LoginAnswer.Identity[]>(row.Claims) ?? [])));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            LogVouchFailed(log, e, row.Provider);
            return null;
        }
    }

    private async Task<string?> SuppliedAsync(SignInMethods.SuppliedVouch supplied, Kept row, CancellationToken ct)
    {
        if (Said(answer => supplied.Email(row.Provider, answer), row) is not { } email)
        {
            return null;
        }
        // The dispatcher refuses any send from a parent's write, the source's read as well: dropping the address there would
        // read as the provider's silence.
        if (AmbientOperation.Current is OperationContext { Scope.Parent: not null, Descriptor: { ReadOnly: false } writing })
        {
            throw new InvalidOperationException(SignInRunTime.VouchedInParentWrite.Format(writing.Name, supplied.Operation.Name));
        }
        bool resolves;
        try
        {
            resolves = await schemes.SuppliedNowAsync(row.Provider, ct) is not null;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // One login's read failing is that login vouching for nothing, never the person's other addresses unread.
            LogTrustThrew(log, e, supplied.Operation.Name, row.Provider);
            return null;
        }
        return resolves && await TrustsAsync(supplied, row.Provider, email, ct) == true ? email : null;
    }

    /// <summary>
    /// The app's trust read (<see cref="SignInMethods.EmailVouchedBy{TOperation}"/>) for <paramref name="email"/> said by a login of
    /// <paramref name="provider"/>, sent now as the system: null where it couldn't be made or read.
    /// </summary>
    public async Task<bool?> TrustsAsync(SignInMethods.SuppliedVouch supplied, string provider, string email, CancellationToken ct)
    {
        Result<bool> answered;
        try
        {
            var operation = supplied.Make(provider, email);
            if (operation?.GetType() != supplied.Operation)
            {
                LogTrustMisplaced(log, operation?.GetType().Name ?? "null", supplied.Operation.Name);
                return null;
            }
            // A scheme naming its tenant is trusted by that tenant alone: a read the app makes for another scope is refused before it runs.
            var trusted = await dispatcher.SendScopedAsync(operation, SignInCaller.Principal, ct, SchemeName.PartitionOf(provider));
            answered = trusted.IsSuccess ? trusted.Value.Value : trusted.Error;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            LogTrustThrew(log, e, supplied.Operation.Name, provider);
            return null;
        }
        if (!answered.IsSuccess)
        {
            LogTrustFailed(log, supplied.Operation.Name, provider, answered.Error.Code, answered.Error.Message);
            return null;
        }
        return answered.Value;
    }

    private sealed class Kept
    {
        public required string Provider { get; init; }

        public required string Claims { get; init; }

        public required bool Supplied { get; init; }
    }

    [LoggerMessage(LogLevel.Error, "EmailVouchedBy's delegate threw reading the {Scheme} login's answer, so that login vouches for nothing.")]
    private static partial void LogVouchFailed(ILogger logger, Exception exception, string scheme);

    [LoggerMessage(LogLevel.Error, "o.SignIn.EmailVouchedBy made {Made}, not the declared {Declared}, so no supplied login vouches for an email.")]
    private static partial void LogTrustMisplaced(ILogger logger, string made, string declared);

    [LoggerMessage(LogLevel.Error, "{Operation} threw for the {Scheme} login, so it vouches for nothing.")]
    private static partial void LogTrustThrew(ILogger logger, Exception exception, string operation, string scheme);

    [LoggerMessage(LogLevel.Warning, "{Operation} answered {Code} for the {Scheme} login, so it vouches for nothing: {Message}")]
    private static partial void LogTrustFailed(ILogger logger, string operation, string scheme, string code, string message);
}
