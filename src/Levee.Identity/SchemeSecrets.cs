using System.Linq.Expressions;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Levee.Identity;

public static partial class LeveeIdentityServiceCollectionExtensions
{
    /// <summary>
    /// Where a confidential supplied scheme's client secret is sealed (<see cref="ExternalScheme.Confidential"/>): in
    /// <paramref name="column"/> of the <typeparamref name="TRoot"/> whose key the scheme's name carries (<see cref="SchemeName.Of"/>'s,
    /// or the name itself), a [Credential] record holding the issuer it was entered for beside the secret. Levee reads it as the
    /// code is redeemed, in the scope the scheme's read ran in (for a name saying its partition, from that partition's own row
    /// in a table isolated by it), and sends it to that issuer's token endpoint alone, so the app writes nothing that opens it; an issuer changed
    /// since leaves it unopened until the tenant enters it again. The Composition's to call, since it names the Domain root.
    /// </summary>
    /// <param name="services">The app's services.</param>
    /// <param name="column">The root's sealed column: <c>r =&gt; r.Client</c>.</param>
    /// <param name="issuer">The credential's member holding the issuer it's for, exactly as the scheme's authority is answered.</param>
    /// <param name="secret">The credential's member holding the client secret, <c>[property: Secret]</c>.</param>
    public static IServiceCollection AddLeveeSchemeSecrets<TRoot, TCredential>(this IServiceCollection services, Expression<Func<TRoot, Sealed<TCredential>?>> column,
        Expression<Func<TCredential, string?>> issuer, Expression<Func<TCredential, string?>> secret)
        where TRoot : class
        where TCredential : class
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(column);
        ArgumentNullException.ThrowIfNull(issuer);
        ArgumentNullException.ThrowIfNull(secret);
        var kept = SchemeSecretsKept.Of(typeof(TRoot), typeof(TCredential), column, issuer, secret);
        if (services.Any(d => d.ServiceType == typeof(SchemeSecretsKept)))
        {
            throw new InvalidOperationException(SchemeSecretChecks.DeclaredTwice.Format());
        }
        services.AddSingleton(kept);
        services.TryAddSingleton<SchemeSecretOpener>();
        StartChecks.Add(services, SchemeSecretsAtStart.Instance);
        return services;
    }
}

/// <summary>Where a confidential supplied scheme's secret is sealed, as <c>AddLeveeSchemeSecrets</c> named it: each a member, never computed.</summary>
internal sealed record SchemeSecretsKept(Type Root, string Column, Type Credential, string Issuer, string Secret)
{
    public static SchemeSecretsKept Of(Type root, Type credential, LambdaExpression column, LambdaExpression issuer, LambdaExpression secret)
    {
        var slot = Property(column);
        if (slot is null || slot.PropertyType != typeof(Sealed<>).MakeGenericType(credential))
        {
            throw new ArgumentException(SchemeSecretChecks.ColumnNotSealed.Format(column, root.Name, credential.Name), nameof(column));
        }
        // Read from the opened record by name, never through the record's own code.
        var members = SealedPayload.Members(credential);
        var from = Property(issuer);
        if (from is null || members.All(m => m.Name != from.Name) || from.IsDefined(typeof(SecretAttribute), inherit: false))
        {
            throw new ArgumentException(SchemeSecretChecks.IssuerNotAMember.Format(issuer, credential.Name), nameof(issuer));
        }
        var key = Property(secret);
        if (key is null || members.All(m => m.Name != key.Name))
        {
            throw new ArgumentException(SchemeSecretChecks.SecretNotAMember.Format(secret, credential.Name), nameof(secret));
        }
        if (!key.IsDefined(typeof(SecretAttribute), inherit: false))
        {
            throw new ArgumentException(SchemeSecretChecks.SecretNotSecret.Format(credential.Name, key.Name), nameof(secret));
        }
        return new(root, slot.Name, credential, from.Name, key.Name);
    }

    /// <summary>
    /// The row a confidential scheme's name is the key of: the name itself, a Guid as <c>"D"</c> writes it, or the provider a
    /// <see cref="SchemeName"/> says; null for any other name.
    /// </summary>
    public static Guid? Key(string name) => Guid.TryParseExact(name, "D", out var key) && key.ToString("D") == name ? key : SchemeName.ProviderOf(name);

    private static PropertyInfo? Property(LambdaExpression selection) =>
        (selection.Body is UnaryExpression { NodeType: ExpressionType.Convert, Operand: var operand } ? operand : selection.Body)
            is MemberExpression { Member: PropertyInfo property, Expression: ParameterExpression on } && on == selection.Parameters[0] ? property : null;
}

/// <summary>
/// Opens a confidential scheme's secret for its code's redemption, and for nothing else: its row read in Levee's own unit as
/// sign-in, in the scope the scheme's read ran in, the table held and its isolation proven; opened under its row's slot; its
/// issuer the one the scheme answered; told to the app's <see cref="ICredentialOpenings"/>.
/// </summary>
internal sealed partial class SchemeSecretOpener(SchemeSecretsKept kept, Dispatcher dispatcher, CredentialOpeningsTold told, ILogger<SchemeSecretOpener> log,
    ISealedKeyRing? ring = null)
{
    public const string Action = "token";

    public async Task<Result<string>> OpenAsync(OfferedScheme scheme, CancellationToken ct)
    {
        if (scheme is not { Supplied.Confidential: true, Authority: { } issuer, Scope: { } scope } || SchemeSecretsKept.Key(scheme.Name) is not { } key)
        {
            return Refused(scheme.Name, "it wasn't resolved as a confidential scheme");
        }
        if (ring is not { Present: true } keys)
        {
            return Refused(scheme.Name, "the Host has no key ring to open it with (AddLeveePostgres registers Data Protection's)");
        }
        // A name saying its partition reads its row only where the table is isolated by it and the row is that partition's
        // exactly: in a shared table any tenant's name would read every tenant's row.
        var partition = SchemeName.PartitionOf(scheme.Name);
        var read = await dispatcher.InUnitOrRefusedAsync(scope, SignInCaller.Principal, $"the external scheme {scheme.Name}'s secret", async (services, token) =>
        {
            var rows = services.GetService<ISealedRows>() ?? throw new InvalidOperationException(SchemeSecretChecks.NoStore.Format(kept.Root.Name));
            var row = await rows.ReadAsync(kept.Root, kept.Column, key, token, owner: partition);
            return (Row: row, Opened: row.Ciphertext is { } ciphertext && row.Origin is null ? keys.Open(row.Slot.Purposes, ciphertext) : default);
        }, ct);
        if (!read.IsSuccess)
        {
            return Refused(scheme.Name, $"its row wasn't read ({read.Error.Code})");
        }
        var (found, open) = read.Value;
        var opened = partition is not null && !found.ByScope ? Refused(scheme.Name, $"its name says the partition {partition}, and {found.Slot.Table} isn't isolated by the scope it's read in")
            : found.Ciphertext is null ? Refused(scheme.Name, $"no secret is sealed on {found.Slot.Connection} where its read's scope sees it")
            : found.Origin is not null ? Refused(scheme.Name, $"{found.Slot.Connection} keeps a tenant's endpoint, whose origin it's held to instead of its issuer")
            : open.Outcome switch
            {
                SealedOutcome.Opened when open.Payload!.GetValueOrDefault(kept.Issuer) != issuer =>
                    Refused(scheme.Name, $"{found.Slot.Connection}'s secret was entered for another issuer than the one the scheme answers"),
                SealedOutcome.Opened when open.Payload!.GetValueOrDefault(kept.Secret) is not { } secret || string.IsNullOrWhiteSpace(secret) =>
                    Refused(scheme.Name, $"{found.Slot.Connection}'s credential has no {kept.Secret}"),
                SealedOutcome.Opened => Result<string>.Success(open.Payload![kept.Secret]!),
                SealedOutcome.Unreachable => Unavailable(scheme.Name, found.Slot, open.Failure),
                _ => Refused(scheme.Name, $"{found.Slot.Connection}'s secret doesn't open (its key gone from the ring, its ciphertext changed or copied from another row)", open.Failure),
            };
        if (found.Ciphertext is not null)
        {
            told.Tell(new CredentialOpening(found.Root, found.Slot.Schema, found.Slot.Table, found.Slot.Key, found.Slot.Column,
                opened.IsSuccess ? CredentialOpened.Opened : opened.Error.Code == LeveeErrors.ProviderCredentialUnavailable ? CredentialOpened.Unavailable : CredentialOpened.Unreadable,
                told.Time.GetUtcNow())
            {
                Scope = scope, Caller = SignInCaller.Principal, Provider = scheme.Name, Action = Action,
            });
        }
        return opened;
    }

    private Error Refused(string scheme, string why, Exception? failure = null)
    {
        LogRefused(log, failure, scheme, why);
        return Error.Forbidden(LeveeErrors.ProviderCredentialUnreadable, $"The external scheme {scheme}'s secret wasn't sent: {why}.");
    }

    private Error Unavailable(string scheme, SealedSlot slot, Exception? failure)
    {
        LogRefused(log, failure, scheme, $"the key ring couldn't reach the key {slot.Connection}'s secret is sealed under");
        return Error.Unavailable(LeveeErrors.ProviderCredentialUnavailable, $"The external scheme {scheme}'s secret wasn't sent: the key ring couldn't reach its key. It may be tried again.");
    }

    [LoggerMessage(LogLevel.Error, "The external scheme {Scheme}'s client secret wasn't sent, so no one signs in with it: {Why}. "
        + "Fix: the tenant enters its provider's client secret again, sealed for the issuer the scheme answers; it's never copied.")]
    private static partial void LogRefused(ILogger logger, Exception? exception, string scheme, string why);
}

/// <summary>Where the secrets are sealed, held as the Host starts: a sealed column of a table of the app's own, read by Levee's store.</summary>
internal sealed class SchemeSecretsAtStart : ILeveeStartCheck
{
    public static readonly SchemeSecretsAtStart Instance = new();

    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        var kept = services.GetRequiredService<SchemeSecretsKept>();
        IReadOnlyList<string> problems = services.GetService<SignInMethods>()?.Source is null ? [SchemeSecretChecks.NoSource.Format(kept.Root.Name)]
            : services.GetService<ISealedRows>() is not { } rows ? [SchemeSecretChecks.NoStore.Format(kept.Root.Name)]
            : rows.Unmapped(kept.Root, kept.Column) is { } context ? [SchemeSecretChecks.Unmapped.Format(kept.Root.Name, kept.Column, context)]
            : [];
        return Task.FromResult(problems);
    }
}

internal static class SchemeSecretChecks
{
    private const string Area = "Security";

    public static readonly RunTimeCheck DeclaredTwice = new(Area,
        "AddLeveeSchemeSecrets is called twice, and a confidential scheme's secret is sealed in one place: its provider's row. "
        + "Fix: call it once, in the Composition, services.AddLeveeSchemeSecrets<<YourProviderRoot>, <YourClientCredential>>(r => r.<YourSecretColumn>, c => c.<YourIssuer>, c => c.<YourSecret>).");

    public static readonly RunTimeCheck ColumnNotSealed = new(Area,
        "AddLeveeSchemeSecrets names {0} as where the secret is sealed, which isn't one of {1}'s own Sealed<{2}> properties: Levee reads it from the row's own "
        + "column, never a value computed from it. Fix: name the property itself, r => r.<YourSecretColumn>.");

    public static readonly RunTimeCheck IssuerNotAMember = new(Area,
        "AddLeveeSchemeSecrets reads the issuer as {0}, which isn't one of {1}'s members, or is a [Secret]: the issuer the secret was entered for is read from "
        + "the opened record by name and compared with the scheme's. Fix: name the member itself, c => c.<YourIssuer>, a positional parameter of {1} that isn't [Secret].");

    public static readonly RunTimeCheck SecretNotAMember = new(Area,
        "AddLeveeSchemeSecrets reads the secret as {0}, which isn't one of {1}'s members: it's read from the opened record by name, never computed. "
        + "Fix: name the member itself, c => c.<YourSecret>, one of {1}'s positional parameters.");

    public static readonly RunTimeCheck SecretNotSecret = new(Area,
        "AddLeveeSchemeSecrets reads the secret from {0}.{1}, which isn't [Secret]: a client secret is never printed, answered or audited. "
        + "Fix: mark it, [property: Secret] string {1}, in {0}, the client's own [Credential] record.");

    public static readonly StartupCheck NoSource = new(Area,
        "AddLeveeSchemeSecrets says where the secrets of {0}'s providers are sealed, and AddLeveeIdentity supplies no scheme as it runs, so none is ever sent. "
        + "Fix: o.SignIn.ExternalLogins(name => new <YourReadScheme>(name), (<YourProvider> provider) => new ExternalScheme(<YourName>, <YourDisplayName>, new Uri(<YourIssuer>), <YourClientId>) {{ Confidential = <YourHasSecret> }}); or take AddLeveeSchemeSecrets out.");

    public static readonly StartupCheck NoStore = new(Area,
        "AddLeveeSchemeSecrets says the secrets are sealed on {0}, and the Host has no store of Levee's that reads a sealed column. "
        + "Fix: builder.Services.AddLeveePostgres<<YourDbContext>>(), the context mapping {0}.");

    public static readonly StartupCheck Unmapped = new(Area,
        "AddLeveeSchemeSecrets says the secrets are sealed in {0}.{1}, and {2} doesn't map {0} to one table of its own with {1} a sealed column of it, so none is ever read. "
        + "Fix: map {0} in {2}, a table of its own keyed by one Guid (the id the scheme's name carries), {1} its Sealed<<YourClientCredential>>? column.");
}
