using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Levee.Identity;

/// <summary>Who Levee's sign-in sends the app's operations as: the system, so the access policy grants it by name.</summary>
internal static class SignInCaller
{
    public const string Subject = "levee.identity";

    public static SystemPrincipal Principal { get; } = new(Subject);

    /// <summary>How long a send under a key is left to the request making it before the sweep sends it again.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromMinutes(5);

    // For a send between its check against the window and the dispatcher's own.
    private static readonly TimeSpan Margin = TimeSpan.FromMinutes(5);

    /// <summary>
    /// The shortest <see cref="LeveeOptions.IdempotencyKeyLifetime"/> under which a failed send is still answered as its first
    /// when the sweep comes for it: settled, then a whole sweep's interval, then the margin.
    /// </summary>
    public static TimeSpan ShortestLifetime => Settle + IdentitySweep.Every + Margin;

    /// <summary>How long after a send's first attempt another under its key is still answered as that first.</summary>
    public static TimeSpan ReplayWindow(LeveeOptions levee) => levee.IdempotencyKeyLifetime - Margin;
}

/// <summary>
/// Sends a code through the app's own operation, as the system: never with the code anywhere the audit keeps it whole. A send
/// that fails is logged and answered as one that didn't, so the page says the same either way.
/// </summary>
internal sealed partial class CodeDeliveries(SignInMethods methods, Dispatcher dispatcher, ILogger<CodeDeliveries> log)
{
    public async Task SendAsync(CodeChannel channel, SignInCode code, CancellationToken ct)
    {
        var delivery = (channel == CodeChannel.Email ? methods.Email : methods.Sms) ?? throw new InvalidOperationException($"No {channel} code is declared.");
        var operation = delivery.Make(code);
        if (SignInMethodsAtStart.Leaks(delivery, code.Address, code.Expires, operation) is { } why)
        {
            LogUnsent(log, delivery.Operation.Name, why);
            return;
        }
        var sent = await dispatcher.SendAsync(operation, SignInCaller.Principal, ct);
        if (!sent.IsSuccess)
        {
            LogFailed(log, delivery.Operation.Name, sent.Error.Code, sent.Error.Message);
        }
    }

    [LoggerMessage(LogLevel.Error, "A sign-in code wasn't sent: {Operation} {Why}.")]
    private static partial void LogUnsent(ILogger logger, string operation, string why);

    [LoggerMessage(LogLevel.Warning, "A sign-in code's send failed: {Operation} answered {Code}: {Message}")]
    private static partial void LogFailed(ILogger logger, string operation, string code, string message);
}

/// <summary>
/// A guest's promotion: the app's operation sent once in the guest's partition, as the system, under one idempotency key per
/// guest, so a second send inside the dispatcher's replay window answers the first. Past that window it's never sent again:
/// whether the first committed can't be known, and sending it again could undo what the member has changed since.
/// </summary>
internal sealed partial class GuestPromotions(SignInMethods methods, Dispatcher dispatcher, LeveeOptions levee, TimeProvider time, ILogger<GuestPromotions> log)
{
    public static string Key(string guest) => "levee.guest:" + guest;

    /// <summary>
    /// Decided longer ago than the dispatcher answers a send again from its first, or a promotion in place 0.14 decided and
    /// didn't finish (its send may have committed, and this release finishes none): never sent again, an operator's.
    /// </summary>
    public bool Stranded(GuestRow decided) =>
        decided.Member == decided.Subject || decided.DecidedAt is { } at && time.GetUtcNow() - at > SignInCaller.ReplayWindow(levee);

    /// <summary>
    /// Whether the guest's work now belongs to its member: sent and committed, or answered so by the replay; refused with nothing
    /// committed for it, known; or neither, so the decision stands.
    /// </summary>
    public async Task<PromotionSent> SendAsync(GuestRow decided, CancellationToken ct)
    {
        if (decided.Member is not { } member || decided.DecidedAt is not { } at)
        {
            return PromotionSent.Unknown;
        }
        // Judged before the promoter is: one withdrawn since leaves nothing to send it with either way.
        if (member == decided.Subject)
        {
            LogInPlace(log, decided.Subject);
            return PromotionSent.Stranded;
        }
        if (Stranded(decided))
        {
            LogStranded(log, decided.Subject, member);
            return PromotionSent.Stranded;
        }
        if (methods.Guest is not { } promoter)
        {
            return PromotionSent.Unknown;
        }
        var operation = promoter.Make(new GuestPromotion(decided.Subject, member));
        if (operation.GetType() != promoter.Operation || ((IScopedOperation)operation).ScopeKey != decided.Subject)
        {
            LogMisplaced(log, promoter.Operation.Name, decided.Subject);
            return PromotionSent.Unknown;
        }
        var (sent, nothing) = await dispatcher.SendKeyedAsync(operation, SignInCaller.Principal, Key(decided.Subject), decided.Subject, ct);
        if (sent.IsSuccess)
        {
            return PromotionSent.Moved;
        }
        LogFailed(log, promoter.Operation.Name, decided.Subject, sent.Error.Code, sent.Error.Message);
        return nothing ? PromotionSent.Refused : PromotionSent.Unknown;
    }

    [LoggerMessage(LogLevel.Error, "Guest {Guest}'s promotion to {Member} was decided longer ago than the dispatcher keeps its answer, so it isn't sent again: "
        + "whether it committed is for an operator to see (the guest's partition's members).")]
    private static partial void LogStranded(ILogger logger, string guest, string member);

    [LoggerMessage(LogLevel.Error, "Guest {Guest}'s promotion in place was decided by 0.14 and never finished, so it isn't sent: whether its send committed "
        + "is for an operator to see (the guest's partition), and the guest's row (identity.levee_guests) theirs to settle.")]
    private static partial void LogInPlace(ILogger logger, string guest);

    [LoggerMessage(LogLevel.Error, "{Operation}, made for guest {Guest}'s promotion, isn't the declared operation in the guest's own partition, so it isn't sent.")]
    private static partial void LogMisplaced(ILogger logger, string operation, string guest);

    [LoggerMessage(LogLevel.Warning, "{Operation} for guest {Guest} answered {Code}: {Message}")]
    private static partial void LogFailed(ILogger logger, string operation, string guest, string code, string message);
}

/// <summary>What sending a guest's promotion came to (<see cref="GuestPromotions.SendAsync"/>).</summary>
internal enum PromotionSent
{
    /// <summary>The work is the member's: committed, or answered so by the replay.</summary>
    Moved,

    /// <summary>The app's operation refused it, for a reason that won't pass, and nothing committed for it, by this send or one before.</summary>
    Refused,

    /// <summary>Neither is known: a failure that may pass, one that may have committed, or none sent. The decision stands.</summary>
    Unknown,

    /// <summary>
    /// Not sent: decided longer ago than the dispatcher keeps its answer, or in place by 0.14, so whether it committed is an
    /// operator's to see.
    /// </summary>
    Stranded,
}

/// <summary>
/// The operations sign-in sends, held as the Host starts: each in the catalog, the platform's own, handled, of the scope it's
/// sent in; a code's send never carrying the code where the audit keeps it whole.
/// </summary>
internal sealed class SignInMethodsAtStart(SignInMethods methods, IServiceProvider services, IOptions<AuthenticationOptions> authentication) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (methods.SecondFactor && !methods.Codes)
        {
            throw new InvalidOperationException(SignInChecks.SecondFactorWithoutCode.Format());
        }
        if (methods.Guest is not null && !methods.Codes && !methods.PasskeysDeclared)
        {
            throw new InvalidOperationException(SignInChecks.GuestsUnverifiable.Format());
        }
        if ((methods.SignOut is not null ? "o.SignIn.SignsOut" : methods.Guest is not null ? "o.SignIn.Guests" : null) is { } keyed
            && services.GetRequiredService<LeveeOptions>().IdempotencyKeyLifetime is var lifetime && lifetime < SignInCaller.ShortestLifetime)
        {
            throw new InvalidOperationException(SignInChecks.LifetimeTooShort.Format(lifetime, keyed, SignInCaller.ShortestLifetime));
        }
        // The composition's own schemes, never a registry the app could add to: the start sends none of the app's reads.
        var offered = authentication.Value.Schemes.Where(s => !string.IsNullOrEmpty(s.DisplayName)).Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
        if (methods.ExternalDeclared && methods.Source is null && offered.Count == 0)
        {
            throw new InvalidOperationException(SignInChecks.ExternalWithoutScheme.Format());
        }
        using (var scope = services.CreateScope())
        {
            if (scope.ServiceProvider.GetService<ILookupNormalizer>() is { } normalizer && normalizer.GetType() != typeof(UpperInvariantLookupNormalizer))
            {
                throw new InvalidOperationException(SignInChecks.NormalizerReplaced.Format(normalizer.GetType().Name));
            }
        }
        foreach (var scheme in methods.Vouches.Keys)
        {
            if (!methods.ExternalDeclared || !offered.Contains(scheme))
            {
                throw new InvalidOperationException(SignInChecks.VouchUnoffered.Format(scheme));
            }
        }
        if (methods.SuppliedVouches is not null && methods.Source is null)
        {
            throw new InvalidOperationException(SignInChecks.VouchUnsupplied.Format());
        }
        var catalog = services.GetService<OperationCatalog>();
        var known = services.GetService<IServiceProviderIsService>();
        foreach (var (channel, delivery) in new[] { ("EmailCodes", methods.Email), ("SmsCodes", methods.Sms) })
        {
            if (delivery is null)
            {
                continue;
            }
            Held(catalog, known, delivery.Operation, $"o.SignIn.{channel}", "an internal operation of no one's scope, Unscoped = true", d => d.Unscoped && !d.Platform);
            if (Leaks(delivery, "someone@example.test", DateTimeOffset.UnixEpoch, delivery.Make(new("someone@example.test", "000000", DateTimeOffset.UnixEpoch))) is { } why)
            {
                throw new InvalidOperationException(SignInChecks.CodeUnsealed.Format(delivery.Operation.Name, channel, why));
            }
        }
        if (methods.Source is { } source)
        {
            if (methods.Localhost && services.GetService<IHostEnvironment>() is { } environment && !environment.IsDevelopment())
            {
                throw new InvalidOperationException(SignInChecks.LocalhostOutsideDevelopment.Format(environment.EnvironmentName));
            }
            // Asked wherever a scheme is needed, so a kept answer would outlive a provider withdrawn or replaced.
            Held(catalog, known, source.Operation, "o.SignIn.ExternalLogins", "an internal read, never [Cached]: of no one's scope, Unscoped = true, or an IScopedOperation in the scope its name says",
                d => !d.Platform && !d.CallerScoped && d.ReadOnly && d.Cached is null, source.Answer);
            if (source.Listed is { } listed)
            {
                Held(catalog, known, listed, "o.SignIn.ExternalLogins", "an internal read of no one's scope, Unscoped = true, never [Cached]",
                    d => d.Unscoped && !d.Platform && d.ReadOnly && d.Cached is null, typeof(IReadOnlyList<string>));
            }
        }
        if (methods.Router is { } router)
        {
            if (!methods.ExternalDeclared || !methods.Codes)
            {
                throw new InvalidOperationException(SignInChecks.RouteWithoutWay.Format(router.Operation.Name));
            }
            // Asked at every code issued and redeemed, so a kept answer would outlive a route taken or withdrawn; of no one's
            // scope or every one's, since an address names no tenant until its route does.
            Held(catalog, known, router.Operation, "o.SignIn.RoutesAddresses", "an internal read of no one's scope or every one's, Unscoped = true or Platform = true, never [Cached]",
                d => (d.Unscoped || d.Platform) && d.ReadOnly && d.Cached is null, typeof(string));
        }
        if (methods.SuppliedVouches is { } vouch)
        {
            // Asked each time an address is read, so a kept answer would outlive a domain's trust withdrawn; and sent by the
            // system, which holds no parent's level.
            Held(catalog, known, vouch.Operation, "o.SignIn.EmailVouchedBy", "an internal read, never [Cached]: of no one's scope, Unscoped = true, or an IScopedOperation in the scope its scheme says",
                d => !d.Platform && !d.CallerScoped && d.Level == ScopeLevel.Partition && d.ReadOnly && d.Cached is null, typeof(bool));
        }
        if (methods.Guest is { } promoter)
        {
            Held(catalog, known, promoter.Operation, "o.SignIn.Guests", "an internal, idempotent write in the guest's partition, an IScopedOperation with Effects = Effects.Write, Idempotency = Idempotency.Idempotent",
                d => !d.Platform && !d.Unscoped && !d.CallerScoped && d.Effects.HasFlag(Effects.Write) && d.Idempotency == Idempotency.Idempotent);
        }
        if (methods.Provisioning is { } provisioner)
        {
            // Only a supplied scheme is bound to a partition.
            if (methods.Source is null)
            {
                throw new InvalidOperationException(SignInChecks.ProvisionsUnsupplied.Format());
            }
            Held(catalog, known, provisioner.Operation, "o.SignIn.Provisions", "an internal, idempotent write in the scheme's partition, an IScopedOperation with Effects = Effects.Write, Idempotency = Idempotency.Idempotent",
                d => !d.Platform && !d.Unscoped && !d.CallerScoped && d.Effects.HasFlag(Effects.Write) && d.Idempotency == Idempotency.Idempotent);
        }
        if (methods.Decider is { } decider)
        {
            // Asked at every issuance, so a kept answer would outlive the standing it read.
            Held(catalog, known, decider.Operation, "o.SignIn.Decides", "an internal read of no one's scope, Unscoped = true, never [Cached]",
                d => d.Unscoped && !d.Platform && d.ReadOnly && d.Cached is null, typeof(SignInAs));
        }
        if (methods.SignOut is { } signOut)
        {
            // Sent once per session under its key, so a confirmation asked again answers the first.
            Held(catalog, known, signOut.Operation, "o.SignIn.SignsOut", "an internal, idempotent write of no one's scope, Unscoped = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent",
                d => d.Unscoped && !d.Platform && d.Effects.HasFlag(Effects.Write) && d.Idempotency == Idempotency.Idempotent);
        }
        if (methods.ClientAdmission is { } admission)
        {
            // Asked for every token, in the client's own scope, so it reads that scope's standing as it is now.
            Held(catalog, known, admission.Operation, "AdmitsClients", "an internal read in the client's scope, an IScopedOperation, never [Cached]",
                d => !d.Unscoped && !d.Platform && !d.CallerScoped && d.ReadOnly && d.Cached is null, typeof(bool));
        }
        if (methods.ParentClientAdmission is { } parents)
        {
            // Asked for every token, at the client's own parent, so it reads that organization's standing as it is now.
            Held(catalog, known, parents.Operation, "AdmitsParentClients", "an internal read at the parent's level, an IParentScopedOperation with Level = ScopeLevel.Parent, never [Cached]",
                d => d.Level == ScopeLevel.Parent && d.ReadOnly && d.Cached is null, typeof(bool));
        }
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>An operation Levee sends the app's (<paramref name="named"/> names it), in the catalog, handled, internal, and of the shape it's sent as.</summary>
    internal static void Held(OperationCatalog? catalog, IServiceProviderIsService? known, Type operation, string named, string shape, Func<OperationDescriptor, bool> fits,
        Type? result = null)
    {
        var descriptor = catalog?.Find(operation);
        var handled = known is null || known.IsService(typeof(IOperationHandler<,>).MakeGenericType(operation, result ?? typeof(Unit)));
        if (descriptor is null || !handled)
        {
            throw new InvalidOperationException(SignInChecks.OperationUnknown.Format(operation.Name, named, shape));
        }
        if (!descriptor.Internal || !fits(descriptor))
        {
            throw new InvalidOperationException(SignInChecks.OperationMisdeclared.Format(operation.Name, named, shape));
        }
    }

    /// <summary>
    /// Why <paramref name="operation"/> would keep its code where the audit keeps it whole, or null: made again for the same
    /// address with another code, it must read the same to the audit, so the code is in a <c>[Secret]</c> member alone.
    /// </summary>
    public static string? Leaks(SignInMethods.CodeDelivery delivery, string address, DateTimeOffset expires, IOperation<Unit> operation)
    {
        if (operation.GetType() != delivery.Operation)
        {
            return $"is made as {operation.GetType().Name}, not the declared {delivery.Operation.Name}";
        }
        var other = delivery.Make(new SignInCode(address, "999999", expires));
        var probe = delivery.Make(new SignInCode(address, "000000", expires));
        return LeveeJson.Redact(probe, delivery.Operation) == LeveeJson.Redact(other, delivery.Operation)
            && LeveeJson.Redact(operation, delivery.Operation) == LeveeJson.Redact(probe, delivery.Operation)
            ? null
            : "keeps the code in a member the audit records whole";
    }
}

internal static class SignInChecks
{
    private const string Area = "Security";

    public static readonly StartupCheck SecondFactorWithoutCode = new(Area,
        "AddLeveeIdentity declares a password's second factor and no code to send for it. "
        + "Fix: declare the code it sends, o.SignIn.Passwords(secondFactor: true).EmailCodes(code => new <YourSendCode>(code.Address, code.Code)).");

    public static readonly StartupCheck GuestsUnverifiable = new(Area,
        "AddLeveeIdentity declares guests and no way for one to verify who it is, so none could become a member. "
        + "Fix: declare passkeys or a code alongside them, o.SignIn.Passkeys().Guests(promotion => new <YourKeepGuestWork>(promotion.Partition, promotion.Member)).");

    public static readonly StartupCheck LocalhostOutsideDevelopment = new(Area,
        "AddLeveeIdentity's supplied external logins reach a provider on this machine (ReachesLocalhost(true)), and the environment is {0}: a tenant's provider "
        + "reaches no address of the platform's own outside Development. Fix: o.SignIn.ExternalLogins(...).ReachesLocalhost(builder.Environment.IsDevelopment()).");

    public static readonly StartupCheck ExternalWithoutScheme = new(Area,
        "AddLeveeIdentity declares external logins and the Host adds none, so the sign-in page would offer nothing. "
        + "Fix: add each on what AddLeveeIdentity answers, builder.Services.AddLeveeIdentity(builder.Configuration, builder.Environment, <YourSignIn>).AddGoogle(<YourGoogleOptions>); "
        + "or supply them as the app runs, o.SignIn.ExternalLogins(name => new <YourReadScheme>(name), (<YourProvider> provider) => new ExternalScheme(<YourName>, <YourDisplayName>, new Uri(<YourIssuer>), <YourClientId>)); or take ExternalLogins() out.");

    public static readonly StartupCheck ProvisionsUnsupplied = new(Area,
        "AddLeveeIdentity declares o.SignIn.Provisions and no external logins the app supplies, so no scheme is provisioned in a partition. "
        + "Fix: supply them, and answer each provisioned in its partition, o.SignIn.ExternalLogins(name => new <YourReadScheme>(name), (<YourProvider> provider) => "
        + "new ExternalScheme(<YourName>, <YourDisplayName>, new Uri(<YourIssuer>), <YourClientId>).ProvisionedIn(<YourPartition>)).Provisions(first => new <YourProvision>(first.Partition, first.Subject)); "
        + "or take Provisions out.");

    public static readonly StartupCheck NormalizerReplaced = new(Area,
        "The Host replaces Identity's ILookupNormalizer with {0}, and an address's account is found, claimed and held unique by Identity's own normalized form, which the Tool's LeveeIdentitySetup.PersonAsync and every Host compare alike. "
        + "Fix: take out the registration of {0}; Identity's UpperInvariantLookupNormalizer is the one sign-in compares by.");

    public static readonly StartupCheck VouchUnoffered = new(Area,
        "AddLeveeIdentity's o.SignIn.EmailVouchedBy(\"{0}\", ...) names no external login the sign-in page offers, so none would ever vouch for an address. "
        + "Fix: declare external logins and add the scheme it names, o.SignIn.ExternalLogins().EmailVouchedBy(\"{0}\", <YourVouchedEmail>) with "
        + "builder.Services.AddLeveeIdentity(builder.Configuration, builder.Environment, <YourSignIn>).AddGoogle(\"{0}\", <YourGoogleOptions>) or its provider's own, or take EmailVouchedBy out.");

    public static readonly StartupCheck RouteWithoutWay = new(Area,
        "AddLeveeIdentity's o.SignIn.RoutesAddresses(...) routes an address by {0}, and the Host declares no code to send it or no external login to route it to, so it would route nothing. "
        + "Fix: declare both beside it, o.SignIn.EmailCodes(code => new <YourSendCode>(code.Address, code.Code)).ExternalLogins(name => new <YourReadScheme>(name), (<YourProvider> provider) => new ExternalScheme(<YourName>, <YourDisplayName>, new Uri(<YourIssuer>), <YourClientId>)).RoutesAddresses(address => new {0}(address)); or take RoutesAddresses out.");

    public static readonly StartupCheck VouchUnsupplied = new(Area,
        "AddLeveeIdentity's o.SignIn.EmailVouchedBy(email, (scheme, address) => ...) trusts the schemes the app supplies, and it supplies none, so none would ever vouch for an address. "
        + "Fix: supply them, o.SignIn.ExternalLogins(name => new <YourReadScheme>(name), (<YourProvider> provider) => new ExternalScheme(<YourName>, <YourDisplayName>, new Uri(<YourIssuer>), <YourClientId>)); "
        + "or, for a scheme added at start, o.SignIn.ExternalLogins().EmailVouchedBy(\"<YourScheme>\", <YourVouchedEmail>).");

    public static readonly StartupCheck LifetimeTooShort = new(Area,
        "IdempotencyKeyLifetime is {0}, and {1} sends the app's operation under a key that sign-in's sweep sends again, every ten minutes, "
        + "while the dispatcher still answers it as its first: under {2}, a send that failed could pass that before a sweep comes, and never be sent. "
        + "Fix: keep the lifetime at {2} or more (24 hours by default), builder.Services.AddLeveeOperations(builder.Configuration, o => o.IdempotencyKeyLifetime = TimeSpan.FromHours(24)).");

    public static readonly StartupCheck OperationUnknown = new(Area,
        "{0}, named by {1}, isn't an operation of the catalog with a handler, so sign-in has nothing to send. "
        + "Fix: declare it in Contracts, [Operation(\"<your.name>\", \"<your-access>\", Internal = true)], {2}, and its handler in Application.");

    public static readonly StartupCheck OperationMisdeclared = new(Area,
        "{0}, named by {1}, isn't declared as sign-in sends it. Fix: declare it {2}, and grant it to the system principal "
        + "\"levee.identity\" in the access policy.");

    public static readonly StartupCheck CodeUnsealed = new(Area,
        "{0}, named by o.SignIn.{1}, {2}, so the audit would keep every code it sends. "
        + "Fix: carry the code in one member marked secret, public sealed record {0}(string To, [property: Secret] string Code), and put it nowhere else.");
}
