using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>
/// A module of Levee's own, a package declaring <c>[assembly: LeveeModule(...)]</c>: composed by every root that references it,
/// published by the app's context's project, refused where a root composes one with tables apart from it (LEVEE210), and the
/// generator's alone to name (LEVEE020).
/// </summary>
public sealed class LeveeModuleTests
{
    /// <summary>EF's types and Levee.EntityFrameworkCore's, by the names the generator writes them by.</summary>
    private static readonly Lazy<Task<MetadataReference>> Ef = new(async () => (await Probe.CompileAsync("", """
        using System;
        namespace Microsoft.EntityFrameworkCore
        {
            public class ModelBuilder { }
            public class DbContext { protected virtual void OnModelCreating(ModelBuilder modelBuilder) { } }
        }
        namespace Levee.EntityFrameworkCore
        {
            [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)] public sealed class LeveeMapsModuleAttribute(Type model) : Attribute { internal Type Model { get; } = model; }
            [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)] public sealed class LeveeComposesModuleAttribute(Type module) : Attribute { internal Type Module { get; } = module; }
            public static class LeveePostgresServiceCollectionExtensions
            {
                public static Microsoft.Extensions.DependencyInjection.IServiceCollection AddLeveePostgres<TContext>(this Microsoft.Extensions.DependencyInjection.IServiceCollection services)
                    where TContext : Microsoft.EntityFrameworkCore.DbContext => services;
            }
        }
        """, "Levee.EntityFrameworkCore", GeneratorTests.Di)).Reference());

    private static async Task<Probe.Output> Compile(string role, string assembly, string code, params MetadataReference[] more) =>
        await Probe.CompileAsync(role, "using Levee;\n" + code, assembly, [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, await Ef.Value, .. more]);

    /// <summary>A package of Levee's own, named as one Levee's core lets derive its modules.</summary>
    private static async Task<MetadataReference> Package(int schema)
    {
        var package = await Compile("", "Levee.Fixtures.Tally", $$"""
            [assembly: LeveeModule(typeof(Levee.Fixtures.Tally.TallyModule), "tally", {{schema}})]
            namespace Levee.Fixtures.Tally;
            public sealed class TallyModule : LeveeModule { }
            """);
        // Built as Levee's packages are, where no analyzer runs: none of the app's rules, LEVEE001's role among them, is asked of it.
        Assert.All(package.Errors, e => Assert.Equal("LEVEE001", e.Id));
        return package.Reference();
    }

    private const string Context = """
        namespace Acme.Adapters;
        public sealed class AcmeDb : Microsoft.EntityFrameworkCore.DbContext { }
        """;

    private const string Root = "namespace Acme.Composition;\ninternal static class Nothing { }";

    [Fact]
    public async Task A_root_composes_each_module_it_references_and_hands_it_to_the_registration()
    {
        var composition = await Compile("Composition", "Acme.Composition", Root, await Package(schema: 0));

        Assert.Empty(composition.Errors);
        var generated = composition.Generated("Levee.Composition.g.cs");
        Assert.Contains("new global::Levee.Fixtures.Tally.TallyModule(),", generated, StringComparison.Ordinal);
        Assert.Contains("global::Levee.LeveeServiceCollectionExtensions.AddLeveeComposition(services, Catalog, configure, configuration, Modules);", generated, StringComparison.Ordinal);
        Assert.Contains("[assembly: global::Levee.LeveeComposedModule(\"tally\", 0)]", generated, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_root_that_references_no_module_composes_none()
    {
        var composition = await Compile("Composition", "Acme.Composition", Root);

        Assert.Empty(composition.Errors);
        var generated = composition.Generated("Levee.Composition.g.cs");
        Assert.Contains("Modules { get; } = new global::Levee.LeveeModule[]\n        {\n        };", generated.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("global::Levee.LeveeServiceCollectionExtensions.AddLevee(services, Catalog, configure);", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("LeveeComposedModule", generated, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_apps_context_project_publishes_each_module_it_references_and_a_root_through_it_is_held()
    {
        var package = await Package(schema: 1);
        var adapters = await Compile("Adapter", "Acme.Adapters", Context, package);
        var composition = await Compile("Composition", "Acme.Composition", Root, package, adapters.Reference());

        Assert.Empty(adapters.Errors);
        Assert.Contains("[assembly: global::Levee.EntityFrameworkCore.LeveeComposesModule(typeof(global::Levee.Fixtures.Tally.TallyModule))]",
            adapters.Generated("Levee.Modules.g.cs"), StringComparison.Ordinal);
        Assert.DoesNotContain("LEVEE210", composition.Ids);
    }

    [Fact]
    public async Task A_root_composing_a_module_with_tables_its_context_project_doesnt_reference_is_refused()
    {
        var package = await Package(schema: 1);
        var adapters = await Compile("Adapter", "Acme.Adapters", Context);
        var composition = await Compile("Composition", "Acme.Composition", Root, package, adapters.Reference());

        var refused = Assert.Single(composition.Errors, d => d.Id == "LEVEE210");
        Assert.StartsWith("Acme.Composition composes Levee's module tally from Levee.Fixtures.Tally, which keeps tables in the app's database",
            refused.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_unit_of_works_context_project_references_each_module_with_tables_the_registration_composes()
    {
        var package = await Package(schema: 1);
        var adapters = await Compile("Adapter", "Acme.Adapters", Context, package);
        var other = await Compile("Adapter", "Acme.Other", "namespace Acme.Other;\npublic sealed class OtherDb : Microsoft.EntityFrameworkCore.DbContext { }");
        static string Registering(string context) => $$"""
            using Levee.EntityFrameworkCore;
            namespace Acme.Composition;
            internal static class Composed
            {
                public static void Add(Microsoft.Extensions.DependencyInjection.IServiceCollection services) => services.AddLeveePostgres<{{context}}>();
            }
            """;

        var elsewhere = await Compile("Composition", "Acme.Composition", Registering("Acme.Other.OtherDb"), package, adapters.Reference(), other.Reference());
        var there = await Compile("Composition", "Acme.Composition", Registering("Acme.Adapters.AcmeDb"), package, adapters.Reference(), other.Reference());

        var refused = Assert.Single(elsewhere.Errors, d => d.Id == "LEVEE210");
        Assert.StartsWith("AddLeveePostgres<OtherDb> makes OtherDb the unit of work, and Levee's module tally",
            refused.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.DoesNotContain("LEVEE210", there.Ids);
    }

    /// <summary>
    /// Found by the port it provides, never its name: a module of another name providing IInvitations composes the acceptance;
    /// one named invitations that doesn't, or provides a look-alike port of another assembly's, leaves it refused.
    /// </summary>
    [Fact]
    public async Task An_invitations_acceptance_is_composed_with_a_provider_of_invitations_and_refused_without_one()
    {
        static async Task<Probe.Output> Module(string name, string provides, params MetadataReference[] references) => await Compile("", "Levee." + name, $$"""
            [assembly: LeveeModule(typeof(Levee.{{name}}.{{name}}Module), "{{name.ToLowerInvariant()}}", 1{{provides}})]
            namespace Levee.{{name}};
            public sealed class {{name}}Module : LeveeModule { }
            """, references);
        var invitations = await Module("Invitations", ", Provides = [typeof(IInvitations)]");
        var renamed = await Module("Plans", ", Provides = [typeof(IInvitations)]");
        var unmarked = await Module("Invitations", "");
        var impostor = await Compile("", "Levee.Invitations", """
            [assembly: LeveeModule(typeof(Levee.Invitations.InvitationsModule), "invitations", 1, Provides = [typeof(Levee.IInvitations)])]
            namespace Levee { public interface IInvitations { } }
            namespace Levee.Invitations { public sealed class InvitationsModule : LeveeModule { } }
            """);
        var contracts = await Compile("Contracts", "Acme.Contracts", """
            namespace Acme.Contracts;
            [Operation("workspaces.accept", "person", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Joins = Join.Invited)]
            public sealed record AcceptInvitation(string Workspace) : IOperation<Unit>, IScopedOperation { string IScopedOperation.ScopeKey => Workspace; }
            [Operation("workspaces.create", "person", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Joins = Join.Found)]
            public sealed record FoundWorkspace(string Workspace) : IOperation<Unit>, IScopedOperation { string IScopedOperation.ScopeKey => Workspace; }
            """);
        async Task<Probe.Output> Composing(Probe.Output module, params MetadataReference[] more) =>
            await Compile("Composition", "Acme.Composition", Root,
                [contracts.Reference(), module.Reference(), (await Compile("Adapter", "Acme.Adapters", Context, module.Reference())).Reference(), .. more]);

        var without = await Compile("Composition", "Acme.Composition", Root, contracts.Reference());

        var refused = Assert.Single(without.Errors, d => d.Id == "LEVEE235");
        Assert.StartsWith("Acme.Composition composes Acme.Contracts.AcceptInvitation, which joins its caller by an invitation (Joins = Join.Invited)",
            refused.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.DoesNotContain("LEVEE235", (await Composing(invitations)).Ids);
        var composingRenamed = await Composing(renamed);
        Assert.DoesNotContain("LEVEE235", composingRenamed.Ids);
        // What the CLI reads of the build is the port, so it finds the provider whatever its name.
        Assert.Contains("[assembly: global::Levee.LeveeComposedModule(\"plans\", 1, typeof(global::Levee.IInvitations))]",
            composingRenamed.Generated("Levee.Composition.g.cs"), StringComparison.Ordinal);
        Assert.Contains("LEVEE235", (await Composing(unmarked)).Ids);
        Assert.Contains("LEVEE235", (await Composing(impostor)).Ids);
    }

    /// <summary>As a consumer's root reads a project it references: its reference assembly, its internal types left out.</summary>
    private static PortableExecutableReference Interface(Probe.Output output)
    {
        using var image = new MemoryStream();
        var emitted = output.Compilation.Emit(image, options: new Microsoft.CodeAnalysis.Emit.EmitOptions(metadataOnly: true, includePrivateMembers: false));
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        return MetadataReference.CreateFromImage(image.ToArray());
    }

    /// <summary>
    /// A port a module provides, taken by what the generator registers, is composed with a module providing it: by its name in
    /// the build, whatever the root can see of the project taking it.
    /// </summary>
    [Fact]
    public async Task A_port_a_module_provides_is_composed_with_a_provider_of_it_and_refused_without_one()
    {
        var contracts = await Compile("Contracts", "Acme.Contracts", """
            namespace Acme.Contracts;
            [Operation("hooks.list", "member")]
            public sealed record ListHooks(string Workspace) : IOperation<int>, IScopedOperation { string IScopedOperation.ScopeKey => Workspace; }
            [Operation("keys.list", "member")]
            public sealed record ListKeys(string Workspace) : IOperation<int>, IScopedOperation { string IScopedOperation.ScopeKey => Workspace; }
            [Operation("plans.list", "member")]
            public sealed record ListPlans(string Workspace) : IOperation<int>, IScopedOperation { string IScopedOperation.ScopeKey => Workspace; }
            """);
        var application = await Compile("Application", "Acme.Application", """
            using System.Threading;
            using System.Threading.Tasks;
            using Acme.Contracts;
            namespace Acme.Application;
            internal sealed class ListHooksHandler(IWebhooks webhooks) : IOperationHandler<ListHooks, int>
            {
                public async Task<Result<int>> HandleAsync(ListHooks operation, OperationContext context, CancellationToken ct) => (await webhooks.ListAsync(ct)).Count;
            }
            internal sealed class ListKeysHandler(IApiKeys keys) : IOperationHandler<ListKeys, int>
            {
                public async Task<Result<int>> HandleAsync(ListKeys operation, OperationContext context, CancellationToken ct) => (await keys.ListAsync(ct)).Count;
            }
            internal sealed class Unregistered(IStaff staff) { }
            internal sealed class ListPlansHandler : IOperationHandler<ListPlans, int>
            {
                public ListPlansHandler() { }
                private ListPlansHandler(IPlans plans) { }
                public Task<Result<int>> HandleAsync(ListPlans operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<int>>(0);
            }
            """, contracts.Reference());
        var webhooks = await Compile("", "Levee.Webhooks", """
            [assembly: LeveeModule(typeof(Levee.Webhooks.WebhooksModule), "webhooks", 0, Provides = [typeof(IWebhooks)])]
            namespace Levee.Webhooks;
            public sealed class WebhooksModule : LeveeModule { }
            """);
        MetadataReference[] app = [contracts.Reference(), Interface(application)];

        var without = await Compile("Composition", "Acme.Composition", Root, app);
        var with = await Compile("Composition", "Acme.Composition", Root, [.. app, webhooks.Reference()]);

        Assert.Equal(
            [
                "Acme.Composition composes what takes IApiKeys (Acme.Application.ListKeysHandler), and no module of Levee's it composes provides IApiKeys",
                "Acme.Composition composes what takes IWebhooks (Acme.Application.ListHooksHandler), and no module of Levee's it composes provides IWebhooks",
            ],
            without.Errors.Where(d => d.Id == "LEVEE235").Select(d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture).Split(", so every call")[0]).Order(StringComparer.Ordinal));
        Assert.Contains("Fix: reference Levee.ApiAccess from the Adapter project that declares the app's context (<PackageReference Include=\"Levee.ApiAccess\" />)",
            without.Errors.Single(d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture).Contains("IApiKeys", StringComparison.Ordinal)).GetMessage(System.Globalization.CultureInfo.InvariantCulture),
            StringComparison.Ordinal);
        Assert.Single(with.Errors, d => d.Id == "LEVEE235");
        Assert.DoesNotContain(with.Errors, d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture).Contains("IWebhooks", StringComparison.Ordinal));
    }

    /// <summary>A flag is read where no module answers it, since the app's own source may: only IPlans needs Levee.Plans.</summary>
    [Fact]
    public async Task A_handler_reading_a_flag_composes_without_Levee_Plans_and_one_taking_IPlans_doesnt()
    {
        var contracts = await Compile("Contracts", "Acme.Contracts", """
            namespace Acme.Contracts;
            [Flag("reports.beta")] public sealed record BetaReports;
            [Operation("reports.flagged", "member")]
            public sealed record Flagged(string Workspace) : IOperation<bool>, IScopedOperation { string IScopedOperation.ScopeKey => Workspace; }
            [Operation("reports.planned", "member")]
            public sealed record Planned(string Workspace) : IOperation<bool>, IScopedOperation { string IScopedOperation.ScopeKey => Workspace; }
            """);
        var application = await Compile("Application", "Acme.Application", """
            using System.Threading;
            using System.Threading.Tasks;
            using Acme.Contracts;
            namespace Acme.Application;
            internal sealed class FlaggedHandler(IFlags flags) : IOperationHandler<Flagged, bool>
            {
                public async Task<Result<bool>> HandleAsync(Flagged operation, OperationContext context, CancellationToken ct) => await flags.IsOnAsync<BetaReports>(ct);
            }
            internal sealed class PlannedHandler(IPlans plans) : IOperationHandler<Planned, bool>
            {
                public async Task<Result<bool>> HandleAsync(Planned operation, OperationContext context, CancellationToken ct) => await plans.IsOnAsync<BetaReports>(ct);
            }
            """, contracts.Reference());
        Assert.DoesNotContain(application.Errors, e => e.Id == "LEVEE240");

        var composition = await Compile("Composition", "Acme.Composition", Root, contracts.Reference(), Interface(application));

        var refused = Assert.Single(composition.Errors, d => d.Id == "LEVEE235").GetMessage(System.Globalization.CultureInfo.InvariantCulture);
        Assert.StartsWith("Acme.Composition composes what takes IPlans (Acme.Application.PlannedHandler)", refused, StringComparison.Ordinal);
    }

    /// <summary>An adapter registered whatever the settings say is held to its port; one a setting chooses is left to its stand-in.</summary>
    [Theory]
    [InlineData("[Port]", "", true)]
    [InlineData("[Port(SelectedBy = \"Providers:Hooks\")]", "[Adapter(\"levee\")]", false)]
    public async Task An_adapter_taking_a_modules_port_is_held_to_it_where_no_setting_chooses_it(string port, string adapter, bool refused)
    {
        var application = await Compile("Application", "Acme.Application", $$"""
            namespace Acme.Application;
            {{port}} public interface IHooks { }
            """);
        var adapters = await Compile("Adapter", "Acme.Adapters", $$"""
            using Acme.Application;
            namespace Acme.Adapters;
            {{adapter}} internal sealed class LeveeHooks(IWebhooks webhooks) : IHooks { }
            """, application.Reference());

        var composition = await Compile("Composition", "Acme.Composition", Root, application.Reference(), Interface(adapters));

        Assert.Equal(refused, composition.Errors.Any(d => d.Id == "LEVEE235"
            && d.GetMessage(System.Globalization.CultureInfo.InvariantCulture).StartsWith("Acme.Composition composes what takes IWebhooks (Acme.Adapters.LeveeHooks)", StringComparison.Ordinal)));
    }

    /// <summary>A module's options configured with its package unreferenced: the compiler can't name the package, so LEVEE235 does.</summary>
    [Theory]
    [InlineData("o => o.Webhooks(w => { })", "Webhooks", "Levee.Webhooks")]
    [InlineData("o => o.Membership(m => { }).Staff()", "Staff", "Levee.Identity")]
    public async Task A_modules_options_without_its_package_are_told_the_reference(string configure, string method, string package)
    {
        var composition = await Compile("Composition", "Acme.Composition", $$"""
            namespace Acme.Composition;
            internal static class Composed
            {
                public static void Add(Microsoft.Extensions.DependencyInjection.IServiceCollection services) =>
                    services.AddLevee(new OperationCatalog([]), {{configure}});
            }
            """);

        var refused = composition.Errors.Where(d => d.Id == "LEVEE235").Select(d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)).ToList();
        Assert.Contains(refused, m => m.StartsWith($"Acme.Composition configures LeveeOptions.{method}, the options of Levee's module in {package}, and doesn't reference {package}",
            StringComparison.Ordinal));
        Assert.Contains("CS1061", composition.Ids);
    }

    [Fact]
    public async Task A_chain_of_modules_options_is_told_the_one_package_it_doesnt_reference()
    {
        var composition = await Compile("Composition", "Acme.Composition", """
            using Levee.Events;
            namespace Acme.Composition;
            internal static class Composed
            {
                public static void Add(Microsoft.Extensions.DependencyInjection.IServiceCollection services) =>
                    services.AddLevee(new OperationCatalog([]), o => o.Invitations(i => { }).Events(e => { }).Webhooks(w => { }));
            }
            """, await EventsPackage());

        Assert.Equal(
            ["Acme.Composition configures LeveeOptions.Invitations, the options of Levee's module in Levee.Invitations",
                "Acme.Composition configures LeveeOptions.Webhooks, the options of Levee's module in Levee.Webhooks"],
            composition.Errors.Where(d => d.Id == "LEVEE235").Select(d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture).Split(", and doesn't")[0]).Order(StringComparer.Ordinal));
    }

    private static async Task<MetadataReference> EventsPackage() => (await Compile("", "Levee.Events", """
        namespace Levee.Events;
        public static class LeveeEventsOptionsExtensions { public static LeveeOptions Events(this LeveeOptions options, System.Action<object> configure) => options; }
        """)).Reference();

    [Fact]
    public async Task A_modules_options_its_package_declares_and_a_call_that_isnt_one_are_the_compilers()
    {
        var composition = await Compile("Composition", "Acme.Composition", """
            using Levee.Events;
            namespace Acme.Composition;
            internal static class Composed
            {
                public static void Add(Microsoft.Extensions.DependencyInjection.IServiceCollection services) =>
                    services.AddLevee(new OperationCatalog([]), o => o.Events().Unknown().Events(e => { }));
            }
            """, await EventsPackage());

        Assert.DoesNotContain("LEVEE235", composition.Ids);
        Assert.Contains("CS7036", composition.Ids);
    }

    [Fact]
    public async Task A_module_without_tables_may_be_composed_from_the_root_alone()
    {
        var composition = await Compile("Composition", "Acme.Composition", Root, await Package(schema: 0), (await Compile("Adapter", "Acme.Adapters", Context)).Reference());

        Assert.DoesNotContain("LEVEE210", composition.Ids);
    }

    [Theory]
    [InlineData("[assembly: LeveeModule(typeof(Acme.Composition.Nothing), \"acme\")]\n" + Root)]
    [InlineData("[assembly: LeveeComposedModule(\"tally\", 1)]\n" + Root)]
    [InlineData("namespace Acme.Composition;\ninternal static class Made { public static LeveeModule Tally() => new Levee.Fixtures.Tally.TallyModule(); }")]
    [InlineData("""
        namespace Acme.Composition;
        internal static class Composed
        {
            public static void Add(Microsoft.Extensions.DependencyInjection.IServiceCollection services) =>
                services.AddLeveeComposition(Levee.Generated.LeveeComposition.Catalog, null, null, Levee.Generated.LeveeComposition.Modules);
        }
        """)]
    public async Task A_module_or_its_composition_written_by_hand_is_the_generators(string code)
    {
        var composition = await Compile("Composition", "Acme.Composition", code, await Package(schema: 0));

        Assert.Contains("LEVEE020", composition.Ids);
    }

    /// <summary>ASP.NET Core's authentication builder, which sign-in answers and API keys extend.</summary>
    private static readonly Lazy<Task<MetadataReference>> Authentication = new(async () => (await Probe.CompileAsync("",
        "namespace Microsoft.AspNetCore.Authentication { public class AuthenticationBuilder { } }", "Microsoft.AspNetCore.Authentication")).Reference());

    private const string HostSideCalls = """
        namespace Acme.Host;
        internal static class Program
        {
            public static void Run(Microsoft.Extensions.DependencyInjection.IServiceCollection services, WebApplication app)
            {
                services.AddLeveeIdentity(null!, null!).AddLeveeApiKeys();
                app.MapLeveeIdentity();
                app.MapLeveeWebhook<object>("/hooks/acme");
            }
        }
        """;

    /// <summary>A Host or Tool left on a module's package calls what its Host side declares: the compiler can't name the package, so LEVEE235 does.</summary>
    [Fact]
    public async Task What_a_modules_Host_side_declares_without_it_is_told_the_reference()
    {
        var host = await HostPartTests.Compile("Host", "Acme.Host", HostSideCalls, await Authentication.Value);
        var tool = await HostPartTests.Compile("Tool", "Acme.Tool", """
            namespace Acme.Tool;
            internal static class Program { public static object Run() => LeveeIdentitySetup.MigrateAsync(null!, default); }
            """);

        Assert.Equal(
            ["Acme.Host calls AddLeveeApiKeys, which Levee.ApiAccess.Host declares, the Host side of Levee's module in Levee.ApiAccess",
                "Acme.Host calls AddLeveeIdentity, which Levee.Identity.Host declares, the Host side of Levee's module in Levee.Identity",
                "Acme.Host calls MapLeveeIdentity, which Levee.Identity.Host declares, the Host side of Levee's module in Levee.Identity",
                "Acme.Host calls MapLeveeWebhook, which Levee.Inbound.Host declares, the Host side of Levee's module in Levee.Inbound"],
            host.Errors.Where(d => d.Id == "LEVEE235").Select(d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture).Split(", and doesn't")[0]).Order(StringComparer.Ordinal));
        Assert.Contains("CS1061", host.Ids);
        var refused = Assert.Single(tool.Errors, d => d.Id == "LEVEE235");
        Assert.StartsWith("Acme.Tool calls LeveeIdentitySetup, which Levee.Identity.Host declares", refused.GetMessage(System.Globalization.CultureInfo.InvariantCulture),
            StringComparison.Ordinal);
        Assert.Contains("CS0103", tool.Ids);
    }

    [Fact]
    public async Task What_a_Host_side_declares_with_it_referenced_or_a_call_of_another_type_is_the_compilers()
    {
        var authentication = await Authentication.Value;
        var identity = (await HostPartTests.Compile("", "Levee.Identity.Host", """
            namespace Levee.Identity;
            public static class LeveeIdentityHost
            {
                public static Microsoft.AspNetCore.Authentication.AuthenticationBuilder AddLeveeIdentity(this Microsoft.Extensions.DependencyInjection.IServiceCollection services, object configuration, object environment) => new();
                public static IEndpointRouteBuilder MapLeveeIdentity(this IEndpointRouteBuilder endpoints) => endpoints;
            }
            """, authentication)).Reference();
        var unrelated = await HostPartTests.Compile("Host", "Acme.Host", """
            namespace Acme.Host;
            internal static class Program { public static void Run(string app) => app.MapLeveeIdentity(); }
            """);

        var host = await HostPartTests.Compile("Host", "Acme.Host", "using Levee.Identity;\n" + HostSideCalls, authentication, identity);

        Assert.DoesNotContain(host.Errors, d => d.Id == "LEVEE235" && d.GetMessage(System.Globalization.CultureInfo.InvariantCulture).Contains("Levee.Identity.Host", StringComparison.Ordinal));
        Assert.Equal(2, host.Errors.Count(d => d.Id == "LEVEE235"));
        Assert.DoesNotContain("LEVEE235", unrelated.Ids);
        Assert.Contains("CS1061", unrelated.Ids);
    }

    [Fact]
    public async Task A_root_composing_sign_in_apart_from_the_context_is_told_the_Host_side_takes_its_place()
    {
        var identity = await Compile("", "Levee.Identity", """
            [assembly: LeveeModule(typeof(Levee.Identity.IdentityModule), "identity", 1)]
            namespace Levee.Identity;
            public sealed class IdentityModule : LeveeModule { }
            """);
        var composition = await Compile("Composition", "Acme.Composition", Root, identity.Reference(), (await Compile("Adapter", "Acme.Adapters", Context)).Reference());

        var refused = Assert.Single(composition.Errors, d => d.Id == "LEVEE210");
        Assert.Contains("not from Acme.Composition; where Acme.Composition calls what Levee.Identity.Host declares (AddLeveeIdentity, MapLeveeIdentity, LeveeIdentitySetup), "
            + "it references Levee.Identity.Host, the module's Host side, in Levee.Identity's place", refused.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }
}
