namespace Levee.Analyzers.Tests;

public sealed partial class GeneratorTests
{
    [Theory]
    [InlineData("Composition", """_ = OperationDescriptor.Create<Ping, int>("ping", "", "x", Effects.Read, Idempotency.Safe, platform: true);""", true)]
    [InlineData("Composition", """_ = OperationDescriptor.CreateJoining<Ping, int>("ping", "", "x", Effects.Write, Idempotency.Idempotent, Join.Found);""", true)]
    [InlineData("Composition", """_ = new OperationCatalog([]);""", true)]
    [InlineData("PipelineTest", """_ = new OperationCatalog([]);""", false)]
    [InlineData("Composition", """Levee.Generated.LeveeRegistration_App.Register(null!, null);""", true)]
    [InlineData("Composition", """PortSelection.Bind<Ping>(null!, null, "P", "IPrices", new System.Collections.Generic.Dictionary<string, AdapterLifetime>(), null);""", true)]
    [InlineData("Composition", """_ = PortSelection.Wants(null, "P", "a");""", true)]
    [InlineData("Composition", """_ = Levee.Generated.LeveeComposition.Catalog.Find("ping")!.HoldingResult("!");""", true)]
    [InlineData("Composition", """_ = Levee.Generated.LeveeComposition.Catalog.Find("ping")!.ReachingEveryHolder();""", true)]
    public async Task The_catalog_is_built_only_by_generated_code(string role, string statement, bool refused)
    {
        var output = await CompileAgainstLevee(role, $$"""
            [Operation("ping", "x", Platform = true)] public sealed record Ping : IOperation<int>;
            internal sealed class PingHandler : IOperationHandler<Ping, int>
            {
                public System.Threading.Tasks.Task<Result<int>> HandleAsync(Ping operation, OperationContext context, System.Threading.CancellationToken ct) =>
                    System.Threading.Tasks.Task.FromResult<Result<int>>(1);
            }
            public static class Hand { public static void Go() { {{statement}} } }
            """, "App", GeneratorTests.Di, GeneratorTests.Configuration);

        Assert.Equal(refused, output.Ids.Contains("LEVEE020"));
    }

    [Theory]
    [InlineData("Host", "public static class Wire { public static System.Type Of(OperationDescriptor d) => d.InputType; }", true)]
    [InlineData("Projection", "public static class Wire { public static string Of(OperationDescriptor d) => d.Name; }", false)]
    [InlineData("Contracts", "public static class Send { public static System.Threading.Tasks.Task<Result<int>> Go(Dispatcher d, IOperation<int> o, Principal p) => d.SendAsync(o, p, default); }", true)]
    [InlineData("Host", "public static class Send { public static System.Threading.Tasks.Task<Result<int>> Go(Dispatcher d, IOperation<int> o, Principal p) => d.SendAsync(o, p, default); }", false)]
    [InlineData("Application", "public static class Send { public static System.Threading.Tasks.Task<Result<int>> Go(Dispatcher d, IOperation<int> o, Principal p) => d.SendAsync(o, p, default); }", false)]
    public async Task Sending_by_name_is_Levees_projections_alone(string role, string declaration, bool refused)
    {
        var output = await Probe.CompileAsync(new Probe.Settings(role, Exe: role == "Host"), "using Levee;\n" + declaration
            + (role == "Host" ? "\npublic static class Program { public static void Main() { } }" : ""), "App." + role, GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration);

        Assert.Equal(refused, output.Ids.Contains("LEVEE020"));
    }

    [Theory]
    [InlineData("System.Linq.Enumerable.ToList(System.Linq.Enumerable.Select(typeof(Program).Assembly.GetTypes(), t => System.Reflection.CustomAttributeExtensions.GetCustomAttribute<OperationAttribute>(t)))", true)]
    [InlineData("System.Attribute.GetCustomAttribute(typeof(Program), typeof(OperationAttribute))", true)]
    [InlineData("d.SendAsync((dynamic)op, p, System.Threading.CancellationToken.None)", true)]
    [InlineData("d.SendAsync((IOperation<int>)op, p, default)", false)]
    [InlineData("System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.ObsoleteAttribute>(typeof(Program))", false)]
    [InlineData("Tagged.Kind", false)]
    public async Task Operations_are_found_by_name_only_by_Levees_projections(string expression, bool refused)
    {
        var output = await Probe.CompileAsync(new Probe.Settings("Host", Exe: true), $$"""
            using Levee;
            [System.AttributeUsage(System.AttributeTargets.Class)] public sealed class KindAttribute(System.Type kind) : System.Attribute { public System.Type Kind { get; } = kind; }
            [Kind(typeof(OperationAttribute))] public static class Tagged { public static System.Type Kind => typeof(int); }
            public static class Program
            {
                public static void Main() { }
                public static object? Find(Dispatcher d, object op, Principal p) => {{expression}};
            }
            """, "App.Host", GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration);

        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        Assert.Equal(refused, output.Ids.Contains("LEVEE020"));
    }

    [Theory]
    [InlineData("typeof(Program).GetCustomAttributes(false).OfType<OperationAttribute>().Select(a => a.Name).ToList()", true)]
    [InlineData("typeof(Program).GetCustomAttributes(false).FirstOrDefault(a => a is OperationAttribute)", true)]
    [InlineData("typeof(Program).GetCustomAttributes(false) is [Levee.OperationAttribute op, ..] ? op.Name : null", true)]
    [InlineData("(OperationAttribute?)System.Attribute.GetCustomAttribute(typeof(Program), typeof(System.Attribute))", true)]
    [InlineData("typeof(OperationAttribute)", true)]
    [InlineData("typeof(Program).GetCustomAttributes(false).OfType<Named>().ToList()", true, "using Named = Levee.OperationAttribute;")]
    [InlineData("typeof(Program).GetCustomAttributes(false).OfType<System.ObsoleteAttribute>().ToList()", false)]
    [InlineData("Tagged.Kind", false)]
    public async Task OperationAttribute_is_named_only_as_an_attribute(string expression, bool refused, string header = "")
    {
        var output = await Probe.CompileAsync(new Probe.Settings("Host", Exe: true), $$"""
            {{header}}
            using System.Linq;
            using Levee;
            [System.AttributeUsage(System.AttributeTargets.Class)] public sealed class KindAttribute(System.Type kind) : System.Attribute { public System.Type Kind { get; } = kind; }
            [Kind(typeof(OperationAttribute))] public static class Tagged { public static System.Type Kind => typeof(int); }
            /// <summary>Not a <see cref="OperationAttribute"/>.</summary>
            public static class Program
            {
                public static void Main() { }
                public static object? Find() => {{expression}};
            }
            """, "App.Host", GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration);

        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        Assert.Equal(refused ? ["LEVEE020"] : [], output.Ids.Distinct());
        Assert.Equal(refused ? 1 : 0, output.Errors.Length);
    }

    [Theory]
    [InlineData("typeof(Dispatcher).GetMethod(\"SendJsonAsync\", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)", true)]
    [InlineData("d.GetType().GetMethod(\"SendFromClientAsync\")", true)]
    [InlineData("typeof(Program).GetMethod(\"Main\")", false)]
    [InlineData("System.Reflection.IntrospectionExtensions.GetTypeInfo(typeof(Dispatcher)).GetDeclaredMethod(\"SendJsonAsync\")", true)]
    [InlineData("System.Reflection.RuntimeReflectionExtensions.GetRuntimeMethods(typeof(Dispatcher))", true)]
    [InlineData("System.Type.GetType(\"Levee.Dispatcher, Levee\")!.GetMethods()", true)]
    [InlineData("System.Activator.CreateInstance(typeof(OperationContext))", true)]
    [InlineData("System.Reflection.IntrospectionExtensions.GetTypeInfo(typeof(Dispatcher)).DeclaredMethods", true)]
    [InlineData("((System.Func<object>)(() => { var t = typeof(int); t = typeof(Dispatcher); return t.GetFields(); }))()", true)]
    [InlineData("Held.GetMethods()", true)]
    [InlineData("Mine.GetMethods()", false)]
    public async Task Levees_own_types_are_called_not_reflected_into(string lookup, bool refused)
    {
        var output = await Probe.CompileAsync(new Probe.Settings("Host", Exe: true),
            $"using Levee;\npublic static class Program {{ public static void Main() {{ }} public static object? Find(Dispatcher d) => {lookup}; "
            + "static readonly System.Type Held = typeof(Dispatcher); static readonly System.Type Mine = typeof(Program); }",
            "App.Host", GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration);

        Assert.Equal(refused, output.Ids.Contains("LEVEE020"));
    }

    [Theory]
    [InlineData("[System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method, Name = \"SendJsonAsync\")] static extern object Send(Dispatcher d);", true)]
    [InlineData("[System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method, Name = \"Run\")] static extern void Run([System.Runtime.CompilerServices.UnsafeAccessorType(\"Levee.Worker, Levee\")] object w);", true)]
    [InlineData("[System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method, Name = \"SendJsonAsync\")] static extern System.Threading.Tasks.Task<Result<System.Text.Json.JsonElement>> SendJson(Dispatcher dispatcher, string name, System.Text.Json.JsonElement input, Principal principal, System.Threading.CancellationToken ct);", true)]
    [InlineData("[System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Constructor)] static extern OperationContext Make(Principal p, OperationDescriptor d, WorkScope s, System.DateTimeOffset now);", true)]
    [InlineData("[System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Field, Name = \"_items\")] static extern ref int[] Items(System.Collections.Generic.List<int> list);", false)]
    [InlineData("[System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method, Name = \"Log\")] static extern void Log(System.Collections.Generic.List<int> list, Principal who);", false)]
    public async Task An_unsafe_accessor_into_Levee_is_reflection_by_another_name(string accessor, bool refused)
    {
        var output = await Probe.CompileAsync(new Probe.Settings("Host", Exe: true),
            $"using Levee;\npublic static class Program {{ public static void Main() {{ }} {accessor} }}", "App.Host",
            GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration);

        Assert.Equal(refused, output.Ids.Contains("LEVEE020"));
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
            namespace Acme;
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
            """, "Acme.Kernel", [GeneratorTests.Levee]);
        var reference = kernel.Reference();
        var contracts = await Probe.CompileAsync("Contracts", """
            using Levee;
            namespace Acme;
            public sealed record Issued(Token Token);
            [Operation("tokens.issue", "member", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
            public sealed record Issue(string Name) : IOperation<Issued>;
            """, "Acme.Contracts", [GeneratorTests.Levee, reference]);
        Assert.DoesNotContain(kernel.Errors.Concat(contracts.Errors), e => e.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error);

        Assert.Contains("LeveeHeldSecret(typeof(global::Acme.Token), \"Seal\", \"Seal\")", kernel.Generated("Levee.Assembly.g.cs"), StringComparison.Ordinal);
        Assert.Contains("\\\"replayable\\\":false", contracts.Generated("Levee.Assembly.g.cs"), StringComparison.Ordinal);

        // The dispatcher keeps a keyed write's answer only when this finds no secret in its result: the same answer.
        var images = new System.Runtime.Loader.AssemblyLoadContext("held", isCollectible: true);
        var kernelAssembly = images.LoadFromStream(Image(kernel));
        images.Resolving += (_, name) => name.Name == "Acme.Kernel" ? kernelAssembly : null;
        var issued = images.LoadFromStream(Image(contracts)).GetType("Acme.Issued", throwOnError: true)!;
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
            namespace Acme;
            public sealed record @event(string Name) { [JsonInclude, Secret] private string Seal { get; init; } = ""; }
            public sealed record Outer(int Id) { public sealed record Inner(int Id) { [JsonInclude, Secret] private string Seal { get; init; } = ""; } }
            public sealed record Box<T>(T Item) { [JsonInclude, Secret] private string Seal { get; init; } = ""; }
            file sealed record Local(int Id) { [JsonInclude, Secret] private string Seal { get; init; } = ""; }
            """, "Acme.Kernel", [GeneratorTests.Levee]);

        Assert.DoesNotContain(kernel.Errors, e => e.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error);
        var published = kernel.Generated("Levee.Assembly.g.cs");
        Assert.Contains("LeveeHeldSecret(typeof(global::Acme.@event), \"Seal\", \"Seal\")", published, StringComparison.Ordinal);
        Assert.Contains("LeveeHeldSecret(typeof(global::Acme.Outer.Inner), \"Seal\", \"Seal\")", published, StringComparison.Ordinal);
        Assert.Contains("LeveeHeldSecret(typeof(global::Acme.Box<>), \"Seal\", \"Seal\")", published, StringComparison.Ordinal);
        Assert.DoesNotContain("Local", published, StringComparison.Ordinal);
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
            namespace Acme;
            public sealed record Password([property: Secret] string Value);
            public static class Outer<T>
            {
                public sealed record Slot(int Id) { [JsonInclude] private T Held { get; init; } = default!; }
            }
            """, "Acme.Kernel", [GeneratorTests.Levee]);
        var contracts = await Probe.CompileAsync("Contracts", """
            using Levee;
            using System.Text.Json;
            using System.Text.Json.Serialization;
            namespace Acme;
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
            """, "Acme.Contracts", [GeneratorTests.Levee, kernel.Reference()]);
        Assert.DoesNotContain(kernel.Errors.Concat(contracts.Errors), e => e.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error);

        Assert.Contains("LeveeHeldSecret(typeof(global::Acme.Outer<>.Slot), null, null, 0)", kernel.Generated("Levee.Assembly.g.cs"), StringComparison.Ordinal);
        Assert.Contains("\\\"replayable\\\":false", contracts.Generated("Levee.Assembly.g.cs"), StringComparison.Ordinal);

        var images = new System.Runtime.Loader.AssemblyLoadContext("enclosing", isCollectible: true);
        var kernelAssembly = images.LoadFromStream(Image(kernel));
        images.Resolving += (_, name) => name.Name == "Acme.Kernel" ? kernelAssembly : null;
        var issued = images.LoadFromStream(Image(contracts)).GetType("Acme.Issued", throwOnError: true)!;
        var find = typeof(OperationCatalog).Assembly.GetType("Levee.LeveeJson", throwOnError: true)!
            .GetMethod("FindSecret", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static, [typeof(System.Type), typeof(System.Text.Json.JsonSerializerOptions)])!;
        Assert.NotNull(find.Invoke(null, [issued, null]));
        images.Unload();
    }

    /// <summary>A kernel built before its generator published what it hides says nothing, which isn't "nothing hidden".</summary>
    [Fact]
    public async Task A_contract_reaching_a_kernel_built_before_it_published_what_it_hides_is_refused_rather_than_guessed()
    {
        var kernel = await Probe.CompileAsync("Kernel", """
            using Levee;
            using System.Text.Json;
            using System.Text.Json.Serialization;
            namespace Acme;
            [JsonConverter(typeof(TokenJson))][ValueObject(typeof(string))]
            public sealed record Token(string Value) { [JsonInclude, Secret] private string Seal { get; init; } = ""; }
            public sealed class TokenJson : JsonConverter<Token>
            {
                public override Token Read(ref Utf8JsonReader r, System.Type t, JsonSerializerOptions o) => new(r.GetString()!);
                public override void Write(Utf8JsonWriter w, Token v, JsonSerializerOptions o) => w.WriteStringValue(v.Value);
            }
            """, "Acme.Kernel", [GeneratorTests.Levee]);
        var reference = Unpublished(kernel);
        var contracts = await Probe.CompileAsync("Contracts", """
            using Levee;
            namespace Acme;
            public sealed record Issued(Token Token);
            [Operation("tokens.issue", "member", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
            public sealed record Issue(string Name) : IOperation<Issued>;
            """, "Acme.Contracts", [GeneratorTests.Levee, reference]);
        var holder = await Probe.CompileAsync("Kernel", """
            using Levee;
            using System.Text.Json.Serialization;
            namespace Acme.More;
            public sealed record Wallet(int Id) { [JsonInclude] private Acme.Token Held { get; init; } = new(""); }
            """, "Acme.More", [GeneratorTests.Levee, reference]);

        var refused = Assert.Single(contracts.Errors, e => e.Id == "LEVEE020");
        Assert.Contains("Acme.Issue reaches types of Acme.Kernel", refused.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Contains("rebuild Acme.Kernel with Levee 0.0.1-alpha.4", refused.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.DoesNotContain("LeveeContract(", contracts.Generated("Levee.Assembly.g.cs"), StringComparison.Ordinal);
        Assert.Contains(holder.Errors, e => e.Id == "LEVEE020" && e.GetMessage(System.Globalization.CultureInfo.InvariantCulture).StartsWith("Acme.More.Wallet reaches types of Acme.Kernel", StringComparison.Ordinal));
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
            namespace Acme;
            [JsonConverter(typeof(TokenJson))][ValueObject(typeof(string))]
            public sealed record Token(string Value);
            public sealed class TokenJson : JsonConverter<Token>
            {
                public override Token Read(ref Utf8JsonReader r, System.Type t, JsonSerializerOptions o) => new(r.GetString()!);
                public override void Write(Utf8JsonWriter w, Token v, JsonSerializerOptions o) => w.WriteStringValue(v.Value);
            }
            """, "Acme.Kernel", [GeneratorTests.Levee]);
        var contracts = await Probe.CompileAsync("Contracts", """
            using Levee;
            namespace Acme;
            [Operation("tokens.issue", "member", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
            public sealed record Issue([property: Secret] string Password, Token Token) : IOperation<int>;
            """, "Acme.Contracts", [GeneratorTests.Levee, Unpublished(kernel)]);

        var refused = Assert.Single(contracts.Errors, e => e.Id == "LEVEE020");
        Assert.Contains("Acme.Issue reaches types of Acme.Kernel", refused.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    /// <summary>The kernel as a Levee before alpha.4 built it: its role written, and nothing of what it hides.</summary>
    private static Microsoft.CodeAnalysis.PortableExecutableReference Unpublished(Probe.Output output)
    {
        var generated = output.Compilation.SyntaxTrees.Single(t => t.FilePath.EndsWith("Levee.Assembly.g.cs", StringComparison.Ordinal));
        var lines = generated.ToString().Split('\n').Where(l => !l.Contains("LeveeHeldSecret", StringComparison.Ordinal))
            .Select(l => l.Replace(", Metadata = 2", "", StringComparison.Ordinal));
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
}
