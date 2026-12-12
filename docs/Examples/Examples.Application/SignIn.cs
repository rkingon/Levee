using Examples.Contracts;
using Levee;

namespace Examples.Application;

// begin-snippet: sign-in-handlers
internal sealed class SendSignInEmailHandler(IMailer mailer) : IOperationHandler<SendSignInEmail, Unit>
{
    // Sent inline: a person is waiting at the page.
    public Task<Result<Unit>> HandleAsync(SendSignInEmail operation, OperationContext context, CancellationToken ct) =>
        mailer.SendAsync(new Mail("platform", "Your sign-in code", $"Your code is {operation.Code}. It works once, for ten minutes.", operation.To),
            operation.SendId, ct);
}

internal sealed class KeepGuestWorkHandler(IMemberships memberships) : IOperationHandler<KeepGuestWork, Unit>
{
    // What the guest made stays in its partition, which becomes the member's: its owner, in the same write.
    public async Task<Result<Unit>> HandleAsync(KeepGuestWork operation, OperationContext context, CancellationToken ct)
    {
        await memberships.GrantAsync(operation.Member, "owner", ct);
        return Unit.Value;
    }
}
// end-snippet

// begin-snippet: sign-in-decision-handler
internal sealed class DecideSignInHandler(IOperatorAccounts operators) : IOperationHandler<DecideSignIn, SignInAs>
{
    // Admin is the platform's staff's alone (its grant, or the operators table), the portal its people's and guests', the
    // partners' console only someone who belongs to a tenant or is invited to one, and a connector a member consents to acts
    // for them as a member. What it reads is read at every token, so standing taken away ends a session at its next refresh.
    public async Task<Result<SignInAs>> HandleAsync(DecideSignIn operation, OperationContext context, CancellationToken ct) =>
        (operation.Client, operation.Guest, operation.Granted || await operators.HoldsAsync(operation.Subject, ct)) switch
        {
            (_, false, _) when operation.ThirdParty => SignInAs.Person,
            ("admin", false, true) => SignInAs.Staff,
            ("portal", false, false) => SignInAs.Person,
            ("portal", true, _) => SignInAs.Guest,
            ("partners", false, false) when operation.Belongs => SignInAs.Person,
            _ => SignInAs.Refused,
        };
}
// end-snippet

// begin-snippet: staff-grant-handler
internal sealed class GrantStaffHandler(IStaff staff) : IOperationHandler<GrantStaff, StaffGranted>
{
    public async Task<Result<StaffGranted>> HandleAsync(GrantStaff operation, OperationContext context, CancellationToken ct)
    {
        var granted = await staff.GrantAsync(operation.Address, ct);
        return granted.IsSuccess ? new StaffGranted(granted.Value.Id) : granted.Error;
    }
}

internal sealed class GrantStaffDomainHandler(IStaff staff) : IOperationHandler<GrantStaffDomain, StaffGranted>
{
    public async Task<Result<StaffGranted>> HandleAsync(GrantStaffDomain operation, OperationContext context, CancellationToken ct)
    {
        var granted = await staff.GrantDomainAsync(operation.Domain, ct);
        return granted.IsSuccess ? new StaffGranted(granted.Value.Id) : granted.Error;
    }
}
// end-snippet

internal sealed class SignedOutHandler : IOperationHandler<SignedOut, Unit>
{
    // Nothing kept per sign-in here yet: an app that keeps what's open per sid ends it here.
    public Task<Result<Unit>> HandleAsync(SignedOut operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

/// <summary>The tenants' single sign-on providers, each by its scheme's name.</summary>
[Port]
public interface ISignOnProviders
{
    Task<SignOnProvider?> FindAsync(string scheme, CancellationToken ct);

    /// <summary>The scheme of the provider whose tenant verified <paramref name="domain"/>, or null.</summary>
    Task<string?> RoutedAsync(string domain, CancellationToken ct);

    /// <summary>Whether the tenant whose provider <paramref name="scheme"/> is has verified <paramref name="domain"/>; false where there's none.</summary>
    Task<bool> VerifiedAsync(string scheme, string domain, CancellationToken ct);
}

// begin-snippet: supplied-scheme-handler
internal sealed class ReadSignOnProviderHandler(ISignOnProviders providers) : IOperationHandler<ReadSignOnProvider, SignOnProvider?>
{
    public async Task<Result<SignOnProvider?>> HandleAsync(ReadSignOnProvider operation, OperationContext context, CancellationToken ct) =>
        Result<SignOnProvider?>.Success(await providers.FindAsync(operation.Scheme, ct));
}
// end-snippet

// begin-snippet: address-route-handler
internal sealed class RouteSignInAddressHandler(ISignOnProviders providers) : IOperationHandler<RouteSignInAddress, string?>
{
    // A phone number is no domain's: it signs in by its code.
    public async Task<Result<string?>> HandleAsync(RouteSignInAddress operation, OperationContext context, CancellationToken ct) =>
        Result<string?>.Success(operation.Address.Split('@') is [_, var domain] ? await providers.RoutedAsync(domain, ct) : null);
}
// end-snippet

// begin-snippet: supplied-vouch-handler
internal sealed class SignOnVouchesHandler(ISignOnProviders providers) : IOperationHandler<SignOnVouches, bool>
{
    public async Task<Result<bool>> HandleAsync(SignOnVouches operation, OperationContext context, CancellationToken ct) =>
        await providers.VerifiedAsync(operation.Scheme, operation.Domain, ct);
}
// end-snippet

// begin-snippet: provisioned-sign-in-handler
internal sealed class ProvisionSignOnMemberHandler(ISignOnProviders providers, IMemberships memberships) : IOperationHandler<ProvisionSignOnMember, Unit>
{
    // A provider answering an address outside its organization's verified domains is refused, granting nothing: the login
    // waits, so the organization verifying that domain admits them at their next sign-in. Never sent again once it's granted,
    // so a member the organization removes later stays removed.
    public async Task<Result<Unit>> HandleAsync(ProvisionSignOnMember operation, OperationContext context, CancellationToken ct)
    {
        if (operation.Domain is not { } domain || !await providers.VerifiedAsync(operation.Scheme, domain, ct))
        {
            return Error.Forbidden("sign_on.outside_domains", "That address isn't at a domain this organization has verified.");
        }
        await memberships.GrantAsync(operation.Subject, "member", ct);
        return Unit.Value;
    }
}
// end-snippet
