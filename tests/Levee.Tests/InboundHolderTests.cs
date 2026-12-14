using System.Text.Json;

namespace Levee.Tests;

/// <summary>
/// A delivery bound to a held root's holder: its caller holds it, its binding and a job's carry it, and an unheld delivery's
/// job args and kept read's caller are what they were before holders.
/// </summary>
public sealed class InboundHolderTests
{
    [Fact]
    public void A_held_connections_caller_holds_its_rows_holder_in_its_scope_and_an_unheld_ones_none()
    {
        var held = new ConnectionInScope("agents", "public.agent_lines", Guid.CreateVersion7(), "acme", "agent:7");
        var unheld = new ConnectionInScope("agents", "public.agent_lines", Guid.CreateVersion7(), "acme");

        Assert.Equal(("agent:7", "acme"), (Dispatcher.HeldBy(held), ((IScopedPrincipal)held).ScopeKey));
        Assert.Equal("", unheld.Holder);
        Assert.Null(Dispatcher.HeldBy(unheld));
    }

    [Fact]
    public void An_unheld_connections_caller_serializes_as_it_did_before_holders()
    {
        var caller = new ConnectionInScope("agents", "public.agent_lines", Guid.Parse("0193f3a2-0000-7000-8000-000000000001"), "acme");

        Assert.DoesNotContain("Holder", JsonSerializer.Serialize(caller, caller.GetType()), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void An_unheld_deliverys_job_binding_is_written_as_before_and_a_held_ones_carries_its_holder_back()
    {
        var unheld = new DeliveryBound("public.agent_lines/1@scope:acme", "acme", null, null, null);
        var held = new DeliveryBound("public.agent_lines/1@holder:agent%3A7@scope:acme", "acme", null, null, null, "agent:7");

        Assert.Equal("""{"Namespace":"public.agent_lines/1@scope:acme","Scope":"acme","Parent":null,"Partition":null,"HandedTo":null}""", JsonSerializer.Serialize(unheld));
        Assert.Equal(held, JsonSerializer.Deserialize<DeliveryBound>(JsonSerializer.Serialize(held)));
        var caller = new JobPrincipal("connection/agents/public.agent_lines/1", System: false, "acme") { Holder = "agent:7" };
        held.Hold(caller);
        Assert.Equal("agent:7", Dispatcher.DeliveryBinding(caller)!.Holder);
    }

    [Theory]
    [InlineData("public.agent_lines/0193f3a2-0000-7000-8000-000000000001@holder:agent%3A7@scope:acme", true)]
    [InlineData("public.agent_lines/0193f3a2-0000-7000-8000-000000000001@scope:acme", false)]
    // An owner's own text, which isn't escaped, never spells a held namespace.
    [InlineData("public.agent_lines/0193f3a2-0000-7000-8000-000000000001@scope:acme@holder:agent:7", false)]
    [InlineData("public.agent_lines/0193f3a2-0000-7000-8000-000000000001@platform", false)]
    public void A_kept_namespace_is_a_held_connections_only_where_its_holder_follows_its_rows_key(string @namespace, bool held) =>
        Assert.Equal(held, InboundBinding.Held(@namespace));
}
