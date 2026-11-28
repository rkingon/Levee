using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>An access policy or an admission decides whether a call runs: it holds nothing that acts (LEVEE117).</summary>
public sealed class CheckTests
{
    private static readonly MetadataReference Http = MetadataReference.CreateFromFile(typeof(Levee.Http.ProviderClient<>).Assembly.Location);

    private static Task<Probe.Output> Compile(string role, string source) =>
        Probe.CompileAsync(role, $$"""
            using System;
            using System.Threading;
            using System.Threading.Tasks;
            using Levee;
            using Levee.Http;
            namespace App;
            public interface IMembers { Task<bool> HasAsync(string subject, CancellationToken ct); }
            {{source}}
            """, $"App.{role}", GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, Http);

    private static string[] Checks(Probe.Output output) => [.. output.Errors.Where(d => d.Id == "LEVEE117").Select(d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture))];

    [Theory]
    [InlineData("internal sealed class Gate(Dispatcher dispatcher) : IAdmission { public Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct) => Task.FromResult<Error?>(null); }", "dispatcher (Dispatcher)")]
    [InlineData("internal sealed class Gate : IAdmission { private readonly IJobs _jobs; public Gate(IJobs jobs) => _jobs = jobs; public Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct) => Task.FromResult<Error?>(null); }", "_jobs (IJobs)")]
    [InlineData("internal sealed class Gate(Func<IJobs> jobs) : IAdmission { public Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct) => Task.FromResult<Error?>(null); }", "jobs (Func<IJobs>)")]
    [InlineData("[Refuses(\"access.denied\")] internal sealed class Access(Lazy<Dispatcher> dispatcher) : IAccessPolicy { public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) => ValueTask.FromResult<Error?>(request.Scope.Key == \"acme\" ? null : Error.Forbidden(\"access.denied\", \"No.\")); }", "dispatcher (Lazy<Dispatcher>)")]
    [InlineData("internal abstract class Base { protected IJobs? Jobs { get; init; } } internal sealed class Gate : Base, IAdmission { public Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct) => Task.FromResult<Error?>(null); }", "Jobs (IJobs?)")]
    public async Task A_check_that_holds_what_acts_is_refused(string check, string held)
    {
        var output = await Compile("Application", check);

        var refused = Assert.Single(Checks(output));
        Assert.Contains($"it holds {held}", refused, StringComparison.Ordinal);
        Assert.Contains("Fix: decide from the request and what its ports read", refused, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_check_in_an_adapter_holds_no_vendor_client()
    {
        var output = await Compile("Adapter", """
            [Provider("vendor")]
            public sealed class Vendor(ProviderClient<Vendor> vendor) { private readonly ProviderClient<Vendor> _vendor = vendor; }
            internal sealed class ByVendor(Vendor vendor) : IAdmission { public Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct) => Task.FromResult<Error?>(null); }
            internal sealed class ByClient(ProviderClient<Vendor> client) : IAdmission { public Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct) => Task.FromResult<Error?>(null); }
            """);

        Assert.Equal(2, Checks(output).Length);
    }

    [Theory]
    [InlineData("Application", "internal sealed class Gate(IMembers members) : IAdmission { public async Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct) => await members.HasAsync(context.Principal.Subject, ct) ? null : Error.Forbidden(\"members.none\", \"No.\"); }")]
    // A test's checks are fakes that drive the dispatcher.
    [InlineData("Test", "internal sealed class Gate(Dispatcher dispatcher, IJobs jobs) : IAdmission { public Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct) => Task.FromResult<Error?>(null); }")]
    // What acts, held by something that isn't a check.
    [InlineData("Application", "internal sealed class Helper(IJobs jobs) { public IJobs Jobs => jobs; }")]
    public async Task A_check_that_decides_from_what_it_reads_is_fine(string role, string check)
    {
        var output = await Compile(role, check);

        Assert.Empty(Checks(output));
    }
}
