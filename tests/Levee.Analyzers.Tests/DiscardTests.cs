using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>LEVEE123: a job's discard is declared on a write, and is an internal write of the same scope kind that may run again.</summary>
public sealed class DiscardTests
{
    private static Task<Probe.Output> Compile(string code, params MetadataReference[] more) =>
        Probe.CompileAsync("Contracts", code, "App.Contracts", [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, .. more]);

    private const string Right = ", Internal = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent";

    private static string Messages(string job = ", Effects = Effects.Write, Idempotency = Idempotency.Idempotent", string discard = Right,
        string discardScope = "IScopedOperation", string discardOwn = "") => $$"""
        using System;
        using Levee;
        [Operation("messages.send", "member", Internal = true{{job}})]
        public sealed record SendMessage(Guid Id, string Tenant) : IOperation<Unit>, IScopedOperation, IDiscardedAs<MarkMessageFailed>
        {
            string IScopedOperation.ScopeKey => Tenant;
            public MarkMessageFailed Discarded(JobDiscarded discarded) => new(Id, Tenant, discarded.ErrorCode);
        }
        [Operation("messages.mark_failed", "member"{{discard}})]
        public sealed record MarkMessageFailed(Guid Id, string Tenant, string Code) : IOperation<Unit>{{(discardScope == "IScopedOperation" ? ", IScopedOperation" : "")}}{{discardOwn}}
        {
            {{(discardScope == "IScopedOperation" ? "string IScopedOperation.ScopeKey => Tenant;" : "")}}
            {{(discardOwn == "" ? "" : "public SendMessage Discarded(JobDiscarded discarded) => new(Id, Tenant);")}}
        }
        """;

    [Fact]
    public async Task An_internal_write_of_the_jobs_scope_kind_is_its_discard()
    {
        var contracts = await Compile(Messages());

        Assert.DoesNotContain("LEVEE123", contracts.Ids);
    }

    [Fact]
    public async Task A_discard_is_declared_on_a_write()
    {
        var contracts = await Compile(Messages(job: ""));

        var refused = Assert.Single(contracts.Errors, d => d.Id == "LEVEE123");
        Assert.Contains("messages.send declares its discard MarkMessageFailed but no write", refused.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(", Effects = Effects.Write, Idempotency = Idempotency.Idempotent", "IScopedOperation", "", "isn't Internal")]
    [InlineData(", Internal = true, Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent", "IScopedOperation", "", "declares Effects.Write | Effects.External")]
    [InlineData(", Internal = true, Effects = Effects.Write, Idempotency = Idempotency.None", "IScopedOperation", "", "declares Idempotency.None")]
    [InlineData(Right, "IScopedOperation", ", IDiscardedAs<SendMessage>", "declares a discard of its own")]
    [InlineData(", Internal = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Platform = true", "IOperation<Unit>", "", "is Platform, where messages.send is IScopedOperation")]
    public async Task A_discard_that_isnt_an_internal_write_of_its_jobs_scope_kind_is_refused(string discard, string scope, string own, string why)
    {
        var contracts = await Compile(Messages(discard: discard, discardScope: scope, discardOwn: own));

        var refused = contracts.Errors.Where(d => d.Id == "LEVEE123").Select(d => d.GetMessage(CultureInfo.InvariantCulture)).ToList();
        Assert.Contains(refused, m => m.StartsWith("messages.send's discard MarkMessageFailed", StringComparison.Ordinal) && m.Contains(why, StringComparison.Ordinal)
            && m.Contains("Fix: declare MarkMessageFailed [Operation(\"<your-area>.<your-verb>\", \"<your-access>\", Internal = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)] implementing IScopedOperation", StringComparison.Ordinal));
    }
}
