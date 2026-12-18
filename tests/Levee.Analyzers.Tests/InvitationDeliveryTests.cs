using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>LEVEE212: where Levee.Invitations is composed, a partition's invitations delivered alone leave an organization's unsent.</summary>
public sealed class InvitationDeliveryTests
{
    private static readonly MetadataReference Levee = MetadataReference.CreateFromFile(typeof(IOperation).Assembly.Location);

    /// <summary>Levee.Invitations' options, and the staff's invite it handles, by the names Levee's ship; the invite unhandled where it isn't composed.</summary>
    private static readonly Lazy<Task<(MetadataReference Handled, MetadataReference Unhandled, MetadataReference Admin)>> Packages = new(async () =>
    {
        var admin = (await Probe.CompileAsync("", "namespace Levee.Admin { public sealed record InviteMember(string Organization) : Levee.IOperation<System.Guid>; }",
            "Levee.Admin.Contracts", Levee)).Reference();
        const string Options = """
            namespace Levee
            {
                public sealed class InvitationOptions
                {
                    public InvitationOptions Deliver<TOperation>(System.Func<InvitationDelivery, TOperation> send) where TOperation : IOperation<Unit> => this;
                    public InvitationOptions DeliverToParents<TOperation>(System.Func<InvitationDelivery, TOperation> send) where TOperation : IOperation<Unit> => this;
                }

                public static class InvitationOptionsExtensions
                {
                    public static LeveeOptions Invitations(this LeveeOptions options, System.Action<InvitationOptions> configure) => options;
                }
            }
            """;
        var handled = (await Probe.CompileAsync("", "[assembly: Levee.LeveeHandles(typeof(Levee.Admin.InviteMember))]\n" + Options, "Levee.Invitations", Levee, admin)).Reference();
        var unhandled = (await Probe.CompileAsync("", Options, "Levee.Invitations", Levee, admin)).Reference();
        return (handled, unhandled, admin);
    });

    private static async Task<IReadOnlyList<string>> ComposedAsync(string configure, string role = "Composition", bool handled = true)
    {
        var (served, unserved, admin) = await Packages.Value;
        var output = await Probe.CompileAsync(role, $$"""
            using System;
            using Levee;

            public sealed record SendInvitation(Guid Id, string To) : IOperation<Unit>;

            public sealed record SendOrganizationInvitation(Guid Id, string To) : IOperation<Unit>;

            public static class Composition
            {
                public static void Configure(LeveeOptions o)
                {
                    {{configure}}
                }

                public static Action<InvitationOptions> Elsewhere { get; set; } = _ => { };

                public static void Partitions(InvitationOptions i) => i.Deliver(invite => new SendInvitation(invite.Id, invite.Address));
            }
            """, "App.Composition", Levee, admin, handled ? served : unserved);
        return [.. output.Errors.Where(d => d.Id == "LEVEE212").Select(d => d.GetMessage(CultureInfo.InvariantCulture))];
    }

    [Theory]
    [InlineData("o.Invitations(i => i.Deliver(invite => new SendInvitation(invite.Id, invite.Address)));")]
    [InlineData("o.Invitations(i => { i.Deliver(invite => new SendInvitation(invite.Id, invite.Address)); });")]
    public async Task A_partitions_delivery_alone_fails_the_build_naming_the_organizations(string configure)
    {
        var message = Assert.Single(await ComposedAsync(configure));

        Assert.StartsWith("The app composes Levee.Invitations, whose staff's levee.invitations.invite invites to an organization, and declares Deliver (SendInvitation)",
            message, StringComparison.Ordinal);
        Assert.Contains("Fix: declare its email apart, an operation of its own declared as SendInvitation is, beside the partition's: .DeliverToParents(invite => new <YourSendOrganizationInvitation>(",
            message, StringComparison.Ordinal);
    }

    /// <summary>An organization's delivery declared anywhere, or a configuration the build can't see whole, is never the build's to refuse.</summary>
    [Theory]
    [InlineData("o.Invitations(i => i.Deliver(invite => new SendInvitation(invite.Id, invite.Address)).DeliverToParents(invite => new SendOrganizationInvitation(invite.Id, invite.Address)));")]
    [InlineData("o.Invitations(i => i.Deliver(invite => new SendInvitation(invite.Id, invite.Address))); o.Invitations(i => i.DeliverToParents(invite => new SendOrganizationInvitation(invite.Id, invite.Address)));")]
    [InlineData("o.Invitations(i => { i.Deliver(invite => new SendInvitation(invite.Id, invite.Address)); Elsewhere(i); });")]
    [InlineData("o.Invitations(Partitions);")]
    [InlineData("Action<InvitationOptions> configure = Partitions; o.Invitations(configure);")]
    [InlineData("o.Invitations(i => { });")]
    public async Task An_organizations_delivery_or_a_configuration_out_of_sight_builds(string configure) =>
        Assert.Empty(await ComposedAsync(configure));

    [Fact]
    public async Task A_partitions_delivery_alone_builds_where_the_staffs_invite_isnt_served_or_in_a_test()
    {
        const string Partitions = "o.Invitations(i => i.Deliver(invite => new SendInvitation(invite.Id, invite.Address)));";

        Assert.Empty(await ComposedAsync(Partitions, handled: false));
        Assert.Empty(await ComposedAsync(Partitions, role: "PipelineTest"));
    }
}
