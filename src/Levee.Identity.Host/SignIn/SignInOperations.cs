using System.Text.Json;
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
    public const string Subject = IdentitySender.Subject;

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
/// that fails is logged and answered as one that didn't, so the page says the same either way. Where the app's vendor makes the
/// code, it's asked to send one, and asked again about what a person typed.
/// </summary>
internal sealed partial class CodeDeliveries(SignInMethods methods, Dispatcher dispatcher, SignInCodeStore codes, TimeProvider time, ILogger<CodeDeliveries> log)
{
    /// <summary>How long a vendor is waited for: its answer is kept whether or not the browser still waits, so never forever.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private const int LongestReference = 512;

    public Task SendAsync(CodeChannel channel, IssuedCode issued, CancellationToken ct) => methods.Delivery(channel) switch
    {
        SignInMethods.LeveeCodes levees => SendAsync(levees, new SignInCode(issued.Address, issued.Code!, issued.Expires), ct),
        SignInMethods.VendorCodes vendors => AskAsync(vendors, issued),
        _ => throw new InvalidOperationException($"No {channel} code is declared."),
    };

    private async Task AskAsync(SignInMethods.VendorCodes vendors, IssuedCode issued)
    {
        using var patience = new CancellationTokenSource(Patience, time);
        try
        {
            var operation = vendors.Ask(new SignInCodeAsk(issued.Challenge, issued.Address, issued.Expires));
            if (operation.GetType() != vendors.Operation)
            {
                LogUnsent(log, vendors.Operation.Name, $"is made as {operation.GetType().Name}, not the declared {vendors.Operation.Name}");
                return;
            }
            var sent = await dispatcher.SendAsync(operation, SignInCaller.Principal, patience.Token);
            if (!sent.IsSuccess)
            {
                LogFailed(log, vendors.Operation.Name, sent.Error.Code, sent.Error.Message);
                return;
            }
            if (sent.Value is not { Length: <= LongestReference } reference || string.IsNullOrWhiteSpace(reference))
            {
                LogUnreferenced(log, vendors.Operation.Name, LongestReference);
                return;
            }
            if (!await codes.AttachAsync(issued.Challenge, issued.Address, reference, CancellationToken.None))
            {
                LogReferenceTaken(log, vendors.Operation.Name);
            }
        }
        catch (Exception e)
        {
            LogThrew(log, vendors.Operation.Name, e.GetType().Name);
        }
    }

    /// <summary>
    /// What the app's vendor says of <paramref name="code"/>, typed for the code it holds under <paramref name="reference"/>: null
    /// where it couldn't be asked, which is logged for the operator and is no one's wrong guess.
    /// </summary>
    public async Task<SignInCodeVerdict?> JudgeAsync(SignInMethods.VendorCodes vendors, string address, string reference, string code)
    {
        using var patience = new CancellationTokenSource(Patience, time);
        try
        {
            var tried = new SignInCodeTry(Guid.CreateVersion7(), address, reference, code);
            var operation = vendors.Try(tried);
            if (SignInMethodsAtStart.Leaks(vendors, tried, operation) is { } why)
            {
                LogUnjudged(log, vendors.Check.Name, why);
                return null;
            }
            var judged = await dispatcher.SendAsync(operation, SignInCaller.Principal, patience.Token);
            if (!judged.IsSuccess)
            {
                // Never its message, which may quote the code back.
                LogUnjudged(log, vendors.Check.Name, $"answered {judged.Error.Code}");
                return null;
            }
            if (judged.Value == SignInCodeVerdict.Expired)
            {
                LogExpired(log, vendors.Check.Name);
            }
            return judged.Value;
        }
        catch (Exception e)
        {
            LogUnjudged(log, vendors.Check.Name, $"threw {e.GetType().Name}");
            return null;
        }
    }

    private async Task SendAsync(SignInMethods.LeveeCodes delivery, SignInCode code, CancellationToken ct)
    {
        try
        {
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
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Answered as a send that went: whether a code went is never the caller's to tell, whatever failed.
            LogThrew(log, delivery.Operation.Name, e.GetType().Name);
        }
    }

    [LoggerMessage(LogLevel.Error, "A sign-in code wasn't sent: {Operation} {Why}.")]
    private static partial void LogUnsent(ILogger logger, string operation, string why);

    [LoggerMessage(LogLevel.Error, "A sign-in code's send threw: {Operation} ({Exception}); whether it went is unknown, and it's answered as one sent.")]
    private static partial void LogThrew(ILogger logger, string operation, string exception);

    [LoggerMessage(LogLevel.Error, "A sign-in code's reference wasn't kept, so the code signs no one in: {Operation} answered none, or one past {Longest} characters. "
        + "Fix: answer the vendor's id of the verification it began, or its failure.")]
    private static partial void LogUnreferenced(ILogger logger, string operation, int longest);

    [LoggerMessage(LogLevel.Warning, "A sign-in code's reference wasn't kept, so the code signs no one in here: {Operation} answered one a newer code for the address has, or one already used.")]
    private static partial void LogReferenceTaken(ILogger logger, string operation);

    [LoggerMessage(LogLevel.Error, "A sign-in code wasn't judged, so it signed no one in, and the person was told it wasn't confirmed: {Operation} {Why}.")]
    private static partial void LogUnjudged(ILogger logger, string operation, string why);

    [LoggerMessage(LogLevel.Information, "A sign-in code was tried that its vendor no longer holds, so it signed no one in: {Operation} answered Expired.")]
    private static partial void LogExpired(ILogger logger, string operation);

    [LoggerMessage(LogLevel.Warning, "A sign-in code's send failed: {Operation} answered {Code}: {Message}")]
    private static partial void LogFailed(ILogger logger, string operation, string code, string message);
}

/// <summary>
/// The operations sign-in sends, held as the Host starts: each in the catalog, the platform's own, handled, of the scope it's
/// sent in; a code's send never carrying the code where the audit keeps it whole.
/// </summary>
internal sealed class SignInMethodsAtStart(SignInMethods methods, IServiceProvider services, IOptions<AuthenticationOptions> authentication) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (methods.SecondFactorProvider is { } provider)
        {
            if (!methods.SecondFactor)
            {
                throw new InvalidOperationException(SignInChecks.ProviderWithoutSecondFactor.Format(provider));
            }
            // Disposed as the Host disposes a request's: a provider may hold what only disposes asynchronously.
            await using var scope = services.CreateAsyncScope();
            if (!services.GetRequiredService<IOptions<IdentityOptions>>().Value.Tokens.ProviderMap.TryGetValue(provider, out var mapped)
                || (mapped.ProviderInstance ?? scope.ServiceProvider.GetService(mapped.ProviderType)) is not IUserTwoFactorTokenProvider<IdentityUser>)
            {
                throw new InvalidOperationException(SignInChecks.ProviderUnregistered.Format(provider));
            }
        }
        else if (methods.SecondFactor && !methods.Codes)
        {
            throw new InvalidOperationException(SignInChecks.SecondFactorWithoutCode.Format());
        }
        if (methods.InviteOnlyDeclared && methods.Guest is not null)
        {
            throw new InvalidOperationException(SignInChecks.InviteOnlyGuests.Format());
        }
        if (methods.InviteOnlyDeclared && !methods.Codes && (methods.PasswordsRegister || methods.PasskeysDeclared))
        {
            throw new InvalidOperationException(SignInChecks.InviteOnlyUnproved.Format(methods.PasskeysDeclared ? "Passkeys()" : "Passwords()"));
        }
        if (methods.InviteOnlyDeclared && services.GetService<ComposedModules>()?.Provides<IInvitations>() != true)
        {
            throw new InvalidOperationException(SignInChecks.InviteOnlyUninvitable.Format());
        }
        if (methods.Guest is not null && !methods.Codes && !methods.PasskeysDeclared)
        {
            throw new InvalidOperationException(SignInChecks.GuestsUnverifiable.Format());
        }
        if ((methods.SignOut is not null ? "o.SignIn.SignsOut" : null) is { } keyed
            && services.GetRequiredService<LeveeOptions>().IdempotencyKeyLifetime is var lifetime && lifetime < SignInCaller.ShortestLifetime)
        {
            throw new InvalidOperationException(SignInChecks.LifetimeTooShort.Format(lifetime, keyed, SignInCaller.ShortestLifetime));
        }
        // The composition's own schemes, never a registry the app could add to: the start sends none of the app's reads.
        var offered = authentication.Value.Schemes.Where(s => OfferedSchemes.Offers(s.DisplayName)).Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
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
        foreach (var scheme in methods.NewWithoutAskingSchemes)
        {
            if (!methods.ExternalDeclared || !offered.Contains(scheme))
            {
                throw new InvalidOperationException(SignInChecks.NewUnoffered.Format(scheme));
            }
        }
        // A scheme added with no external logins declared has no page to reach it, and its handler's options are never read until a request fails on them.
        if (!methods.ExternalDeclared && offered.Count > 0)
        {
            throw new InvalidOperationException(SignInChecks.SchemeUndeclared.Format(string.Join(", ", offered.Order(StringComparer.Ordinal))));
        }
        var catalog = services.GetService<OperationCatalog>();
        var known = services.GetService<IServiceProviderIsService>();
        foreach (var (channel, delivery) in new[] { ("EmailCodes", methods.Email), ("SmsCodes", methods.Sms) })
        {
            if (delivery is null)
            {
                continue;
            }
            Held(catalog, known, delivery.Operation, $"o.SignIn.{channel}", "an internal operation of no one's scope, Unscoped = true, never [Cached]",
                d => d.Unscoped && !d.Platform && d.Cached is null, delivery is SignInMethods.VendorCodes ? typeof(string) : null);
            if (delivery is SignInMethods.LeveeCodes levees
                && Leaks(levees, "someone@example.test", DateTimeOffset.UnixEpoch, levees.Make(new("someone@example.test", "000000", DateTimeOffset.UnixEpoch))) is { } why)
            {
                throw new InvalidOperationException(SignInChecks.CodeUnsealed.Format(delivery.Operation.Name, channel, why));
            }
            if (delivery is SignInMethods.VendorCodes vendors)
            {
                // Never a kept answer: a code judged once would be judged so again.
                Held(catalog, known, vendors.Check, $"o.SignIn.{channel}'s check", "an internal operation of no one's scope, Unscoped = true, never [Cached]",
                    d => d.Unscoped && !d.Platform && d.Cached is null, typeof(SignInCodeVerdict));
                var tried = new SignInCodeTry(Guid.Empty, "someone@example.test", "reference", "000000");
                if (Leaks(vendors, tried, vendors.Try(tried)) is { } leak)
                {
                    throw new InvalidOperationException(SignInChecks.TryUnsealed.Format(vendors.Check.Name, channel, leak));
                }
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
            // A move is one transaction, so a refusal of it is known to have left nothing: no effect outside it (a job enqueued
            // from it is enlisted in it).
            Held(catalog, known, promoter.Operation, "o.SignIn.Guests",
                "an internal, idempotent write in the guest's partition and nowhere else, an IScopedOperation with Effects = Effects.Write (never Effects.External: enqueue a job from it), Idempotency = Idempotency.Idempotent",
                d => !d.Platform && !d.Unscoped && !d.CallerScoped && d.Effects.HasFlag(Effects.Write) && !d.Effects.HasFlag(Effects.External)
                    && d.Idempotency == Idempotency.Idempotent);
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
    public static string? Leaks(SignInMethods.LeveeCodes delivery, string address, DateTimeOffset expires, IOperation<Unit> operation)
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

    /// <summary>
    /// Why <paramref name="operation"/>, made from <paramref name="tried"/>, isn't one to send the vendor, or null: as
    /// <see cref="Leaks(SignInMethods.LeveeCodes, string, DateTimeOffset, IOperation{Unit})"/> judges a delivery, and carrying the code
    /// at all, since one that doesn't asks the vendor nothing.
    /// </summary>
    public static string? Leaks(SignInMethods.VendorCodes vendors, SignInCodeTry tried, IOperation<SignInCodeVerdict> operation)
    {
        if (operation.GetType() != vendors.Check)
        {
            return $"is made as {operation.GetType().Name}, not the declared {vendors.Check.Name}";
        }
        var (one, other) = (vendors.Try(tried with { Code = "000000" }), vendors.Try(tried with { Code = "999999" }));
        if (JsonSerializer.Serialize(one, vendors.Check, LeveeJson.Options) == JsonSerializer.Serialize(other, vendors.Check, LeveeJson.Options))
        {
            return "doesn't carry the code a person typed";
        }
        // By the address alone, the vendor could answer for a code this browser never asked for.
        if (JsonSerializer.Serialize(one, vendors.Check, LeveeJson.Options)
            == JsonSerializer.Serialize(vendors.Try(tried with { Code = "000000", Reference = tried.Reference + "-other" }), vendors.Check, LeveeJson.Options))
        {
            return "doesn't carry the vendor's reference to the code";
        }
        // [Secret] and not [Personal], which a job's stored input keeps whole.
        string? Kept(object made) => LeveeJson.WithoutSecrets(made, vendors.Check)?.GetRawText();
        return Kept(one) is { } kept && kept == Kept(other) && kept == Kept(operation)
            ? null
            : "keeps the code in a member not marked [Secret]";
    }
}

internal static class SignInChecks
{
    private const string Area = "Security";

    public static readonly StartupCheck SecondFactorWithoutCode = new(Area,
        "The Host's sign-in declares a password's second factor and no code to send for it. "
        + "Fix: declare the code it sends, o.SignIn.Passwords(secondFactor: true).EmailCodes(code => new <YourSendCode>(code.Address, code.Code)), "
        + "or the token provider whose code it is, o.SignIn.Passwords(secondFactor: true).SecondFactorBy(TokenOptions.DefaultAuthenticatorProvider).");

    public static readonly StartupCheck ProviderWithoutSecondFactor = new(Area,
        "The Host's sign-in names the token provider {0} for a password's second factor (SecondFactorBy) and declares no second factor, "
        + "so a password alone would sign in. Fix: o.SignIn.Passwords(secondFactor: true).SecondFactorBy(\"{0}\"), or take SecondFactorBy out.");

    public static readonly StartupCheck ProviderUnregistered = new(Area,
        "The Host's sign-in names the token provider {0} for a password's second factor, and Identity has no two-factor token provider "
        + "under that name that its services make. Fix: TokenOptions.DefaultAuthenticatorProvider for an authenticator app, which Levee "
        + "registers; or map the app's own under that name, o.Identity = identity => identity.Tokens.ProviderMap[\"{0}\"] = "
        + "new TokenProviderDescriptor(typeof(YourTokenProvider)), with builder.Services.AddTransient<YourTokenProvider>().");

    public static readonly StartupCheck GuestsUnverifiable = new(Area,
        "The Host's sign-in declares guests and no way for one to verify who it is, so none could become a member. "
        + "Fix: declare passkeys or a code alongside them, o.SignIn.Passkeys().Guests(promotion => new <YourKeepGuestWork>(promotion.Partition, promotion.Member)).");

    public static readonly StartupCheck LocalhostOutsideDevelopment = new(Area,
        "Sign-in's supplied external logins reach a provider on this machine (ReachesLocalhost(true)), and the environment is {0}: a tenant's provider "
        + "reaches no address of the platform's own outside Development. Fix: o.SignIn.ExternalLogins(...).ReachesLocalhost(builder.Environment.IsDevelopment()).");

    public static readonly StartupCheck SchemeUndeclared = new(Area,
        "The Host adds the external sign-in scheme {0} and the Host's sign-in declares no external logins, so no page offers it, and a request it's asked for fails on "
        + "its options (a client id never set). Fix: declare them where the Host composes sign-in, " + HostComposition.SignInWith("o.SignIn.ExternalLogins()", "auth.Add<YourScheme>(<YourOptions>)") + ", "
        + "or take the scheme out.");

    public static readonly StartupCheck ExternalWithoutScheme = new(Area,
        "The Host's sign-in declares external logins and the Host adds none with a display name, the name the sign-in page offers a scheme by, so it would offer nothing. "
        + "Fix: add each where the Host composes sign-in, " + HostComposition.SignInWith("o.SignIn.ExternalLogins()", "auth.AddGoogle(<YourGoogleOptions>)") + "; "
        + "or supply them as the app runs, o.SignIn.ExternalLogins(name => new <YourReadScheme>(name), (<YourProvider> provider) => new ExternalScheme(<YourName>, <YourDisplayName>, new Uri(<YourIssuer>), <YourClientId>)); or take ExternalLogins() out.");

    public static readonly StartupCheck ProvisionsUnsupplied = new(Area,
        "The Host's sign-in declares o.SignIn.Provisions and no external logins the app supplies, so no scheme is provisioned in a partition. "
        + "Fix: supply them, and answer each provisioned in its partition, o.SignIn.ExternalLogins(name => new <YourReadScheme>(name), (<YourProvider> provider) => "
        + "new ExternalScheme(<YourName>, <YourDisplayName>, new Uri(<YourIssuer>), <YourClientId>).ProvisionedIn(<YourPartition>)).Provisions(first => new <YourProvision>(first.Partition, first.Subject)); "
        + "or take Provisions out.");

    public static readonly StartupCheck NormalizerReplaced = new(Area,
        "The Host replaces Identity's ILookupNormalizer with {0}, and an address's account is found, claimed and held unique by Identity's own normalized form, which the Tool's LeveeIdentitySetup.PersonAsync and every Host compare alike. "
        + "Fix: take out the registration of {0}; Identity's UpperInvariantLookupNormalizer is the one sign-in compares by.");

    public static readonly StartupCheck VouchUnoffered = new(Area,
        "Sign-in's o.SignIn.EmailVouchedBy(\"{0}\", ...) names no external login the sign-in page offers, so none would ever vouch for an address. "
        + "Fix: declare external logins and add the scheme it names, "
        + HostComposition.SignInWith("o.SignIn.ExternalLogins().EmailVouchedBy(\"{0}\", <YourVouchedEmail>)", "auth.AddGoogle(\"{0}\", <YourGoogleOptions>)")
        + " or its provider's own; or take EmailVouchedBy out.");

    public static readonly StartupCheck InviteOnlyGuests = new(Area,
        "Sign-in is invite-only (o.SignIn.InviteOnly()) and starts guests (o.SignIn.Guests(...)), and a guest is an account made for no one's invitation. "
        + "Fix: take Guests(...) out where the Host composes sign-in, or InviteOnly() out.");

    public static readonly StartupCheck InviteOnlyUnproved = new(Area,
        "Sign-in is invite-only (o.SignIn.InviteOnly()) and o.SignIn.{0} registers an account by a name no code proves, so no invitation could ever be matched to it. "
        + "Fix: declare a code to prove the address with where the Host composes sign-in, o.SignIn.EmailCodes(code => new <YourSendCode>(code.Address, code.Code)); "
        + "or take InviteOnly() out.");

    public static readonly StartupCheck InviteOnlyUninvitable = new(Area,
        "Sign-in is invite-only (o.SignIn.InviteOnly()) and the app doesn't compose Levee's invitations, so no invitation could ever admit anyone. "
        + "Fix: reference the Levee.Invitations package from the project that declares the app's context, <PackageReference Include=\"Levee.Invitations\" />, "
        + "and install it with LeveeSchema.Modules(LeveeComposition.Modules) where the Tool runs the grants; or take InviteOnly() out.");

    public static readonly StartupCheck NewUnoffered = new(Area,
        "Sign-in's o.SignIn.NewWithoutAsking(\"{0}\") names no external login added at start that the sign-in page offers, so no sign-in would skip the question. "
        + "Fix: declare external logins and add the scheme it names, "
        + HostComposition.SignInWith("o.SignIn.ExternalLogins().NewWithoutAsking(\"{0}\")", "auth.AddGoogle(\"{0}\", <YourGoogleOptions>)")
        + " or its provider's own; a scheme the app supplies, answer it new ExternalScheme(...).ProvisionedIn(<YourPartition>, newWithoutAsking: true); or take NewWithoutAsking out.");

    public static readonly StartupCheck RouteWithoutWay = new(Area,
        "Sign-in's o.SignIn.RoutesAddresses(...) routes an address by {0}, and the Host declares no code to send it or no external login to route it to, so it would route nothing. "
        + "Fix: declare both beside it, o.SignIn.EmailCodes(code => new <YourSendCode>(code.Address, code.Code)).ExternalLogins(name => new <YourReadScheme>(name), (<YourProvider> provider) => new ExternalScheme(<YourName>, <YourDisplayName>, new Uri(<YourIssuer>), <YourClientId>)).RoutesAddresses(address => new {0}(address)); or take RoutesAddresses out.");

    public static readonly StartupCheck VouchUnsupplied = new(Area,
        "Sign-in's o.SignIn.EmailVouchedBy(email, (scheme, address) => ...) trusts the schemes the app supplies, and it supplies none, so none would ever vouch for an address. "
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

    public static readonly StartupCheck TryUnsealed = new(Area,
        "{0}, the check named by o.SignIn.{1}, {2}, so the vendor couldn't be asked about the very code it sent, or not without the audit keeping what was typed. "
        + "Fix: carry what the person typed in one member marked secret, public sealed record {0}(string Reference, [property: Secret] string Code), put the code nowhere else, and ask the vendor by the reference.");
}
