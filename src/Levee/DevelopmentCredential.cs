namespace Levee;

/// <summary>
/// What holds a Development token (<see cref="DevelopmentToken"/>) to Development. The token a web's Development sign-in holds for its user and forwards as <c>Authorization: Bearer</c>, and a Host's
/// Development authentication reads: the values the app's sign-in form asked, each by the name the app gave it, unsigned, so
/// it's honored only in Development, and each side refuses to start anywhere else (<see cref="OutsideDevelopment"/>). Levee
/// names none of them: what they are (a subject, a tenant, an org) is the app's, read by the Host's own mapping. Outside
/// Development the same two places hold the app's own: a web's sign-in saving its identity provider's access token, and a
/// Host validating it.
/// </summary>
internal static class DevelopmentCredential
{
    public static readonly StartupCheck OutsideDevelopment = new("Security",
        "{0} is registered in {1}, outside Development: it signs in whoever a request says it is, with no password. Fix: register it "
        + "only where builder.Environment.IsDevelopment(), as the scaffold does, and the app's own sign-in everywhere else: a web's "
        + "cookie with OpenID Connect saving its tokens (SaveTokens, so ForwardCredentials forwards the access token either one "
        + "holds), and a Host's JwtBearer validating them.");
}
