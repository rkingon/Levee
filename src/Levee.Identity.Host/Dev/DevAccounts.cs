using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Levee.Identity;

/// <summary>
/// The app's accounts as the dev provider's page offers them: each login of the scheme it stands in for, as the provider last
/// answered for it (its email, name and claims), kept in Identity's own token table beside the account as the login is added
/// or signs in, so a restart of the Host forgets no one the database still holds. Composed only where the dev provider is.
/// </summary>
internal sealed partial class DevAccounts(LeveeUsersDb db, DevSignIn provider, TimeProvider time, ILogger<DevAccounts> log)
{
    /// <summary>
    /// The token row's provider, as <c>levee.dev:</c> and the hex SHA-256 of the login's subject (a subject is as long as a
    /// row's provider may be), its name the scheme: one record per login.
    /// </summary>
    internal const string Kept = "levee.dev:";

    /// <summary>How many the page offers, the latest signed in first.</summary>
    internal const int Offered = 20;

    /// <summary>
    /// Who the provider answered as <paramref name="login"/> for <paramref name="scheme"/>, recorded against <paramref name="user"/>
    /// as the login is added or signs in; signed in by the real provider (a scheme <c>Identity:Dev:Real</c> names), what was
    /// recorded goes. A record that can't be written is logged, never a sign-in refused.
    /// </summary>
    public async Task KeepAsync(string user, string scheme, string login, CancellationToken ct)
    {
        var who = provider.Answered(scheme, login);
        try
        {
            if (who is null)
            {
                // One it stands in for but no longer remembers (answered before a restart) keeps what was kept.
                if (!provider.StandsIn(scheme))
                {
                    await ForgetAsync(db, user, scheme, login, ct);
                }
                return;
            }
            var record = JsonSerializer.Serialize(new Record(who.Email, who.Name, [.. who.Claims.Select(c => new[] { c.Key, c.Value })], time.GetUtcNow()));
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                insert into identity."AspNetUserTokens" ("UserId", "LoginProvider", "Name", "Value")
                values ({user}, {Kept} || encode(sha256(convert_to({login}, 'UTF8')), 'hex'), {scheme}, {record})
                on conflict ("UserId", "LoginProvider", "Name") do update set "Value" = excluded."Value"
                """, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            LogUnkept(log, e, scheme);
        }
    }

    /// <summary>What was kept for <paramref name="user"/>'s login, gone: the login removed, or signed in by the real provider.</summary>
    internal static Task ForgetAsync(LeveeUsersDb db, string user, string scheme, string login, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            delete from identity."AspNetUserTokens"
            where "UserId" = {user} and "LoginProvider" = {Kept} || encode(sha256(convert_to({login}, 'UTF8')), 'hex') and "Name" = {scheme}
            """, ct);

    /// <summary>
    /// The logins of <paramref name="scheme"/>, held under its binding as a sign-in finds them, each as recorded where its record
    /// still fits the page, else by its subject alone (a login from before records were kept): the latest signed in first;
    /// null where they couldn't be read.
    /// </summary>
    public async Task<IReadOnlyList<DevIdentity>?> ListAsync(OfferedScheme scheme, CancellationToken ct)
    {
        List<Row> rows;
        try
        {
            rows = await (scheme.Authority is { } issuer
            ? db.Database.SqlQuery<Row>($"""
                select l."ProviderKey" as "Key", t."Value" as "Value" from identity."AspNetUserLogins" l
                left join identity."AspNetUserTokens" t on t."UserId" = l."UserId" and t."Name" = l."LoginProvider"
                  and t."LoginProvider" = {Kept} || encode(sha256(convert_to(l."ProviderKey", 'UTF8')), 'hex')
                where l."LoginProvider" = {scheme.Name}
                  and exists (select 1 from identity.levee_external_schemes s where s.name = {scheme.Name} and s.issuer = {issuer})
                """)
            : db.Database.SqlQuery<Row>($"""
                select l."ProviderKey" as "Key", t."Value" as "Value" from identity."AspNetUserLogins" l
                left join identity."AspNetUserTokens" t on t."UserId" = l."UserId" and t."Name" = l."LoginProvider"
                  and t."LoginProvider" = {Kept} || encode(sha256(convert_to(l."ProviderKey", 'UTF8')), 'hex')
                where l."LoginProvider" = {scheme.Name}
                  and not exists (select 1 from identity.levee_external_schemes s where s.name = {scheme.Name})
                """)).ToListAsync(ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // The page still offers the people declared, those lately and a typed one.
            LogUnread(log, e, scheme.Name);
            return null;
        }
        return [.. rows.Select(r => Read(r.Key, r.Value)).OrderByDescending(r => r.At).ThenBy(r => r.Identity.Subject, StringComparer.Ordinal).Select(r => r.Identity)];
    }

    /// <summary>A login's record as the page holds what's typed, every claim of it or none: else its subject, exactly, and nothing it never said.</summary>
    private static (DevIdentity Identity, DateTimeOffset At) Read(string key, string? value)
    {
        try
        {
            if (value is not null && JsonSerializer.Deserialize<Record>(value) is { Claims: { } claims } kept && claims.All(c => c is [{ } _, { } _])
                && DevSignInPages.Person(kept.Email, key, kept.Name, [.. claims.Select(c => KeyValuePair.Create(c[0], c[1]))]) is ({ } who, _))
            {
                // The subject as the login holds it, whatever the page would trim from one typed.
                return (who with { Subject = key }, kept.At);
            }
        }
        catch (JsonException)
        {
        }
        return (new DevIdentity(key, null, key, []), DateTimeOffset.MinValue);
    }

    private sealed record Record(string? Email, string? Name, string[][]? Claims, DateTimeOffset At);

    private sealed class Row
    {
        public string Key { get; init; } = "";

        public string? Value { get; init; }
    }

    [LoggerMessage(LogLevel.Warning, "Who Levee's dev provider signed in with {Scheme} wasn't kept for its page, which offers the login by its subject alone.")]
    private static partial void LogUnkept(ILogger logger, Exception exception, string scheme);

    [LoggerMessage(LogLevel.Warning, "The app's accounts holding a {Scheme} login couldn't be read for Levee's dev provider's page, which offers the people declared and those lately.")]
    private static partial void LogUnread(ILogger logger, Exception exception, string scheme);
}
