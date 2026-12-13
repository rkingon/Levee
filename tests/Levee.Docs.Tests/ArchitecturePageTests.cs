namespace Levee.Docs.Tests;

public sealed class ArchitecturePageTests
{
    [Fact]
    public async Task The_examples_architecture_is_their_build() =>
        Repo.Holds("docs/reference/architecture.md", await ArchitecturePage.RenderAsync(TestContext.Current.CancellationToken));
}
