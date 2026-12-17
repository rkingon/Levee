using System.Linq.Expressions;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Levee.Identity;

/// <summary>Where a confidential supplied scheme's secret is sealed: the Composition's to declare, since it names the Domain root.</summary>
public static class LeveeSchemeSecrets
{
    /// <summary>
    /// Where a confidential supplied scheme's client secret is sealed (<c>ExternalScheme.Confidential</c>): in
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
        // Opened by the Host side alone (AddLeveeIdentity), where a supplied scheme redeems its code.
        services.AddSingleton(kept);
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
        "AddLeveeSchemeSecrets says where the secrets of {0}'s providers are sealed, and the Host's sign-in supplies no scheme as it runs, so none is ever sent. "
        + "Fix: o.SignIn.ExternalLogins(name => new <YourReadScheme>(name), (<YourProvider> provider) => new ExternalScheme(<YourName>, <YourDisplayName>, new Uri(<YourIssuer>), <YourClientId>) {{ Confidential = <YourHasSecret> }}); or take AddLeveeSchemeSecrets out.");

    public static readonly StartupCheck NoStore = new(Area,
        "AddLeveeSchemeSecrets says the secrets are sealed on {0}, and the Host has no store of Levee's that reads a sealed column. "
        + "Fix: builder.Services.AddLeveePostgres<<YourDbContext>>(), the context mapping {0}.");

    public static readonly StartupCheck Unmapped = new(Area,
        "AddLeveeSchemeSecrets says the secrets are sealed in {0}.{1}, and {2} doesn't map {0} to one table of its own with {1} a sealed column of it, so none is ever read. "
        + "Fix: map {0} in {2}, a table of its own keyed by one Guid (the id the scheme's name carries), {1} its Sealed<<YourClientCredential>>? column.");
}
