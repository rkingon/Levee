using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

/// <summary>
/// Ports and adapters by construction. LEVEE010: a port is declared in Application. LEVEE011: a port is implemented only in
/// an Adapter project, and an adapter implements nothing of Application's but ports. LEVEE012: Contracts, Domain and
/// Application do no I/O (network, files, processes, databases, the console, the environment): that's an adapter's, behind a
/// port. LEVEE013: a Host names nothing of Application's or Domain's: it reaches them through the dispatcher. LEVEE014–015:
/// Composition exposes only registration and never calls into the application. LEVEE016: Application and Domain implement
/// nothing of Kernel's, Contracts' or a package's, which would hand them to whoever holds that interface. Kernel, Contracts,
/// Domain and Application do no I/O (LEVEE012), and a Web none of its own but HTTP's, which ProviderAnalyzer holds, and what
/// it hands data protection's key ring. LEVEE002,
/// a Tool's half: it names nothing of a Projection's or a Client's, which it may carry through the Composition it registers from.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class HexagonAnalyzer : DiagnosticAnalyzer
{
    private static readonly ImmutableHashSet<string> IoNamespaces = ImmutableHashSet.Create(
        "System.Net.Http", "System.Net.Http.Json", "System.Net.Sockets", "System.Net.WebSockets",
        "System.Net.NetworkInformation", "System.Net.Security", "System.Net.Quic", "System.Data.Common", "System.Data.Odbc",
        "System.Data.OleDb", "System.Data.SqlClient", "System.IO.Pipes", "System.IO.Ports", "System.IO.MemoryMappedFiles",
        "System.IO.IsolatedStorage", "Microsoft.Win32");

    private static readonly ImmutableHashSet<string> IoTypes = ImmutableHashSet.Create(
        "System.Net.WebClient", "System.Net.WebRequest", "System.Net.HttpWebRequest", "System.Net.FtpWebRequest", "System.Net.Dns",
        "System.Net.HttpListener", "System.Net.Mail.SmtpClient", "System.Data.IDbConnection", "System.Data.IDbCommand",
        "System.Data.IDbTransaction", "System.IO.File", "System.IO.Directory", "System.IO.FileInfo", "System.IO.DirectoryInfo",
        "System.IO.FileStream", "System.IO.DriveInfo", "System.IO.FileSystemWatcher", "System.IO.RandomAccess", "System.Console",
        "System.IO.Compression.ZipFile", "System.Security.Cryptography.X509Certificates.X509Store", "System.Xml.XmlUrlResolver",
        "System.Diagnostics.Process", "System.Diagnostics.ProcessStartInfo");

    private static readonly ImmutableHashSet<string> EnvironmentIo = ImmutableHashSet.Create(
        "GetEnvironmentVariable", "GetEnvironmentVariables", "SetEnvironmentVariable", "Exit", "FailFast", "CurrentDirectory", "GetCommandLineArgs",
        "ExpandEnvironmentVariables", "GetFolderPath", "MachineName", "UserName", "UserDomainName");

    // Levee's ports to the database and the queue: Application's to take, never Kernel's, Contracts' or Domain's.
    private static readonly ImmutableHashSet<string> LeveeIoPorts = ImmutableHashSet.Create(
        "Levee.Dispatcher", "Levee.IJobs", "Levee.IFlush", "Levee.IChangeSignals", "Levee.IAggregateHistory", "Levee.IBilledSends", "Levee.IUsage", "Levee.IUsageRecords", "Levee.IExternalEffects", "Levee.ProcessContext",
        "Levee.IInboundDeliveries");

    // What a Web's names aren't held to here: HTTP is ProviderAnalyzer's, and a process's console is its own.
    private static readonly ImmutableHashSet<string> WebLeaves = ImmutableHashSet.Create(
        "System.Net.Http", "System.Net.Http.Json", "System.Net.WebClient", "System.Net.WebRequest", "System.Net.HttpWebRequest", "System.Net.FtpWebRequest",
        "System.Console");

    // What a web hands data protection's key ring (a directory, a certificate): the framework's own state (antiforgery,
    // cookies), not the app's, so no port is there to hold it.
    private static readonly ImmutableHashSet<string> KeyRingArguments = ImmutableHashSet.Create(
        "System.IO.DirectoryInfo", "System.Security.Cryptography.X509Certificates.X509CertificateLoader");

    // Values a contract may carry, though their namespace is the network's.
    private static readonly ImmutableHashSet<string> IoValues = ImmutableHashSet.Create("System.Net.Http.HttpMethod", "System.Net.Http.HttpVersionPolicy");

    /// <summary>Members that touch the file system when given a path, on types that are pure otherwise.</summary>
    private static readonly ImmutableHashSet<string> PathIo = ImmutableHashSet.Create(
        "System.IO.StreamReader", "System.IO.StreamWriter", "System.Xml.Linq.XDocument", "System.Xml.Linq.XElement", "System.Xml.XmlReader",
        "System.Xml.XmlWriter", "System.Xml.XmlDocument", "System.Xml.XmlTextReader");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(Descriptors.PortPlacement, Descriptors.AdapterPlacement, Descriptors.CoreIo, Descriptors.CoreIoPort, Descriptors.CoreIoProcess, Descriptors.WebIo,
            Descriptors.HostReach, Descriptors.CompositionSurface, Descriptors.CompositionDrives, Descriptors.ApplicationExposed, Descriptors.ToolUses, Descriptors.ModuleNamed);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var role = Roles.Of(start.Options);
            if (role == Role.None || Roles.IsTest(role) || !Roles.UsesLevee(start.Compilation))
            {
                return;
            }
            var roles = new ConcurrentDictionary<IAssemblySymbol, Role>(SymbolEqualityComparer.Default);
            Role RoleOf(IAssemblySymbol assembly) =>
                SymbolEqualityComparer.Default.Equals(assembly, start.Compilation.Assembly) ? role : roles.GetOrAdd(assembly, Roles.Of);

            start.RegisterSymbolAction(c =>
            {
                if (!c.Symbol.Locations.All(l => Known.IsLeveeGenerated(l.SourceTree)))
                {
                    OnType(c, role, RoleOf);
                }
            }, SymbolKind.NamedType);
            var io = Roles.IsInner(role) || role == Role.Web;
            if (role == Role.Adapter)
            {
                start.RegisterSyntaxNodeAction(c =>
                {
                    if (!Known.IsLeveeGenerated(c.Node.SyntaxTree))
                    {
                        OnModuleNamed(c, RoleOf);
                    }
                }, SyntaxKind.IdentifierName, SyntaxKind.GenericName);
            }
            if (io || Roles.Drives(role))
            {
                start.RegisterSyntaxNodeAction(c =>
                {
                    if (!Known.IsLeveeGenerated(c.Node.SyntaxTree))
                    {
                        OnName(c, role, RoleOf);
                    }
                }, SyntaxKind.IdentifierName, SyntaxKind.GenericName);
            }
            if (io)
            {
                start.RegisterOperationAction(c => Known.Unless(c, () => OnPathIo(c, role)), OperationKind.Invocation, OperationKind.ObjectCreation);
                // Native code does whatever it likes.
                start.RegisterSymbolAction(c =>
                {
                    var method = (IMethodSymbol)c.Symbol;
                    if (method.GetDllImportData() is not null
                        || method.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.Runtime.InteropServices.LibraryImportAttribute"))
                    {
                        c.ReportDiagnostic(IoIn(role, c.Compilation, method.Locations.FirstOrDefault(), $"{method.Name} (native code)"));
                    }
                }, SymbolKind.Method);
            }
            if (Roles.Drives(role))
            {
                // What a Host holds, however it got it (var, a method's result): not only what it names.
                start.RegisterOperationAction(c => Known.Unless(c, () => OnHostValue(c, role, RoleOf)), OperationKind.Invocation, OperationKind.PropertyReference,
                    OperationKind.FieldReference, OperationKind.MethodReference);
            }
            if (role == Role.Composition)
            {
                // A method group is a call deferred: f = handler.RunAsync; f() reaches the application all the same.
                start.RegisterOperationAction(c => Known.Unless(c, () => OnCompositionCall(c, RoleOf)), OperationKind.Invocation, OperationKind.MethodReference);
            }
        });
    }

    private static void OnType(SymbolAnalysisContext context, Role role, Func<IAssemblySymbol, Role> roleOf)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        var location = type.Locations.FirstOrDefault() ?? Location.None;
        if (Known.IsPort(type) && role != Role.Application)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.PortPlacement, location, type.Name, role));
        }
        if (role == Role.Composition && IsPublic(type))
        {
            var members = type.GetMembers().Where(m => m.DeclaredAccessibility == Accessibility.Public && !m.IsImplicitlyDeclared).ToList();
            var exposed = !type.IsStatic
                ? type.Name
                : members.FirstOrDefault(m => m is not IMethodSymbol { IsExtensionMethod: true } and not INamedTypeSymbol) is { } member
                    ? $"{type.Name}.{member.Name}"
                    // An extension method that hands out the application's (or an adapter's) types is a way in all the same.
                    : members.OfType<IMethodSymbol>().FirstOrDefault(m => Signature(m).Any(t => Inner(t, roleOf))) is { } leak
                        ? $"{type.Name}.{leak.Name}, which takes or returns the application's types,"
                        : null;
            if (exposed is not null)
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.CompositionSurface, location, exposed));
            }
        }
        if (type.TypeKind is not (TypeKind.Class or TypeKind.Struct))
        {
            return;
        }
        // An operation (or a subscription) is a message: a shared marker on it (a tenant id) is data, not a way in.
        // Shared interfaces (Kernel, Contracts) and a package's (a health check, a hosted callback) both hand the class to code that
        // calls it around the dispatcher; the BCL's own value contracts (IEquatable, IComparable) and Levee's don't.
        // A shared base class (Kernel's, Contracts') is a way in the same: whatever holds the base calls the override, directly or
        // through a template method.
        if (role is Role.Application or Role.Domain && !type.AllInterfaces.Any(i => i.ToDisplayString() == Known.Operation)
            && (type.AllInterfaces.FirstOrDefault(i => Exposes(i, roleOf))
                ?? SharedBase(type, roleOf)) is { } shared)
        {
            var whose = roleOf(shared.ContainingAssembly) is var r && r != Role.None ? r.ToString() : shared.ContainingAssembly?.Name ?? "a package";
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.ApplicationExposed, location, type.Name, shared.Name, whose));
        }
        // A port reached through an interface of the app's own that extends it is a port all the same.
        static bool PortLike(INamedTypeSymbol i) => Known.IsPort(i) || i.AllInterfaces.Any(Known.IsPort);
        foreach (var contract in type.Interfaces)
        {
            if (PortLike(contract) && role != Role.Adapter)
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.AdapterPlacement, location, type.Name,
                    $"implements port {contract.Name} in a {role} project. Fix: move it to an Adapter project and mark it [Adapter]"));
            }
            // An interface of static members only (static abstract) can't be called through, so it's no way in.
            else if (role == Role.Adapter && !PortLike(contract) && !(contract.GetMembers().Any() && contract.GetMembers().All(m => m.IsStatic))
                && roleOf(contract.ContainingAssembly) is Role.Application or Role.Domain or Role.Kernel or Role.Contracts)
            {
                // A shared interface an adapter implements is a way to drive it (a migrator, a store) around the dispatcher.
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.AdapterPlacement, location, type.Name,
                    $"implements {contract.Name}, which isn't a port. Fix: if the application needs {contract.Name} from outside, declare it a [Port] in Application; if it's a shape several adapters share (a vendor's credentials, a transport's contract), move it to an Infrastructure project; for work run as the database's owner (migrations, bootstrap), call the adapter from a Tool project"));
            }
        }
    }

    /// <summary>What an Adapter names of a module's Adapters, which it references only for its context to map the module's model.</summary>
    private static void OnModuleNamed(SyntaxNodeAnalysisContext context, Func<IAssemblySymbol, Role> roleOf)
    {
        if (context.Node is IdentifierNameSyntax { IsVar: true } || context.Node.IsPartOfStructuredTrivia()
            || context.SemanticModel.GetSymbolInfo(context.Node, context.CancellationToken).Symbol is not { } symbol || symbol is INamespaceSymbol
            || symbol.ContainingAssembly is not { } from || SymbolEqualityComparer.Default.Equals(from, context.Compilation.Assembly) || roleOf(from) != Role.Adapter)
        {
            return;
        }
        context.ReportDiagnostic(Diagnostic.Create(Descriptors.ModuleNamed, context.Node.GetLocation(), symbol.Name, from.Name));
    }

    private static void OnName(SyntaxNodeAnalysisContext context, Role role, Func<IAssemblySymbol, Role> roleOf)
    {
        // A doc comment's cref names a type without using it.
        if (context.Node is IdentifierNameSyntax { IsVar: true } || context.Node.IsPartOfStructuredTrivia())
        {
            return;
        }
        var symbol = context.SemanticModel.GetSymbolInfo(context.Node, context.CancellationToken).Symbol;
        if (symbol is null)
        {
            return;
        }
        if (role == Role.Tool && symbol is not INamespaceSymbol && symbol.ContainingAssembly is { } from && Roles.ToolMayCarry(roleOf(from)))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.ToolUses, context.Node.GetLocation(), symbol.Name, from.Name, roleOf(from)));
            return;
        }
        if (Roles.Drives(role))
        {
            // Naming an adapter is how a Host without a Composition project registers it; calling it is what's refused.
            if (symbol is INamedTypeSymbol type && roleOf(type.ContainingAssembly) is Role.Application or Role.Domain)
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.HostReach, context.Node.GetLocation(), type.Name, roleOf(type.ContainingAssembly),
                    Wiring(context.Compilation, roleOf, type.Name)));
            }
            return;
        }
        // A name read for its text (nameof) does nothing.
        if (context.Node.Ancestors().OfType<InvocationExpressionSyntax>().Any(i => i.Expression is IdentifierNameSyntax { Identifier.ValueText: "nameof" }
                && context.SemanticModel.GetSymbolInfo(i, context.CancellationToken).Symbol is null))
        {
            return;
        }
        if (Io(symbol, role) is { } io)
        {
            if (!(role == Role.Web && KeyRing(symbol as INamedTypeSymbol ?? symbol.ContainingType, context.Node, context.SemanticModel, context.CancellationToken)))
            {
                context.ReportDiagnostic(IoIn(role, context.SemanticModel.Compilation, context.Node.GetLocation(), io));
            }
        }
        // A web can't run the dispatcher or the queue: their unit of work is Levee.EntityFrameworkCore's, which it may not reference.
        else if (role is not (Role.Application or Role.Web) && (LeveePort(symbol) ?? LeveePort(Receiver(context))) is { } port)
        {
            context.ReportDiagnostic(port == "ProcessContext"
                ? Diagnostic.Create(Descriptors.CoreIoProcess, context.Node.GetLocation(), role)
                : Diagnostic.Create(Descriptors.CoreIoPort, context.Node.GetLocation(), port, role));
        }
    }

    /// <summary>
    /// The type a member is called on (<c>x.Go()</c>, <c>x?.Go()</c>), as it's bound: an extension of anyone's on a port, or a
    /// method a port's subtype inherits from elsewhere, is called through the port.
    /// </summary>
    private static ITypeSymbol? Receiver(SyntaxNodeAnalysisContext context)
    {
        var receiver = context.Node.Parent switch
        {
            MemberAccessExpressionSyntax access when access.Name == context.Node => access.Expression,
            MemberBindingExpressionSyntax binding when binding.Name == context.Node => binding.FirstAncestorOrSelf<ConditionalAccessExpressionSyntax>()?.Expression,
            _ => null,
        };
        return receiver is null ? null : context.SemanticModel.GetTypeInfo(receiver, context.CancellationToken).Type;
    }

    /// <summary>
    /// The port of Levee's a name reaches: the port itself, a type of anyone's that is one (an interface extending it), or a
    /// member called through one.
    /// </summary>
    private static string? LeveePort(ISymbol? symbol)
    {
        // Levee's own, by its assembly: a type of the app's that happens to share a name is none.
        static bool Is(INamedTypeSymbol type) =>
            type.OriginalDefinition.ContainingAssembly?.Name == "Levee" && LeveeIoPorts.Contains(type.OriginalDefinition.ToDisplayString());
        var type = symbol as INamedTypeSymbol ?? (symbol is IMethodSymbol or IPropertySymbol or IEventSymbol ? symbol.ContainingType : null);
        return type is null ? null
            : Is(type) ? type.Name
            : type.AllInterfaces.FirstOrDefault(Is) is { } inherited ? inherited.Name
            : null;
    }

    private static void OnHostValue(OperationAnalysisContext context, Role role, Func<IAssemblySymbol, Role> roleOf)
    {
        var (type, member) = context.Operation switch
        {
            IInvocationOperation i => (i.Type, (ISymbol)i.TargetMethod),
            IPropertyReferenceOperation p => (p.Type, p.Property),
            IFieldReferenceOperation f => (f.Type, f.Field),
            IMethodReferenceOperation m => (null, m.Method),
            _ => (null, null!),
        };
        // A Projection's or a Client's value a Tool holds without naming it (var, another's result, a Task or a list of one):
        // named, OnName reports it.
        if (role == Role.Tool && !(member?.ContainingAssembly is { } owner && Roles.ToolMayCarry(roleOf(owner)))
            && (type is null ? null : Expand(type).FirstOrDefault(t => t.ContainingAssembly is { } a && Roles.ToolMayCarry(roleOf(a)))) is { } carried)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.ToolUses, context.Operation.Syntax.GetLocation(), carried.Name,
                carried.ContainingAssembly.Name, roleOf(carried.ContainingAssembly)));
            return;
        }
        // A Tool drives adapters (a migrator, the role bootstrap) as the owner; a Host never does.
        Role? Drives(ITypeSymbol t) => Reached(t, roleOf) is { } r && !(role == Role.Tool && r == Role.Adapter) ? r : null;
        var reached = new[] { type, member?.ContainingType }.OfType<ITypeSymbol>().SelectMany(Expand).FirstOrDefault(t => Drives(t) is not null);
        if (reached is not null)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.HostReach, context.Operation.Syntax.GetLocation(), reached.Name, Drives(reached),
                Wiring(context.Compilation, roleOf, reached.Name)));
        }
    }

    /// <summary>
    /// LEVEE013's way out for wiring that needs <paramref name="type"/>: into the Composition project the Host references, or,
    /// for an app made without one, the Composition project to add, which nothing writes after <c>dotnet levee new</c>.
    /// </summary>
    private static string Wiring(Compilation compilation, Func<IAssemblySymbol, Role> roleOf, string type) =>
        compilation.SourceModule.ReferencedAssemblySymbols.FirstOrDefault(a => roleOf(a) == Role.Composition) is { } composition
            ? $"wiring that needs {type} moves into {composition.Name}, beside the app's registration"
            : $"wiring that needs {type} (a connection's source, ConnectFrom) moves into a Composition project, which this app has none of yet: "
              + "a project with <LeveeRole>Composition</LeveeRole> referencing the Adapters project (and a Projection, where the app has one), "
              + "<InternalsVisibleTo Include=\"<YourApp>.Host\" /> and the tests' beside it, holding public static IServiceCollection "
              + "<YourRegistration>(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment) with what the "
              + "Host's Program.cs registers and its access policy; the Host references it in place of Adapters and calls "
              + "builder.Services.<YourRegistration>(builder.Configuration, builder.Environment), as dotnet levee new --composition writes it";

    private static void OnCompositionCall(OperationAnalysisContext context, Func<IAssemblySymbol, Role> roleOf)
    {
        var method = context.Operation switch
        {
            IInvocationOperation i => i.TargetMethod,
            IMethodReferenceOperation m => m.Method,
            _ => null,
        };
        if (method is null)
        {
            return;
        }
        var reached = method.MethodKind == MethodKind.Ordinary ? roleOf(method.ContainingType.ContainingAssembly) : Role.None;
        // An adapter registers what it needs beyond its ports (its options, an HttpClient) in one extension of its own, called to
        // register: as a statement, or chained into the next registration. One called for a value is the adapter's logic.
        if (reached == Role.Adapter && context.Operation is IInvocationOperation invocation && Registers(invocation))
        {
            return;
        }
        if (reached is Role.Application or Role.Domain or Role.Adapter)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.CompositionDrives, context.Operation.Syntax.GetLocation(), $"{method.ContainingType.Name}.{method.Name}"));
        }
    }

    private const string ServiceCollection = "Microsoft.Extensions.DependencyInjection.IServiceCollection";

    /// <summary>
    /// A registration extension called as one: on IServiceCollection, returning it or nothing, its result discarded, chained into
    /// another call on it, or returned from a registration of Composition's own.
    /// </summary>
    private static bool Registers(IInvocationOperation invocation)
    {
        var method = invocation.TargetMethod;
        if (!method.IsExtensionMethod || (method.ReducedFrom ?? method).Parameters.FirstOrDefault()?.Type.ToDisplayString() != ServiceCollection
            || !(method.ReturnsVoid || method.ReturnType.ToDisplayString() == ServiceCollection))
        {
            return false;
        }
        var at = invocation.Parent;
        while (at is IConversionOperation)
        {
            at = at.Parent;
        }
        return at switch
        {
            IExpressionStatementOperation => true,
            IInvocationOperation next => next.Instance is not null,
            IArgumentOperation { Parent: IInvocationOperation next, Parameter: { Ordinal: 0 } } => next.TargetMethod.IsExtensionMethod
                && (next.TargetMethod.ReducedFrom ?? next.TargetMethod).Parameters[0].Type.ToDisplayString() == ServiceCollection,
            IReturnOperation => invocation.SemanticModel?.GetEnclosingSymbol(invocation.Syntax.SpanStart) is IMethodSymbol { ReturnType: var returned }
                && returned.ToDisplayString() == ServiceCollection,
            _ => false,
        };
    }

    private static bool Exposes(INamedTypeSymbol contract, Func<IAssemblySymbol, Role> roleOf)
    {
        var assembly = contract.ContainingAssembly;
        if (assembly is null || Known.IsPort(contract))
        {
            return false;
        }
        var role = roleOf(assembly);
        if (role is Role.Kernel or Role.Contracts)
        {
            return true;
        }
        if (role != Role.None)
        {
            return false;
        }
        var name = assembly.Name;
        var bcl = name is "System" or "mscorlib" or "netstandard" || name.StartsWith("System.", StringComparison.Ordinal);
        return !bcl && name != "Levee" && !name.StartsWith("Levee.", StringComparison.Ordinal);
    }

    // Value semantics: what a value object's base calls back into, not a way into the application.
    private static readonly HashSet<string> ValueMembers =
    [
        "Equals", "GetHashCode", "ToString", "PrintMembers", "EqualityContract", "CompareTo", "GetEqualityComponents", "GetAtomicValues",
        "EqualityComponents",
    ];

    /// <summary>A Kernel or Contracts base with anything to override: whatever holds the base calls into the override.</summary>
    private static INamedTypeSymbol? SharedBase(INamedTypeSymbol type, Func<IAssemblySymbol, Role> roleOf)
    {
        for (var t = type.BaseType; t is not null; t = t.BaseType)
        {
            if (t.ContainingAssembly is { } a && roleOf(a) is Role.Kernel or Role.Contracts
                && t.GetMembers().Any(m => (m.IsAbstract || m.IsVirtual) && !m.IsOverride && !m.IsImplicitlyDeclared && (m.CanBeReferencedByName || m is IPropertySymbol { IsIndexer: true })
                    && !ValueMembers.Contains(m.Name) && m.DeclaredAccessibility != Accessibility.Private))
            {
                return t;
            }
        }
        return null;
    }

    private static Role? Reached(ITypeSymbol type, Func<IAssemblySymbol, Role> roleOf)
    {
        var role = type.ContainingAssembly is { } assembly ? roleOf(assembly) : Role.None;
        return role is Role.Application or Role.Domain or Role.Adapter ? role : null;
    }

    private static bool Inner(ITypeSymbol type, Func<IAssemblySymbol, Role> roleOf) =>
        Expand(type).Any(t => t.ContainingAssembly is { } a && roleOf(a) is Role.Application or Role.Domain or Role.Adapter);

    private static IEnumerable<ITypeSymbol> Signature(IMethodSymbol method) => method.Parameters.Select(p => p.Type).Prepend(method.ReturnType);

    /// <summary>A type and every type it's made of: generic arguments, array elements.</summary>
    private static IEnumerable<ITypeSymbol> Expand(ITypeSymbol type) => type switch
    {
        INamedTypeSymbol named => new[] { type }.Concat(named.TypeArguments.SelectMany(Expand)),
        IArrayTypeSymbol array => new[] { type }.Concat(Expand(array.ElementType)),
        _ => [type],
    };

    private static bool IsPublic(INamedTypeSymbol type)
    {
        for (var t = type; t is not null; t = t.ContainingType)
        {
            if (t.DeclaredAccessibility != Accessibility.Public)
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsException(INamedTypeSymbol type)
    {
        for (var t = type; t is not null; t = t.BaseType)
        {
            if (t.ToDisplayString() == "System.Exception")
            {
                return true;
            }
        }
        return false;
    }

    private static Diagnostic IoIn(Role role, Compilation compilation, Location? location, string io) =>
        role == Role.Web ? Diagnostic.Create(Descriptors.WebIo, location, io, Descriptors.WebClientRegistration(compilation)) : Diagnostic.Create(Descriptors.CoreIo, location, io, role);

    /// <summary>
    /// The I/O a name reaches: a type that does it, or one of Environment's process-level members. A web is a process, so its
    /// console and environment are its own; what sends HTTP is ProviderAnalyzer's, which holds a sender however it's come by and
    /// leaves a web the request a DelegatingHandler is handed.
    /// </summary>
    private static string? Io(ISymbol symbol, Role role)
    {
        var web = role == Role.Web;
        if (symbol is INamedTypeSymbol type)
        {
            // Naming an exception (to classify a port's failure) or an enum (to read a value) does no I/O.
            if (type.TypeKind == TypeKind.Enum || IsException(type))
            {
                return null;
            }
            return IsIoType(type, web) ? type.Name : null;
        }
        if (symbol.ContainingType?.ToDisplayString() == "System.Environment")
        {
            return !web && EnvironmentIo.Contains(symbol.Name) ? $"Environment.{symbol.Name}" : null;
        }
        // A member named without its type (using static System.IO.File; ReadAllText(...)) is its type's I/O.
        return symbol is IMethodSymbol or IPropertySymbol or IFieldSymbol && symbol.ContainingType is { } owner
            && owner.TypeKind != TypeKind.Enum && !IsException(owner) && IsIoType(owner, web)
            ? $"{owner.Name}.{symbol.Name}"
            : null;
    }

    private static bool IsIoType(INamedTypeSymbol type, bool web)
    {
        var definition = type.OriginalDefinition;
        var name = definition.ToDisplayString();
        var ns = definition.ContainingNamespace?.ToDisplayString() ?? "";
        if (web && (WebLeaves.Contains(ns) || WebLeaves.Contains(name)))
        {
            return false;
        }
        return !IoValues.Contains(name) && (IoNamespaces.Contains(ns) || IoTypes.Contains(name));
    }

    /// <summary>A path handed to a reader, writer or document, or a temporary file asked for: the file system, by another door.</summary>
    private static void OnPathIo(OperationAnalysisContext context, Role role)
    {
        var (owner, member, arguments) = context.Operation switch
        {
            IInvocationOperation i => (i.TargetMethod.ContainingType, i.TargetMethod.Name, i.Arguments),
            IObjectCreationOperation o => (o.Type as INamedTypeSymbol, "new", o.Arguments),
            _ => (null, "", ImmutableArray<IArgumentOperation>.Empty),
        };
        var name = owner?.OriginalDefinition.ToDisplayString();
        var io = name == "System.IO.Path" && member is "GetTempFileName" or "GetTempPath"
            || (name == "System.Security.Cryptography.X509Certificates.X509CertificateLoader" && member.EndsWith("FromFile", StringComparison.Ordinal))
            || (name == "System.Reflection.Assembly" && member is "LoadFrom" or "LoadFile" or "UnsafeLoadFrom")
            || (name is not null && PathIo.Contains(name) && member is "new" or "Load" or "Save" or "Create"
                && arguments.FirstOrDefault()?.Parameter?.Type.SpecialType == SpecialType.System_String);
        if (io && !(role == Role.Web && KeyRing(owner, context.Operation.Syntax, context.Operation.SemanticModel!, context.CancellationToken)))
        {
            context.ReportDiagnostic(IoIn(role, context.Compilation, context.Operation.Syntax.GetLocation(), $"{owner!.Name}.{member}"));
        }
    }

    /// <summary>
    /// A directory or a certificate made in an argument to data protection's key ring (<c>PersistKeysTo*</c>,
    /// <c>ProtectKeysWith*</c>, <c>UnprotectKeysWithAnyCertificate</c> on <c>IDataProtectionBuilder</c>): anything else read
    /// there, or beside it, is still held.
    /// </summary>
    private static bool KeyRing(INamedTypeSymbol? type, SyntaxNode node, SemanticModel model, CancellationToken ct) =>
        type is not null && KeyRingArguments.Contains(type.OriginalDefinition.ToDisplayString())
        && node.Ancestors().OfType<ArgumentSyntax>().Any(a => a.Parent?.Parent is InvocationExpressionSyntax call
            && model.GetSymbolInfo(call, ct).Symbol is IMethodSymbol method
            && (method.ReducedFrom ?? method) is { IsExtensionMethod: true } extension
            && extension.Parameters.FirstOrDefault()?.Type.ToDisplayString() == "Microsoft.AspNetCore.DataProtection.IDataProtectionBuilder"
            && (extension.Name.StartsWith("PersistKeysTo", StringComparison.Ordinal) || extension.Name.StartsWith("ProtectKeysWith", StringComparison.Ordinal)
                // A certificate rotated out still reads the keys it protected.
                || extension.Name == "UnprotectKeysWithAnyCertificate"));
}
