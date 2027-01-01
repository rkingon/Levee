using System.Security.Claims;

namespace Levee.Identity;

/// <summary>
/// How the app's people sign in, each method declared, none assumed: Levee composes only what's declared (its pages, its
/// token providers, what it writes), so a method left out has no page, no endpoint and nothing stored. An app that declares
/// no password stores no password's hash.
/// </summary>
[Brief("A sign-in ended for every client it reached (a person signing out)",
    Shape = "Levee's: a web's revocation (connect/revoke) or connect/endsession ends that sign-in for every client; the person's other sign-ins go on. Only an app keeping something per sign-in adds o.SignIn.SignsOut(...), its write sent after a confirmed sign-out.",
    Index = "Levee's, at `connect/revoke` and `connect/endsession`; what the app keeps per sign-in: `o.SignIn.SignsOut(...)`",
    Doc = "docs/sign-in.md#Signing out")]
public sealed class SignInMethods
{
    internal SignInMethods()
    {
    }

    internal bool PasskeysDeclared { get; private set; }

    internal bool PasswordsDeclared { get; private set; }

    internal bool SecondFactor { get; private set; }

    /// <summary>The Identity token provider whose code is a password's second factor for an account that enrolled it, or null.</summary>
    internal string? SecondFactorProvider { get; private set; }

    internal bool ExternalDeclared { get; private set; }

    internal SchemeSource? Source { get; private set; }

    internal CodeDelivery? Email { get; private set; }

    internal CodeDelivery? Sms { get; private set; }

    internal GuestPromoter? Guest { get; private set; }

    internal Provisioner? Provisioning { get; private set; }

    internal SignInDecider? Decider { get; private set; }

    internal ClientAdmitter? ClientAdmission { get; private set; }

    internal SignOutTeller? SignOut { get; private set; }

    internal ParentClientAdmitter? ParentClientAdmission { get; private set; }

    internal AddressRouter? Router { get; private set; }

    private readonly Dictionary<string, Func<ClaimsPrincipal, string?>> _vouches = new(StringComparer.Ordinal);

    /// <summary>Each scheme the app trusts to vouch for an email, and how it reads that from the provider's answer.</summary>
    internal IReadOnlyDictionary<string, Func<ClaimsPrincipal, string?>> Vouches => _vouches;

    /// <summary>How the schemes the app supplies vouch for an email, one for them all; null where none does.</summary>
    internal SuppliedVouch? SuppliedVouches { get; private set; }

    internal bool Vouching => _vouches.Count > 0 || SuppliedVouches is not null;

    internal bool InviteOnlyDeclared { get; private set; }

    private readonly HashSet<string> _newWithoutAsking = new(StringComparer.Ordinal);

    /// <summary>The schemes added at start whose login no account holds makes an account of its own, never asking.</summary>
    internal IReadOnlySet<string> NewWithoutAskingSchemes => _newWithoutAsking;

    /// <summary>
    /// How long a guest lasts unused: its refresh token's lifetime, after which the guest and its tokens are removed. What it
    /// made is the app's to keep or sweep.
    /// </summary>
    public TimeSpan GuestLifetime { get; set; } = TimeSpan.FromDays(30);

    /// <summary>How many guests one client address may start in an hour: for a web's server, the visitor's address it names.</summary>
    public int GuestsPerAddressPerHour { get; set; } = 10;

    /// <summary>
    /// How many guests one device a native app's attestation vouched for may start in an hour (<see cref="IGuestAttestation"/>),
    /// counted in place of its client address, which a carrier shares among many phones.
    /// </summary>
    public int GuestsPerDevicePerHour { get; set; } = 3;

    /// <summary>How many codes one address (an email, a phone) is sent in an hour; past it, the page answers the same and sends none.</summary>
    public int CodesPerAddressPerHour { get; set; } = 5;

    /// <summary>How many codes one client address may ask for in an hour, whatever addresses it names.</summary>
    public int CodesPerClientPerHour { get; set; } = 20;

    internal bool Any => PasskeysDeclared || PasswordsDeclared || ExternalDeclared || Email is not null || Sms is not null;

    internal bool Codes => Email is not null || Sms is not null;

    /// <summary>
    /// Whether the Register page makes an account by a password: never where a provider's code alone follows one, since a new
    /// account has enrolled none, so its password could never complete.
    /// </summary>
    internal bool PasswordsRegister => PasswordsDeclared && (!SecondFactor || Codes);

    /// <summary>Passkeys (WebAuthn): registered on the Register and Passkeys pages, offered first on the sign-in page.</summary>
    public SignInMethods Passkeys()
    {
        PasskeysDeclared = true;
        return this;
    }

    /// <summary>
    /// Passwords, hashed by Identity and every wrong one counted towards lockout. With <paramref name="secondFactor"/>, a
    /// correct password is followed by a code the app's declared code method sends, or the account's token provider makes
    /// (<see cref="SecondFactorBy(string)"/>), so a password is never the only factor.
    /// A forgotten password is a code's sign-in and a new password set: there's no reset link.
    /// </summary>
    public SignInMethods Passwords(bool secondFactor = false)
    {
        PasswordsDeclared = true;
        SecondFactor = secondFactor;
        return this;
    }

    /// <summary>
    /// A password's second factor (<see cref="Passwords(bool)"/> with <c>secondFactor: true</c>) is the code
    /// <paramref name="tokenProvider"/> makes, for an account that has enrolled it: Identity's own authenticator app
    /// (<c>TokenOptions.DefaultAuthenticatorProvider</c>, which Levee registers), or the app's own
    /// <c>IUserTwoFactorTokenProvider&lt;IdentityUser&gt;</c> mapped under that name on <c>o.Identity</c>'s
    /// <c>Tokens.ProviderMap</c>. An account that has enrolled it is asked for it after the password, and only for it; one that
    /// hasn't is sent the declared code, and with none declared its password doesn't sign it in. Enrolling (the shared key, its
    /// QR code, recovery) is the app's own page in the Host.
    /// </summary>
    public SignInMethods SecondFactorBy(string tokenProvider)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tokenProvider);
        SecondFactorProvider = tokenProvider;
        return this;
    }

    /// <summary>The external logins, each scheme added on sign-in's authentication (<c>host.Identity(o =&gt; o.SignIn.ExternalLogins(), auth =&gt; auth.AddGoogle())</c>), each offered on the sign-in page.</summary>
    public SignInMethods ExternalLogins()
    {
        ExternalDeclared = true;
        return this;
    }

    /// <summary>
    /// The external logins added at start, and those the app supplies as it runs (a tenant's provider, from its own table):
    /// <paramref name="scheme"/> makes the app's internal read from a scheme's name, which Levee sends as the system wherever
    /// it needs that scheme (its challenge and callback, a login added, the check that an account keeps a way in), on any
    /// replica and after a restart, and which answers the app's own record, or null for none; <paramref name="answer"/> makes
    /// the <see cref="ExternalScheme"/> from it. None is listed on the sign-in pages: a person reaches one by its name. Each
    /// provider's discovery, keys and tokens are fetched as a tenant's endpoint is sent to, never from an address of the
    /// platform's own (<see cref="ReachesLocalhost"/>).
    /// </summary>
    public SignInMethods ExternalLogins<TScheme, TAnswer>(Func<string, TScheme> scheme, Func<TAnswer, ExternalScheme> answer)
        where TScheme : IOperation<TAnswer?> where TAnswer : class
    {
        ArgumentNullException.ThrowIfNull(scheme);
        ArgumentNullException.ThrowIfNull(answer);
        ExternalDeclared = true;
        Source = new(typeof(TScheme), typeof(TAnswer), name => new Asked<TAnswer>(scheme(name), answer), null, null);
        return this;
    }

    /// <summary>
    /// Whether a supplied provider whose authority is on this machine is reached (a provider run beside the app as it's
    /// developed), at that authority alone: <c>ReachesLocalhost(builder.Environment.IsDevelopment())</c>, refused at start
    /// anywhere but Development.
    /// </summary>
    public SignInMethods ReachesLocalhost(bool localhost)
    {
        Localhost = localhost;
        return this;
    }

    internal bool Localhost { get; private set; }

    /// <summary>
    /// As <see cref="ExternalLogins{TScheme, TAnswer}(Func{string, TScheme}, Func{TAnswer, ExternalScheme})"/>, and
    /// <paramref name="listed"/> makes the app's internal, unscoped read of the names the Login and Logins pages list beside
    /// those added at start, each then read by <paramref name="scheme"/>; a name it doesn't answer isn't listed.
    /// </summary>
    public SignInMethods ExternalLogins<TScheme, TAnswer, TListed>(Func<string, TScheme> scheme, Func<TAnswer, ExternalScheme> answer, Func<TListed> listed)
        where TScheme : IOperation<TAnswer?> where TAnswer : class where TListed : IOperation<IReadOnlyList<string>>
    {
        ArgumentNullException.ThrowIfNull(listed);
        ExternalLogins(scheme, answer);
        Source = Source! with { Listed = typeof(TListed), List = () => listed() };
        return this;
    }

    /// <summary>
    /// Which external login an address signs in by (a tenant's verified domain, its provider): <paramref name="route"/> makes
    /// the app's internal read from the address as sign-in keeps it (an email lower-cased, a phone number <c>+</c> and its
    /// digits), which Levee sends as the system and which answers the scheme's name, or null for none. It's asked wherever a
    /// code would be issued (the Code page's send, registering, a password's second factor) and again where one is redeemed:
    /// only null issues or honors a code; a scheme sends the person to it; a read that fails, or a scheme that doesn't
    /// resolve, issues none. An address it routes counts as no way in when a login or passkey is removed.
    /// </summary>
    public SignInMethods RoutesAddresses<TRoute>(Func<string, TRoute> route) where TRoute : IOperation<string?>
    {
        ArgumentNullException.ThrowIfNull(route);
        Router = new(typeof(TRoute), address => route(address));
        return this;
    }

    /// <summary>
    /// A login of the external login <paramref name="scheme"/>, added at start, that no account holds makes a new account of
    /// its own at its first sign-in, as "I'm new here" does, never asking "new here, or add to an account?". Adding it to an
    /// account the person has stays theirs to do, from that account's Logins page; a person with an account by another way in
    /// who signs in with it first gets a second account instead, so it's for an app where that's no risk (one that signs in by
    /// that scheme alone). A scheme the app supplies says so itself (<see cref="ExternalScheme.ProvisionedIn"/>).
    /// </summary>
    public SignInMethods NewWithoutAsking(string scheme)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scheme);
        _newWithoutAsking.Add(scheme);
        return this;
    }

    /// <summary>
    /// No account is made but for an invitation: a first sign-in makes one only for the address it just proved (a code's, or
    /// the email an external login's provider vouches for, <see cref="EmailVouchedBy(string, Func{ClaimsPrincipal, string?})"/>)
    /// where a pending invitation names it, a partition's or a parent's, or, where the app declares staff, a live staff grant would
    /// match it as they sign in. Anyone else is told so, and nothing is made: the app's own pages read <c>sign_in.uninvited</c>.
    /// An account that exists signs in as it does, and the Tool's
    /// <c>LeveeIdentitySetup.PersonAsync</c> makes a person whatever this says. A login of a scheme the app supplies makes an
    /// account only where it's provisioned in its tenant's partition (<see cref="ExternalScheme.ProvisionedIn"/>), which is
    /// that tenant's admission. Refused at start beside guests, or a way to register with no address to prove.
    /// </summary>
    public SignInMethods InviteOnly()
    {
        InviteOnlyDeclared = true;
        return this;
    }

    /// <summary>
    /// Trusts the external login <paramref name="scheme"/> to vouch for an email (<c>IVerifiedAddresses</c>) that an invitation
    /// and the platform's staff grants match (an address's grant, or its domain's), and nothing else: the address never finds,
    /// signs into or links an account, since only a code confirms one. <paramref name="email"/> reads the provider's last
    /// answer for a login (its claims, as its handler made them) and answers the address it vouches for, or null; it's asked
    /// each time the addresses are read, so trust withdrawn or narrowed holds at once, and what the provider says is learned
    /// at each sign-in with the login.
    /// </summary>
    public SignInMethods EmailVouchedBy(string scheme, Func<ClaimsPrincipal, string?> email)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scheme);
        ArgumentNullException.ThrowIfNull(email);
        if (!_vouches.TryAdd(scheme, email))
        {
            throw new ArgumentException($"{scheme} already vouches for an email: one delegate per scheme.", nameof(scheme));
        }
        return this;
    }

    /// <summary>
    /// Trusts each scheme the app supplies (<see cref="ExternalLogins{TScheme, TAnswer}(Func{string, TScheme}, Func{TAnswer, ExternalScheme})"/>)
    /// to vouch for an email as its tenant does, matched as <see cref="EmailVouchedBy(string, Func{ClaimsPrincipal, string?})"/>'s
    /// is and never more. <paramref name="email"/> reads the provider's last answer for a login of the scheme it names (its
    /// claims, as its handler made them) and answers the address it says, or null; <paramref name="trusts"/> makes the app's
    /// internal read from the login's scheme and that address (as sign-in keeps it, lower case), which Levee sends as the
    /// system and which answers whether that scheme vouches for it now ("its tenant has verified the domain"). Both are asked
    /// each time the addresses are read, the read only while the scheme still resolves to the provider the login was made
    /// with, so a domain's trust withdrawn holds at once, with no sign-in between.
    /// </summary>
    public SignInMethods EmailVouchedBy<TOperation>(Func<string, ClaimsPrincipal, string?> email, Func<string, string, TOperation> trusts)
        where TOperation : IOperation<bool>
    {
        ArgumentNullException.ThrowIfNull(email);
        ArgumentNullException.ThrowIfNull(trusts);
        if (SuppliedVouches is not null)
        {
            throw new ArgumentException("The schemes the app supplies already vouch for an email: one delegate for them all.", nameof(trusts));
        }
        SuppliedVouches = new(typeof(TOperation), email, (scheme, address) => trusts(scheme, address));
        return this;
    }

    /// <summary>
    /// A code sent by email, single use, short-lived and rate-limited, delivered by the app's own operation:
    /// <paramref name="send"/> makes it from the code (an internal, unscoped operation, its code a <c>[property: Secret]</c>),
    /// and Levee sends it as the system, so the app's port reaches its vendor.
    /// </summary>
    public SignInMethods EmailCodes<TOperation>(Func<SignInCode, TOperation> send) where TOperation : IOperation<Unit>
    {
        ArgumentNullException.ThrowIfNull(send);
        Email = new LeveeCodes(typeof(TOperation), code => send(code));
        return this;
    }

    /// <summary>
    /// A code sent by email that the app's vendor makes and checks (a verification service such as Twilio Verify, or the app's
    /// own): <paramref name="send"/> makes the app's operation that has the vendor send one and answers the vendor's reference to
    /// it, and <paramref name="check"/> the one that asks the vendor about that exact reference and what the person typed. Both are
    /// internal and unscoped, sent by Levee as the system, the typed code a <c>[property: Secret]</c>. What's around the code stays
    /// Levee's: its hour's counts, ten minutes, five tries, single use, lockout, the browser it's redeemed in and the account it
    /// signs into.
    /// </summary>
    public SignInMethods EmailCodes<TSend, TCheck>(Func<SignInCodeAsk, TSend> send, Func<SignInCodeTry, TCheck> check)
        where TSend : IOperation<string> where TCheck : IOperation<SignInCodeVerdict>
    {
        Email = ByVendor(send, check);
        return this;
    }

    /// <summary>A code sent by text message, as <see cref="EmailCodes{TOperation}"/> is, to a phone number.</summary>
    public SignInMethods SmsCodes<TOperation>(Func<SignInCode, TOperation> send) where TOperation : IOperation<Unit>
    {
        ArgumentNullException.ThrowIfNull(send);
        Sms = new LeveeCodes(typeof(TOperation), code => send(code));
        return this;
    }

    /// <summary>
    /// A code sent to a phone number that the app's vendor makes and checks, as <see cref="EmailCodes{TSend, TCheck}"/> is: by text, or
    /// however the vendor reaches one.
    /// </summary>
    public SignInMethods SmsCodes<TSend, TCheck>(Func<SignInCodeAsk, TSend> send, Func<SignInCodeTry, TCheck> check)
        where TSend : IOperation<string> where TCheck : IOperation<SignInCodeVerdict>
    {
        Sms = ByVendor(send, check);
        return this;
    }

    private static VendorCodes ByVendor<TSend, TCheck>(Func<SignInCodeAsk, TSend> send, Func<SignInCodeTry, TCheck> check)
        where TSend : IOperation<string> where TCheck : IOperation<SignInCodeVerdict>
    {
        ArgumentNullException.ThrowIfNull(send);
        ArgumentNullException.ThrowIfNull(check);
        return new(typeof(TSend), ask => send(ask), typeof(TCheck), tried => check(tried));
    }

    /// <summary>
    /// Guests: a visitor a web makes on its server (<c>SignInAsGuestAsync</c>, its client registered for guests) or through the
    /// provider (<c>levee_guest</c> on its sign-in), or a native app at the token endpoint, its token the app's
    /// <c>[SignedIn(Caller.Guest)]</c> record, held to a partition of its own. A web's guest moves to the person its web's
    /// sign-in admits, by its merge, and nowhere else: <paramref name="promote"/> makes the app's internal operation, sent once
    /// in the guest's partition as the system, that moves what it made to the member
    /// (<c>IMemberships.GrantAsync(promotion.Member, ...)</c>).
    /// </summary>
    public SignInMethods Guests<TOperation>(Func<GuestPromotion, TOperation> promote) where TOperation : IOperation<Unit>, IScopedOperation
    {
        ArgumentNullException.ThrowIfNull(promote);
        Guest = new(typeof(TOperation), promotion => promote(promotion));
        return this;
    }

    /// <summary>
    /// What a login's first sign-in makes, for a scheme the app supplies provisioned in a partition
    /// (<see cref="ExternalScheme.ProvisionedIn"/>): <paramref name="provision"/> makes the app's internal, idempotent write in
    /// that partition (a tenant's membership, <c>IMemberships.GrantAsync(first.Subject, ...)</c>), which Levee sends as the
    /// system once Identity holds the account's login, before the person's cookie is issued. It's sent until it commits,
    /// done once for that account and login for good, recorded in its own transaction: two callbacks at once, or one sent
    /// again after the first's answer was lost, make one effect, and what the app revokes later isn't granted again at the
    /// next sign-in.
    /// </summary>
    public SignInMethods Provisions<TOperation>(Func<FirstSignIn, TOperation> provision) where TOperation : IOperation<Unit>, IScopedOperation
    {
        ArgumentNullException.ThrowIfNull(provision);
        Provisioning = new(typeof(TOperation), first => provision(first));
        return this;
    }

    /// <summary>
    /// Who signs into which of the app's clients, and as what: <paramref name="decide"/> makes the app's internal, unscoped
    /// read from each attempt, which Levee sends as the system and which answers <see cref="SignInAs"/>. It's asked as a
    /// person or a guest signs into a client (authorizing, approving a device) and again for every token issued (the code
    /// exchanged, each refresh): a refusal, or an answer other than the kind the session was issued as, ends that session.
    /// Undeclared, every account signs in as a person and every guest as a guest, and no one as staff.
    /// </summary>
    public SignInMethods Decides<TOperation>(Func<SignInAttempt, TOperation> decide) where TOperation : IOperation<SignInAs>
    {
        ArgumentNullException.ThrowIfNull(decide);
        Decider = new(typeof(TOperation), attempt => decide(attempt));
        return this;
    }

    /// <summary>
    /// Whether a scope's client is issued a token now (its project suspended, its mode not served): <paramref name="admit"/> makes
    /// the app's internal read in the client's scope from each attempt, which Levee sends as the system in that scope key, whole,
    /// and which answers whether to issue it. Asked for every client-credentials token of a client bound to a scope (one a scope
    /// registered, or the Tool's), never the platform's: false refuses that token, and the next request asks again. What each
    /// call may do is the operations' <c>IAdmission</c>, as for any caller. Undeclared, every client is issued its token.
    /// </summary>
    public SignInMethods AdmitsClients<TOperation>(Func<ClientAttempt, TOperation> admit) where TOperation : IOperation<bool>, IScopedOperation
    {
        ArgumentNullException.ThrowIfNull(admit);
        ClientAdmission = new(typeof(TOperation), attempt => admit(attempt));
        return this;
    }

    /// <summary>
    /// What the app does when a person signs out: <paramref name="signedOut"/> makes the app's internal, unscoped, idempotent
    /// write from the session that ended, which Levee sends once as the system after a confirmed sign-out
    /// (<c>connect/endsession</c> at once for the web that named it, or the sign-out page's confirmation), so the app ends
    /// what it keeps per session (<c>sid</c>). The session is ended for every client either way, every token carrying it
    /// refused as it's used.
    /// </summary>
    public SignInMethods SignsOut<TOperation>(Func<SessionEnded, TOperation> signedOut) where TOperation : IOperation<Unit>
    {
        ArgumentNullException.ThrowIfNull(signedOut);
        SignOut = new(typeof(TOperation), ended => signedOut(ended));
        return this;
    }

    /// <summary>
    /// Whether a parent's client (one registered at an organization's level) is issued a token now (its organization suspended):
    /// <paramref name="admit"/> makes the app's internal read at that parent's level, declared <c>Level = ScopeLevel.Parent</c>,
    /// which Levee sends as a <see cref="ParentClientAdmitter"/> held to that parent (the access policy grants it by type), and
    /// which answers whether to issue it. Asked for every client-credentials token of
    /// such a client: false refuses that token, and the next request asks again. Undeclared, every parent's client is issued its token.
    /// </summary>
    public SignInMethods AdmitsParentClients<TOperation>(Func<ParentClientAttempt, TOperation> admit) where TOperation : IOperation<bool>, IParentScopedOperation
    {
        ArgumentNullException.ThrowIfNull(admit);
        ParentClientAdmission = new(typeof(TOperation), attempt => admit(attempt));
        return this;
    }

    internal sealed record SchemeSource(Type Operation, Type Answer, Func<string, SchemeRead> Make, Type? Listed, Func<IOperation<IReadOnlyList<string>>>? List);

    /// <summary>
    /// The app's read of one scheme, and how its answer, typed as the app declared it, is sent and made a scheme: answered with
    /// the scope the read ran in, and whether it took one at all.
    /// </summary>
    internal abstract record SchemeRead(object Operation)
    {
        public abstract Task<(Result<(ExternalScheme? Scheme, WorkScope Scope)> Answer, bool Scoped)> SendAsync(Dispatcher dispatcher, Principal principal, string? within,
            CancellationToken ct);
    }

    private sealed record Asked<TAnswer>(IOperation<TAnswer?> Read, Func<TAnswer, ExternalScheme> Answer) : SchemeRead(Read) where TAnswer : class
    {
        public override async Task<(Result<(ExternalScheme? Scheme, WorkScope Scope)> Answer, bool Scoped)> SendAsync(Dispatcher dispatcher, Principal principal,
            string? within, CancellationToken ct)
        {
            var (answered, scoped) = await dispatcher.SendTakingScopeAsync(Read, principal, ct, within);
            if (!answered.IsSuccess)
            {
                return (answered.Error, scoped);
            }
            var (value, scope) = answered.Value;
            return ((value is null ? null : Answer(value), scope), scoped);
        }
    }

    internal sealed record SuppliedVouch(Type Operation, Func<string, ClaimsPrincipal, string?> Email, Func<string, string, IOperation<bool>> Make);

    /// <summary>How a channel's codes are declared: <paramref name="Operation"/> sends one.</summary>
    internal abstract record CodeDelivery(Type Operation);

    /// <summary>Codes Levee makes and checks, the app's operation delivering each.</summary>
    internal sealed record LeveeCodes(Type Operation, Func<SignInCode, IOperation<Unit>> Make) : CodeDelivery(Operation);

    /// <summary>Codes the app's vendor makes and checks.</summary>
    internal sealed record VendorCodes(Type Operation, Func<SignInCodeAsk, IOperation<string>> Ask, Type Check, Func<SignInCodeTry, IOperation<SignInCodeVerdict>> Try)
        : CodeDelivery(Operation);

    /// <summary>Whether the app's vendor makes and checks <paramref name="channel"/>'s codes.</summary>
    internal bool Vendors(CodeChannel channel) => Delivery(channel) is VendorCodes;

    /// <summary>How <paramref name="channel"/>'s codes are declared; null where they aren't.</summary>
    internal CodeDelivery? Delivery(CodeChannel channel) => channel switch
    {
        CodeChannel.Email => Email,
        CodeChannel.Sms => Sms,
        _ => null,
    };

    internal sealed record SignOutTeller(Type Operation, Func<SessionEnded, IOperation<Unit>> Make);

    internal sealed record SignInDecider(Type Operation, Func<SignInAttempt, IOperation<SignInAs>> Make);

    internal sealed record ClientAdmitter(Type Operation, Func<ClientAttempt, IOperation<bool>> Make);

    internal sealed record ParentClientAdmitter(Type Operation, Func<ParentClientAttempt, IOperation<bool>> Make);

    internal sealed record AddressRouter(Type Operation, Func<string, IOperation<string?>> Make);

    internal sealed record GuestPromoter(Type Operation, Func<GuestPromotion, IOperation<Unit>> Make);

    internal sealed record Provisioner(Type Operation, Func<FirstSignIn, IOperation<Unit>> Make);
}

/// <summary>A provider sign-in a person ended by signing out: whose, and the session (<c>sid</c>) every token of it carried.</summary>
public sealed record SessionEnded(string Subject, string Session);

/// <summary>A code to send: to whom (an email or a phone number, as given), the code, and when it stops being honored.</summary>
public sealed record SignInCode(string Address, string Code, DateTimeOffset Expires);

/// <summary>
/// A code for the app's vendor to make and send: to whom (an email or a phone number, as sign-in keeps it), and when Levee stops
/// honoring it, whatever the vendor's own time. <see cref="Id"/> names this send alone, so it's the send's idempotency key.
/// </summary>
[Brief("Sign-in codes a vendor makes and checks (Twilio Verify, an OTP service)",
    Shape = "o.SignIn.SmsCodes(ask => new <YourSend>(ask.Id, ask.Address), tried => new <YourCheck>(tried.Id, tried.Reference, tried.Code)), EmailCodes the same: the send an internal, unscoped IOperation<string> answering the vendor's reference, the check an IOperation<SignInCodeVerdict> with the code [Secret], both through the app's port. Never a code page or an endpoint of the app's own.",
    Index = "`o.SignIn.SmsCodes(ask => ..., tried => ...)`, `EmailCodes` the same: the send answers the vendor's reference, the check a `SignInCodeVerdict`",
    Doc = "docs/sign-in.md#A code its vendor makes and checks")]
public sealed record SignInCodeAsk(Guid Id, string Address, DateTimeOffset Expires);

/// <summary>
/// A code a person typed, for the app's vendor to judge: sent to <see cref="Address"/> under the vendor's <see cref="Reference"/>,
/// which is what's asked about, never the address alone: a vendor may hold another code for it. <see cref="Id"/> names this try
/// alone. <see cref="Code"/> is as typed, its ends trimmed.
/// </summary>
public sealed record SignInCodeTry(Guid Id, string Address, string Reference, string Code)
{
    // Never the code, which a log line or an exception's message would carry, nor whose it is.
    public override string ToString() => $"{nameof(SignInCodeTry)} {{ Id = {Id}, Reference = {Reference} }}";
}

/// <summary>
/// A guest becoming a member: <see cref="Partition"/> is the guest's own (its subject), where the operation runs;
/// <see cref="Member"/> the subject who now keeps what it made: the account the sign-in proved, made by it or there before.
/// </summary>
public sealed record GuestPromotion(string Partition, string Member);

/// <summary>
/// A login's first sign-in, as the app's provisioning (<see cref="SignInMethods.Provisions{TOperation}"/>) is sent it:
/// <see cref="Partition"/> the one its scheme is provisioned in, where the operation runs; <see cref="Subject"/> the account
/// that holds the login; <see cref="ProviderKey"/> the provider's subject; and <see cref="Login"/> what the provider answered
/// at the sign-in that attached it, its <c>Provider</c> the scheme's name. The same at every send for that account and login.
/// </summary>
public sealed record FirstSignIn(string Partition, string Subject, string ProviderKey, ExternalSignIn Login);

/// <summary>
/// A person or a guest signing into one of the app's clients, as the app's decision (<see cref="SignInMethods.Decides{TOperation}"/>)
/// is asked it: the account, the client (a web's or a device's client id), and how the provider's sign-in was proved, as of
/// that sign-in: <c>pwd</c>, <c>pwd+otp</c>, <c>otp</c>, <c>passkey</c>, <c>external</c>, <c>guest</c>, or empty for a
/// session issued before Levee kept it. Their memberships and invitations are read as they are now, each time it's asked.
/// </summary>
public sealed record SignInAttempt(string Subject, string Client, string Method, ExternalSignIn? Login)
{
    /// <summary>A guest's attempt, admitted only as <see cref="SignInAs.Guest"/>.</summary>
    public bool Guest => Method == Accounts.GuestMethod;

    /// <summary>
    /// The provider's sign-in the tokens it issues carry as <c>sid</c>; null for a third-party client's, whose delegate's
    /// tokens carry none.
    /// </summary>
    public string? Session { get; init; }

    /// <summary>
    /// The person's partitions and parents, each with their roles, as <c>IMemberships.MineAsync</c> answers them; a guest's
    /// are empty, held to its own partition.
    /// </summary>
    public IReadOnlyList<Membership> Memberships { get; init; } = [];

    /// <summary>
    /// The invitations pending to the person's verified addresses, partitions' and parents', as <c>IInvitations.MineAsync</c>
    /// answers them: one before any membership is how an app admitting only members lets an invitee in to accept it.
    /// </summary>
    public IReadOnlyList<PendingInvitation> Invitations { get; init; } = [];

    /// <summary>
    /// Whether the platform's grant (<c>IStaff</c>, declared <c>o.Staff()</c>) holds the person: matched now by a verified
    /// address or its domain, or before. Admitted as <see cref="SignInAs.Staff"/>, their session is held to that grant, ended
    /// from the next call once it's revoked.
    /// </summary>
    public bool Staff { get; init; }

    /// <summary>
    /// A member consenting to a third-party client (an MCP connector), whose token acts for them as a delegate: admitted only as
    /// <see cref="SignInAs.Person"/>, since a delegate holds no more than its member's memberships.
    /// </summary>
    public bool ThirdParty { get; init; }

    /// <summary>
    /// Signed in by the first-party client's own server with an address it verified (<c>SignInWithProofAsync</c>), not on
    /// the provider's pages: asked so at that sign-in and at every refresh of its session.
    /// </summary>
    public bool FirstParty { get; init; }
}

/// <summary>
/// The external login the provider's sign-in was proved by: its scheme, and the claims its handler made, each its type and
/// value alone, issued by the scheme, as they were at that sign-in.
/// </summary>
public sealed record ExternalSignIn(string Provider, IReadOnlyList<System.Security.Claims.Claim> Claims);

/// <summary>
/// A scope's client asking for a token, as the app's admission (<see cref="SignInMethods.AdmitsClients{TOperation}"/>) is asked
/// it: its <c>client_id</c>, the full scope key it's bound to (mode and all), and the access words it was issued.
/// </summary>
public sealed record ClientAttempt(string Client, string ScopeKey, IReadOnlySet<string> Access);

/// <summary>
/// A parent's client asking for a token, as the app's admission (<see cref="SignInMethods.AdmitsParentClients{TOperation}"/>) is
/// asked it: its <c>client_id</c>, the parent it's bound to (an organization's id), and the access words its token would carry.
/// </summary>
[Brief("An organization's own server calling any of its projects (a client registered at its level)",
    Shape = "IRegisteredClients in a Level = ScopeLevel.Parent write; its token a [SignedIn(Caller.ParentClient)] record (Subject, ParentKey, Access), each call naming its project; o.SignIn.AdmitsParentClients(...) asks whether it's issued one.",
    Index = "`IRegisteredClients` in a `Level = ScopeLevel.Parent` write, `[SignedIn(Caller.ParentClient)]`, `AdmitsParentClients`",
    Doc = "docs/sign-in.md#An organization's own server")]
public sealed record ParentClientAttempt(string Client, string Parent, IReadOnlySet<string> Access);
