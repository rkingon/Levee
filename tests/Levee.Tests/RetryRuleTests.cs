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
    [InlineData(Effects.Write | Effects.External, Idempotency.Conflicts, true, false)]
    [InlineData(Effects.External, Idempotency.Conflicts, true, false)]
    // Beside a read, an effect outside the platform is still one: no read's free retry.
    [InlineData(Effects.Read | Effects.External, Idempotency.Conflicts, true, false)]
    [InlineData(Effects.Read | Effects.External, Idempotency.Safe, true, false)]
    public void A_failed_try_is_tried_again_only_as_far_as_its_operation_declares_a_repeat_safe(Effects effects, Idempotency idempotency, bool writesHeld,
        bool again)
    {
        var descriptor = OperationDescriptor.Create<Echo, EchoView>("probe.rule", "", "member", effects, idempotency, platform: true);

        Assert.Equal(again, descriptor.MayTryAgain(writesHeld));
    }

    [Fact]
    public void Acting_outside_the_platform_is_never_read_only_even_beside_a_read() =>
        Assert.False(OperationDescriptor.Create<Echo, EchoView>("probe.rule", "", "member", Effects.Read | Effects.External, Idempotency.Conflicts, platform: true)
            .ReadOnly);
}
