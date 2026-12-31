using Microsoft.EntityFrameworkCore;

namespace Levee.IntegrationTests;

/// <summary>An organization's own read, at its level: the organization the call is at, as its pin holds it.</summary>
[Operation("identity.org_read", "integration", Level = ScopeLevel.Parent)]
public sealed record OrgRead(string Organization) : IOperation<string>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

internal sealed class OrgReadHandler : IOperationHandler<OrgRead, string>
{
    public Task<Result<string>> HandleAsync(OrgRead operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<string>>(context.Scope.Parent!);
}

/// <summary>An organization's id as an app types it: made by its converter alone.</summary>
[ValueObject(typeof(string))]
[System.Text.Json.Serialization.JsonConverter(typeof(Json))]
public readonly record struct OrgId
{
    private readonly string _value;

    private OrgId(string value) => _value = value;

    public override string ToString() => _value;

    public sealed class Json : System.Text.Json.Serialization.JsonConverter<OrgId>
    {
        public override OrgId Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options) => new(reader.GetString()!);

        public override void Write(System.Text.Json.Utf8JsonWriter writer, OrgId value, System.Text.Json.JsonSerializerOptions options) => writer.WriteStringValue(value._value);
    }
}

/// <summary>The projects under the organization: what a client connected to all of it reads to name the project each call is for.</summary>
[Operation("identity.org_projects", "integration", Level = ScopeLevel.Parent)]
public sealed record OrgProjects(OrgId Organization) : IOperation<IReadOnlyList<string>>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization.ToString();
}

internal sealed class OrgProjectsHandler(Sample.Adapters.SampleDbContext db) : IOperationHandler<OrgProjects, IReadOnlyList<string>>
{
    public async Task<Result<IReadOnlyList<string>>> HandleAsync(OrgProjects operation, OperationContext context, CancellationToken ct) =>
        await db.Database.SqlQuery<string>($"select id as \"Value\" from projects order by id").ToListAsync(ct);
}

/// <summary>A member's role at the organization, changed at its level: the whole set, as IMemberships takes it.</summary>
[Operation("identity.org_grant", "keys", Level = ScopeLevel.Parent, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record OrgGrant(string Organization, string Subject, string Role) : IOperation<Unit>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

internal sealed class OrgGrantHandler(IMemberships memberships) : IOperationHandler<OrgGrant, Unit>
{
    public async Task<Result<Unit>> HandleAsync(OrgGrant operation, OperationContext context, CancellationToken ct)
    {
        await memberships.GrantAsync(operation.Subject, [operation.Role], ct);
        return Unit.Value;
    }
}

/// <summary>Someone invited to the organization, at its level.</summary>
[Operation("identity.org_invite", "keys", Level = ScopeLevel.Parent, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record OrgInvite(string Organization, [property: Personal] string Address, string Role) : IOperation<Unit>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

internal sealed class OrgInviteHandler(IInvitations invitations) : IOperationHandler<OrgInvite, Unit>
{
    public async Task<Result<Unit>> HandleAsync(OrgInvite operation, OperationContext context, CancellationToken ct)
    {
        var invited = await invitations.InviteAsync(operation.Address, [operation.Role], context.Now.AddDays(7), ct);
        return invited.IsSuccess ? Unit.Value : invited.Error;
    }
}

/// <summary>What an organization is called where its member picks it: sign-in's read at its level.</summary>
[Operation("identity.org_name", "sign-in", Internal = true, Level = ScopeLevel.Parent)]
public sealed record NameOrganization(string Organization) : IOperation<string>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

internal sealed class NameOrganizationHandler : IOperationHandler<NameOrganization, string>
{
    public Task<Result<string>> HandleAsync(NameOrganization operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<string>>(operation.Organization is "acme-org" or "twin-org" ? "Acme Organization" : operation.Organization == "other-org" ? "Other Organization" : "");
}
