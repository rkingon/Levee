using Fixture = Levee.Fixtures.Plans;

namespace Levee.Plans.Tests;

/// <summary>
/// The plans, flags and settings an app declares, as the Host's start judges them: every problem said at once, each with its
/// fix, and nothing read from declarations that don't hold. The fixture's are what no build lets through.
/// </summary>
public sealed class DeclarationTests
{
    private static OperationDescriptor Of<TOperation>(string name, bool unscoped = false) where TOperation : class, IOperation<int> =>
        OperationDescriptor.Create<TOperation, int>(name, "", "member", Effects.Read, Idempotency.Safe, platform: false,
            metadata: [.. typeof(TOperation).GetCustomAttributes(inherit: false).OfType<Attribute>()], unscoped: unscoped);

    private static readonly OperationDescriptor[] Operations =
        [Of<Fixture.Lookup>("probe.lookup"), Of<Fixture.Ring>("probe.call"), Of<Fixture.Export>("probe.export"), Of<Fixture.Everywhere>("probe.everywhere", unscoped: true)];

    [Theory]
    [InlineData("Pro's [Plan(\"Pro\")] isn't lowercase and dotted")]
    [InlineData("AlsoFree, Free each are the Default")]
    [InlineData("Pro's [Plan(Flags = [typeof(Unmarked)])] names Unmarked, which isn't a [Flag] record")]
    [InlineData("The plan Pro limits the quota calls, but it's counted By = QuotaBy.Subject")]
    [InlineData("The plan Pro limits the quota missing, but no operation declares that quota")]
    [InlineData("The plan Pro limits the quota lookups, but its limit is 0")]
    [InlineData("probe.everywhere's [Gated(typeof(Unmarked))] names Unmarked, which isn't a [Flag] record")]
    [InlineData("probe.everywhere is [Gated(typeof(Unmarked))], but it's unscoped")]
    [InlineData("Undefaulted is a tenant's settings, but a member has no default")]
    [InlineData("Keyed is a tenant's settings, but it holds a secret")]
    public void Each_problem_is_said_with_its_fix(string problem)
    {
        var declared = new PlanDeclarations(Operations, typeof(Fixture.Free).Assembly.GetTypes());

        Assert.Equal(10, declared.Problems.Count);
        Assert.Contains(" Fix: ", Assert.Single(declared.Problems, p => p.Contains(problem, StringComparison.Ordinal)), StringComparison.Ordinal);
    }

    [Fact]
    public void Nothing_is_read_from_declarations_that_dont_hold()
    {
        var declared = new PlanDeclarations(Operations, typeof(Fixture.Free).Assembly.GetTypes());

        Assert.Contains("isn't lowercase and dotted", Assert.Throws<InvalidOperationException>(() => declared.Plan("free")).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Declared_as_they_hold_a_plan_reads_its_flags_and_limits_and_settings_read_from_no_value_as_their_defaults()
    {
        var declared = new PlanDeclarations([Of<Fixture.Lookup>("probe.lookup"), Of<Fixture.Export>("probe.export")], [typeof(Fixture.Free), typeof(Fixture.CsvExports), typeof(Fixture.Branding)]);

        Assert.Empty(declared.Problems);
        Assert.Equal("free", declared.Default!.Name);
        Assert.Equal(2, declared.Default.Limits["lookups"]);
        Assert.True(declared.Limiting);
        Assert.Equal("exports.csv", declared.Flag(typeof(Fixture.CsvExports)));
        Assert.Equal("branding", declared.Settings(typeof(Fixture.Branding)));
        Assert.Contains("Undefaulted is a tenant's settings, but a member has no default",
            Assert.Throws<InvalidOperationException>(() => declared.Settings(typeof(Fixture.Undefaulted))).Message, StringComparison.Ordinal);
        Assert.Contains("Unmarked isn't a [Flag] record", Assert.Throws<InvalidOperationException>(() => declared.Flag(typeof(Fixture.Unmarked))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_no_plan_declared_a_quota_holds_to_its_own_limit_and_no_plan_is_read()
    {
        var declared = new PlanDeclarations([Of<Fixture.Lookup>("probe.lookup")], []);

        Assert.Empty(declared.Problems);
        Assert.Null(declared.Default);
        Assert.False(declared.Limiting);
        // No plan sets a limit, so none is read: the reader's context is never touched.
        var limits = new PlanLimits(null!, declared);
        Assert.Null(await limits.LimitAsync(Operations[0].Quota!, null!, TestContext.Current.CancellationToken));
    }
}
