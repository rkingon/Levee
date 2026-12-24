using System.Globalization;

namespace Levee.Analyzers.Tests;

/// <summary>
/// LEVEE215: an input naming its holder is the platform's own operation's; and Holders = Any reaches the descriptor. LEVEE216:
/// what reaches every holder opens no credential.
/// </summary>
public sealed class HolderRuleTests
{
    [Theory]
    [InlineData("""[Operation("connections.rotate", "admin", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Internal = true)] public sealed record Op(string Tenant, string? Agent) : IOperation<int>, IScopedOperation, IHeldOperation { string IScopedOperation.ScopeKey => Tenant; string? IHeldOperation.HolderKey => Agent; }""",
        false)]
    [InlineData("""[Operation("connections.rotate", "admin", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)] public sealed record Op(string Tenant, string? Agent) : IOperation<int>, IScopedOperation, IHeldOperation { string IScopedOperation.ScopeKey => Tenant; string? IHeldOperation.HolderKey => Agent; }""",
        true)]
    [InlineData("""[Operation("connections.list", "member")] public sealed record Op(string Tenant) : IOperation<int>, IScopedOperation { string IScopedOperation.ScopeKey => Tenant; }""",
        false)]
    [InlineData("""[Operation("connections.rotate", "admin", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)] public sealed record Op(string Tenant) : IOperation<int>, IScopedOperation, IHeldOperation { string IScopedOperation.ScopeKey => Tenant; string? IHeldOperation.HolderKey => null; }""",
        false)]
    [InlineData("""[Operation("connections.rotate", "admin", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)] public sealed record Op(string Tenant) : IOperation<int>, IScopedOperation, IHeldOperation { string IScopedOperation.ScopeKey => Tenant; string? IHeldOperation.HolderKey { get { return string.Empty; } } }""",
        false)]
    [InlineData("""[Operation("connections.rotate", "admin", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)] public sealed record Op(string Tenant) : IOperation<int>, IScopedOperation, IHeldOperation { string IScopedOperation.ScopeKey => Tenant; string? IHeldOperation.HolderKey => " "; }""",
        true)]
    public async Task An_input_names_its_holder_only_on_the_platforms_own_operation(string operation, bool refused)
    {
        var name = $"Held{operation.GetHashCode(StringComparison.Ordinal):x8}";
        var output = await Probe.CompileAsync(new Probe.Settings("Contracts"), $"using Levee;\n{operation}", name, GeneratorTests.Levee);

        if (!refused)
        {
            Assert.Empty(output.Errors);
            return;
        }
        var error = Assert.Single(output.Errors);
        Assert.Equal("LEVEE215", error.Id);
        Assert.StartsWith("connections.rotate takes its holder from its input (Op is an IHeldOperation) and a client can call it", error.GetMessage(CultureInfo.InvariantCulture),
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""[Operation("agents.drive_connect", "admin", Effects = Effects.Write, Idempotency = Idempotency.None, Holders = Holders.Consent)] public sealed record Op(string Tenant, string Agent) : IOperation<int>, IScopedOperation, IHeldOperation { string IScopedOperation.ScopeKey => Tenant; string? IHeldOperation.HolderKey => Agent; }""",
        null)]
    [InlineData("""[Operation("agents.drive_connect", "admin", Effects = Effects.Write, Idempotency = Idempotency.None, Holders = Holders.Consent)] public sealed record Op(string Tenant) : IOperation<int>, IScopedOperation { string IScopedOperation.ScopeKey => Tenant; }""",
        "agents.drive_connect consents for a holder (Holders = Holders.Consent), and Op doesn't name the one it consents for in the partition it runs in")]
    [InlineData("""[Operation("agents.drive_connect", "admin", Effects = Effects.Write, Idempotency = Idempotency.None, Holders = Holders.Consent, CallerScoped = true)] public sealed record Op(string Agent) : IOperation<int>, IHeldOperation { string? IHeldOperation.HolderKey => Agent; }""",
        "agents.drive_connect consents for a holder (Holders = Holders.Consent), and Op doesn't name the one it consents for in the partition it runs in")]
    [InlineData("""[Operation("agents.drive_connect", "admin", Effects = Effects.Write, Idempotency = Idempotency.None, Holders = Holders.Consent)] public sealed record Op(string Tenant) : IOperation<int>, IScopedOperation, IHeldOperation { string IScopedOperation.ScopeKey => Tenant; string? IHeldOperation.HolderKey => ""; }""",
        "agents.drive_connect consents for a holder (Holders = Holders.Consent), and Op doesn't name the one it consents for in the partition it runs in")]
    [InlineData("""[Operation("agents.drive_watch", "admin", Holders = Holders.Consent)] public sealed record Op(string Tenant, string Agent) : ISubscription<int>, IScopedOperation, IHeldOperation { string IScopedOperation.ScopeKey => Tenant; string? IHeldOperation.HolderKey => Agent; }""",
        "agents.drive_watch consents for a holder (Holders = Holders.Consent) and is a subscription (Op)")]
    public async Task A_consent_for_a_holder_names_the_holder_and_its_partition_and_a_client_calls_it(string operation, string? refused)
    {
        var name = $"Consent{operation.GetHashCode(StringComparison.Ordinal):x8}";
        var output = await Probe.CompileAsync(new Probe.Settings("Contracts"), $"using Levee;\n{operation}", name, GeneratorTests.Levee);

        if (refused is null)
        {
            Assert.Empty(output.Errors);
            return;
        }
        var error = Assert.Single(output.Errors);
        Assert.Equal("LEVEE215", error.Id);
        Assert.StartsWith(refused, error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Holders = Holders.Any", true)]
    [InlineData("Holders = Holders.Own", false)]
    [InlineData("Platform = false", false)]
    public async Task Reaching_every_holder_is_the_descriptors_as_the_contract_declares(string declared, bool every)
    {
        var output = await Probe.CompileAsync("Composition", $$"""
            using Levee;
            [Operation("connections.list", "admin", {{declared}})] public sealed record Op(string Tenant) : IOperation<int>, IScopedOperation { string IScopedOperation.ScopeKey => Tenant; }
            internal sealed class OpHandler : IOperationHandler<Op, int>
            {
                public System.Threading.Tasks.Task<Result<int>> HandleAsync(Op operation, OperationContext context, System.Threading.CancellationToken ct) =>
                    System.Threading.Tasks.Task.FromResult<Result<int>>(1);
            }
            """, "App", GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration);

        Assert.Equal(every, output.Generated("Levee.Composition.g.cs").Contains(".ReachingEveryHolder()", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Consenting_for_a_holder_is_the_descriptors_as_the_contract_declares()
    {
        var output = await Probe.CompileAsync("Composition", """
            using Levee;
            [Operation("agents.drive_connect", "admin", Effects = Effects.Write, Idempotency = Idempotency.None, Holders = Holders.Consent)] public sealed record Op(string Tenant, string Agent) : IOperation<int>, IScopedOperation, IHeldOperation { string IScopedOperation.ScopeKey => Tenant; string? IHeldOperation.HolderKey => Agent; }
            internal sealed class OpHandler : IOperationHandler<Op, int>
            {
                public System.Threading.Tasks.Task<Result<int>> HandleAsync(Op operation, OperationContext context, System.Threading.CancellationToken ct) =>
                    System.Threading.Tasks.Task.FromResult<Result<int>>(1);
            }
            """, "App", GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration);

        var generated = output.Generated("Levee.Composition.g.cs");
        Assert.Contains(".ConsentingForHolder()", generated, StringComparison.Ordinal);
        Assert.DoesNotContain(".ReachingEveryHolder()", generated, StringComparison.Ordinal);
    }

    private const string Pushes = """
        using Levee;
        namespace Acme.Contracts;
        [Credential] public sealed partial record DestinationKey([property: Secret] string Key);
        public sealed class Connection { public Sealed<DestinationKey> Key { get; private set; } = Sealed.Of(new DestinationKey("k")); public void Rotate(Sealed<DestinationKey> key) => Key = key; }
        [Operation("connections.push_any", "admin", Effects = Effects.External, Idempotency = Idempotency.Idempotent, Holders = Holders.Any)]
        public sealed record PushAny(string Tenant) : IOperation<Unit>, IScopedOperation { string IScopedOperation.ScopeKey => Tenant; }
        [Operation("connections.push", "member", Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
        public sealed record Push(string Tenant) : IOperation<Unit>, IScopedOperation { string IScopedOperation.ScopeKey => Tenant; }
        [Operation("connections.rotate_any", "admin", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Holders = Holders.Any)]
        public sealed record RotateAny(string Tenant, string Key) : IOperation<Unit>, IScopedOperation { string IScopedOperation.ScopeKey => Tenant; }
        """;

    private static async Task<Probe.Output> Handling(string handler)
    {
        var contracts = await Probe.CompileAsync("Contracts", Pushes, "Acme.Contracts", GeneratorTests.Levee);
        return await Probe.CompileAsync("Application", $$"""
            using System.Threading;
            using System.Threading.Tasks;
            using Levee;
            using Acme.Contracts;
            namespace Acme.Application;
            [Port] public interface IDestinations { Task<Result<Unit>> PushAsync(Sealed<DestinationKey> key, CancellationToken ct); }
            [Port] public interface IConnections { Task<Connection> FindAsync(CancellationToken ct); }
            public interface IKeyIndex { bool Contains(Sealed<DestinationKey> key); }
            {{handler}}
            """, "Acme.Application", GeneratorTests.Levee, contracts.Reference());
    }

    [Theory]
    [InlineData("await destinations.PushAsync((await connections.FindAsync(ct)).Key, ct)", "(await connections.FindAsync(ct)).Key")]
    [InlineData("await destinations.PushAsync(key, ct)", "key")]
    [InlineData("await connections.FindAsync(ct) is { Key: { } held } ? await destinations.PushAsync(held, ct) : Unit.Value", "held")]
    [InlineData("(await connections.FindAsync(ct)).Key is { } held ? await destinations.PushAsync(held, ct) : Unit.Value", "held")]
    public async Task What_reaches_every_holder_hands_no_credential_it_read_to_a_port(string push, string handed)
    {
        var output = await Handling($$"""
            internal sealed class PushAnyHandler(IConnections connections, IDestinations destinations) : IOperationHandler<PushAny, Unit>
            {
                public async Task<Result<Unit>> HandleAsync(PushAny operation, OperationContext context, CancellationToken ct)
                {
                    var key = (await connections.FindAsync(ct)).Key;
                    return {{push}};
                }
            }
            """);

        var refused = Assert.Single(output.Errors, d => d.Id == "LEVEE216");
        Assert.StartsWith($"PushAnyHandler handles PushAny, which reaches every holder's rows (Holders = Holders.Any), and hands {handed}, a credential read from a row, to IDestinations.PushAsync",
            refused.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Its_holders_call_hands_it_to_a_port_and_what_reaches_every_holder_looks_at_it_and_rotates_it()
    {
        var output = await Handling("""
            internal sealed class PushHandler(IConnections connections, IDestinations destinations) : IOperationHandler<Push, Unit>
            {
                public async Task<Result<Unit>> HandleAsync(Push operation, OperationContext context, CancellationToken ct) =>
                    await destinations.PushAsync((await connections.FindAsync(ct)).Key, ct);
            }
            internal sealed class RotateAnyHandler(IConnections connections) : IOperationHandler<RotateAny, Unit>
            {
                public async Task<Result<Unit>> HandleAsync(RotateAny operation, OperationContext context, CancellationToken ct)
                {
                    var connection = await connections.FindAsync(ct);
                    if (Kept(connection.Key))
                    {
                        connection.Rotate(Sealed.Of(new DestinationKey(operation.Key)));
                    }
                    return Unit.Value;
                }

                private static bool Kept(Sealed<DestinationKey>? key) => key is not null;
            }
            internal sealed class ListAnyHandler(IConnections connections, IDestinations destinations, System.Collections.Generic.ICollection<Sealed<DestinationKey>> seen,
                IKeyIndex index) : IOperationHandler<PushAny, Unit>
            {
                public async Task<Result<Unit>> HandleAsync(PushAny operation, OperationContext context, CancellationToken ct)
                {
                    if (seen.Contains((await connections.FindAsync(ct)).Key) || index.Contains((await connections.FindAsync(ct)).Key))
                    {
                        return Unit.Value;
                    }
                    var key = (await connections.FindAsync(ct)).Key;
                    key = Sealed.Of(new DestinationKey("new"));
                    return await destinations.PushAsync(key, ct);
                }
            }
            """);

        Assert.DoesNotContain("LEVEE216", output.Ids);
    }

    [Fact]
    public async Task A_handler_of_both_is_refused_in_the_every_holder_operations_handling_alone()
    {
        var output = await Handling("""
            internal sealed class PushesHandler(IConnections connections, IDestinations destinations) : IOperationHandler<Push, Unit>, IOperationHandler<PushAny, Unit>
            {
                async Task<Result<Unit>> IOperationHandler<Push, Unit>.HandleAsync(Push operation, OperationContext context, CancellationToken ct) =>
                    await destinations.PushAsync((await connections.FindAsync(ct)).Key, ct);

                async Task<Result<Unit>> IOperationHandler<PushAny, Unit>.HandleAsync(PushAny operation, OperationContext context, CancellationToken ct) =>
                    await destinations.PushAsync((await connections.FindAsync(ct)).Key, ct);
            }
            """);

        var refused = Assert.Single(output.Errors, d => d.Id == "LEVEE216");
        Assert.StartsWith("PushesHandler handles PushAny", refused.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    /// <summary>Code the compiler refuses (a local initialized from itself) is its error alone, followed without end by nothing.</summary>
    [Fact]
    public async Task A_local_initialized_from_itself_is_the_compilers_error_alone()
    {
        var output = await Handling("""
            internal sealed class PushAnyHandler(IDestinations destinations) : IOperationHandler<PushAny, Unit>
            {
                public async Task<Result<Unit>> HandleAsync(PushAny operation, OperationContext context, CancellationToken ct)
                {
                    Sealed<DestinationKey> key = key;
                    return await destinations.PushAsync(key, ct);
                }
            }
            """);

        Assert.Contains("CS0165", output.Ids);
        Assert.DoesNotContain("LEVEE216", output.Ids);
    }
}
