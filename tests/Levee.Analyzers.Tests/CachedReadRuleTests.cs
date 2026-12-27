using System.Globalization;
using System.Reflection;
using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>
/// LEVEE121: [Cached] keeps a scope's read alone, held by the build and again where the catalog is made. LEVEE041: a read
/// cached for every caller reads nothing of who's asking. LEVEE038: no cache keyed by a string alone where a handler runs.
/// </summary>
public sealed class CachedReadRuleTests
{
    [Theory]
    [InlineData("""[Operation("plans.list", "member", CallerScoped = true)] [Cached(Seconds = 60)] public sealed record Op : IOperation<int>;""", null)]
    [InlineData("""[Operation("plans.list", "member", Unscoped = true)] [Cached(Seconds = 86400, Shared = true)] public sealed record Op : IOperation<int>;""", null)]
    [InlineData("""[Operation("plans.add", "member", CallerScoped = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)] [Cached(Seconds = 60)] public sealed record Op : IOperation<int>;""",
        "it writes")]
    [InlineData("""[Operation("plans.all", "member", Platform = true)] [Cached(Seconds = 60)] public sealed record Op : IOperation<int>;""", "it reads every scope's rows")]
    [InlineData("""[Operation("plans.watch", "member", CallerScoped = true)] [Cached(Seconds = 60)] public sealed record Op : ISubscription<int>;""", "it streams")]
    [InlineData("""[Operation("plans.list", "member", CallerScoped = true)] [Cached] public sealed record Op : IOperation<int>;""", "it keeps its result 0 seconds")]
    [InlineData("""[Operation("plans.list", "member", CallerScoped = true)] [Cached(Seconds = 86401)] public sealed record Op : IOperation<int>;""", "it keeps its result 86401 seconds")]
    // Its key would hold the secret's digest, found again by trying each value.
    [InlineData("""[Operation("plans.lookup", "member", CallerScoped = true)] [Cached(Seconds = 60)] public sealed record Op([property: Secret] string TaxId) : IOperation<int>;""", "its input's")]
    [InlineData("""public sealed record Who([property: Secret] string TaxId); [Operation("plans.lookup", "member", CallerScoped = true)] [Cached(Seconds = 60)] public sealed record Op(Who Who) : IOperation<int>;""", "its input's")]
    [InlineData("""
        [System.Text.Json.Serialization.JsonConverter(typeof(TaxIdJson))] [ValueObject(typeof(string))] public readonly record struct TaxId(string Digits);
        public sealed class TaxIdJson : System.Text.Json.Serialization.JsonConverter<TaxId>
        {
            public override TaxId Read(ref System.Text.Json.Utf8JsonReader reader, System.Type type, System.Text.Json.JsonSerializerOptions options) => new(reader.GetString()!);
            public override void Write(System.Text.Json.Utf8JsonWriter writer, TaxId value, System.Text.Json.JsonSerializerOptions options) => writer.WriteStringValue(value.Digits);
        }
        [Operation("plans.lookup", "member", CallerScoped = true)] [Cached(Seconds = 60)] public sealed record Op([property: Secret] TaxId TaxId) : IOperation<int>;
        """, "its input's")]
    [InlineData("""
        [System.Text.Json.Serialization.JsonDerivedType(typeof(ByTaxId), "taxId")] [System.Text.Json.Serialization.JsonDerivedType(typeof(ByName), "name")] public abstract record Lookup;
        public sealed record ByTaxId([property: Secret] string TaxId) : Lookup;
        public sealed record ByName(string Name) : Lookup;
        [Operation("plans.lookup", "member", CallerScoped = true)] [Cached(Seconds = 60)] public sealed record Op(Lookup By) : IOperation<int>;
        """, "its input's")]
    [InlineData("""[Operation("plans.lookup", "member", CallerScoped = true)] [Cached(Seconds = 60)] public sealed record Op(string Name, [property: Personal] string Email) : IOperation<int>;""", null)]
    // One result for every caller in every scope: a read of what no tenant owns, answered alike whoever asks.
    [InlineData("""[Operation("plans.rate", "member", Unscoped = true)] [Cached(Seconds = 600, Shared = true, AcrossScopes = true)] public sealed record Op : IOperation<int>;""", null)]
    [InlineData("""[Operation("plans.rate", "member", CallerScoped = true)] [Cached(Seconds = 600, Shared = true, AcrossScopes = true)] public sealed record Op : IOperation<int>;""",
        "it's kept AcrossScopes, one result for every caller in every scope, and it's a scope's read.")]
    [InlineData("""[Operation("plans.rate", "member", Unscoped = true)] [Cached(Seconds = 600, AcrossScopes = true)] public sealed record Op : IOperation<int>;""",
        "it's kept AcrossScopes, one result for every caller in every scope, and it's each caller's own.")]
    public async Task Only_a_scopes_read_is_cached(string operation, string? why)
    {
        var name = $"Cached{operation.GetHashCode(StringComparison.Ordinal):x8}";
        var output = await Probe.CompileAsync(new Probe.Settings("Contracts"), $"using Levee;\n{operation}", name, GeneratorTests.Levee);

        if (why is null)
        {
            Assert.Empty(output.Errors);
        }
        else
        {
            var error = Assert.Single(output.Errors);
            Assert.Equal("LEVEE121", error.Id);
            Assert.Matches($@"^plans\.\w+ is \[Cached\], but {System.Text.RegularExpressions.Regex.Escape(why)}", error.GetMessage(CultureInfo.InvariantCulture));
            Assert.StartsWith("Cached", error.Location.SourceTree!.ToString()[error.Location.SourceSpan.Start..], StringComparison.Ordinal);
        }

        // The catalog made from an assembly the build didn't judge refuses it too, in the same words.
        using var image = new MemoryStream();
        Assert.True(output.Compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
        var catalog = Assembly.Load(image.ToArray()).GetType($"{name}.LeveeCatalog", throwOnError: true)!;
        var made = Record.Exception(() => catalog.GetProperty("Catalog")!.GetValue(null));
        if (why is null)
        {
            Assert.Null(made);
        }
        else
        {
            var refused = Assert.IsType<InvalidOperationException>(Assert.IsType<TypeInitializationException>(Assert.IsType<TargetInvocationException>(made).InnerException).InnerException);
            Assert.Contains($"is [Cached], but {why}", refused.Message, StringComparison.Ordinal);
            Assert.Contains(output.Errors[0].GetMessage(CultureInfo.InvariantCulture).Split("Fix: ")[1].Split(" (dotnet levee explain")[0], refused.Message, StringComparison.Ordinal);
        }
    }

    private const string Plans = """
        using Levee;
        namespace App;
        public sealed record PlanView(string Name, string Owner);
        [Operation("plans.board", "member", CallerScoped = true)] [Cached(Seconds = 60, Shared = true)] public sealed record Board : IOperation<PlanView>;
        [Operation("plans.mine", "member", CallerScoped = true)] [Cached(Seconds = 60)] public sealed record Mine : IOperation<PlanView>;
        """;

    [Theory]
    [InlineData("internal sealed class BoardHandler : IOperationHandler<Board, PlanView> { public System.Threading.Tasks.Task<Result<PlanView>> HandleAsync(Board operation, OperationContext context, System.Threading.CancellationToken ct) => System.Threading.Tasks.Task.FromResult<Result<PlanView>>(new PlanView(\"board\", context.Principal.Subject)); }",
        "BoardHandler answers Board, which is [Cached(Shared = true)], so one result answers every caller in its scope, but it reads context.Principal")]
    [InlineData("internal sealed class BoardHandler : IOperationHandler<Board, PlanView> { public System.Threading.Tasks.Task<Result<PlanView>> HandleAsync(Board operation, OperationContext context, System.Threading.CancellationToken ct) { string Who() => context.Principal.Subject; return System.Threading.Tasks.Task.FromResult<Result<PlanView>>(new PlanView(\"board\", Who())); } }",
        "BoardHandler answers Board")]
    [InlineData("internal sealed class BoardHandler : IOperationHandler<Board, PlanView> { public System.Threading.Tasks.Task<Result<PlanView>> HandleAsync(Board operation, OperationContext context, System.Threading.CancellationToken ct) => System.Threading.Tasks.Task.FromResult<Result<PlanView>>(new PlanView(\"board\", context.Scope.Key ?? \"\")); }",
        null)]
    [InlineData("internal sealed class MineHandler : IOperationHandler<Mine, PlanView> { public System.Threading.Tasks.Task<Result<PlanView>> HandleAsync(Mine operation, OperationContext context, System.Threading.CancellationToken ct) => System.Threading.Tasks.Task.FromResult<Result<PlanView>>(new PlanView(\"mine\", context.Principal.Subject)); }",
        null)]
    [InlineData("internal sealed class BoardHandler : IOperationHandler<Board, PlanView> { public System.Threading.Tasks.Task<Result<PlanView>> HandleAsync(Board operation, OperationContext context, System.Threading.CancellationToken ct) => System.Threading.Tasks.Task.FromResult<Result<PlanView>>(new PlanView(\"board\", context.PrincipalAs<Principal>().Subject)); }",
        "BoardHandler answers Board, which is [Cached(Shared = true)], so one result answers every caller in its scope, but it reads context.PrincipalAs<Principal>()")]
    [InlineData("internal sealed class BoardHandler : IOperationHandler<Board, PlanView> { public System.Threading.Tasks.Task<Result<PlanView>> HandleAsync(Board operation, OperationContext context, System.Threading.CancellationToken ct) => System.Threading.Tasks.Task.FromResult<Result<PlanView>>(new PlanView(\"board\", string.Join(\",\", context.Roles))); }",
        "BoardHandler answers Board, which is [Cached(Shared = true)], so one result answers every caller in its scope, but it reads context.Roles")]
    [InlineData("internal sealed class MineHandler : IOperationHandler<Mine, PlanView> { public System.Threading.Tasks.Task<Result<PlanView>> HandleAsync(Mine operation, OperationContext context, System.Threading.CancellationToken ct) => System.Threading.Tasks.Task.FromResult<Result<PlanView>>(new PlanView(\"mine\", string.Join(\",\", context.Roles))); }",
        null)]
    [InlineData("internal sealed class BoardHandler : IOperationHandler<Board, PlanView> { public System.Threading.Tasks.Task<Result<PlanView>> HandleAsync(Board operation, OperationContext context, System.Threading.CancellationToken ct) => System.Threading.Tasks.Task.FromResult<Result<PlanView>>(new PlanView(\"board\", string.Join(\",\", context.Access ?? new System.Collections.Generic.HashSet<string>()))); }",
        "BoardHandler answers Board, which is [Cached(Shared = true)], so one result answers every caller in its scope, but it reads context.Access")]
    // The operation's own word, the same whoever asks.
    [InlineData("internal sealed class BoardHandler : IOperationHandler<Board, PlanView> { public System.Threading.Tasks.Task<Result<PlanView>> HandleAsync(Board operation, OperationContext context, System.Threading.CancellationToken ct) => System.Threading.Tasks.Task.FromResult<Result<PlanView>>(new PlanView(\"board\", context.Descriptor.Access)); }",
        null)]
    [InlineData("internal sealed class MineHandler : IOperationHandler<Mine, PlanView> { public System.Threading.Tasks.Task<Result<PlanView>> HandleAsync(Mine operation, OperationContext context, System.Threading.CancellationToken ct) => System.Threading.Tasks.Task.FromResult<Result<PlanView>>(new PlanView(\"mine\", string.Join(\",\", context.Access ?? new System.Collections.Generic.HashSet<string>()))); }",
        null)]
    // One class handling a per-caller read beside the shared one reads the caller in that read's method alone.
    [InlineData("internal sealed class PlansHandler : IOperationHandler<Board, PlanView>, IOperationHandler<Mine, PlanView> { public System.Threading.Tasks.Task<Result<PlanView>> HandleAsync(Board operation, OperationContext context, System.Threading.CancellationToken ct) => System.Threading.Tasks.Task.FromResult<Result<PlanView>>(new PlanView(\"board\", \"\")); public System.Threading.Tasks.Task<Result<PlanView>> HandleAsync(Mine operation, OperationContext context, System.Threading.CancellationToken ct) => System.Threading.Tasks.Task.FromResult<Result<PlanView>>(new PlanView(\"mine\", context.Principal.Subject)); }",
        null)]
    [InlineData("internal sealed class PlansHandler : IOperationHandler<Board, PlanView>, IOperationHandler<Mine, PlanView> { public System.Threading.Tasks.Task<Result<PlanView>> HandleAsync(Board operation, OperationContext context, System.Threading.CancellationToken ct) => System.Threading.Tasks.Task.FromResult<Result<PlanView>>(new PlanView(\"board\", context.Principal.Subject)); public System.Threading.Tasks.Task<Result<PlanView>> HandleAsync(Mine operation, OperationContext context, System.Threading.CancellationToken ct) => System.Threading.Tasks.Task.FromResult<Result<PlanView>>(new PlanView(\"mine\", \"\")); }",
        "PlansHandler answers Board")]
    public async Task A_read_cached_for_every_caller_reads_nothing_of_its_caller(string handler, string? saying)
    {
        var contracts = await Probe.CompileAsync(new Probe.Settings("Contracts"), Plans, "App.Contracts", GeneratorTests.Levee);
        Assert.Empty(contracts.Errors);
        var output = await Probe.CompileAsync(new Probe.Settings("Application"), $"using Levee;\nnamespace App;\n{handler}", "App.Application", GeneratorTests.Levee,
            contracts.Compilation.ToMetadataReference());

        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        if (saying is null)
        {
            Assert.DoesNotContain(output.Errors, e => e.Id == "LEVEE041");
            return;
        }
        var error = Assert.Single(output.Errors, e => e.Id == "LEVEE041");
        Assert.StartsWith(saying, error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    private const string Addressed = """
        using Levee;
        namespace App;
        public sealed record PlanView(string Name, string Owner);
        [Operation("plans.mine", "member", CallerScoped = true)] [Cached(Seconds = 60)] public sealed record Mine : IOperation<PlanView>;
        [Operation("plans.board", "member", CallerScoped = true)] [Cached(Seconds = 60, Shared = true)] public sealed record Board : IOperation<PlanView>;
        [Operation("plans.profile", "member", Unscoped = true)] public sealed record Profile : IOperation<PlanView>;
        """;

    private const string Handles = "public async System.Threading.Tasks.Task<Result<PlanView>> HandleAsync";

    [Theory]
    [InlineData($"internal sealed class MineHandler(ICallerAddresses addresses) : IOperationHandler<Mine, PlanView> {{ {Handles}(Mine operation, OperationContext context, System.Threading.CancellationToken ct) => new PlanView(\"mine\", (await addresses.MineAsync(ct)).Count.ToString()); }}",
        "MineHandler answers Mine, which is [Cached], but it reads ICallerAddresses.MineAsync")]
    [InlineData($"internal sealed class BoardHandler(ICallerAddresses addresses) : IOperationHandler<Board, PlanView> {{ {Handles}(Board operation, OperationContext context, System.Threading.CancellationToken ct) {{ async System.Threading.Tasks.Task<int> Count() => (await addresses.MineAsync(ct)).Count; return new PlanView(\"board\", (await Count()).ToString()); }} }}",
        "BoardHandler answers Board, which is [Cached], but it reads ICallerAddresses.MineAsync")]
    [InlineData($"internal sealed class ProfileHandler(ICallerAddresses addresses) : IOperationHandler<Profile, PlanView> {{ {Handles}(Profile operation, OperationContext context, System.Threading.CancellationToken ct) => new PlanView(\"profile\", (await addresses.MineAsync(ct)).Count.ToString()); }}",
        null)]
    // A class handling an uncached read beside a cached one reads addresses in that read's method alone.
    [InlineData($"internal sealed class PlansHandler(ICallerAddresses addresses) : IOperationHandler<Mine, PlanView>, IOperationHandler<Profile, PlanView> {{ {Handles}(Mine operation, OperationContext context, System.Threading.CancellationToken ct) => new PlanView(\"mine\", \"\"); {Handles}(Profile operation, OperationContext context, System.Threading.CancellationToken ct) => new PlanView(\"profile\", (await addresses.MineAsync(ct)).Count.ToString()); }}",
        null)]
    public async Task A_cached_read_reads_no_verified_address(string handler, string? saying)
    {
        var contracts = await Probe.CompileAsync(new Probe.Settings("Contracts"), Addressed, "App.Contracts", GeneratorTests.Levee);
        Assert.Empty(contracts.Errors);
        var output = await Probe.CompileAsync(new Probe.Settings("Application"), $"using Levee;\nnamespace App;\n{handler}", "App.Application", GeneratorTests.Levee,
            contracts.Compilation.ToMetadataReference());

        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        if (saying is null)
        {
            Assert.DoesNotContain(output.Errors, e => e.Id == "LEVEE162");
            return;
        }
        var error = Assert.Single(output.Errors, e => e.Id == "LEVEE162");
        Assert.StartsWith(saying, error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    private static readonly MetadataReference Caches = MetadataReference.CreateFromFile(typeof(Microsoft.Extensions.Caching.Hybrid.HybridCache).Assembly.Location);

    private static readonly MetadataReference Memory = MetadataReference.CreateFromFile(typeof(Microsoft.Extensions.Caching.Memory.MemoryCache).Assembly.Location);

    private static readonly MetadataReference Distributed = MetadataReference.CreateFromFile(typeof(Microsoft.Extensions.Caching.Distributed.IDistributedCache).Assembly.Location);

    private static readonly MetadataReference Options = MetadataReference.CreateFromFile(typeof(Microsoft.Extensions.Options.IOptions<>).Assembly.Location);

    private static Task<Probe.Output> Compile(string role, string code) =>
        Probe.CompileAsync(role, "using Levee;\nusing Microsoft.Extensions.Caching.Hybrid;\nusing Microsoft.Extensions.Caching.Distributed;\n"
            + "using Microsoft.Extensions.Caching.Memory;\nnamespace App;\n" + code, $"App.{role}", GeneratorTests.Levee, GeneratorTests.Di, Caches, Memory, Distributed, Options);

    [Theory]
    [InlineData("Application", "internal sealed class Prices(HybridCache cache) { public object Held => cache; }", "Prices..ctor", "HybridCache")]
    [InlineData("Application", "internal sealed class Prices { private readonly IDistributedCache? _cache; public bool Held => _cache is not null; }", "Prices._cache", "IDistributedCache")]
    [InlineData("Adapter", "internal sealed class Prices(System.Lazy<IMemoryCache> cache) { public object Held => cache; }", "Prices..ctor", "IMemoryCache")]
    [InlineData("Adapter", "internal sealed class Prices { public object Made() { IMemoryCache made = null!; return made; } }", "Prices: made", "IMemoryCache")]
    [InlineData("Domain", "public sealed class Prices { public object Make() => new MemoryCache(new MemoryCacheOptions()); }", "Prices: new MemoryCache", "MemoryCache")]
    // Reached through what another type holds: no declaration here names it.
    [InlineData("Adapter", "public sealed class Holder { public object? Inner { get; init; } }\ninternal sealed class Prices(Holder holder) { public void Keep() => ((IMemoryCache)holder.Inner!).Set(\"plan\", 1); }",
        "Prices: (IMemoryCache)holder.Inner!", "IMemoryCache")]
    public async Task A_cache_keyed_by_a_string_alone_is_refused_where_a_handler_runs(string role, string code, string where, string cache)
    {
        var output = await Compile(role, code);

        var error = Assert.Single(output.Errors, e => e.Id == "LEVEE038");
        Assert.StartsWith($"{where} holds {cache}, a cache keyed by a string alone", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
    }

    [Theory]
    // What composes registers a cache (the app's IDistributedCache, which kept reads are stored in), and Infrastructure sees nothing a scope read.
    [InlineData("Composition", "public static class Wiring { public static object Of(IDistributedCache cache) => cache; }")]
    [InlineData("Infrastructure", "internal sealed class Tokens(IMemoryCache cache) { public IMemoryCache Cache => cache; }")]
    [InlineData("Application", "internal sealed class Prices { public object Held => new object(); }")]
    public async Task One_where_nothing_runs_in_a_scope_is_not(string role, string code)
    {
        var output = await Compile(role, code);

        Assert.DoesNotContain(output.Errors, e => e.Id == "LEVEE038");
        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
    }
}
