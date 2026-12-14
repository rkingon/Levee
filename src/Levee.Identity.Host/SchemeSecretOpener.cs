using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Levee.Identity;

/// <summary>
/// Opens a confidential scheme's secret for its code's redemption, and for nothing else: its row read in Levee's own unit as
/// sign-in, in the scope the scheme's read ran in, the table held and its isolation proven; opened under its row's slot; its
/// issuer the one the scheme answered; told to the app's <see cref="ICredentialOpenings"/>.
/// </summary>
internal sealed partial class SchemeSecretOpener(Dispatcher dispatcher, CredentialOpeningsTold told, ILogger<SchemeSecretOpener> log,
    SchemeSecretsKept? declared = null, ISealedKeyRing? ring = null)
{
    public const string Action = "token";

    public async Task<Result<string>> OpenAsync(OfferedScheme scheme, CancellationToken ct)
    {
        // Registered with the Host side whether or not the Composition says where secrets are sealed (AddLeveeSchemeSecrets).
        if (declared is not { } kept)
        {
            return Refused(scheme.Name, "the app declares no column its secret is sealed in (AddLeveeSchemeSecrets)");
        }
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
        if (services.GetService<SchemeSecretsKept>() is not { } kept)
        {
            return Task.FromResult<IReadOnlyList<string>>([]);
        }
        IReadOnlyList<string> problems = services.GetService<SignInMethods>()?.Source is null ? [SchemeSecretChecks.NoSource.Format(kept.Root.Name)]
            : services.GetService<ISealedRows>() is not { } rows ? [SchemeSecretChecks.NoStore.Format(kept.Root.Name)]
            : rows.Unmapped(kept.Root, kept.Column) is { } context ? [SchemeSecretChecks.Unmapped.Format(kept.Root.Name, kept.Column, context)]
            : [];
        return Task.FromResult(problems);
    }
}

