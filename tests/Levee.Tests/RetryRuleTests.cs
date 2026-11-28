using Levee;

namespace Levee.Tests;

/// <summary>The one rule a client and a job each try a failed operation again by, read from what it declares.</summary>
public sealed class RetryRuleTests
{
    [Theory]
    [InlineData(Effects.Read, Idempotency.Safe, false, true)]
    [InlineData(Effects.Write, Idempotency.Idempotent, true, true)]
    [InlineData(Effects.Write, Idempotency.Conflicts, true, true)]
    [InlineData(Effects.Write, Idempotency.Idempotent, false, false)]
    [InlineData(Effects.Write | Effects.External, Idempotency.Idempotent, true, true)]
    [InlineData(Effects.Write | Effects.External, Idempotency.Idempotent, false, false)]
    public void A_failed_try_is_tried_again_only_as_far_as_its_operation_declares_a_repeat_safe(Effects effects, Idempotency idempotency, bool writesHeld,
        bool again)
    {
        var descriptor = OperationDescriptor.Create<Echo, EchoView>("probe.rule", "", "member", effects, idempotency, platform: true);

        Assert.Equal(again, descriptor.MayTryAgain(writesHeld));
    }

    [Fact]
    public void Acting_outside_the_platform_is_never_read_only_even_beside_a_read() =>
        Assert.False(OperationDescriptor.Create<Echo, EchoView>("probe.rule", "", "member", Effects.Read | Effects.External, Idempotency.Idempotent, platform: true)
            .ReadOnly);

    [Theory]
    [InlineData(Effects.External, Idempotency.Conflicts)]
    [InlineData(Effects.Write | Effects.External, Idempotency.None)]
    [InlineData(Effects.Read | Effects.External, Idempotency.Safe)]
    public void An_operation_acting_outside_the_platform_that_doesnt_declare_a_repeat_harmless_is_refused_where_the_catalog_is_made(Effects effects,
        Idempotency idempotency)
    {
        var refused = Assert.Throws<InvalidOperationException>(() =>
            new OperationCatalog([OperationDescriptor.Create<Echo, EchoView>("probe.rule", "", "member", effects, idempotency, platform: true)]));

        Assert.Contains("probe.rule acts outside the platform (Effects.External)", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: declare Idempotency.Idempotent", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void One_acting_outside_the_platform_that_declares_a_repeat_harmless_is_in_the_catalog() =>
        Assert.Single(new OperationCatalog([OperationDescriptor.Create<Echo, EchoView>("probe.rule", "", "member", Effects.Write | Effects.External,
            Idempotency.Idempotent, platform: true)]).All);
}
