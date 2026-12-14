using System.Reflection;
using System.Text.RegularExpressions;
using Levee.EntityFrameworkCore;
using Levee.Invitations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Levee.IntegrationTests;

/// <summary>
/// Levee's invitations as a module of Levee's own: its delivery held as it registers, its SQL state its own, and the module's
/// registration giving core what core asks of it.
/// </summary>
public sealed class InvitationsModuleTests
{
    [Fact]
    public void A_delivery_carries_its_address_to_the_handler_and_keeps_it_out_of_the_audit()
    {
        static string? Why<T>(Func<InvitationDelivery, T> send) where T : IOperation<Unit> =>
            InvitationDeliveryCheck.Unmarked(new InvitationOptions().Deliver(send).Delivery!);

        Assert.Null(Why(i => new DeliveredOp(i.Address, i.Partition)));
        Assert.Equal("keeps the address in a member the audit records whole", Why(i => new UnmarkedOp(i.Address, i.Partition)));
        Assert.Equal("is made without the invitation's address, so it would be sent to no one", Why(i => new AddresslessOp(i.Partition)));
    }

    /// <summary>
    /// Both deliveries' emails carry a secret for one person, so dev shows them to the /codes lookup alone; a write at a parent's
    /// level may enqueue the parent's delivery alone, which is the only one an invitation there is sent through.
    /// </summary>
    [Fact]
    public void Each_delivery_is_code_bearing_and_only_a_parents_is_enqueued_from_a_parents_write()
    {
        var levee = new LeveeOptions().Invitations(i => i
            .Deliver(invite => new DeliveredOp(invite.Address, invite.Partition))
            .DeliverToParents(invite => new SendOrgInvitation(invite.Id, invite.Address, invite.Partition, invite.Role, invite.InvitedBy)));
        var services = new ServiceCollection();

        new InvitationsModule().Register(services, null, levee);

        var codes = new CodeBearingOperations(services.Select(d => d.ImplementationInstance).OfType<CodeBearingOperation>());
        Assert.True(codes.Bears(typeof(DeliveredOp)));
        Assert.True(codes.Bears(typeof(SendOrgInvitation)));
        var declared = Assert.Single(levee.ParentWriteJobs);
        Assert.Same(InvitationSender.Principal, declared.Sender);
        Assert.Equal(typeof(SendOrgInvitation), declared.Operation);
    }

    /// <summary>Core's refusal and the module's port, registered in either order, leave the module's alone.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_modules_invitations_take_cores_refusals_place_whichever_registers_first(bool coreFirst)
    {
        var services = new ServiceCollection();
        void Core() => services.TryAddScoped<IInvitations, UncomposedInvitations>();
        if (coreFirst)
        {
            Core();
        }
        new InvitationsModule().Register(services, null, new LeveeOptions());
        if (!coreFirst)
        {
            Core();
        }

        Assert.Equal(typeof(PostgresInvitations), Assert.Single(services, d => d.ServiceType == typeof(IInvitations)).ImplementationType);
    }

    /// <summary>
    /// Levee's SQL states are one space across its core and its modules: each declared by one owner, and each a module's SQL raises
    /// either its own or core's, so a moved state answers as it did and no two features answer one state two ways.
    /// </summary>
    [Fact]
    public void Every_LV_state_is_declared_once_across_core_and_its_modules()
    {
        static bool Levee(string state) => Regex.IsMatch(state, "^LV[0-9]{3}$");
        var core = typeof(LeveeSchema).GetFields(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => (string)f.GetRawConstantValue()!).Where(Levee).ToList();
        var modules = AppDomain.CurrentDomain.GetAssemblies()
            .SelectMany(a => a.GetCustomAttributes<LeveeModuleAttribute>())
            .Select(a => (LeveeModule)Activator.CreateInstance(a.Module)!)
            .OfType<ISchemaModule>()
            .Select(m => (Name: ((LeveeModule)m).Name, m.Schema))
            .ToList();
        Assert.Contains(modules, m => m.Name == "invitations");

        var owners = core.Select(s => (State: s, Owner: "core")).Concat(modules.SelectMany(m => m.Schema.States.Keys.Select(s => (State: s, Owner: m.Name)))).ToList();
        Assert.All(owners, o => Assert.True(Levee(o.State), o.State));
        Assert.Empty(owners.GroupBy(o => o.State).Where(g => g.Count() > 1).Select(g => $"{g.Key}: {string.Join(", ", g.Select(o => o.Owner))}"));
        foreach (var (name, schema) in modules)
        {
            var raised = Regex.Matches(schema.Install("public"), "errcode = '(LV[0-9]{3})'").Select(m => m.Groups[1].Value).Distinct();
            Assert.All(raised, state => Assert.True(schema.States.ContainsKey(state) || core.Contains(state), $"{name} raises {state}, declared by no one"));
        }
        var coreRaised = Regex.Matches(LeveeSchema.Create("public"), "errcode = '(LV[0-9]{3})'").Select(m => m.Groups[1].Value).Distinct();
        Assert.All(coreRaised, state => Assert.Contains(state, core));
        Assert.Equal(LeveeErrors.Uninvited, new InvitationsSchema().States["LV003"].Code);
    }
}

[Operation("module_probe.invitation_delivered", "system", Internal = true, Unscoped = true, Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record DeliveredOp([property: Personal] string To, string Tenant) : IOperation<Unit>;

[Operation("module_probe.invitation_unmarked", "system", Internal = true, Unscoped = true, Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record UnmarkedOp(string To, string Tenant) : IOperation<Unit>;

[Operation("module_probe.invitation_addressless", "system", Internal = true, Unscoped = true, Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record AddresslessOp(string Tenant) : IOperation<Unit>;

internal sealed class DeliveredOpHandler : IOperationHandler<DeliveredOp, Unit>
{
    public Task<Result<Unit>> HandleAsync(DeliveredOp operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

internal sealed class UnmarkedOpHandler : IOperationHandler<UnmarkedOp, Unit>
{
    public Task<Result<Unit>> HandleAsync(UnmarkedOp operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

internal sealed class AddresslessOpHandler : IOperationHandler<AddresslessOp, Unit>
{
    public Task<Result<Unit>> HandleAsync(AddresslessOp operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}
