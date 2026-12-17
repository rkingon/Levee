using System.ComponentModel;
using Levee.Admin;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

[assembly: Levee.LeveeModule(typeof(Levee.Organizations.OrganizationsModule), Levee.Organizations.OrganizationsModule.ModuleName, 0)]

// The operations the directory contributes, handled here, as a module of Levee's own declares them.
[assembly: Levee.LeveeHandles(typeof(ListOrganizations))]
[assembly: Levee.LeveeHandles(typeof(FoundOrganization))]
[assembly: Levee.LeveeHandles(typeof(ListMembers))]
[assembly: Levee.LeveeHandles(typeof(GrantMember))]
[assembly: Levee.LeveeHandles(typeof(RevokeMember))]

namespace Levee.Organizations;

/// <summary>
/// The platform's directory, a module of Levee's own: its staff list the organizations Levee holds (<see cref="IMemberships.ParentsAsync"/>),
/// found one with its first owner, and list, grant and revoke its members, as Levee's own operations, through any client they
/// connect. Over core's memberships, so it installs nothing of its own.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class OrganizationsModule : LeveeModule
{
    internal const string ModuleName = "organizations";

    internal override void Register(IServiceCollection services, IConfiguration? configuration, LeveeOptions options)
    {
        services.AddScoped<IOperationHandler<ListOrganizations, OrganizationsPage>, ListOrganizationsHandler>();
        services.AddScoped<IOperationHandler<FoundOrganization, Unit>, FoundOrganizationHandler>();
        services.AddScoped<IOperationHandler<ListMembers, IReadOnlyList<MemberListed>>, ListMembersHandler>();
        services.AddScoped<IOperationHandler<GrantMember, Unit>, GrantMemberHandler>();
        services.AddScoped<IOperationHandler<RevokeMember, bool>, RevokeMemberHandler>();
    }
}

/// <summary>
/// The app's own record of an organization, made as Levee's <c>levee.orgs.found</c> makes its first owner: in the same
/// transaction, so a founding refused leaves no row of the app's, and a row the app refuses founds nothing. Registered by the app
/// where it keeps one (its name, its plan); without it, the founding makes the membership alone.
/// </summary>
[Brief("An organization founded by the platform's staff, its row the app's",
    Shape = "A class in the Adapters implementing IParentFounding: FoundAsync(parent, owner, context, ct) inserts the app's organization row through its context and answers Unit.Value, or the app's refusal; registered builder.Services.AddScoped<IParentFounding, <YourFounding>>().",
    Index = "`IParentFounding`",
    Doc = "docs/admin.md#An organization founded by staff")]
public interface IParentFounding
{
    /// <summary>
    /// Makes the app's row for <paramref name="parent"/>, its first owner <paramref name="owner"/>, in the founding's transaction,
    /// before Levee makes the owner its member. A refusal answers the founding <c>orgs.refused</c>, of its kind and with its message.
    /// </summary>
    Task<Result<Unit>> FoundAsync(string parent, string owner, OperationContext context, CancellationToken ct);
}

internal sealed class ListOrganizationsHandler(IMemberships memberships) : IOperationHandler<ListOrganizations, OrganizationsPage>
{
    public async Task<Result<OrganizationsPage>> HandleAsync(ListOrganizations operation, OperationContext context, CancellationToken ct)
    {
        if (operation.Limit is < 1 or > ParentsPage.Most)
        {
            return Error.Validation(LeveeErrors.InvalidInput, $"A page lists 1 to {ParentsPage.Most} organizations.");
        }
        var page = await memberships.ParentsAsync(operation.After, operation.Limit, ct);
        return new OrganizationsPage([.. page.Parents.Select(p => new OrganizationListed(p.Parent, p.Members, p.Owners, p.Partitions, p.PendingInvitations))], page.Next);
    }
}

internal sealed class FoundOrganizationHandler(IMemberships memberships, IServiceProvider services) : IOperationHandler<FoundOrganization, Unit>
{
    public async Task<Result<Unit>> HandleAsync(FoundOrganization operation, OperationContext context, CancellationToken ct)
    {
        if (services.GetService<IParentFounding>() is { } founding)
        {
            var made = await founding.FoundAsync(operation.Organization, operation.Owner, context, ct);
            // The operation's contract is Levee's, so the app's refusal answers under its one declared code, the app's reason kept.
            if (!made.IsSuccess)
            {
                return Error.Of(made.Error.Kind, AdminErrors.FoundingRefused, made.Error.Message) with { Fields = made.Error.Fields };
            }
        }
        await memberships.FoundParentAsync(operation.Organization, operation.Owner, ct);
        return Unit.Value;
    }
}

internal sealed class ListMembersHandler(IMemberships memberships) : IOperationHandler<ListMembers, IReadOnlyList<MemberListed>>
{
    public async Task<Result<IReadOnlyList<MemberListed>>> HandleAsync(ListMembers operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<MemberListed>>.Success([.. (await memberships.ListAsync(operation.Organization, ct)).Select(m => new MemberListed(m.Subject, m.Role))]);
}

internal sealed class GrantMemberHandler(IMemberships memberships, LeveeOptions options) : IOperationHandler<GrantMember, Unit>
{
    public Task<Result<Unit>> HandleAsync(GrantMember operation, OperationContext context, CancellationToken ct) =>
        options.Roles.Declares(operation.Role)
            ? memberships.GrantAsync(operation.Organization, operation.Subject, operation.Role, ct)
            : Task.FromResult<Result<Unit>>(Error.Validation(LeveeErrors.InvalidInput, $"'{operation.Role}' is no role: one of {string.Join(", ", options.Roles.Names)}."));
}

internal sealed class RevokeMemberHandler(IMemberships memberships) : IOperationHandler<RevokeMember, bool>
{
    public async Task<Result<bool>> HandleAsync(RevokeMember operation, OperationContext context, CancellationToken ct) =>
        await memberships.RevokeAsync(operation.Organization, operation.Subject, ct);
}
