using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Levee.Modules.Tests;

/// <summary>
/// An app that doesn't compose Levee's inbound module: nothing of the inbox is installed, a Host registering a source doesn't
/// start, and what reaches a vendor's deliveries (a handler's <see cref="IInboundDeliveries"/>, a test's faked wire or socket)
/// is refused with the reference that composes them.
/// </summary>
public sealed class InboundUncomposedTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<LeveePostgres> StartAsync() =>
        LeveePostgres.StartAsync(new LeveePostgresOptions
        {
            Image = Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine",
            Shared = true,
            Modules = LeveeComposition.Modules,
        }, Ct);

    private static HostApplicationBuilder Builder(string app)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Production" });
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(app));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddDbContext<TallyDb>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveePostgres<TallyDb>();
        builder.Services.AddSingleton<IAccessPolicy, Anyone>();
        return builder;
    }

    [Fact]
    public async Task A_Host_with_a_source_doesnt_start_and_a_handlers_deliveries_are_refused_naming_the_module()
    {
        var builder = Builder("Host=127.0.0.1;Username=app");
        builder.Services.AddLeveeInbound<Hooks, Hook>("hooks", o => o.Connect = (_, _, _) => ValueTask.FromResult<InboundConnection?>(null));
        using var host = builder.Build();
        using var scope = host.Services.CreateScope();

        var problems = await Assert.Single(host.Services.GetServices<ILeveeStartCheck>().OfType<InboundComposedAtStart>()).ProblemsAsync(host.Services, Ct);
        var listed = await Assert.ThrowsAsync<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<IInboundDeliveries>().ListAsync("hooks", DateTimeOffset.MinValue, 10, Ct));

        Assert.StartsWith("The inbound sources hooks are registered, and the app doesn't compose Levee's inbound module", Assert.Single(problems), StringComparison.Ordinal);
        Assert.Contains("<PackageReference Include=\"Levee.Inbound\" />", problems[0], StringComparison.Ordinal);
        Assert.StartsWith("A vendor's deliveries were listed, and the app doesn't compose Levee's inbound module", listed.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A source needs a module that provides the deliveries, whatever it's named: one named otherwise that provides them starts,
    /// and one named <c>inbound</c> that provides nothing doesn't.
    /// </summary>
    [Fact]
    public async Task A_source_needs_the_module_that_provides_the_deliveries_not_one_named_inbound()
    {
        static async Task<IReadOnlyList<string>> Problems(LeveeModule module)
        {
            var services = new ServiceCollection();
            services.AddLeveeInbound<Hooks, Hook>("hooks", o => o.Connect = (_, _, _) => ValueTask.FromResult<InboundConnection?>(null));
            services.AddSingleton(new ComposedModules([module]));
            await using var provider = services.BuildServiceProvider();
            return await InboundComposedAtStart.Instance.ProblemsAsync(provider, Ct);
        }

        Assert.Empty(await Problems(new Declared("deliveries", typeof(IInboundDeliveries))));
        Assert.StartsWith("The inbound sources hooks are registered, and the app doesn't compose Levee's inbound module", Assert.Single(await Problems(new Declared("inbound"))),
            StringComparison.Ordinal);
    }

    private sealed class Declared(string name, params Type[] provides) : LeveeModule
    {
        internal override string Name => name;

        internal override int SchemaVersion => 0;

        internal override IReadOnlyList<Type> Provides => provides;
    }

    [Fact]
    public async Task Nothing_of_the_inbox_is_installed_and_a_faked_wire_or_socket_drives_nothing()
    {
        await using var postgres = await StartAsync();
        var builder = Builder(postgres.App);
        var wire = builder.Services.AddLeveeVendorWire("acme");
        await using var socket = await VendorSocket.StartAsync(Ct);
        builder.Services.AddLeveeVendorSocket(socket);
        using var host = builder.Build();
        await host.StartAsync(Ct);

        var polled = await Assert.ThrowsAsync<InvalidOperationException>(() => wire.PollAsync("hooks", Guid.CreateVersion7(), Ct));
        var held = await Assert.ThrowsAsync<InvalidOperationException>(() => socket.HoldAsync("hooks", Guid.CreateVersion7(), Ct));
        await host.StopAsync(Ct);

        Assert.StartsWith("The inbound source hooks was driven by a test in a Host that doesn't compose Levee's inbound module", polled.Message, StringComparison.Ordinal);
        Assert.Equal(polled.Message, held.Message);
        await using var connection = new NpgsqlConnection(postgres.Owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("select count(*) from pg_class where relname like 'levee\\_inbound%'", connection);
        Assert.Equal(0L, await command.ExecuteScalarAsync(Ct));
    }

    private sealed class Anyone : IAccessPolicy
    {
        public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) => ValueTask.FromResult<Error?>(null);
    }
}

public sealed record Hook(string Id);

internal sealed class Hooks : IInboundSource<Hook>
{
    public string? EventId(InboundEnvelope envelope) => null;

    public bool Verify(InboundEnvelope envelope, InboundMaterial material, DateTimeOffset now) => false;

    public Task<Result<Unit>> DeliverAsync(Hook record, InboundDelivery delivery, InboundSender send, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}
