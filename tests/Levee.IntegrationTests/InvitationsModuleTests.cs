using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Invitations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Sample.Adapters;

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

    /// <summary>Each delivery is enqueued as a job with its invitation, so one a job can't run refuses the start, whichever option names it.</summary>
    [Fact]
    public async Task A_delivery_no_job_may_run_refuses_the_start_from_either_option()
    {
        async Task<IReadOnlyList<string>> ProblemsAsync(Func<InvitationOptions, InvitationOptions> declare)
        {
            var services = new ServiceCollection().AddSingleton<IPlatformJobs, NoJobs>().BuildServiceProvider();
            return await new InvitationDeliveryCheck(declare(new InvitationOptions()), Levee.Generated.LeveeComposition.Catalog, new Handled(), services)
                .AtStartAsync(null!, TestContext.Current.CancellationToken);
        }

        // A partition's delivered beside a parent's: the catalog serves the staff's invite to an organization.
        var deliver = await ProblemsAsync(i => i.Deliver(invite => new UnrepeatableOp(invite.Address, invite.Partition))
            .DeliverToParents(invite => new DeliveredOp(invite.Address, invite.Partition)));
        var toParents = await ProblemsAsync(i => i.DeliverToParents(invite => new UnrepeatableOp(invite.Address, invite.Partition)));

        Assert.Contains("UnrepeatableOp, named by LeveeOptions.Invitations' Deliver, is enqueued as a job", Assert.Single(deliver), StringComparison.Ordinal);
        Assert.Contains("Idempotency.None", Assert.Single(deliver), StringComparison.Ordinal);
        Assert.Contains("UnrepeatableOp, named by LeveeOptions.Invitations' DeliverToParents, is enqueued as a job", Assert.Single(toParents), StringComparison.Ordinal);
        Assert.Empty(await ProblemsAsync(i => i.Deliver(invite => new DeliveredOp(invite.Address, invite.Partition))
            .DeliverToParents(invite => new DeliveredOp(invite.Address, invite.Partition))));
        Assert.Empty(await ProblemsAsync(i => i.DeliverToParents(invite => new DeliveredOp(invite.Address, invite.Partition))));
    }

    private sealed class Handled : IServiceProviderIsService
    {
        public bool IsService(Type serviceType) => true;
    }

    private sealed class NoJobs : IPlatformJobs
    {
        public Task<Result<Enqueued>> EnqueueAsAsync(SystemPrincipal caller, IOperation operation, JobOptions? options, CancellationToken ct) =>
            throw new NotSupportedException();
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
            .DeliverToParents(invite => new SendOrgInvitation(invite.Id, invite.Address, invite.Partition, RoleText.Of(invite.Roles)!, invite.InvitedBy)));
        var services = new ServiceCollection();

        new InvitationsModule().Register(services, null, levee);

        var codes = new CodeBearingOperations(services.Select(d => d.ImplementationInstance).OfType<CodeBearingOperation>());
        Assert.True(codes.Bears(typeof(DeliveredOp)));
        Assert.True(codes.Bears(typeof(SendOrgInvitation)));
        var declared = Assert.Single(levee.ParentWriteJobs);
        Assert.Same(InvitationSender.Principal, declared.Sender);
        Assert.Equal(typeof(SendOrgInvitation), declared.Operation);
    }

    /// <summary>
    /// Core's refusal (AddLeveePostgres) and the module's port (its composition, generated or built by hand), registered in
    /// either order, leave the module's alone, and the dispatcher, resolved before any Host starts, finds it composed.
    /// </summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void The_modules_invitations_take_cores_refusals_place_whichever_registers_first(bool coreFirst, bool generated)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        var services = builder.Services;
        services.AddDbContext<SampleDbContext>(o => o.UseNpgsql("Host=unreached"));
        services.AddSingleton<IAccessPolicy, TenantAccess>();
        void Composed()
        {
            if (generated)
            {
                services.AddLeveeOperations(builder.Configuration);
            }
            else
            {
                // The module built by hand; the catalog's other modules as generated, since it holds their operations too.
                services.AddLeveeComposition(LeveeComposition.Catalog, null, builder.Configuration,
                    [new InvitationsModule(), .. LeveeComposition.Modules.Where(m => m is not InvitationsModule)]);
            }
        }
        if (coreFirst)
        {
            services.AddLeveePostgres<SampleDbContext>();
        }
        Composed();
        if (!coreFirst)
        {
            services.AddLeveePostgres<SampleDbContext>();
        }
        using var provider = services.BuildServiceProvider();

        Assert.NotNull(provider.GetRequiredService<Dispatcher>());
        Assert.True(provider.GetRequiredService<ComposedModules>().Provides<IInvitations>());
        using var scope = provider.CreateScope();
        Assert.IsType<PostgresInvitations>(Assert.Single(scope.ServiceProvider.GetServices<IInvitations>()));
    }

    /// <summary>Invitations' own state answers as it did in core; that no state has two owners is ModuleStatesTests' (Levee.Docs.Tests).</summary>
    [Fact]
    public void An_uninvited_join_answers_as_it_did_before_the_module()
    {
        Assert.Equal(LeveeErrors.Uninvited, new InvitationsSchema().States["LV003"].Code);
    }
}

[Operation("module_probe.invitation_delivered", "system", Internal = true, Unscoped = true, Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record DeliveredOp([property: Personal] string To, string Tenant) : IOperation<Unit>;

[Operation("module_probe.invitation_unmarked", "system", Internal = true, Unscoped = true, Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record UnmarkedOp(string To, string Tenant) : IOperation<Unit>;

[Operation("module_probe.invitation_addressless", "system", Internal = true, Unscoped = true, Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record AddresslessOp(string Tenant) : IOperation<Unit>;

[Operation("module_probe.invitation_unrepeatable", "system", Internal = true, Unscoped = true, Effects = Effects.Write, Idempotency = Idempotency.None)]
public sealed record UnrepeatableOp([property: Personal] string To, string Tenant) : IOperation<Unit>;

internal sealed class UnrepeatableOpHandler : IOperationHandler<UnrepeatableOp, Unit>
{
    public Task<Result<Unit>> HandleAsync(UnrepeatableOp operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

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
