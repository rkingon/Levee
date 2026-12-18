namespace Levee;

/// <summary>
/// What beginning a user's consent at a vendor answers (<c>AuthorizationCode&lt;TClient&gt;.BeginAsync</c>): where the browser
/// goes, the <see cref="State"/> it comes back with, the scope the callback's operation is sent in, and when the attempt
/// ends. The attempt and its PKCE verifier stay in Levee's store; the begin <c>MapLeveeConsent</c> maps binds the browser to it.
/// </summary>
/// <param name="Authorize">The vendor's authorization request, made by Levee: its client, redirect URI, scope, state and PKCE challenge.</param>
/// <param name="State">The attempt's <c>state</c>, which the vendor sends back to the callback.</param>
/// <param name="Callback">The redirect URI the vendor sends the browser back to, as the request names it: the callback <c>MapLeveeConsent</c> maps, which the begin holds it to.</param>
/// <param name="Scope">The scope the attempt was begun in, which its finish is sent in.</param>
/// <param name="Until">When the attempt ends, finished or not.</param>
public sealed record OAuthConsentRequest([property: Secret] Uri Authorize, [property: Secret] string State, Uri Callback, string Scope, DateTimeOffset Until)
{
    public override string ToString() => $"a consent to {Callback.GetLeftPart(UriPartial.Path)} in '{Scope}' until {Until:O}";
}

/// <summary>
/// The vendor's answer at a consent's callback, as the mapping that checked it hands it on (<c>MapLeveeConsent</c>): the
/// attempt, by its <see cref="State"/> in its <see cref="Scope"/>, and the code. The callback's operation carries it whole to
/// <c>AuthorizationCode&lt;TClient&gt;.FinishAsync</c>, made by the mapping alone (LEVEE252).
/// </summary>
/// <param name="Scope">The scope the attempt was begun in: the callback's operation's scope key.</param>
/// <param name="State">The attempt's <c>state</c>, as the vendor sent it back.</param>
/// <param name="Code">The authorization code, spent once by Levee.</param>
public sealed record OAuthConsentCallback(string Scope, [property: Secret] string State, [property: Secret] string Code)
{
    public override string ToString() => $"a consent's callback in '{Scope}'";
}
