using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Levee.Cli.Tests;

/// <summary>
/// <c>dotnet levee new</c>'s choices: asked on a terminal, each naming its flag, and never anywhere else; the shapes they
/// write; and a build that fails leaving the app in place. ScaffoldOneLineTests builds what they write.
/// </summary>
public sealed class NewAppTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("levee-new-app-").FullName;

    private static string Version => global::Levee.Cli.Cli.Version;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private async Task<(int Code, string Output, string Error)> Run(TextReader? terminal, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await global::Levee.Cli.Cli.RunAsync(args, output, error, _dir, terminal);
        return (code, output.ToString(), error.ToString());
    }

    private string Read(params string[] path) => File.ReadAllText(Path.Combine([_dir, .. path]));

    /// <summary>A terminal no one types at: reading it fails the test.</summary>
    private sealed class Untouched : TextReader
    {
        public override string? ReadLine() => throw new InvalidOperationException("It asked.");
    }

    [Fact]
    public async Task On_a_terminal_a_missing_name_asks_each_choice_with_its_flag_then_prints_the_command_that_says_it_all()
    {
        // A name refused, then taken; a web refused, then taken; Enter for the defaults it keeps.
        var answers = string.Join('\n', "acme", "Acme.Billing", "both", "n", "y", "", "", "", "", "site", "Site", "", "", "n") + "\n";

        var (code, output, error) = await Run(new StringReader(answers), "new");

        Assert.Equal((0, ""), (code, error));
        foreach (var asked in new[] { "(<Name>)", "(--surface) [http]", "(--jobs | --no-jobs) [Y/n]", "(--composition) [y/N]", "(--api-access) [y/N]", "(--sign-in) [y/N]", "(--emails) [y/N]", "(--tool) [y/N]",
            "(--web) [none]", "Expected none, or PascalCase names", $"(--output) [.{Path.DirectorySeparatorChar}Acme.Billing]", "(--package-source) [none]", "(--no-build skips) [Y/n]", "Expected PascalCase segments" })
        {
            Assert.Contains(asked, output, StringComparison.Ordinal);
        }
        Assert.Contains($"The same, without the questions:\n  dotnet tool exec Levee.Cli@{Version} new Acme.Billing --surface both --no-jobs --composition --web Site --no-build\n",
            output.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains("builder.Services.AddAcmeBilling(builder.Configuration, builder.Environment);", Read("Acme.Billing", "src", "Acme.Billing.Host", "Program.cs"), StringComparison.Ordinal);
        Assert.Contains("app.MapMcp(\"/mcp\");", Read("Acme.Billing", "src", "Acme.Billing.Host", "Program.cs"), StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(_dir, "Acme.Billing", "src", "Acme.Billing.Site", "Acme.Billing.Site.csproj")));
        Assert.DoesNotContain("Oxbow", Read("Acme.Billing", "src", "Acme.Billing.Composition", "AcmeBillingComposition.cs"), StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(_dir, "Acme.Billing", "src", "Acme.Billing.Tool")));
    }

    [Fact]
    public async Task A_flag_given_is_never_asked_and_ask_asks_the_rest_though_the_name_was_given()
    {
        await File.WriteAllTextAsync(Path.Combine(_dir, "Ledger"), "mine", TestContext.Current.CancellationToken);

        // The default is a file, no directory at all, so it's asked again.
        var (code, output, _) = await Run(new StringReader(string.Join('\n', "", "", "", "", "", "", "", "Elsewhere", "", "n") + "\n"),
            "new", "Ledger", "--ask", "--surface", "mcp", "--tool");

        Assert.Equal(0, code);
        Assert.DoesNotContain("<Name>", output, StringComparison.Ordinal);
        Assert.DoesNotContain("(--surface)", output, StringComparison.Ordinal);
        Assert.DoesNotContain("(--tool)", output, StringComparison.Ordinal);
        Assert.Contains("Expected a directory: a new one, or one whose files the app's don't collide with.", output, StringComparison.Ordinal);
        Assert.Contains($"dotnet tool exec Levee.Cli@{Version} new Ledger --surface mcp --tool --output Elsewhere --no-build", output, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(_dir, "Elsewhere", "Ledger.slnx")));
    }

    [Fact]
    public async Task Without_a_terminal_or_with_yes_nothing_is_asked()
    {
        var noTerminal = await Run(null, "new");
        var defaults = await Run(new Untouched(), "new", "--defaults");
        var named = await Run(new Untouched(), "new", "Ledger", "--no-build");
        var askWithoutTerminal = await Run(null, "new", "Ledger", "--ask");

        Assert.Equal((1, 1, 0, 1), (noTerminal.Code, defaults.Code, named.Code, askWithoutTerminal.Code));
        Assert.Contains("Missing the app's name. Fix: dotnet levee new <Name>", noTerminal.Error, StringComparison.Ordinal);
        Assert.Contains("Missing the app's name.", defaults.Error, StringComparison.Ordinal);
        Assert.Contains("--ask asks on a terminal, and this isn't one. Fix:", askWithoutTerminal.Error, StringComparison.Ordinal);
        Assert.Equal("", noTerminal.Output + defaults.Output + askWithoutTerminal.Output);
        Assert.Equal([Path.Combine(_dir, "Ledger")], Directory.GetFileSystemEntries(_dir));
    }

    [Fact]
    public async Task Input_that_ends_before_every_answer_writes_nothing()
    {
        var (code, _, error) = await Run(new StringReader("Acme.Billing\nboth\n"), "new");

        Assert.Equal(1, code);
        Assert.Contains("The input ended before --jobs | --no-jobs was answered; nothing was written.", error, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFileSystemEntries(_dir));
    }

    [Theory]
    [InlineData("--jobs", "--no-jobs")]
    [InlineData("--ask", "--defaults")]
    [InlineData("--surface", "grpc")]
    public async Task Choices_that_contradict_or_arent_known_are_refused_before_anything_is_written(params string[] flags)
    {
        var (code, _, error) = await Run(null, ["new", "Ledger", "--no-build", .. flags]);

        Assert.Equal(1, code);
        Assert.Contains("Fix:", error, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFileSystemEntries(_dir));
    }

    [Theory]
    [InlineData("A", "aa")]
    [InlineData("Acme.Billing", "acmebilling")]
    [InlineData("Acme.Billing.Reconciliation", "acmebillingrec")]
    public void An_apps_credential_leads_are_its_names_letters_each_a_lead_the_options_take(string name, string stem)
    {
        var declared = NewApp.Leads(name);
        Assert.Equal($"new CredentialLeads {{ RegisteredClients = new(\"{stem}_\"), ThirdPartyClients = new(\"{stem}c_\"), ApiKeys = new(\"{stem}k_\") }}", declared);
        new LeveeOptions().CredentialLeads(new CredentialLeads { RegisteredClients = new($"{stem}_"), ThirdPartyClients = new($"{stem}c_"), ApiKeys = new($"{stem}k_") });
    }

    [Fact]
    public async Task The_shapes_write_what_they_name()
    {
        Assert.Equal(0, (await Run(null, "new", "Plain", "--no-build")).Code);
        Assert.Equal(0, (await Run(null, "new", "Full", "--surface", "both", "--no-jobs", "--composition", "--api-access", "--no-build")).Code);

        // The default: HTTP, jobs, the Host its own composition root, and no API access: no credential leads, no credential tables.
        var plain = Read("Plain", "src", "Plain.Host", "Program.cs");
        Assert.Contains("builder.Services.AddLeveeOperations(builder.Configuration, o => o.Membership(m => m.Role(\"owner\", \"owner\", \"member\").Role(\"member\", \"member\")));",
            plain, StringComparison.Ordinal);
        Assert.DoesNotContain(Directory.EnumerateFiles(Path.Combine(_dir, "Plain"), "*.cs*", SearchOption.AllDirectories),
            f => File.ReadAllText(f) is var text && (text.Contains("CredentialLeads", StringComparison.Ordinal) || text.Contains("Levee.ApiAccess", StringComparison.Ordinal)));
        // API access: the module composed by the context's project, the app's own credential prefixes from its name, declared once: the
        // Host composes with them, the owner's Tool writes them after the modules, and the pipeline fixture the same, so moving a lead
        // is one edit. It implies the Tool, which installs the module.
        const string Leads = "new CredentialLeads { RegisteredClients = new(\"full_\"), ThirdPartyClients = new(\"fullc_\"), ApiKeys = new(\"fullk_\") }";
        Assert.Contains("<PackageReference Include=\"Levee.ApiAccess\" />", Read("Full", "src", "Full.Adapters", "Full.Adapters.csproj"), StringComparison.Ordinal);
        Assert.Contains($"public static CredentialLeads Leads {{ get; }} = {Leads};", Read("Full", "src", "Full.Contracts", "FullCredentials.cs"), StringComparison.Ordinal);
        var tool = Read("Full", "src", "Full.Tool", "Program.cs");
        Assert.True(tool.IndexOf("LeveeSchema.Modules(LeveeComposition.Modules)", StringComparison.Ordinal)
            < tool.IndexOf("LeveeSchema.CredentialLeads(FullCredentials.Leads)", StringComparison.Ordinal), tool);
        var fixture = Read("Full", "tests", "Full.PipelineTests", "PipelineFixture.cs");
        Assert.True(fixture.IndexOf("Modules = LeveeComposition.Modules,", StringComparison.Ordinal) < fixture.IndexOf("CredentialLeads = FullCredentials.Leads,", StringComparison.Ordinal), fixture);
        Assert.DoesNotContain("Sql = ", fixture, StringComparison.Ordinal);
        Assert.Contains(".CredentialLeads(FullCredentials.Leads));", Read("Full", "src", "Full.Composition", "FullComposition.cs"), StringComparison.Ordinal);
        // The Tool reads the drains from the Composition's own registration, and grants none a setting alone names.
        Assert.Contains("registered.AddFull(builder.Configuration, builder.Environment);", tool, StringComparison.Ordinal);
        Assert.Contains("LeveeOwnerPlan.Of(registered).DrainLogins", tool, StringComparison.Ordinal);
        Assert.Contains("{LeveeSchema.Drains([.. drains.Select(d => d.Role)])}", tool, StringComparison.Ordinal);
        // The pipeline fixture reads the same registration over the settings its Host reads, so its database makes the drains that
        // Host declares and no other.
        Assert.Contains("Plan = LeveeHostPlan.Of<Entry>((services, configuration, environment) => services.AddFull(configuration, environment)),", fixture, StringComparison.Ordinal);
        Assert.Single(Directory.EnumerateFiles(Path.Combine(_dir, "Full"), "*.cs", SearchOption.AllDirectories), f => File.ReadAllText(f).Contains("\"full_\"", StringComparison.Ordinal));
        Assert.Contains("builder.Services.AddSingleton<IJobPrincipals, JobPrincipals>();", plain, StringComparison.Ordinal);
        Assert.Contains("ValueTask.FromResult<Principal>(job.Member ? new Member(job.Subject) : job);", Read("Plain", "src", "Plain.Host", "AccessPolicy.cs"), StringComparison.Ordinal);
        // Outside Development the scaffold registers no scheme at all: its summary says so, never a JwtBearer it doesn't write.
        foreach (var summary in new[] { Read("Plain", "src", "Plain.Host", "AccessPolicy.cs"), Read("Full", "src", "Full.Host", "Authentication.cs") })
        {
            Assert.Contains("anywhere else, none until the app's own (JwtBearer) is added, so every caller there is anonymous", summary, StringComparison.Ordinal);
            Assert.DoesNotContain("everywhere else", summary, StringComparison.Ordinal);
        }
        Assert.True(File.Exists(Path.Combine(_dir, "Plain", "tests", "Plain.PipelineTests", "JobPrincipalsTests.cs")));
        Assert.Contains("AddLeveeJobs();", plain, StringComparison.Ordinal);
        Assert.Contains("app.MapLeveeOperations(http => Authentication.Principal(http.User));", plain, StringComparison.Ordinal);
        Assert.Contains("app.MapLeveeHealth().AllowAnonymous();", plain, StringComparison.Ordinal);
        Assert.DoesNotContain("Mcp", plain, StringComparison.Ordinal);
        Assert.Contains("Jobs = true,", Read("Plain", "tests", "Plain.PipelineTests", "PipelineFixture.cs"), StringComparison.Ordinal);

        var full = Read("Full", "src", "Full.Host", "Program.cs");
        Assert.Contains("builder.Services.AddFull(builder.Configuration, builder.Environment);", full, StringComparison.Ordinal);
        Assert.Contains("WithLeveeOperations(request => ValueTask.FromResult(Authentication.Principal(request.User)));", full, StringComparison.Ordinal);
        Assert.Contains("app.MapLeveeOperations(http => Authentication.Principal(http.User));", full, StringComparison.Ordinal);
        Assert.Contains("app.MapLeveeHealth().AllowAnonymous();", full, StringComparison.Ordinal);
        Assert.DoesNotContain("Oxbow", full, StringComparison.Ordinal);
        // Working no queue, it runs no job, so nothing restores one.
        Assert.DoesNotContain("JobPrincipal", Read("Full", "src", "Full.Composition", "AccessPolicy.cs"), StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_dir, "Full", "tests", "Full.PipelineTests", "JobPrincipalsTests.cs")));
        Assert.Contains("<LeveeRole>Composition</LeveeRole>", Read("Full", "src", "Full.Composition", "Full.Composition.csproj"), StringComparison.Ordinal);
        Assert.Contains("../Full.Composition/Full.Composition.csproj", Read("Full", "src", "Full.Host", "Full.Host.csproj"), StringComparison.Ordinal);
        Assert.Contains("internal sealed class AccessPolicy", Read("Full", "src", "Full.Composition", "AccessPolicy.cs"), StringComparison.Ordinal);
        Assert.Contains("`src/Full.Composition/AccessPolicy.cs`", Read("Full", "AGENTS.md"), StringComparison.Ordinal);
        Assert.Contains("<LeveeRole>Tool</LeveeRole>", Read("Full", "src", "Full.Tool", "Full.Tool.csproj"), StringComparison.Ordinal);
        Assert.Contains("db.Database.MigrateAsync()", Read("Full", "src", "Full.Tool", "Program.cs"), StringComparison.Ordinal);
        // Its settings beside it, its content root, wherever it runs from: dev, a deploy, a shell.
        Assert.Contains("ContentRootPath = AppContext.BaseDirectory", Read("Full", "src", "Full.Tool", "Program.cs"), StringComparison.Ordinal);
        Assert.Contains("""<None Update="appsettings*.json" CopyToOutputDirectory="PreserveNewest" />""", Read("Full", "src", "Full.Tool", "Full.Tool.csproj"), StringComparison.Ordinal);
        // dotnet ef's design package, pinned to the EF Core Levee is on: unpinned, it resolved one net10.0 can't run.
        Assert.Contains("""<PackageReference Include="Microsoft.EntityFrameworkCore.Design" PrivateAssets="all" />""", Read("Full", "src", "Full.Adapters", "Full.Adapters.csproj"), StringComparison.Ordinal);
        Assert.Contains("""<PackageVersion Include="Microsoft.EntityFrameworkCore.Design" Version="10.0.15" />""", Read("Full", "Directory.Packages.props"), StringComparison.Ordinal);
        Assert.DoesNotContain("Jobs = true", Read("Full", "tests", "Full.PipelineTests", "PipelineFixture.cs"), StringComparison.Ordinal);
        var solution = Read("Full", "Full.slnx");
        Assert.Contains("src/Full.Composition/Full.Composition.csproj", solution, StringComparison.Ordinal);
        Assert.Contains("src/Full.Tool/Full.Tool.csproj", solution, StringComparison.Ordinal);
    }

    /// <summary>Each of <paramref name="lines"/> in <paramref name="text"/>, in that order.</summary>
    private static void InOrder(string text, params string[] lines)
    {
        var at = -1;
        foreach (var line in lines)
        {
            var found = text.IndexOf(line, at + 1, StringComparison.Ordinal);
            Assert.True(found > at, $"'{line}' isn't after what comes before it:\n{text}");
            at = found;
        }
    }

    [Fact]
    public async Task Sign_in_writes_its_wiring_and_leaves_the_apps_two_choices_stubs_that_refuse()
    {
        Assert.Equal(0, (await Run(null, "new", "Kept", "--surface", "mcp", "--no-build", "--sign-in")).Code);
        Assert.Equal(0, (await Run(null, "new", "Shared", "--composition", "--surface", "both", "--web", "Portal", "--no-build", "--sign-in")).Code);

        foreach (var (app, composes) in new[] { ("Kept", "Host"), ("Shared", "Composition") })
        {
            // The module where the context is, its Host side where sign-in is served and where the store is set up; the Tool implied.
            Assert.Contains("<PackageReference Include=\"Levee.Identity\" />", Read(app, "src", $"{app}.Adapters", $"{app}.Adapters.csproj"), StringComparison.Ordinal);
            Assert.Contains("<PackageReference Include=\"Levee.Identity.Host\" />", Read(app, "src", $"{app}.Host", $"{app}.Host.csproj"), StringComparison.Ordinal);
            Assert.Contains("<PackageReference Include=\"Levee.Identity.Host\" />", Read(app, "src", $"{app}.Tool", $"{app}.Tool.csproj"), StringComparison.Ordinal);
            Assert.Contains($"<PackageVersion Include=\"Levee.Identity.Host\" Version=\"{Version}\" />", Read(app, "Directory.Packages.props"), StringComparison.Ordinal);
            // The Host signs people in itself, Development's stand-in gone; the caller is the generated mapping of its token.
            var host = Read(app, "src", $"{app}.Host", "Program.cs");
            Assert.Contains("builder.AddLeveeHost(host => host.Identity(o => o.SignIn", host, StringComparison.Ordinal);
            Assert.Contains(".EmailCodes(code => new SendSignInCode(code.Address, code.Code, code.Expires,", host, StringComparison.Ordinal);
            Assert.Contains(".Decides(attempt => new DecideSignIn(attempt.Subject, attempt.Client, attempt.Guest))));", host, StringComparison.Ordinal);
            InOrder(host, "app.UseAuthentication();", "app.UseAuthorization();", "app.MapLeveeHost();");
            Assert.DoesNotContain("AddLeveeDevelopment", host, StringComparison.Ordinal);
            Assert.DoesNotContain("Authentication.Principal", host, StringComparison.Ordinal);
            Assert.False(File.Exists(Path.Combine(_dir, app, "src", $"{app}.Host", "Authentication.cs")));
            // The two choices, stubs: a code sent nowhere, refused with what sends it; no one admitted. Each tested as it refuses.
            var stubs = Read(app, "src", $"{app}.Application", "SignIn", "SignInHandlers.cs");
            Assert.Contains("Error.Unavailable(\"sign_in.delivery_unwired\", \"Sign-in sends no code yet", stubs, StringComparison.Ordinal);
            Assert.Contains("Fix: send it through the app's mail port", stubs, StringComparison.Ordinal);
            Assert.Contains("Task.FromResult<Result<SignInAs>>(SignInAs.Refused)", stubs, StringComparison.Ordinal);
            Assert.Contains("\"No one signs into {Client}: DecideSignInHandler is the scaffold's stub, which refuses everyone. \"", stubs, StringComparison.Ordinal);
            Assert.Contains("Fix: answer who signs into which web and as what", stubs, StringComparison.Ordinal);
            Assert.Contains("then drop \\\"sign_in.delivery_unwired\\\" from SendSignInCode's Errors and its test's Outcomes.Failed", stubs, StringComparison.Ordinal);
            Assert.Contains("Outcomes.Failed(sent, ErrorKind.Unavailable, \"sign_in.delivery_unwired\");", Read(app, "tests", $"{app}.PipelineTests", "SignIn", "SignInTests.cs"),
                StringComparison.Ordinal);
            // Sign-in's operations granted to what Levee.Identity sends as, and nothing else of the app's; its tests say so.
            Assert.Contains("(\"sign-in\", SystemPrincipal { Subject: IdentitySender.Subject }) => null,", Read(app, "src", $"{app}.{composes}", "AccessPolicy.cs"), StringComparison.Ordinal);
            Assert.Contains("new SystemPrincipal(InvitationSender.Subject)", Read(app, "tests", $"{app}.PipelineTests", "AccessPolicyTests.cs"), StringComparison.Ordinal);
            // The store as the Tool sets it up every deploy, in the owner's order, and the fixture's the same.
            var tool = Read(app, "src", $"{app}.Tool", "Program.cs");
            InOrder(tool, "LeveeIdentitySetup.CheckUpgradeAsync(owner", "db.Database.MigrateAsync()", "{LeveeSchema.Grants(app)}", "LeveeIdentitySetup.MigrateAsync(owner",
                "LeveeIdentitySetup.Grants(identity)", "LeveeIdentitySetup.WebClientAsync(owner, web.Id!, web.Secret!,");
            Assert.Contains("name one client, {shared.Key}", tool, StringComparison.Ordinal);
            InOrder(tool, "name one client, {shared.Key}", "names no ClientId or no Secret", "LeveeIdentitySetup.CheckUpgradeAsync(owner");
            Assert.Contains("(\"identity\", identity)", tool, StringComparison.Ordinal);
            var fixture = Read(app, "tests", $"{app}.PipelineTests", "PipelineFixture.cs");
            Assert.Contains("await LeveeIdentitySetup.MigrateAsync(owner, TestContext.Current.CancellationToken);", fixture, StringComparison.Ordinal);
            Assert.Contains("host.UseSetting(\"Postgres:Logins:identity:Username\", \"identity\")", fixture, StringComparison.Ordinal);
            Assert.Equal(NewApp.SignInCatalog(app), Read(app, "src", $"{app}.Host", "catalog.json"));
            Assert.Contains("- **Sign-in** is the Host's, Levee.Identity", Read(app, "AGENTS.md"), StringComparison.Ordinal);
        }
        // HTTP: the catalog at /ops as the token's caller, MCP's tools the same. MCP alone: sign-in's pages and its tools, no /ops.
        var both = Read("Shared", "src", "Shared.Host", "Program.cs");
        Assert.Contains("app.MapLeveeOperations(http => LeveeSignIn.Principal(http.User));", both, StringComparison.Ordinal);
        Assert.Contains("WithLeveeOperations(request => ValueTask.FromResult(request.User is { } user ? LeveeSignIn.Principal(user) : null));", both, StringComparison.Ordinal);
        Assert.Contains("using Levee.Generated;", both, StringComparison.Ordinal);
        var mcp = Read("Kept", "src", "Kept.Host", "Program.cs");
        Assert.DoesNotContain("MapLeveeOperations", mcp, StringComparison.Ordinal);
        Assert.Contains("app.MapLeveeHost();", mcp, StringComparison.Ordinal);
        // A web new writes signs in through the Host, its client the Tool's to register, the same id and secret on both sides.
        Assert.Equal(WebClients.With(WebClients.Empty, "Portal"), Read("Shared", "src", "Shared.Tool", "appsettings.Development.json"));
        Assert.Equal(WebClients.Web("Portal"), Read("Shared", "src", "Shared.Portal", "appsettings.Development.json"));
        Assert.Contains("AddLeveeSignIn(builder.Configuration)", Read("Shared", "src", "Shared.Portal", "Program.cs"), StringComparison.Ordinal);
        Assert.Equal(WebClients.Empty, Read("Kept", "src", "Kept.Tool", "appsettings.Development.json"));
        // A web generated after it is written the same way; a public one signs no one in, so it's no client.
        foreach (var web in new[] { new[] { "generate", "web", "Admin" }, ["generate", "web", "Site", "--public"] })
        {
            using var said = new StringWriter();
            Assert.True(await global::Levee.Cli.Cli.RunAsync(web, said, said, Path.Combine(_dir, "Shared"), ct: TestContext.Current.CancellationToken) == 0, said.ToString());
        }
        Assert.Equal(WebClients.With(WebClients.With(WebClients.Empty, "Portal")!, "Admin"), Read("Shared", "src", "Shared.Tool", "appsettings.Development.json"));
        Assert.Equal(WebClients.Web("Admin"), Read("Shared", "src", "Shared.Admin", "appsettings.Development.json"));
        Assert.False(File.Exists(Path.Combine(_dir, "Shared", "src", "Shared.Site", "appsettings.Development.json")));
        // A client the app set already, however its keys are cased, is kept, and the web given it.
        var kept = """{ "identity": { "webs": { "admin": { "ClientId": "back-office", "Secret": "theirs" } } } }""";
        Assert.Equal((kept, "back-office", "theirs"), WebClients.Of(kept, "Admin"));
        Assert.Null(WebClients.Of("""{ "Identity": { "Webs": { "Admin:ClientId": "back-office" } } }""", "Admin"));
        Assert.Contains("\"ClientId\": \"portal\"", WebClients.With(WebClients.Empty, "Portal"), StringComparison.Ordinal);
        Assert.Null(WebClients.With("{ \"Identity\": { \"Web\": { } } }", "Portal"));
    }

    [Theory]
    [InlineData("Plain", "src/Plain.Host/AccessPolicy.cs", "Plain.Host")]
    [InlineData("Full", "src/Full.Composition/AccessPolicy.cs", "Full.Composition")]
    public async Task The_policy_grants_an_owners_work_in_a_tenant_or_at_a_parents_level_never_across_every_scope_and_what_a_module_granted(string app, string file, string space)
    {
        Assert.Equal(0, (await Run(null, app == "Full" ? ["new", app, "--composition", "--no-build"] : ["new", app, "--no-build"])).Code);
        var ct = TestContext.Current.CancellationToken;
        var compiled = CSharpCompilation.Create(app, [CSharpSyntaxTree.ParseText(Generated.Usings, cancellationToken: ct),
                CSharpSyntaxTree.ParseText(Read([app, .. file.Split('/')]), cancellationToken: ct)],
            // A Host's: ASP.NET's shared framework beside the runtime's.
            [.. Generated.Framework(Generated.Runtime), .. Generated.Framework(Path.Combine(Generated.Runtime, "..", "..", "Microsoft.AspNetCore.App", Path.GetFileName(Generated.Runtime))),
                MetadataReference.CreateFromFile(typeof(IAccessPolicy).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var image = new MemoryStream();
        var emitted = compiled.Emit(image, cancellationToken: ct);
        Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics));
        var assembly = System.Reflection.Assembly.Load(image.ToArray());
        var policy = (IAccessPolicy)Activator.CreateInstance(assembly.GetType($"{space}.AccessPolicy", throwOnError: true)!, nonPublic: true)!;
        var ada = (Principal)Activator.CreateInstance(assembly.GetType($"{space}.Member", throwOnError: true)!, "ada")!;
        var write = OperationDescriptor.Create<Sample.Contracts.CreateNoteLater, Unit>("notes.write", "An owner's write.", "owner", Effects.Write, Idempotency.Idempotent, platform: false);
        async Task<string?> Asked(WorkScope scope) =>
            (await policy.AuthorizeAsync(new AccessRequest(ada, write, new Sample.Contracts.CreateNoteLater("acme", "hi"), scope), ct))?.Code;

        Assert.Null(await Asked(new WorkScope("acme", ReadOnly: false)));
        Assert.Null(await Asked(new WorkScope(null, ReadOnly: false) { Parent = "globex" }));
        Assert.Equal("access.unconfigured", await Asked(new WorkScope(null, ReadOnly: false)));
        Assert.Equal("access.unconfigured", await Asked(new WorkScope(null, ReadOnly: false) { Unscoped = true }));
        // A module's word is the module's grant to make, and the app's to accept.
        var module = OperationDescriptor.Create<Sample.Contracts.CreateNoteLater, Unit>("sso.configure", "A module's write.", "sso-admin", Effects.Write, Idempotency.Idempotent, platform: false);
        var granted = new AccessRequest(ada, module, new Sample.Contracts.CreateNoteLater("acme", "hi"), new WorkScope("acme", ReadOnly: false)) { ModuleGranted = true };
        Assert.Null(await policy.AuthorizeAsync(granted, ct));
        Assert.Equal("access.unconfigured", (await policy.AuthorizeAsync(granted with { ModuleGranted = false }, ct))?.Code);
    }

    private static IEnumerable<string> Shells() => new[] { "/bin/sh", "/bin/zsh", "/bin/bash" }.Where(File.Exists);

    private async Task<string> InShell(string shell, string script)
    {
        var (code, said) = await Processes.RunAsync(new System.Diagnostics.ProcessStartInfo(shell, ["-c", script]) { WorkingDirectory = _dir },
            TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.True(code == 0, $"{shell}: {said}");
        return said;
    }

    [Fact(Timeout = 60_000)]
    public async Task The_command_it_prints_reads_back_as_the_same_words_in_a_posix_shell()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "POSIX shells are Unix's.");
        var feed = "/feeds/a&b feed's [x]";
        var command = new NewAppChoices("Acme.Billing", "both", false, true, true, "build here/folder[x]", feed, false, SignIn: true, Emails: true).Command(powerShell: false);

        // The tool's own source before new, so the tool resolves from the feed with nothing cached.
        Assert.StartsWith($"dotnet tool exec Levee.Cli@{Version} --add-source ", command, StringComparison.Ordinal);
        foreach (var shell in Shells())
        {
            var words = await InShell(shell, "printf '%s\\n' " + command["dotnet tool exec ".Length..]);

            Assert.Equal([$"Levee.Cli@{Version}", "--add-source", feed, "new", "Acme.Billing", "--surface", "both", "--no-jobs", "--composition", "--tool", "--sign-in", "--emails",
                "--output", "build here/folder[x]", "--package-source", feed, "--no-build"], words.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'));
        }
    }

    [Theory(Timeout = 60_000)]
    [InlineData("build here")]
    [InlineData("folder[x]")]
    public async Task The_cd_it_prints_reaches_the_app_in_a_posix_shell(string output)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() || Shell.PowerShell, "Printed for PowerShell here.");
        var (code, said, _) = await Run(null, "new", "Ledger", "--output", output, "--no-build");
        Assert.Equal(0, code);
        var cd = Assert.Single(said.ReplaceLineEndings("\n").Split('\n'), l => l.StartsWith("  cd ", StringComparison.Ordinal)).Trim();

        foreach (var shell in Shells())
        {
            // Physical, so a temp folder behind a link (macOS's /var) reads the same either way.
            Assert.EndsWith($"/{Path.GetFileName(_dir)}/{output}", (await InShell(shell, $"{cd} && pwd -P")).Trim(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_host_of_mcp_alone_maps_its_health_as_every_host_does()
    {
        Assert.Equal(0, (await Run(null, "new", "Tools", "--surface", "mcp", "--no-build")).Code);

        var program = Read("Tools", "src", "Tools.Host", "Program.cs");
        Assert.Contains("using Levee.AspNetCore;", program, StringComparison.Ordinal);
        Assert.Contains("app.MapLeveeHealth().AllowAnonymous();", program, StringComparison.Ordinal);
        Assert.DoesNotContain("MapLeveeOperations", program, StringComparison.Ordinal);
        Assert.Contains("<PackageReference Include=\"Levee.AspNetCore\" />", Read("Tools", "src", "Tools.Host", "Tools.Host.csproj"), StringComparison.Ordinal);
    }

    [Fact]
    public void For_PowerShell_a_word_is_quoted_as_PowerShell_reads_it()
    {
        Assert.Equal("src/Acme.Billing", Shell.Quote("src/Acme.Billing", powerShell: true));
        Assert.Equal("'build here'", Shell.Quote("build here", powerShell: true));
        Assert.Equal("'it''s'", Shell.Quote("it's", powerShell: true));
        Assert.Equal("'a&b'", Shell.Quote("a&b", powerShell: true));
        Assert.Equal("'it'\\''s'", Shell.Quote("it's", powerShell: false));
    }

    /// <summary>
    /// What an app wrote by hand before its first table: dotnet ef pinned beside the CLI at the EF Core Levee is on, the
    /// design-time factory it makes the context from, the first migration making Levee's schema; and, with a Tool, the owner's
    /// whole setup (Oxbow's tables, the roles the Hosts connect as, the modules, the grants), each as dev reads it so dev steps
    /// aside for what the app does itself.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task The_scaffold_ships_dotnet_ef_its_first_migration_and_a_Tool_that_sets_the_database_up_whole(bool tool, bool jobs)
    {
        Assert.Equal(0, (await Run(null, ["new", "Ledger", "--no-build", .. tool ? ["--tool"] : Array.Empty<string>(), .. jobs ? Array.Empty<string>() : ["--no-jobs"]])).Code);
        var root = Path.Combine(_dir, "Ledger");

        Assert.Contains($$"""
            "dotnet-ef": {
                  "version": "{{NewApp.EfVersion}}",
            """.ReplaceLineEndings("\n"), Read("Ledger", ".config", "dotnet-tools.json"), StringComparison.Ordinal);
        Assert.Contains($"""<PackageVersion Include="Microsoft.EntityFrameworkCore.Design" Version="{NewApp.EfVersion}" />""", Read("Ledger", "Directory.Packages.props"), StringComparison.Ordinal);
        Assert.Contains("internal sealed class DesignTimeAppDbContext : IDesignTimeDbContextFactory<AppDbContext>", Read("Ledger", "src", "Ledger.Adapters", "DesignTimeAppDbContext.cs"),
            StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(root, "src", "Ledger.Adapters", "Migrations", "AppDbContextModelSnapshot.cs")));
        Assert.True(File.Exists(Path.Combine(root, "src", "Ledger.Adapters", "Migrations", $"{NewApp.InitialMigration}.Designer.cs")));
        // The pipeline test's database made by that migration, as production's is.
        Assert.Contains("LeveeSchema = false,", Read("Ledger", "tests", "Ledger.PipelineTests", "PipelineFixture.cs"), StringComparison.Ordinal);

        var app = DevDatabase.Read(root);
        var migration = Assert.Single(app.Migrations);
        Assert.Equal((NewApp.InitialMigration, true), (migration.Id, migration.AddsLeveeSchema));
        Assert.True(app.DotnetEf);
        Assert.Equal((tool && jobs, tool), (app.ToolInstallsJobs, app.ToolGrants));
        if (!tool)
        {
            return;
        }
        var program = Read("Ledger", "src", "Ledger.Tool", "Program.cs");
        string[] order = jobs
            ? ["MigrateAsync()", "LeveeJobsSchema.Create()", "BeginTransactionAsync()", "LeveeSchema.Roles(", "LeveeSchema.Modules(", "LeveeSchema.Grants(app)", "LeveeJobsSchema.Grants(app, jobs)", "CommitAsync()",
                "LeveeSchema.FillSearch()", "Migrated."]
            : ["MigrateAsync()", "BeginTransactionAsync()", "LeveeSchema.Roles(", "LeveeSchema.Modules(", "LeveeSchema.Grants(app)", "CommitAsync()", "LeveeSchema.FillSearch()", "Migrated."];
        Assert.Equal(order, order.OrderBy(step => program.IndexOf(step, StringComparison.Ordinal)));
        Assert.All(order, step => Assert.Contains(step, program, StringComparison.Ordinal));
        Assert.Equal(jobs, program.Contains("Oxbow", StringComparison.Ordinal));
        Assert.Equal(jobs, Read("Ledger", "src", "Ledger.Tool", "Ledger.Tool.csproj").Contains("<PackageReference Include=\"Levee.Oxbow\" />", StringComparison.Ordinal));
        // The fill commits as it goes, outside the grants' transaction, unbounded, saying why it waits.
        Assert.Contains("new NpgsqlCommand(LeveeSchema.FillSearch(), connection) { CommandTimeout = 0 }", program, StringComparison.Ordinal);
        Assert.Contains("connection.Notice += (_, e) => Console.WriteLine(e.Notice.MessageText);", program, StringComparison.Ordinal);
        // A password only ever as a setting the server reads: never in a statement's text.
        Assert.Contains("execute format('create role %I login password %L', current_setting('tool.role'), current_setting('tool.password'))", program, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_feed_is_written_absolute_and_as_xml_whatever_its_path_holds()
    {
        // Relative, and not there yet: it's still where it was named from, not under the app.
        var (code, _, error) = await Run(null, "new", "Ledger", "--package-source", "feeds/a&b <feed>", "--no-build");

        Assert.True(code == 0, error);
        var config = System.Xml.Linq.XDocument.Parse(Read("Ledger", "nuget.config"));
        Assert.Equal(Path.GetFullPath("feeds/a&b <feed>", _dir), (string?)config.Descendants("add").Single().Attribute("value"));
    }

    [Fact(Timeout = 5 * 60_000)]
    public async Task A_restore_that_fails_leaves_the_app_and_says_what_to_rerun()
    {
        // A feed that isn't there: the pinned tool's restore fails at once, offline or not.
        var (code, output, error) = await Run(null, "new", "Ledger", "--package-source", Path.Combine(_dir, "no-feed"));

        Assert.NotEqual(0, code);
        Assert.Contains("dotnet tool restore", output, StringComparison.Ordinal);
        Assert.Contains("dotnet tool restore failed", error, StringComparison.Ordinal);
        Assert.Contains("The app is written and left in place.", error, StringComparison.Ordinal);
        Assert.Contains("rerun: cd Ledger && dotnet tool restore && dotnet build", error, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(_dir, "Ledger", "Ledger.slnx")));
    }
}
