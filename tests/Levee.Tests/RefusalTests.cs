namespace Levee.Tests;

public sealed class RefusalTests
{
    [Fact]
    public void The_catalog_lists_what_the_policy_and_admissions_refuse_with_once() =>
        Assert.Equal(["access.maintenance", "access.platform", "access.suspended", "access.tenant", "access.unknown", "admission.closed"], Levee.Generated.LeveeComposition.Catalog.Refusals);
}
