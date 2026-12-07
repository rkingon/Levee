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

    private static string Digest(string discard) => $$"""
        using System;
        using System.Threading;
        using System.Threading.Tasks;
        using Levee;
        namespace App;
        public sealed record DigestDue(string Tenant) : IDiscardedAs<RecordDigestFailed>
        {
            public RecordDigestFailed Discarded(JobDiscarded discarded) => new(Tenant, discarded.ErrorCode);
        }
        [Operation("digests.record_failed", "member"{{discard}})]
        public sealed record RecordDigestFailed(string Tenant, string Code) : IOperation<Unit>, IScopedOperation
        {
            string IScopedOperation.ScopeKey => Tenant;
        }
        internal sealed class RecordDigestFailedHandler : IOperationHandler<RecordDigestFailed, Unit>
        {
            public Task<Result<Unit>> HandleAsync(RecordDigestFailed operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
        }
        internal sealed class SendDigest : IProcess<DigestDue>
        {
            public Task RunAsync(DigestDue due, ProcessContext context, CancellationToken ct) => Task.CompletedTask;
        }
        """;

    /// <summary>A process declares its discard on its input, which its job stores: an internal write that may run again, in whichever scope kind it records in, since a process runs where it was started.</summary>
    [Theory]
    [InlineData(Right, null)]
    [InlineData(", Effects = Effects.Write, Idempotency = Idempotency.Idempotent", "isn't Internal")]
    [InlineData(", Internal = true, Effects = Effects.Write, Idempotency = Idempotency.None", "declares Idempotency.None")]
    public async Task A_processs_input_declares_its_discard_held_as_a_jobs(string discard, string? why)
    {
        var application = await Probe.CompileAsync("Application", Digest(discard), "App.Application", [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration]);

        var refused = application.Errors.Where(d => d.Id == "LEVEE123").Select(d => d.GetMessage(CultureInfo.InvariantCulture)).ToList();
        if (why is null)
        {
            Assert.Empty(refused);
            return;
        }
        Assert.Contains(refused, m => m.StartsWith("DigestDue's discard RecordDigestFailed", StringComparison.Ordinal) && m.Contains(why, StringComparison.Ordinal));
    }
}
