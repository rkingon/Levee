using System.Globalization;

namespace Levee.Analyzers.Tests;

/// <summary>What the alpha.4 release audit found in the generator, held to.</summary>
public sealed class Alpha4AuditTests
{
    private const string Size = "public enum Size { Small, Large }";

    private const string TierValue = """
        public enum Plan { Pro, Free }
        [System.Text.Json.Serialization.JsonConverter(typeof(TierJson))][ValueObject(typeof(Plan))] public readonly record struct Tier(Plan Value);
        public sealed class TierJson : System.Text.Json.Serialization.JsonConverter<Tier>
        {
            public override Tier Read(ref System.Text.Json.Utf8JsonReader r, System.Type t, System.Text.Json.JsonSerializerOptions o) => new(System.Text.Json.JsonSerializer.Deserialize<Plan>(ref r, o));
            public override void Write(System.Text.Json.Utf8JsonWriter w, Tier v, System.Text.Json.JsonSerializerOptions o) => System.Text.Json.JsonSerializer.Serialize(w, v.Value, o);
        }
        """;

    [Theory]
    [InlineData("public enum Size { Small = 1, Large = 1 }", "Size A", "names Small and Large the one value")]
    [InlineData("public enum Size { Small, Large, Big = Large }", "Size A", "names Large and Big the one value")]
    [InlineData("", "int B, System.Guid A = default", "defaults to System.Guid's zero (= default)")]
    [InlineData(Size, "Size A = (Size)5", "defaults to 5, which names no member of Size")]
    [InlineData("", "double A = double.NaN", "defaults to NaN, which the wire can't write")]
    [InlineData("", "float A = float.PositiveInfinity", "defaults to Infinity, which the wire can't write")]
    // Round two: what the wire writes as one name, and a default it can't write back.
    [InlineData("public enum Plan { Pro, PRO }", "Plan A", "writes Pro and PRO by one name, pro")]
    [InlineData("public sealed record Line([property: System.Text.Json.Serialization.JsonPropertyName(\"sku\")] int Code, int Sku);", "Line A", "writes Code and Sku under one name, sku")]
    [InlineData("", "int Ab, int AB", "writes Ab and AB under one name, ab")]
    [InlineData("", "string A = null!", "defaults to null, which the member doesn't take")]
    [InlineData("public sealed record Box<T>(T Item = default!) where T : class;", "Box<string> A", "defaults to null, which the member doesn't take")]
    [InlineData("", "string A = \"\\ud800\"", "defaults to text with half a surrogate pair")]
    [InlineData("", "char A = '\\udc00'", "defaults to half a surrogate pair")]
    // Round three: an enum is its members' names and nothing else, however it's carried.
    [InlineData("public enum Plan { [System.Text.Json.Serialization.JsonStringEnumMemberName(\"pro-plan\")] Pro, Free }", "Plan A", "carries [JsonStringEnumMemberName]")]
    [InlineData("[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<Plan>))] public enum Plan { Pro, Free }", "Plan A", "carries [JsonConverter]")]
    [InlineData("[System.Flags] public enum Tags { None = 0, Red = 1, Blue = 2 }", "Tags A", "is [Flags]")]
    [InlineData("[System.Flags] public enum Tags { None = 0, Red = 1, Blue = 2 }", "System.Collections.Generic.Dictionary<Tags, int> A", "is [Flags]")]
    [InlineData(TierValue, "Tier A", "is a value object written as the enum Plan")]
    // Round four: a choice whose cases a reader can't tell apart.
    [InlineData(TwoAsOne, "Shape A", "names Circle and Square by one discriminator, \"x\"")]
    // Round five: a case under two names, which the wire can't write.
    [InlineData(OneAsTwo, "Shape A", "names Circle by \"a\" and \"b\"")]
    // Its verification: a case is a record, as the catalog's parse reads one, never a value object.
    [InlineData(ValueCase, "Shape A", "names Code as a case, which is a value object")]
    public async Task What_the_catalog_cant_show_as_the_wire_writes_it_is_outside_the_language(string types, string members, string problem)
    {
        var output = await Compile(types, members);

        var refused = Assert.Single(output.Errors, e => e.Id == "LEVEE104").GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains(problem, refused, StringComparison.Ordinal);
        Assert.Contains("Fix: ", refused, StringComparison.Ordinal);
    }

    private const string TwoAsOne = """
        [System.Text.Json.Serialization.JsonDerivedType(typeof(Circle), "x")][System.Text.Json.Serialization.JsonDerivedType(typeof(Square), "x")]
        public abstract record Shape;
        public sealed record Circle(int R) : Shape;
        public sealed record Square(int Side) : Shape;
        """;

    private const string OneAsTwo = """
        [System.Text.Json.Serialization.JsonDerivedType(typeof(Circle), "a")][System.Text.Json.Serialization.JsonDerivedType(typeof(Circle), "b")]
        public abstract record Shape;
        public sealed record Circle(int R) : Shape;
        """;

    internal const string ValueCase = """
        [System.Text.Json.Serialization.JsonDerivedType(typeof(Circle), "c")][System.Text.Json.Serialization.JsonDerivedType(typeof(Code), "k")]
        public abstract record Shape;
        public sealed record Circle(int R) : Shape;
        [System.Text.Json.Serialization.JsonConverter(typeof(CodeJson))][ValueObject(typeof(string))] public sealed record Code(string Value) : Shape;
        public sealed class CodeJson : System.Text.Json.Serialization.JsonConverter<Code>
        {
            public override Code Read(ref System.Text.Json.Utf8JsonReader r, System.Type t, System.Text.Json.JsonSerializerOptions o) => new(r.GetString()!);
            public override void Write(System.Text.Json.Utf8JsonWriter w, Code v, System.Text.Json.JsonSerializerOptions o) => w.WriteStringValue(v.Value);
        }
        """;

    private const string StringAndNumber = """
        [System.Text.Json.Serialization.JsonDerivedType(typeof(Circle), "1")][System.Text.Json.Serialization.JsonDerivedType(typeof(Square), 1)]
        public abstract record Shape;
        public sealed record Circle(int R) : Shape;
        public sealed record Square(int Side) : Shape;
        """;

    [Theory]
    [InlineData(StringAndNumber, "Shape A")]
    [InlineData(Size, "Size A = Size.Large, Size? B = null, Size? C = Size.Small")]
    [InlineData("", "int A = 0, int B = default, int? C = default, string? D = null, System.Guid? E = null, double F = 0.5")]
    [InlineData("public enum Plan { ProPlan, Free }", "Plan A = Plan.ProPlan, System.Collections.Generic.Dictionary<Plan, int> B")]
    [InlineData("public sealed record Line([property: System.Text.Json.Serialization.JsonPropertyName(\"code\")] int Sku, int Size);", "Line A")]
    [InlineData("public sealed record Box<T>(T Item = default!);", "Box<string> A, string B = \"\\ud83d\\ude00\"")]
    public async Task A_default_the_wire_writes_and_an_enum_whose_values_are_its_own_are_in_it(string types, string members) =>
        Assert.DoesNotContain("LEVEE104", (await Compile(types, members)).Ids);

    [Fact]
    public async Task What_a_job_keeps_is_held_to_the_same()
    {
        var output = await Probe.CompileAsync("Application", """
            using Levee;
            using System.Threading;
            using System.Threading.Tasks;
            public enum Plan { Free = 0, Basic = 0 }
            public sealed record Input(string Tenant, Plan Plan);
            public sealed class Run : IProcess<Input>
            {
                public Task RunAsync(Input input, ProcessContext context, CancellationToken ct) => Task.CompletedTask;
            }
            """, "App.Application", [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration]);

        Assert.Contains(output.Errors, e => e.Id == "LEVEE115" && e.GetMessage(CultureInfo.InvariantCulture).Contains("names Free and Basic the one value", StringComparison.Ordinal));
    }

    /// <summary>
    /// Round five: a Kernel's value holds a secret in a member no other assembly can see. Contracts compiled against it can't
    /// look there, so what the Kernel's own generator published is what tells it, and the catalog's <c>replayable</c> is what
    /// the dispatcher, which sees every member, decides by.
    /// </summary>
    [Fact]
    public async Task A_secret_another_assembly_cant_see_is_counted_where_its_type_is_compiled()
    {
        var kernel = await Probe.CompileAsync("Kernel", """
            using Levee;
            using System.Text.Json;
            using System.Text.Json.Serialization;
            namespace Shop;
            [JsonConverter(typeof(TokenJson))][ValueObject(typeof(string))]
            public sealed record Token(string Value)
            {
                [JsonInclude, Secret] private string Seal { get; init; } = "";
            }
            public sealed class TokenJson : JsonConverter<Token>
            {
                public override Token Read(ref Utf8JsonReader r, System.Type t, JsonSerializerOptions o) => new(r.GetString()!);
                public override void Write(Utf8JsonWriter w, Token v, JsonSerializerOptions o) => w.WriteStringValue(v.Value);
            }
            """, "Shop.Kernel", [GeneratorTests.Levee]);
        var reference = kernel.Reference();
        var contracts = await Probe.CompileAsync("Contracts", """
            using Levee;
            namespace Shop;
            public sealed record Issued(Token Token);
            [Operation("tokens.issue", "member", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
            public sealed record Issue(string Name) : IOperation<Issued>;
            """, "Shop.Contracts", [GeneratorTests.Levee, reference]);
        Assert.DoesNotContain(kernel.Errors.Concat(contracts.Errors), e => e.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error);

        Assert.Contains("LeveeHeldSecret(typeof(global::Shop.Token), \"Seal\", \"Seal\")", kernel.Generated("Levee.Assembly.g.cs"), StringComparison.Ordinal);
        Assert.Contains("\\\"replayable\\\":false", contracts.Generated("Levee.Assembly.g.cs"), StringComparison.Ordinal);

        // The dispatcher keeps a keyed write's answer only when this finds no secret in its result: the same answer.
        var images = new System.Runtime.Loader.AssemblyLoadContext("held", isCollectible: true);
        var kernelAssembly = images.LoadFromStream(Image(kernel));
        images.Resolving += (_, name) => name.Name == "Shop.Kernel" ? kernelAssembly : null;
        var issued = images.LoadFromStream(Image(contracts)).GetType("Shop.Issued", throwOnError: true)!;
        var find = typeof(OperationCatalog).Assembly.GetType("Levee.LeveeJson", throwOnError: true)!
            .GetMethod("FindSecret", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static, [typeof(System.Type), typeof(System.Text.Json.JsonSerializerOptions)])!;
        Assert.NotNull(find.Invoke(null, [issued, null]));
        images.Unload();
    }

    [Fact]
    public async Task What_a_kernel_hides_is_published_by_a_name_the_generated_file_can_write_or_not_at_all()
    {
        var kernel = await Probe.CompileAsync("Kernel", """
            using Levee;
            using System.Text.Json.Serialization;
            namespace Shop;
            public sealed record @event(string Name) { [JsonInclude, Secret] private string Seal { get; init; } = ""; }
            public sealed record Outer(int Id) { public sealed record Inner(int Id) { [JsonInclude, Secret] private string Seal { get; init; } = ""; } }
            public sealed record Box<T>(T Item) { [JsonInclude, Secret] private string Seal { get; init; } = ""; }
            file sealed record Local(int Id) { [JsonInclude, Secret] private string Seal { get; init; } = ""; }
            """, "Shop.Kernel", [GeneratorTests.Levee]);

        Assert.DoesNotContain(kernel.Errors, e => e.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error);
        var published = kernel.Generated("Levee.Assembly.g.cs");
        Assert.Contains("LeveeHeldSecret(typeof(global::Shop.@event), \"Seal\", \"Seal\")", published, StringComparison.Ordinal);
        Assert.Contains("LeveeHeldSecret(typeof(global::Shop.Outer.Inner), \"Seal\", \"Seal\")", published, StringComparison.Ordinal);
        Assert.Contains("LeveeHeldSecret(typeof(global::Shop.Box<>), \"Seal\", \"Seal\")", published, StringComparison.Ordinal);
        Assert.DoesNotContain("Local", published, StringComparison.Ordinal);
    }

    /// <summary>A kernel built before its generator published what it hides says nothing, which isn't "nothing hidden".</summary>
    [Fact]
    public async Task A_contract_reaching_a_kernel_built_before_it_published_what_it_hides_is_refused_rather_than_guessed()
    {
        var kernel = await Probe.CompileAsync("Kernel", """
            using Levee;
            using System.Text.Json;
            using System.Text.Json.Serialization;
            namespace Shop;
            [JsonConverter(typeof(TokenJson))][ValueObject(typeof(string))]
            public sealed record Token(string Value) { [JsonInclude, Secret] private string Seal { get; init; } = ""; }
            public sealed class TokenJson : JsonConverter<Token>
            {
                public override Token Read(ref Utf8JsonReader r, System.Type t, JsonSerializerOptions o) => new(r.GetString()!);
                public override void Write(Utf8JsonWriter w, Token v, JsonSerializerOptions o) => w.WriteStringValue(v.Value);
            }
            """, "Shop.Kernel", [GeneratorTests.Levee]);
        var reference = Unpublished(kernel);
        var contracts = await Probe.CompileAsync("Contracts", """
            using Levee;
            namespace Shop;
            public sealed record Issued(Token Token);
            [Operation("tokens.issue", "member", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
            public sealed record Issue(string Name) : IOperation<Issued>;
            """, "Shop.Contracts", [GeneratorTests.Levee, reference]);
        var holder = await Probe.CompileAsync("Kernel", """
            using Levee;
            using System.Text.Json.Serialization;
            namespace Shop.More;
            public sealed record Wallet(int Id) { [JsonInclude] private Shop.Token Held { get; init; } = new(""); }
            """, "Shop.More", [GeneratorTests.Levee, reference]);

        var refused = Assert.Single(contracts.Errors, e => e.Id == "LEVEE020");
        Assert.Contains("Shop.Issue reaches types of Shop.Kernel", refused.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Contains("rebuild Shop.Kernel with Levee 0.0.1-alpha.4", refused.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.DoesNotContain("LeveeContract(", contracts.Generated("Levee.Assembly.g.cs"), StringComparison.Ordinal);
        Assert.Contains(holder.Errors, e => e.Id == "LEVEE020" && e.GetMessage(System.Globalization.CultureInfo.InvariantCulture).StartsWith("Shop.More.Wallet reaches types of Shop.Kernel", StringComparison.Ordinal));
    }

    /// <summary>
    /// A secret found first doesn't settle the rest: a contract reaching a kernel built before alpha.4 is refused whatever
    /// else it carries, since every roled assembly it reaches must publish what it hides.
    /// </summary>
    [Fact]
    public async Task A_contract_reaching_an_unpublished_kernel_is_refused_though_it_carries_a_secret_of_its_own()
    {
        var kernel = await Probe.CompileAsync("Kernel", """
            using Levee;
            using System.Text.Json;
            using System.Text.Json.Serialization;
            namespace Shop;
            [JsonConverter(typeof(TokenJson))][ValueObject(typeof(string))]
            public sealed record Token(string Value);
            public sealed class TokenJson : JsonConverter<Token>
            {
                public override Token Read(ref Utf8JsonReader r, System.Type t, JsonSerializerOptions o) => new(r.GetString()!);
                public override void Write(Utf8JsonWriter w, Token v, JsonSerializerOptions o) => w.WriteStringValue(v.Value);
            }
            """, "Shop.Kernel", [GeneratorTests.Levee]);
        var contracts = await Probe.CompileAsync("Contracts", """
            using Levee;
            namespace Shop;
            [Operation("tokens.issue", "member", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
            public sealed record Issue([property: Secret] string Password, Token Token) : IOperation<int>;
            """, "Shop.Contracts", [GeneratorTests.Levee, Unpublished(kernel)]);

        var refused = Assert.Single(contracts.Errors, e => e.Id == "LEVEE020");
        Assert.Contains("Shop.Issue reaches types of Shop.Kernel", refused.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    /// <summary>
    /// A kernel's nested record whose hidden member is typed by its holder's type parameter (<c>Outer&lt;T&gt;.Slot</c>): what
    /// it carries is the holder's argument, so the kernel publishes that parameter, and a contract compiled against it finds the
    /// secret its argument holds, as the dispatcher does.
    /// </summary>
    [Fact]
    public async Task A_secret_carried_through_an_enclosing_types_parameter_is_counted_across_assemblies()
    {
        var kernel = await Probe.CompileAsync("Kernel", """
            using Levee;
            using System.Text.Json.Serialization;
            namespace Shop;
            public sealed record Password([property: Secret] string Value);
            public static class Outer<T>
            {
                public sealed record Slot(int Id) { [JsonInclude] private T Held { get; init; } = default!; }
            }
            """, "Shop.Kernel", [GeneratorTests.Levee]);
        var contracts = await Probe.CompileAsync("Contracts", """
            using Levee;
            using System.Text.Json;
            using System.Text.Json.Serialization;
            namespace Shop;
            [JsonConverter(typeof(TokenJson))][ValueObject(typeof(string))]
            public sealed record Token(string Value) { [JsonInclude] public Outer<Password>.Slot? Slot { get; init; } }
            public sealed class TokenJson : JsonConverter<Token>
            {
                public override Token Read(ref Utf8JsonReader r, System.Type t, JsonSerializerOptions o) => new(r.GetString()!);
                public override void Write(Utf8JsonWriter w, Token v, JsonSerializerOptions o) => w.WriteStringValue(v.Value);
            }
            public sealed record Issued(Token Token);
            [Operation("tokens.issue", "member", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
            public sealed record Issue(string Name) : IOperation<Issued>;
            """, "Shop.Contracts", [GeneratorTests.Levee, kernel.Reference()]);
        Assert.DoesNotContain(kernel.Errors.Concat(contracts.Errors), e => e.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error);

        Assert.Contains("LeveeHeldSecret(typeof(global::Shop.Outer<>.Slot), null, null, 0)", kernel.Generated("Levee.Assembly.g.cs"), StringComparison.Ordinal);
        Assert.Contains("\\\"replayable\\\":false", contracts.Generated("Levee.Assembly.g.cs"), StringComparison.Ordinal);

        var images = new System.Runtime.Loader.AssemblyLoadContext("enclosing", isCollectible: true);
        var kernelAssembly = images.LoadFromStream(Image(kernel));
        images.Resolving += (_, name) => name.Name == "Shop.Kernel" ? kernelAssembly : null;
        var issued = images.LoadFromStream(Image(contracts)).GetType("Shop.Issued", throwOnError: true)!;
        var find = typeof(OperationCatalog).Assembly.GetType("Levee.LeveeJson", throwOnError: true)!
            .GetMethod("FindSecret", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static, [typeof(System.Type), typeof(System.Text.Json.JsonSerializerOptions)])!;
        Assert.NotNull(find.Invoke(null, [issued, null]));
        images.Unload();
    }

    /// <summary>The kernel as a Levee before alpha.4 built it: its role written, and nothing of what it hides.</summary>
    private static Microsoft.CodeAnalysis.PortableExecutableReference Unpublished(Probe.Output output)
    {
        var generated = output.Compilation.SyntaxTrees.Single(t => t.FilePath.EndsWith("Levee.Assembly.g.cs", StringComparison.Ordinal));
        var lines = generated.ToString().Split('\n').Where(l => !l.Contains("LeveeHeldSecret", StringComparison.Ordinal))
            .Select(l => l.Replace(", Metadata = 1", "", StringComparison.Ordinal));
        var before = output.Compilation.ReplaceSyntaxTree(generated,
            Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(string.Join('\n', lines), (Microsoft.CodeAnalysis.CSharp.CSharpParseOptions)generated.Options, generated.FilePath));
        using var image = new MemoryStream();
        Assert.True(before.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
        return Microsoft.CodeAnalysis.MetadataReference.CreateFromImage(image.ToArray());
    }

    private static MemoryStream Image(Probe.Output output)
    {
        var image = new MemoryStream();
        Assert.True(output.Compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
        image.Position = 0;
        return image;
    }

    private static Task<Probe.Output> Compile(string types, string members) =>
        Probe.CompileAsync("Contracts", $$"""
            using Levee;
            {{types}}
            [Operation("audit.check", "member", Platform = true)] public sealed record Check({{members}}) : IOperation<int>;
            """, "App.Contracts", [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration]);
}
