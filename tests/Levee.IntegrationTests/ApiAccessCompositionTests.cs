using Levee.ApiAccess;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.IntegrationTests;

/// <summary>
/// Levee.ApiAccess' ports as every module's are: core's stand-in where the app doesn't compose it, each call refused with the
/// package that composes it; the module's own where it does, whichever registers first.
/// </summary>
public sealed class ApiAccessCompositionTests
{
    private sealed class ProbeDb : DbContext;

    private static readonly OperationCatalog Catalog = new([]);

    private static Type Resolved<TPort>(IServiceCollection services) => services.Last(d => d.ServiceType == typeof(TPort)).ImplementationType!;

    [Fact]
    public async Task Left_out_each_port_refuses_its_call_with_the_reference_that_composes_it()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddLevee(Catalog);
        services.AddLeveePostgres<ProbeDb>();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var ct = TestContext.Current.CancellationToken;

        var keys = await Assert.ThrowsAsync<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<IApiKeys>().ListAsync(ct));
        var clients = await Assert.ThrowsAsync<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<IRegisteredClients>().ListAsync(ct));

        Assert.StartsWith("An operation asked IApiKeys to list keys, and the app doesn't compose Levee's API access", keys.Message, StringComparison.Ordinal);
        Assert.StartsWith("An operation asked IRegisteredClients to list clients, and the app doesn't compose Levee's API access", clients.Message, StringComparison.Ordinal);
        Assert.All(new[] { keys, clients }, e => Assert.Contains("<PackageReference Include=\"Levee.ApiAccess\" />", e.Message, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Composed_the_modules_ports_are_its_own_whichever_registers_first(bool moduleFirst)
    {
        var services = new ServiceCollection();
        if (!moduleFirst)
        {
            services.AddLeveePostgres<ProbeDb>();
        }
        services.AddLeveeComposition(Catalog, null, null, [new ApiAccessModule()]);
        if (moduleFirst)
        {
            services.AddLeveePostgres<ProbeDb>();
        }

        Assert.Equal("PostgresApiKeys", Resolved<IApiKeys>(services).Name);
        Assert.Equal("PostgresRegisteredClients", Resolved<IRegisteredClients>(services).Name);
    }

    private sealed class FakeKeys : IApiKeys
    {
        public Task<Result<IssuedApiKey>> IssueAsync(Guid id, IReadOnlyCollection<string> access, DateTimeOffset? expiresAt, CancellationToken ct) => throw new NotSupportedException();

        public Task<Result<IssuedApiKey>> IssueForAsync(Guid id, string holder, IReadOnlyCollection<string> access, DateTimeOffset? expiresAt, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<bool> RevokeAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<Levee.ApiKey>> ListAsync(CancellationToken ct) => throw new NotSupportedException();
    }

    [Fact]
    public void A_port_registered_after_the_composition_is_the_one_resolved_and_one_before_is_the_modules()
    {
        var before = new ServiceCollection().AddScoped<IApiKeys, FakeKeys>();
        before.AddLeveeComposition(Catalog, null, null, [new ApiAccessModule()]);
        var after = new ServiceCollection();
        after.AddLeveeComposition(Catalog, null, null, [new ApiAccessModule()]);
        after.AddScoped<IApiKeys, FakeKeys>();

        Assert.Equal("PostgresApiKeys", Resolved<IApiKeys>(before).Name);
        Assert.Equal(typeof(FakeKeys), Resolved<IApiKeys>(after));
    }
}
