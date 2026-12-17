using Levee.Web;

namespace Levee.Identity;

/// <summary>
/// The sign-in pages the app renders itself, each its own component in its own layout: Levee gives it what to say
/// (<see cref="LeveePage{TState}.State"/>) and each form's action, its antiforgery token and the fields its handler reads
/// back (<c>&lt;PostForm To="@State.Password"&gt;</c>), and keeps every handler. Each is named where the Host composes sign-in
/// (<c>builder.AddLeveeHost(host =&gt; host.Identity(o =&gt; o.Pages.Login&lt;SignIn&gt;()))</c>); a page not named is Levee's
/// plain one, restyled by the area's layout.
/// </summary>
public sealed class LeveeIdentityPageComponents
{
    private readonly Dictionary<string, Type> named = new(StringComparer.Ordinal);

    internal LeveeIdentityPageComponents()
    {
    }

    /// <summary>Sign-in, offering the declared methods.</summary>
    public void Login<TPage>() where TPage : LeveePage<LoginState> => Name<TPage>(nameof(Login));

    /// <summary>Where a one-time code sent to an address is entered.</summary>
    public void Code<TPage>() where TPage : LeveePage<CodeState> => Name<TPage>(nameof(Code));

    /// <summary>A new account, by the declared methods.</summary>
    public void Register<TPage>() where TPage : LeveePage<RegisterState> => Name<TPage>(nameof(Register));

    /// <summary>The signed-in person's passkeys.</summary>
    public void Passkeys<TPage>() where TPage : LeveePage<PasskeysState> => Name<TPage>(nameof(Passkeys));

    /// <summary>The signed-in person's password, set or changed.</summary>
    public void Password<TPage>() where TPage : LeveePage<PasswordState> => Name<TPage>(nameof(Password));

    /// <summary>Back from an external provider: a login no account holds yet, or one waiting to be added to the account signed in.</summary>
    public void ExternalLogin<TPage>() where TPage : LeveePage<ExternalLoginState> => Name<TPage>(nameof(ExternalLogin));

    /// <summary>The signed-in person's external logins.</summary>
    public void Logins<TPage>() where TPage : LeveePage<LoginsState> => Name<TPage>(nameof(Logins));

    /// <summary>Signing out, asked first.</summary>
    public void Logout<TPage>() where TPage : LeveePage<LogoutState> => Name<TPage>(nameof(Logout));

    /// <summary>An account locked for a while.</summary>
    public void Lockout<TPage>() where TPage : LeveePage<LockoutState> => Name<TPage>(nameof(Lockout));

    /// <summary>A page the account can't open.</summary>
    public void AccessDenied<TPage>() where TPage : LeveePage<AccessDeniedState> => Name<TPage>(nameof(AccessDenied));

    /// <summary>Where a sign-out that named nowhere to return lands.</summary>
    public void SignedOut<TPage>() where TPage : LeveePage<SignedOutState> => Name<TPage>(nameof(SignedOut));

    /// <summary>A member's answer to a third-party client's request.</summary>
    public void Consent<TPage>() where TPage : LeveePage<ConsentState> => Name<TPage>(nameof(Consent));

    /// <summary>The signed-in member's consents to third-party clients.</summary>
    public void Consents<TPage>() where TPage : LeveePage<ConsentsState> => Name<TPage>(nameof(Consents));

    /// <summary>The app's own page where staff approve a destructive call their caller asked for.</summary>
    public void Approvals<TPage>() where TPage : LeveePage<ApprovalsState> => Name<TPage>(nameof(Approvals));

    /// <summary>The app's own page where staff take a credential a client of theirs asked for.</summary>
    public void Credentials<TPage>() where TPage : LeveePage<CredentialsState> => Name<TPage>(nameof(Credentials));

    /// <summary>A device's approval, OpenIddict's end-user verification endpoint.</summary>
    public void Device<TPage>() where TPage : LeveePage<DeviceState> => Name<TPage>(nameof(Device));

    /// <summary>An error at the authorization or end-session endpoint that can't go back to its client.</summary>
    public void ProviderError<TPage>() where TPage : LeveePage<ProviderErrorState> => Name<TPage>(nameof(ProviderError));

    /// <summary>The app's component for the page named <paramref name="page"/> (its file's, <c>Login</c>), or null for Levee's.</summary>
    internal Type? Of(string page) => named.GetValueOrDefault(page);

    internal bool Any => named.Count > 0;

    private void Name<TPage>(string page) => named[page] = typeof(TPage);
}
