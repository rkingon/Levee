using Examples.Contracts;
using Examples.Composition;
using Levee;
using Levee.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Tests.Declared;

/// <summary>
/// Inbound texts: routed and written only as the organization's connection a delivery verified, and the deliveries an operator
/// reads and replays.
/// </summary>
public sealed class TextsTests(PipelineFixture pipeline)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Dispatcher Dispatcher => pipeline.Host.Services.GetRequiredService<Dispatcher>();

    private async Task<Operator> KeptOperatorAsync()
    {
        var kept = new Operator($"ops-{Guid.NewGuid():N}");
        await Owner.RunAsync(pipeline, $"insert into operators (\"Id\", \"Subject\", \"AddedAt\") values (gen_random_uuid(), '{kept.Subject}', now())", Ct);
        return kept;
    }

    [Fact]
    public async Task A_conversation_stays_in_the_project_it_began_in_and_a_member_routes_nothing()
    {
        var organization = $"org-{Guid.NewGuid():N}";
        var line = InboundCallers.UnderParent("texts", "public.text_lines", Guid.CreateVersion7(), organization);
        var (first, second) = ($"{organization}-help", $"{organization}-sales");
        var ada = new Member("ada", first);
        // The organization's projects, as the app's own table names them through LeveeSchema.ScopeParents, and a conversation
        // that began in the first: the docs' app keeps no inbox table to write one through.
        await Owner.RunAsync(pipeline, $"""
            insert into levee_scope_parent (partition, parent) values ('{first}', '{organization}'), ('{second}', '{organization}');
            insert into levee_partition_claim (parent, kind, key, partition) values ('{organization}', 'route', 'conversation:+15550100:+15550111', '{first}');
            """, Ct);

        var routed = await Dispatcher.SendAsync(new RouteText("+15550100", "+15550111", "SALES"), line, Ct);
        var elsewhere = await Dispatcher.SendAsync(new ReceiveText(second, "evt-2", "+15550100", "+15550111", "Again"), line, Ct);
        var asMember = await Dispatcher.SendAsync(new RouteText("+15550100", "+15550111", "HELP"), ada, Ct);

        Assert.Equal(first, routed.Value.Project);
        Assert.Equal([first], Outcomes.Failed(elsewhere, ErrorKind.Conflict, "routing.elsewhere").Fields!["project"]);
        Assert.Equal(ErrorKind.Forbidden, asMember.Error?.Kind);
    }

    [Fact]
    public async Task An_operator_reads_the_deliveries_and_a_delivery_that_isnt_there_isnt_replayable()
    {
        var ops = await KeptOperatorAsync();

        var deliveries = await Dispatcher.SendAsync(new ListTextDeliveries(DateTimeOffset.UtcNow.AddMinutes(-1)), ops, Ct);
        var replayed = await Dispatcher.SendAsync(new ReplayText(Guid.CreateVersion7()), ops, Ct);

        Assert.True(deliveries.IsSuccess, deliveries.Error?.Message);
        Outcomes.Failed(replayed, ErrorKind.Conflict, "texts.not_replayable");
    }

    [Fact]
    public async Task A_member_asks_nothing_of_the_organizations_numbers_that_its_filter_reads()
    {
        var ada = new Member("ada", $"org-{Guid.NewGuid():N}-help");

        var asked = await Dispatcher.SendAsync(new HoldsNumber("+15550100"), ada, Ct);

        Assert.Equal(ErrorKind.Forbidden, asked.Error?.Kind);
    }

    [Fact]
    public async Task Only_the_system_routes_and_receives_a_text_sent_to_the_platforms_short_code()
    {
        var ada = new Member("ada", $"acme-{Guid.NewGuid():N}");

        var routed = await Dispatcher.SendAsync(new RouteShortCodeText("HELP"), ada, Ct);
        var received = await Dispatcher.SendAsync(new ReceiveShortCodeText(WorkScope.Partitioned(ada.Tenant, "live"), "short-code", "evt-1", "+15550111", "Hi"), ada, Ct);

        Assert.Equal((ErrorKind.Forbidden, ErrorKind.Forbidden), (routed.Error?.Kind, received.Error?.Kind));
    }
}
