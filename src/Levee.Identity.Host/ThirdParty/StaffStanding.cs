namespace Levee.Identity;

/// <summary>A staff connection's standing, read from the consent's row and the platform's grant as they are now.</summary>
internal sealed class StaffStanding(ThirdPartyStore store, StaffUnit staff, OpenIddict.Abstractions.IOpenIddictAuthorizationManager authorizations,
    OpenIddict.Abstractions.IOpenIddictApplicationManager applications) : IStaffStanding
{
    public async Task<bool> HoldsAsync(string subject, StaffConsent connection, CancellationToken ct)
    {
        if (!await store.ValidAsync(connection.Consent, ct) || await authorizations.FindByIdAsync(connection.Consent, ct) is not { } authorization
            || await authorizations.GetSubjectAsync(authorization, ct) != subject
            || await authorizations.GetApplicationIdAsync(authorization, ct) is not { } application
            || await applications.FindByIdAsync(application, ct) is not { } client || await applications.GetClientIdAsync(client, ct) != connection.Client
            || (await authorizations.GetPropertiesAsync(authorization, ct)).GetValueOrDefault(ThirdParty.GrantProperty) is not { ValueKind: System.Text.Json.JsonValueKind.String } kept
            || kept.GetString() != connection.Grant.ToString())
        {
            return false;
        }
        return await staff.LiveAsync(connection.Grant, subject, ct);
    }
}
