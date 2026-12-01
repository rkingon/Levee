using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>
/// LEVEE038: the core and its adapters cache through ICache, whose entries are held to the operation's scope, never a cache
/// keyed by a string alone. LEVEE121: what a key caches holds no [Secret], and [Personal] data only with an expiry of its own.
/// </summary>
public sealed class CacheRuleTests
{
    private static readonly MetadataReference Caches = MetadataReference.CreateFromFile(typeof(Microsoft.Extensions.Caching.Hybrid.HybridCache).Assembly.Location);

    private static readonly MetadataReference Memory = MetadataReference.CreateFromFile(typeof(Microsoft.Extensions.Caching.Memory.MemoryCache).Assembly.Location);

    private static readonly MetadataReference Options = MetadataReference.CreateFromFile(typeof(Microsoft.Extensions.Options.IOptions<>).Assembly.Location);

    private static Task<Probe.Output> Compile(string role, string code) =>
        Probe.CompileAsync(role, "using Levee;\nusing Microsoft.Extensions.Caching.Hybrid;\nusing Microsoft.Extensions.Caching.Distributed;\n"
            + "using Microsoft.Extensions.Caching.Memory;\nnamespace App;\n" + code, $"App.{role}", GeneratorTests.Levee, GeneratorTests.Di, Caches, Memory, Options);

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
    [InlineData("Application", "internal sealed record PriceOf(string Sku) : ICacheKey<int>;\ninternal sealed class Prices(ICache cache) { public ICache Cache => cache; }")]
    // What composes registers the cache, and Infrastructure sees nothing a scope read.
    [InlineData("Composition", "public static class Wiring { public static object Of(HybridCache cache) => cache; }")]
    [InlineData("Infrastructure", "internal sealed class Tokens(IMemoryCache cache) { public IMemoryCache Cache => cache; }")]
    public async Task Levees_cache_and_one_where_nothing_runs_in_a_scope_are_not(string role, string code)
    {
        var output = await Compile(role, code);

        Assert.DoesNotContain(output.Errors, e => e.Id == "LEVEE038");
        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
    }

    private const string Values = """
        public sealed record Issued(string Name, [property: Secret] string Token);
        public sealed record Customer(string Name, [property: Personal] string Email);
        public sealed record Account(string Id, System.Collections.Generic.IReadOnlyList<Customer> Owners);
        public sealed record Price(string Sku, decimal Amount);
        """;

    [Theory]
    [InlineData("internal sealed record IssuedOf(string Id) : ICacheKey<Issued>;", "LEVEE121", "IssuedOf is the key of Issued, whose Token is a [Secret]")]
    [InlineData("[CacheKey(ExpirySeconds = 60)] internal sealed record IssuedOf(string Id) : ICacheKey<Issued>;", "LEVEE121", "IssuedOf is the key of Issued, whose Token is a [Secret]")]
    [InlineData("internal sealed record CustomerOf(string Id) : ICacheKey<Customer>;", "LEVEE121", "CustomerOf is the key of Customer, whose Email is [Personal], with no expiry of its own")]
    [InlineData("internal sealed record AccountOf(string Id) : ICacheKey<Account>;", "LEVEE121", "AccountOf is the key of Account, whose Owners.Email is [Personal]")]
    [InlineData("[CacheKey(ExpirySeconds = 300)] internal sealed record CustomerOf(string Id) : ICacheKey<Customer>;", null, null)]
    [InlineData("[CacheKey(Shared = true)] internal sealed record PriceOf(string Sku) : ICacheKey<Price>;", null, null)]
    public async Task What_a_key_caches_keeps_the_contracts_marks(string key, string? id, string? saying)
    {
        var output = await Compile("Application", Values + key);

        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        if (id is null)
        {
            Assert.DoesNotContain(output.Errors, e => e.Id == "LEVEE121");
            return;
        }
        var error = Assert.Single(output.Errors, e => e.Id == id);
        Assert.StartsWith(saying!, error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_key_declared_in_a_test_is_the_tests_own()
    {
        var output = await Compile("Test", Values + "internal sealed record CustomerOf(string Id) : ICacheKey<Customer>;");

        Assert.DoesNotContain(output.Errors, e => e.Id == "LEVEE121");
    }
}
