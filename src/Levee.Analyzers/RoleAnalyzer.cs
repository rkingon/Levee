using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE001: a project that uses Levee declares its role. LEVEE002: it references only the roles its own may. LEVEE008: a
/// Kernel, Contracts, Domain or Application project references nothing beyond the BCL, Microsoft.Extensions abstractions,
/// Levee and the pure libraries <c>LeveeAllowedReferences</c> names; a Web nothing beyond those, ASP.NET Core's shared
/// framework, Levee.Client, Levee.Assistant and OpenTelemetry. LEVEE009: nothing it references uses Levee without Levee's rules. LEVEE017:
/// a Tool is a process. LEVEE002 holds Levee.Http, the provider client, to the roles that reach a vendor or compose what
/// does, and Levee.AspNetCore and Levee.Mcp to a Host.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class RoleAnalyzer : DiagnosticAnalyzer
{
    private const string AllowedProperty = "build_property.LeveeAllowedReferences";

    /// <summary>What the build resolved for the test's run (its copy-local assemblies), beside what it compiles against: a package a project reference keeps from the compile still runs.</summary>
    private const string RuntimeProperty = "build_property.LeveeRuntimeReferences";

    private static readonly string[] Browsers = ["Microsoft.Playwright"];

    // By name, wherever it comes from: a project reference brings its packages with it, so a TestSupport or an Adapter
    // carrying one carries it into the test too. Microsoft.Data.* by provider, as Microsoft.Data.Analysis is in-memory.
    private static readonly string[] UnitTestRefuses =
    [
        "Microsoft.EntityFrameworkCore", "Npgsql", "Microsoft.Data.SqlClient", "Microsoft.Data.Sqlite", "System.Data.SqlClient", "System.Data.Odbc", "System.Data.OleDb",
        "System.Data.SQLite", "SQLitePCLRaw", "MySqlConnector", "MySql.Data", "Oracle.ManagedDataAccess", "MongoDB.Driver", "Dapper", "Oxbow", "Levee.EntityFrameworkCore", "Levee.ApiAccess", "Levee.Identity", "Levee.Oxbow", "Levee.Testing", "Testcontainers",
        "Microsoft.AspNetCore.Mvc.Testing", .. Browsers,
    ];

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(Descriptors.NoRole, Descriptors.TestRoleSplit, Descriptors.RoleReference, Descriptors.ProviderReference, Descriptors.TestingReference, Descriptors.PackageReference, Descriptors.Unanalyzed,
            Descriptors.ToolProcess, Descriptors.ModuleHostReference, Descriptors.WebHosts, Descriptors.WebData, Descriptors.WebPackage, Descriptors.WebRetries, Descriptors.UnitTestReaches, Descriptors.PipelineTestBrowses);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationAction(Analyze);
    }

    private static void Analyze(CompilationAnalysisContext context)
    {
        if (!Roles.UsesLevee(context.Compilation))
        {
            return;
        }
        var global = context.Options.AnalyzerConfigOptionsProvider.GlobalOptions;
        var declared = Roles.Declared(global);
        var role = Roles.Parse(declared);
        if (declared == "Test")
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.TestRoleSplit, Location.None));
            return;
        }
        if (role == Role.None)
        {
            var why = declared is null ? "declares no role." : $"its role '{declared}' isn't one.";
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.NoRole, Location.None, Roles.Names, why));
            return;
        }

        if (role == Role.Tool && context.Compilation.Options.OutputKind is OutputKind.DynamicallyLinkedLibrary or OutputKind.NetModule)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.ToolProcess, Location.None));
        }
        if (role is Role.UnitTest or Role.PipelineTest)
        {
            Reached(context, role == Role.UnitTest ? UnitTestRefuses : Browsers, role == Role.UnitTest ? Descriptors.UnitTestReaches : Descriptors.PipelineTestBrowses);
        }

        var allowed = global.TryGetValue(AllowedProperty, out var list)
            ? list.Split([';', ','], StringSplitOptions.RemoveEmptyEntries).Select(e => e.Trim()).Where(e => e.Length > 0).ToArray()
            : [];
        var inner = Roles.IsInner(role);
        var web = role == Role.Web;
        if (inner)
        {
            foreach (var entry in allowed.Where(e => Admits(e, Frameworks)))
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.PackageReference, Location.None, role, entry,
                    $"<LeveeAllowedReferences> admits only pure libraries, and {entry} is framework. Fix: remove {entry} from <LeveeAllowedReferences> (what an allowed abstractions package brings with it is already allowed); take settings as a plain record Composition binds, and declare a port in Application for anything {entry} does, implemented in an Adapter"));
            }
        }
        if (web)
        {
            foreach (var entry in allowed.Where(e => Admits(e, WebBarred)))
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.PackageReference, Location.None, role, entry,
                    $"<LeveeAllowedReferences> admits only pure libraries, and {entry} reaches the database, the queue, a vendor or the dispatcher. Fix: remove {entry} from <LeveeAllowedReferences>; a web reaches the platform only through Levee.Client, sending the operation whose handler does what {entry} would"));
            }
            foreach (var entry in allowed.Where(e => Admits(e, Retries)))
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.PackageReference, Location.None, role, entry,
                    $"<LeveeAllowedReferences> admits only pure libraries, and {entry} retries HTTP calls: the LeveeClient already retries a transient failure itself, every attempt under the one idempotency key it keeps for the call, so a retry wrapped around it sends the write again as a call of its own, under another key, and it's written twice. Fix: remove {entry} from <LeveeAllowedReferences>; the client's own retries are LeveeClientOptions.Retries and RetryWindow"));
            }
        }
        foreach (var assembly in context.Compilation.SourceModule.ReferencedAssemblySymbols)
        {
            var theirs = Roles.Of(assembly);
            if (theirs != Role.None)
            {
                // A Tool reaches a Projection or a Client through the Composition that maps them; what it names of theirs is held instead.
                // An Adapter references a module's Adapters for the model its context maps; what it names of them is held instead.
                if (!Roles.MayReference(role, theirs) && !(role == Role.Tool && Roles.ToolMayCarry(theirs))
                    && !(role == Role.Adapter && theirs == Role.Adapter && ModuleModels.Published(assembly, ModuleModels.ModelAttribute).Any()))
                {
                    context.ReportDiagnostic(Diagnostic.Create(Descriptors.RoleReference, Location.None, role, assembly.Name, theirs, Roles.MayReferenceOf(role)));
                }
                continue;
            }
            // A module's Host side is each Host's to serve; a Tool reaches only its owner verbs.
            if (LeveeModules.HostOf(assembly) is { } module && role is not (Role.Host or Role.Tool) && !Roles.IsTest(role))
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.ModuleHostReference, Location.None, role, assembly.Name, module));
                continue;
            }
            if (assembly.Name == "Levee.Testing")
            {
                if (!Roles.IsTest(role))
                {
                    context.ReportDiagnostic(Diagnostic.Create(Descriptors.TestingReference, Location.None, role));
                }
                continue;
            }
            if (assembly.Name == "Levee.Http")
            {
                if (!Roles.MayReachVendors(role))
                {
                    context.ReportDiagnostic(Diagnostic.Create(Descriptors.ProviderReference, Location.None, role));
                }
                continue;
            }
            if (web && assembly.Name is "Levee.AspNetCore" or "Levee.Mcp")
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.WebHosts, Location.None, assembly.Name, Descriptors.WebClientRegistration(context.Compilation)));
                continue;
            }
            if (web && ReachesData(assembly.Name))
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.WebData, Location.None, assembly.Name, Descriptors.WebClientRegistration(context.Compilation)));
                continue;
            }
            if (web && Retries.Any(r => assembly.Name == r || assembly.Name.StartsWith(r + ".", StringComparison.Ordinal)) && !allowed.Any(a => Matches(a, assembly.Name)))
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.WebRetries, Location.None, assembly.Name));
                continue;
            }
            if (!IsLevee(assembly.Name) && assembly.Modules.SelectMany(m => m.ReferencedAssemblies).Any(a => a.Name == "Levee"))
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.Unanalyzed, Location.None, assembly.Name));
            }
            if (inner && assembly.Name.StartsWith("Microsoft.Extensions.Hosting", StringComparison.Ordinal))
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.PackageReference, Location.None, role, assembly.Name,
                    "hosting is composition's. Fix: move the hosted service or loop into Composition or the Host, and have it send operations through the Dispatcher, as a principal it makes there"));
            }
            else if (inner && !IsBaseLibrary(assembly.Name) && !allowed.Any(a => Matches(a, assembly.Name)))
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.PackageReference, Location.None, role, assembly.Name,
                    $"it holds only the BCL, Microsoft.Extensions abstractions and Levee. Fix: declare a port in Application for what {assembly.Name} does, and use {assembly.Name} in the Adapter that implements it. Only a pure library of values and functions (no I/O, caching, clients or framework, like NodaTime) belongs in <LeveeAllowedReferences>"));
            }
            else if (web && !IsBaseLibrary(assembly.Name) && !WebFramework(assembly.Name) && !allowed.Any(a => Matches(a, assembly.Name)))
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.WebPackage, Location.None, assembly.Name));
            }
        }
    }

    /// <summary>
    /// What the test reaches of <paramref name="refused"/>: what it compiles against, what its run loads (a package a project
    /// reference keeps out of the compile still runs), and the roled projects whose own references name one, so the message
    /// says where it comes from.
    /// </summary>
    private static void Reached(CompilationAnalysisContext context, string[] refused, DiagnosticDescriptor descriptor)
    {
        static bool Named(string name, string[] names) => names.Any(r => name == r || name.StartsWith(r + ".", StringComparison.Ordinal));
        var referenced = context.Compilation.SourceModule.ReferencedAssemblySymbols;
        // A package's contracts (Levee.ApiAccess.Contracts) are judged by their role, as the app's are: never by the name they share with their module.
        var contracts = new HashSet<string>(referenced.Where(a => Roles.Of(a) == Role.Contracts).Select(a => a.Name), StringComparer.Ordinal);
        bool Refused(string name) => !contracts.Contains(name) && Named(name, refused);
        var carriers = referenced.Where(a => Roles.Of(a) != Role.None)
            .Select(a => (Assembly: a, Carried: a.Modules.SelectMany(m => m.ReferencedAssemblies).Select(r => r.Name).Where(Refused).ToList()))
            .Where(c => c.Carried.Count > 0)
            .ToList();
        var run = context.Options.AnalyzerConfigOptionsProvider.GlobalOptions.TryGetValue(RuntimeProperty, out var listed)
            ? listed.Split([';', ','], StringSplitOptions.RemoveEmptyEntries).Select(n => n.Trim())
            : [];
        var names = referenced.Select(a => a.Name).Concat(run).Where(Refused).Concat(carriers.SelectMany(c => c.Carried)).Distinct().OrderBy(n => n, StringComparer.Ordinal).ToList();
        if (names.Count == 0)
        {
            return;
        }
        var through = carriers.Count == 0 ? " (directly or through a project it references)"
            : ", through " + string.Join(", ", carriers.Select(c => $"{c.Assembly.Name} ({Roles.Of(c.Assembly)})").OrderBy(n => n, StringComparer.Ordinal));
        var browser = names.Any(n => Named(n, Browsers));
        context.ReportDiagnostic(Diagnostic.Create(descriptor, Location.None, string.Join(", ", names), through,
            Descriptors.UnitTestMoves(data: names.Any(n => !Named(n, Browsers)), browser)));
    }

    private static readonly string[] Frameworks =
        ["Microsoft.Extensions.", "Microsoft.AspNetCore", "Microsoft.EntityFrameworkCore", "Microsoft.Data.", "Npgsql", "Levee."];

    /// <summary>An allowed entry that admits one of <paramref name="barred"/>, as a name or by a wildcard wide enough to cover one.</summary>
    private static bool Admits(string entry, string[] barred)
    {
        var wildcard = entry.EndsWith("*", StringComparison.Ordinal);
        var prefix = wildcard ? entry.Substring(0, entry.Length - 1) : entry;
        return barred.Any(f => prefix.StartsWith(f, StringComparison.Ordinal) || (wildcard && f.StartsWith(prefix, StringComparison.Ordinal)));
    }

    // Named apart from a web's allowlist, so a web that references one is told what it reaches.
    private static readonly string[] DataAccess =
        ["Microsoft.EntityFrameworkCore", "Npgsql", "Microsoft.Data.", "System.Data.SqlClient", "System.Data.Odbc", "System.Data.OleDb", "Dapper", "Oxbow",
            "Levee.EntityFrameworkCore", "Levee.ApiAccess", "Levee.Identity", "Levee.Oxbow"];

    // The shared framework is a web's already, so its <LeveeAllowedReferences> is held only from the data, a vendor and the dispatcher.
    private static readonly string[] WebBarred = [.. DataAccess, "Levee.Http", "Levee.AspNetCore", "Levee.Mcp", "Levee.Testing"];

    // A retry of its own around the Levee.Client repeats a write; the client's retries keep one idempotency key.
    private static readonly string[] Retries = ["Polly"];

    /// <summary>
    /// ASP.NET Core's shared framework and what it brings (its auth handlers' token libraries, and the BCL's own out-of-band
    /// packages those take, Microsoft.Bcl.Cryptography among them), what a process exports its own telemetry with, and the
    /// Levee packages a web is written against.
    /// </summary>
    private static bool WebFramework(string name) =>
        name is "Microsoft.AspNetCore" or "Microsoft.JSInterop" or "Microsoft.Net.Http.Headers" or "Levee.Client" or "Levee.Assistant" or "Levee.Web" or "Levee.Pages" or "OpenTelemetry"
        || name.StartsWith("Microsoft.AspNetCore.", StringComparison.Ordinal)
        || name.StartsWith("Microsoft.Extensions.", StringComparison.Ordinal)
        || name.StartsWith("Microsoft.IdentityModel.", StringComparison.Ordinal)
        || name.StartsWith("Microsoft.Bcl.", StringComparison.Ordinal)
        || name.StartsWith("OpenTelemetry.", StringComparison.Ordinal);

    private static bool ReachesData(string name) =>
        DataAccess.Any(d => d.EndsWith(".", StringComparison.Ordinal)
            ? name.StartsWith(d, StringComparison.Ordinal)
            : name == d || name.StartsWith(d + ".", StringComparison.Ordinal));

    private static bool IsLevee(string name) => name == "Levee" || name.StartsWith("Levee.", StringComparison.Ordinal);

    /// <summary>The BCL, the abstractions the BCL's own packages use, and Levee's core.</summary>
    private static bool IsBaseLibrary(string name) =>
        name is "System" or "mscorlib" or "netstandard" or "WindowsBase" or "Microsoft.CSharp" or "Levee" or "Microsoft.Extensions.Primitives"
            or "Microsoft.Extensions.ObjectPool"
        || name.StartsWith("System.", StringComparison.Ordinal)
        || name.StartsWith("Microsoft.Win32.", StringComparison.Ordinal)
        || name.StartsWith("Microsoft.VisualBasic", StringComparison.Ordinal)
        || (name.StartsWith("Microsoft.Extensions.", StringComparison.Ordinal) && name.EndsWith(".Abstractions", StringComparison.Ordinal));

    private static bool Matches(string pattern, string name) =>
        pattern.EndsWith("*", StringComparison.Ordinal)
            ? name.StartsWith(pattern.Substring(0, pattern.Length - 1), StringComparison.Ordinal)
            : name == pattern;
}
