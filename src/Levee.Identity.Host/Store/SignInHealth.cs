using Levee.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Levee.Identity;

/// <summary>
/// Readiness of sign-in: its store reached as the identity role, with what each of its pages and endpoints writes (Unhealthy:
/// a sign-in that needs it fails here), and its sweep's last turn (Degraded: upkeep every replica shares, so taking one out sweeps nothing).
/// </summary>
internal sealed class SignInHealthChecks : IPostConfigureOptions<HealthCheckServiceOptions>
{
    public void PostConfigure(string? name, HealthCheckServiceOptions options)
    {
        options.Registrations.Add(new HealthCheckRegistration(LeveeHealthChecks.Unique(options.Registrations.Select(r => r.Name), "Levee: sign-in's store"),
            services => ActivatorUtilities.CreateInstance<SignInStoreCheck>(services), HealthStatus.Unhealthy, tags: null, LeveeHealthChecks.Timeout));
        options.Registrations.Add(new HealthCheckRegistration(LeveeHealthChecks.Unique(options.Registrations.Select(r => r.Name), "Levee: sign-in's sweep"),
            services => ActivatorUtilities.CreateInstance<SweepCheck>(services), HealthStatus.Unhealthy, tags: null, LeveeHealthChecks.Timeout));
    }
}

internal sealed class SignInStoreCheck([FromKeyedServices(IdentitySchema.Login)] NpgsqlDataSource identity, SignInMethods methods,
    IOptions<Microsoft.AspNetCore.Identity.IdentityOptions> identityOptions, IServiceProvider services) : IHealthCheck
{
    // What a sign-in does as it happens: an account and its logins, a token, an authorization, a client's own row, a code
    // issued and redeemed; whether its account has ended, and at a sign-up where one ended still holds the address, that
    // account's rest erased first (AccountFinisher). A web's recorded refreshes are the sweep's alone to delete, so a sweep that
    // fails on one is its own check's to say.
    private static readonly (string Table, string[] Privileges)[] Always =
    [
        .. new[] { "AspNetUsers", "AspNetUserLogins", "OpenIddictApplications", "OpenIddictAuthorizations", "OpenIddictTokens", "levee_sign_in_codes" }
            .Select(t => (t, new[] { "SELECT", "INSERT", "UPDATE", "DELETE" })),
        ("levee_account_endings", ["SELECT", "UPDATE"]),
        ("levee_store_proofs", ["INSERT"]),
        .. new[] { "levee_sign_in_challenges", "levee_consent_requests", "levee_staff_choices" }.Select(t => (t, new[] { "SELECT", "DELETE" })),
    ];

    // Read for every external login, whose name a supplied provider may hold; added to by a supplied one's first.
    private static readonly (string Table, string[] Privileges) Held = ("levee_external_schemes", ["SELECT"]);

    private static readonly (string Table, string[] Privileges) Binds = ("levee_external_schemes", ["INSERT"]);

    private static readonly (string Table, string[] Privileges) Provisions = ("levee_provisionings", ["SELECT", "INSERT", "UPDATE"]);

    // A first-party client's challenge, begun, verified and redeemed as it signs in; its DELETE is the sweep's.
    private static readonly (string Table, string[] Privileges) Challenges = ("levee_sign_in_challenges", ["SELECT", "INSERT", "UPDATE"]);

    // Identity's own authenticator keeps an account's key among its tokens; an app's own provider keeps its state where it does.
    private static readonly (string Table, string[] Privileges) Authenticator = ("AspNetUserTokens", ["SELECT", "INSERT", "UPDATE", "DELETE"]);

    // What a staff member last granted a client: read by the consent page, written by Allow, forgotten by a revocation, swept with its client.
    private static readonly (string Table, string[] Privileges) StaffChoices = ("levee_staff_choices", ["SELECT", "INSERT", "UPDATE", "DELETE"]);

    private readonly (string Table, string[] Privileges)[] _needed =
        [
            .. Always,
            .. methods.ExternalDeclared ? new[] { Held } : [],
            .. methods.Source is null ? [] : new[] { Binds },
            .. methods.Provisioning is null ? [] : new[] { Provisions },
            .. methods.Codes ? new[] { Challenges } : [],
            .. services.GetService<LeveeIdentityOptions>()?.ThirdParty?.StaffConnections is null ? [] : new[] { StaffChoices },
            .. methods.SecondFactorProvider is { } provider && Accounts.IdentitysAuthenticator(identityOptions.Value, services, provider) ? new[] { Authenticator } : [],
        ];

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            // Each privilege apiece: Postgres answers a list by whether any one is held.
            await using var command = identity.CreateCommand($"""
                select case when not has_schema_privilege('{IdentitySchema.Name}', 'USAGE') then 'USAGE on schema {IdentitySchema.Name}' else
                  (select string_agg(format('%s on %s', p, t), ', ' order by t, p)
                   from unnest(@tables::text[], @privileges::text[]) g(t, p)
                   where to_regclass(format('{IdentitySchema.Name}.%I', t)) is null or not has_table_privilege(format('{IdentitySchema.Name}.%I', t), p)) end
                """);
            command.Parameters.AddWithValue("tables", _needed.SelectMany(n => n.Privileges.Select(_ => n.Table)).ToArray());
            command.Parameters.AddWithValue("privileges", _needed.SelectMany(n => n.Privileges).ToArray());
            return await command.ExecuteScalarAsync(cancellationToken) is string missing
                ? new HealthCheckResult(context.Registration.FailureStatus,
                    $"The identity role lacks {missing}, so a sign-in that needs it fails here. Fix: as the owner, LeveeIdentitySetup.Grants(<identity-role>) after sign-in's store is migrated.")
                : HealthCheckResult.Healthy();
        }
        // A timeout is ASP.NET's to answer, as it answers every check's.
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return new HealthCheckResult(context.Registration.FailureStatus, $"Sign-in's store isn't reached as the identity role ({e.GetType().Name}).", e);
        }
    }
}

/// <summary>Each turn of sign-in's sweep, as its loop ends it here: what its readiness check reads.</summary>
internal sealed class SweepTurns
{
    private readonly Lock _gate = new();

    private DateTimeOffset? _ended;

    private DateTimeOffset? _failed;

    /// <param name="swept">Whether it swept: false when another replica held the sweep, which says nothing of a failure here.</param>
    public void Returned(DateTimeOffset at, bool swept)
    {
        lock (_gate)
        {
            _ended = at;
            if (swept)
            {
                _failed = null;
            }
        }
    }

    public void Failed(DateTimeOffset at)
    {
        lock (_gate)
        {
            _ended = at;
            _failed = at;
        }
    }

    public (DateTimeOffset? Ended, DateTimeOffset? Failed) Last
    {
        get
        {
            lock (_gate)
            {
                return (_ended, _failed);
            }
        }
    }
}

internal sealed class SweepCheck(SweepTurns turns, HostStarted started, TimeProvider time) : IHealthCheck
{
    // Two turns missed: one may be running long, but a sweep that has ended nothing in two periods is stuck.
    internal static readonly TimeSpan Overdue = 2 * IdentitySweep.Every;

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var (ended, failed) = turns.Last;
        var now = time.GetUtcNow();
        return Task.FromResult(
            failed is { } at ? HealthCheckResult.Degraded($"Sign-in's sweep failed at {at:u} and hasn't swept since; it runs again every {IdentitySweep.Every.TotalMinutes:0} minutes.")
            : started.Past(Overdue, now) && (ended ?? started.At) is { } last && now - last >= Overdue
                ? HealthCheckResult.Degraded($"Sign-in's sweep hasn't ended a turn in {Overdue.TotalMinutes:0} minutes.")
            : HealthCheckResult.Healthy());
    }
}
