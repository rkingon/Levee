using System.Globalization;

namespace Levee.Analyzers.Tests;

/// <summary>
/// LEVEE152: a credential is handed only to an adapter marked for it, the adapter itself, into its own code. LEVEE153: what's
/// handed stays in the call it's handed to.
/// </summary>
public sealed class CredentialHandoverTests
{
    private const string Usings = """
        using System;
        using System.Collections.Generic;
        using System.Diagnostics;
        using System.Linq.Expressions;
        using System.Threading;
        using System.Threading.Tasks;
        using Levee;
        using App;
        using App.Domain;
        using Microsoft.Extensions.DependencyInjection;

        """;

    private static async Task<Probe.Output> CompileAsync(string role, string source)
    {
        var domain = await Probe.CompileAsync("Domain", """
            using System;
            using Levee;
            namespace App.Domain;

            [Credential]
            public sealed partial record AcmeKey(string Account, [property: Secret] string Secret);

            public sealed class Connection : IAggregateRoot
            {
                public Guid Id { get; private set; }

                public Sealed<AcmeKey> Key { get; private set; } = null!;
            }
            """, "App.Domain", [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration]);
        Assert.Empty(domain.Errors);
        var application = await Probe.CompileAsync("Application", Usings.Replace("using App;\n", "", StringComparison.Ordinal) + """
            namespace App;

            [Port]
            public interface IDeploys
            {
                Task<Result<string>> DeployAsync(Guid connection, CancellationToken ct);

                Task<Result<string>> RunAsync(Sealed<AcmeKey> key, CancellationToken ct);
            }
            """, "App.Application", [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, domain.Reference()]);
        Assert.Empty(application.Errors);
        return role == "Application"
            ? await Probe.CompileAsync("Application", Usings + "namespace App.More;\n" + source, "App.More",
                [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, domain.Reference(), application.Reference()])
            : await Probe.CompileAsync("Adapter", Usings + "namespace App.Adapters;\n" + source, "App.Adapters",
                [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, domain.Reference(), application.Reference()]);
    }

    private static void Holds(Probe.Output output, string? id, string? saying)
    {
        if (id is null)
        {
            Assert.Empty(output.Errors);
            return;
        }
        Assert.All(output.Errors, e => Assert.StartsWith("LEVEE", e.Id, StringComparison.Ordinal));
        Assert.Contains(output.Errors, e => e.Id == id && e.GetMessage(CultureInfo.InvariantCulture).Contains(saying!, StringComparison.Ordinal));
    }

    private static string Adapter(string members, string mark = "[Adapter(TakesCredentials = true)]", string serves = " : IDeploys") => $$"""
        {{mark}}
        internal sealed class CliDeploys(ICredentialHandover handover){{serves}}
        {
            {{members}}
        }
        """;

    private const string Deploy = """
        public Task<Result<string>> DeployAsync(Guid connection, CancellationToken ct) =>
            handover.OpenAsync(this, connection, (Connection c) => c.Key, [k => k.Secret], (key, t) => RunCliAsync(key, t), ct);

        private static async Task<Result<string>> RunCliAsync(HandedCredential<AcmeKey> key, CancellationToken ct)
        {
            var cli = new ProcessStartInfo("acme") { Environment = { ["ACME_ACCOUNT"] = key.Of(k => k.Account) } };
            cli.Environment["ACME_KEY"] = key.Of(k => k.Secret);
            await Task.Yield();
            return "ran " + key.Connection;
        }
        """;

    private static string Run(string body) => $$"""
        public Task<Result<string>> RunAsync(Sealed<AcmeKey> key, CancellationToken ct) =>
            handover.OpenAsync<AcmeKey, string>(this, key, [k => k.Secret], async (handed, t) =>
            {
                await Task.Yield();
                {{body}}
            }, ct);
        """;

    private const string Report = """

        internal sealed class Report
        {
            public string? Key { get; set; }

            public string? Name { get; set; }
        }
        """;

    private const string Ran = """
        var cli = new ProcessStartInfo("acme");
        cli.Environment["ACME_KEY"] = handed.Of(k => k.Secret);
        return Result<string>.Success("ran");
        """;

    public static TheoryData<string, string, string?, string?> Cases => new()
    {
        // The shape: a marked adapter serving a port, handing the credential to itself, into its own code, used there.
        { "Adapter", Adapter(Deploy + Run(Ran)), null, null },
        { "Adapter", Adapter(Deploy + Run("""var held = handed.Of(k => k.Secret); var cli = new ProcessStartInfo("acme"); cli.Environment["ACME_KEY"] = held; return "ran";""")), null, null },
        { "Adapter", Adapter(Deploy + Run("""var cli = new ProcessStartInfo("acme"); cli.Environment["ACME_KEY"] = handed.Of(k => k.Secret); using var run = Process.Start(cli); return cli.FileName;""")), null, null },
        { "Adapter", Adapter(Deploy + Run("""var report = new Report(); report.Key = handed.Of(k => k.Secret); return report.Name ?? "ran";""")) + Report, null, null },
        { "Adapter", Adapter(Deploy + Run("""Action<string> note = s => { }; note(handed.Of(k => k.Secret)); return "ran";""")), null, null },

        // LEVEE152: anywhere but a marked adapter's constructor, handed to another, into another's code, or as a delegate.
        { "Adapter", Adapter(Deploy + Run(Ran), mark: "[Adapter]"), "LEVEE152", "CliDeploys holds ICredentialHandover as a constructor's parameter, handover, but isn't marked [Adapter(TakesCredentials = true)]" },
        { "Adapter", Adapter("", serves: ""), "LEVEE152", "but serves no port" },
        { "Application", """
            [Operation("deploys.run", "member", Effects = Effects.External, Idempotency = Idempotency.Idempotent, Platform = true, Internal = true)]
            public sealed record RunDeploy(Guid Connection) : IOperation<string>;

            [Adapter(TakesCredentials = true)]
            internal sealed class RunDeployHandler(ICredentialHandover handover) : IOperationHandler<RunDeploy, string>
            {
                public Task<Result<string>> HandleAsync(RunDeploy operation, OperationContext context, CancellationToken ct) => Task.FromResult(Result<string>.Success(handover.ToString()!));
            }
            """, "LEVEE152", "isn't in an Adapter project" },
        { "Adapter", Adapter(Deploy + """
            public Task<Result<string>> RunAsync(Sealed<AcmeKey> key, CancellationToken ct) =>
                handover.OpenAsync(new object(), key, [k => k.Secret], (handed, t) => Task.FromResult(Result<string>.Success("ran")), ct);
            """), "LEVEE152", "CliDeploys hands a credential to new object(), not to itself" },
        { "Adapter", Adapter(Deploy + """
            private readonly Consumer _consumer = new();
            public Task<Result<string>> RunAsync(Sealed<AcmeKey> key, CancellationToken ct) => handover.OpenAsync(this, key, [k => k.Secret], _consumer.UseAsync, ct);
            """) + """

            internal sealed class Consumer
            {
                public Task<Result<string>> UseAsync(HandedCredential<AcmeKey> key, CancellationToken ct) => Task.FromResult(Result<string>.Success("used"));
            }
            """, "LEVEE152", "CliDeploys hands a credential to _consumer.UseAsync, which isn't CliDeploys's own code" },
        { "Adapter", Adapter(Deploy + """
            public Task<Result<string>> RunAsync(Sealed<AcmeKey> key, CancellationToken ct)
            {
                Func<object, Sealed<AcmeKey>, IReadOnlyList<Expression<Func<AcmeKey, string?>>>, Func<HandedCredential<AcmeKey>, CancellationToken, Task<Result<string>>>, CancellationToken, Task<Result<string>>> open = handover.OpenAsync;
                return open(this, key, [k => k.Secret], (handed, t) => Task.FromResult(Result<string>.Success("ran")), ct);
            }
            """), "LEVEE152", "CliDeploys makes ICredentialHandover.OpenAsync a delegate" },
        { "Adapter", """
            [Adapter]
            internal sealed class Finder(IServiceProvider services)
            {
                public object Find() => services.GetRequiredService<ICredentialHandover>();
            }
            """, "LEVEE152", "Finder holds ICredentialHandover as a resolution from the container" },

        // LEVEE153: kept, returned, put beyond the body's own locals, handed to a delegate it didn't make, or put in an error.
        { "Adapter", Adapter(Deploy + Run(Ran) + "private HandedCredential<AcmeKey>? _kept;"), "LEVEE153", "CliDeploys keeps a handed credential as a field, _kept" },
        { "Adapter", Adapter(Deploy + Run("""var all = new List<HandedCredential<AcmeKey>> { handed }; return all.Count.ToString();""")), "LEVEE153", "keeps a handed credential as a local, all" },
        { "Adapter", Adapter(Deploy + Run("return handed.Of(k => k.Secret);")), "LEVEE153", "CliDeploys returns what it's handed of a credential" },
        { "Adapter", Adapter(Deploy + Run("return Result<string>.Success(handed.Of(k => k.Secret).ToUpperInvariant());")), "LEVEE153", "CliDeploys returns what it's handed of a credential" },
        { "Adapter", Adapter(Deploy + """
            public Task<Result<string>> RunAsync(Sealed<AcmeKey> key, CancellationToken ct) =>
                handover.OpenAsync(this, key, [k => k.Secret], (handed, t) => Task.FromResult(Result<string>.Success(handed.Of(k => k.Secret))), ct);
            """), "LEVEE153", "CliDeploys returns what it's handed of a credential" },
        { "Adapter", Adapter(Deploy + Run("""_secret = handed.Of(k => k.Secret); return "ran";""") + "private string? _secret;"), "LEVEE153", "keeps in _secret" },
        { "Adapter", Adapter(Deploy + Run("""var held = handed.Of(k => k.Secret).Trim(); _secret = held; return "ran";""") + "private string? _secret;"), "LEVEE153", "keeps in _secret" },
        { "Adapter", Adapter(Deploy + Run("""Tell(handed.Of(k => k.Secret)); return "ran";""") + "public Action<string> Tell { get; set; } = _ => { };"), "LEVEE153", "hands to a delegate it didn't make, Tell" },
        { "Adapter", Adapter(Deploy + Run("""var tell = Tell; tell(handed.Of(k => k.Secret)); return "ran";""") + "public Action<string> Tell { get; set; } = _ => { };"), "LEVEE153", "hands to a delegate it didn't make, tell" },
        { "Adapter", Adapter(Deploy + Run("""var parts = new List<string>(); parts.Add(handed.Of(k => k.Secret)); return string.Join(",", parts);""")), "LEVEE153", "CliDeploys returns what it's handed of a credential" },
        { "Adapter", Adapter(Deploy + Run("""var report = new Report(); report.Key = handed.Of(k => k.Secret); return report.Key;""")) + Report, "LEVEE153", "CliDeploys returns what it's handed of a credential" },
        { "Adapter", Adapter(Deploy + Run("""var report = new Report(); report.Key = handed.Of(k => k.Secret); var kept = report; _last = kept; return "ran";""") + "private Report? _last;") + Report, "LEVEE153", "keeps in _last" },
        { "Adapter", Adapter(Deploy + Run("""return Error.Unavailable("deploys.failed", $"refused {handed.Of(k => k.Secret)}");""")), "LEVEE153", "puts in an Error" },
        { "Adapter", Adapter(Deploy + Run("""throw new InvalidOperationException(handed.Of(k => k.Secret));""")), "LEVEE153", "puts in an exception, InvalidOperationException" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task A_credential_is_handed_to_a_marked_adapter_and_stays_in_the_call(string role, string source, string? id, string? saying) =>
        Holds(await CompileAsync(role, source), id, saying);
}
