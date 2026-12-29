using System.Reflection;
using System.Runtime.Loader;

namespace Levee.Analyzers.Tests;

/// <summary>
/// A <c>[SharedRecord]</c> (LEVEE104): judged in the Contracts project that declares it, carried by another's operations, and
/// admitted by the catalog at start as the build admits it.
/// </summary>
public sealed class SharedRecordTests
{
    private const string Address = "[SharedRecord] public sealed record Address(string Line1, string? Line2, string City);";

    private static Task<Probe.Output> HomeAsync(string code, string role = "Contracts", string name = "Acme.Contracts") =>
        Probe.CompileAsync(new Probe.Settings(role), $"using Levee;\nnamespace Acme;\n{code}", name, GeneratorTests.Levee);

    private static Task<Probe.Output> CarriedAsync(Probe.Output home, string input, string result = "int", string name = "Crm.Contracts") =>
        Probe.CompileAsync(new Probe.Settings("Contracts"), $$"""
            using Levee;
            using Acme;
            [Operation("customers.move", "member", Platform = true)] public sealed record Move({{input}}) : IOperation<{{result}}>;
            """, name, GeneratorTests.Levee, home.Reference());

    private static string? Started(Probe.Output home, Probe.Output carrier)
    {
        var context = new AssemblyLoadContext(null, isCollectible: true);
        Assembly Loaded(Probe.Output output)
        {
            using var image = new MemoryStream();
            Assert.True(output.Compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
            image.Position = 0;
            return context.LoadFromStream(image);
        }
        Loaded(home);
        var prove = typeof(OperationCatalog).GetMethod("Prove", BindingFlags.NonPublic | BindingFlags.Static, [typeof(IEnumerable<(string, Type)>), typeof(bool)])!;
        var move = Loaded(carrier).GetType("Move", throwOnError: true)!;
        return Record.Exception(() => prove.Invoke(null, [new[] { ("customers.move", move) }, true]))?.InnerException?.Message;
    }

    [Theory]
    [InlineData(Address, "Address To", "int")]
    [InlineData(Address, "Address? To, System.Collections.Generic.IReadOnlyList<Address> Past", "Address")]
    [InlineData(Address + "[SharedRecord] public sealed record Site(string Name, Address At);", "Site To, Address Billing", "Site")]
    [InlineData("""
        [SharedRecord][System.Text.Json.Serialization.JsonDerivedType(typeof(Card), "card")] public abstract record Pay;
        [SharedRecord] public sealed record Card(string Last4) : Pay;
        """, "Pay With", "Pay")]
    public async Task A_shared_record_is_carried_by_another_contracts_operations_at_build_and_at_start(string shared, string input, string result)
    {
        var home = await HomeAsync(shared);
        var carrier = await CarriedAsync(home, input, result);

        Assert.Empty(home.Errors);
        Assert.Empty(carrier.Errors);
        Assert.Null(Started(home, carrier));
    }

    [Theory]
    // Unmarked, whether met alone or after a shared record that carries it, in either order.
    [InlineData("public sealed record Address(string City);", "Address To", "Contracts")]
    [InlineData("public sealed record Address(string City); [SharedRecord] public sealed record Site(Address At);", "Site To, Address Billing", "Contracts")]
    [InlineData("public sealed record Address(string City); [SharedRecord] public sealed record Site(Address At);", "Address Billing, Site To", "Contracts")]
    // Marked where the domain's own types live, whose rules the wire wouldn't run.
    [InlineData(Address, "Address To", "Kernel")]
    public async Task A_record_unmarked_or_marked_outside_contracts_is_refused_at_build_and_at_start(string declared, string input, string role)
    {
        var home = await HomeAsync(declared, role);
        var carrier = await CarriedAsync(home, input);

        Assert.Contains("LEVEE104", carrier.Ids);
        Assert.Contains("Acme.Contracts's, not the contract's own", Started(home, carrier), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[SharedRecord] public sealed record Address { public string City { get; } }", "declares a member or constructor")]
    [InlineData("[SharedRecord] public sealed record Address(string City) { public Address(int zip) : this(\"\") { } }", "declares a member or constructor")]
    [InlineData("[SharedRecord] public sealed class Address { public string? City { get; set; } }", "isn't in the contract language")]
    [InlineData("[SharedRecord] public sealed record Page<T>(T Item);", "a generic one is another record")]
    [InlineData("[SharedRecord] public sealed record Tag<T>(string Name);", "a generic one is another record")]
    [InlineData("""
        [System.Text.Json.Serialization.JsonDerivedType(typeof(Card), "card")] public abstract record Pay(int Cents) { public int Cents { get; init; } = Cents * 2; }
        [SharedRecord] public sealed record Card(int Cents) : Pay(Cents);
        """, "mark Pay [SharedRecord] too")]
    [InlineData("[SharedRecord] public sealed record Address(object City);", "is untyped")]
    [InlineData("public sealed record Region(string Name); [SharedRecord] public sealed record Address(Region In);", "mark Region [SharedRecord] too")]
    [InlineData("""
        [SharedRecord][System.Text.Json.Serialization.JsonDerivedType(typeof(Card), "card")] public abstract record Pay;
        public sealed record Card(string Last4) : Pay;
        """, "mark Card [SharedRecord] too")]
    public async Task A_shared_record_is_judged_where_its_declared_though_no_operation_there_carries_it(string declared, string problem)
    {
        var home = await HomeAsync(declared);

        var error = Assert.Single(home.Errors, e => e.Id == "LEVEE104");
        Assert.Contains(problem, error.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Kernel")]
    [InlineData("Domain")]
    [InlineData("Application")]
    public async Task A_shared_record_is_declared_in_contracts_alone(string role)
    {
        var home = await HomeAsync(Address, role);

        var error = Assert.Single(home.Errors, e => e.Id == "LEVEE104");
        Assert.Contains($"it's declared in a {role} project", error.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Each_operation_carrying_a_shared_record_publishes_it_under_its_one_name()
    {
        var home = await HomeAsync(Address);
        var crm = await CarriedAsync(home, "Address To", "Address");
        var desk = await CarriedAsync(home, "Address From", name: "Desk.Contracts");

        foreach (var carrier in new[] { crm, desk })
        {
            var published = carrier.Compilation.Assembly.GetAttributes().Single(a => a.AttributeClass!.Name == "LeveeContractAttribute");
            Assert.Contains("\"Acme.Address\":{\"kind\":\"record\"", (string)published.ConstructorArguments[1].Value!, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("[SharedRecord] ", false)]
    [InlineData("", true)]
    public async Task What_a_process_keeps_may_hold_a_shared_record_no_operation_carries(string mark, bool refused)
    {
        var home = await HomeAsync(mark + "public sealed record Address(string City);");
        var output = await Probe.CompileAsync("Application", """
            using System.Threading;
            using System.Threading.Tasks;
            using Levee;
            public sealed record Input(string Tenant, Acme.Address To);
            public sealed class Run : IProcess<Input>
            {
                public Task RunAsync(Input input, ProcessContext context, CancellationToken ct) => Task.CompletedTask;
            }
            """, "App.Application", [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, home.Reference()]);

        Assert.Equal(refused, output.Ids.Contains("LEVEE115"));
    }

    [Theory]
    [InlineData("City", false)]
    [InlineData("Town", true)]
    public async Task A_required_vocabulary_describes_a_shared_record_no_operation_carries(string term, bool refused)
    {
        var home = await Probe.CompileAsync(new Probe.Settings("Contracts"), $$"""
            using Levee;
            [assembly: Vocabulary(typeof(Acme.Terms), Required = true)]
            namespace Acme;
            public static class Terms { public const string {{term}} = "Where it is."; }
            [SharedRecord] public sealed record Address(string City);
            """, "Acme.Contracts", GeneratorTests.Levee);

        Assert.Equal(refused, home.Ids.Contains("LEVEE122"));
    }
}
