using Examples.Composition;
using Levee;
using Levee.Events;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting.Internal;

namespace Examples.Tests;

/// <summary>The app's drains as its composition declares them, and the S3 drain's client checked where that drain is declared.</summary>
public sealed class DrainsTests
{
    private static IReadOnlyList<IStartCheck> Declared(params (string Key, string Value)[] settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings.Select(s => KeyValuePair.Create(s.Key, (string?)s.Value))).Build();
        var services = new ServiceCollection();
        new EventsOptions().Drains(services, configuration, new HostingEnvironment { EnvironmentName = "Development" });
        return [.. services.BuildServiceProvider().GetServices<IStartCheck>()];
    }

    [Fact]
    public async Task A_bucket_with_the_drain_role_declares_the_s3_drain_and_a_start_without_its_client_is_refused()
    {
        var check = Assert.Single(Declared(("Postgres:Logins:drain:Username", "drain"), ("Events:S3:Bucket", "events")));

        var problem = Assert.Single(await check.ProblemsAsync(TestContext.Current.CancellationToken));
        Assert.Contains("no IAmazonS3 is composed", problem.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_bucket_without_the_drain_role_declares_no_drain_and_checks_no_client()
    {
        Assert.Empty(Declared(("Events:S3:Bucket", "events")));
    }
}
