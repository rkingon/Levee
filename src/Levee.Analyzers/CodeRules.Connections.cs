using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

public sealed partial class CodeRules
{
    /// <summary>A connection of its own (outside the operation's transaction), or an ambient one (<c>TransactionScope</c>).</summary>
    private static void OnCreation(OperationAnalysisContext context, Role role)
    {
        var type = ((IObjectCreationOperation)context.Operation).Type as INamedTypeSymbol;
        if (role != Role.Tool && Derives(type, "System.Transactions.TransactionScope"))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.Transaction, context.Operation.Syntax.GetLocation(), "TransactionScope"));
        }
        else if (role != Role.Tool && Derives(type, "System.Data.Common.DbConnection"))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.SideConnection, context.Operation.Syntax.GetLocation(), $"new {type!.Name}"));
        }
        // A context of its own is a connection of its own; EF's design-time factory (dotnet ef) is the one exception.
        else if (role != Role.Tool && Derives(type, "Microsoft.EntityFrameworkCore.DbContext") && !DesignTime(context.ContainingSymbol.ContainingType))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.SideConnection, context.Operation.Syntax.GetLocation(), $"new {type!.Name}"));
        }
        else if (type is not null && type.ContainingNamespace?.ToDisplayString() == "Levee" && type.Name is "OperationCatalog" or "OperationCatalogPart")
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.CatalogByHand, context.Operation.Syntax.GetLocation(), $"new {type.Name}"));
        }
        // A module of Levee's own made by hand is one the composition didn't compose: registered twice, or installed where no Host runs it.
        else if (Derives(type, "Levee.LeveeModule"))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.CatalogByHand, context.Operation.Syntax.GetLocation(), $"new {type!.Name}"));
        }
        else if (type is not null && type.ContainingNamespace?.ToDisplayString() == "Levee" && type.Name is "SettingsRecord" or "Setting")
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.SettingsByHand, context.Operation.Syntax.GetLocation(), $"new {type.Name}"));
        }
    }

    /// <summary>
    /// A connection or data source taken from the container (Npgsql's AddNpgsqlDataSource registers both) is a connection of
    /// its own just the same: its commands run outside the operation's transaction. Judged where the container hands it over
    /// (a constructor, an endpoint's or action's parameter, an injected property).
    /// </summary>
    private static void OnHeld(SymbolAnalysisContext context)
    {
        var held = context.Symbol switch
        {
            // Only a public constructor is the container's to call; any other is the type's own factory's.
            IMethodSymbol { MethodKind: MethodKind.Constructor } constructor
                when constructor.DeclaredAccessibility == Accessibility.Public => constructor.Parameters.Cast<ISymbol>(),
            IMethodSymbol { DeclaredAccessibility: Accessibility.Public, MethodKind: MethodKind.Ordinary } action
                when Derives(action.ContainingType, "Microsoft.AspNetCore.Mvc.ControllerBase") => action.Parameters.Cast<ISymbol>(),
            IMethodSymbol method => method.Parameters.Where(Injected).Cast<ISymbol>(),
            IPropertySymbol property when Injected(property) => [property],
            _ => [],
        };
        foreach (var symbol in held)
        {
            Report(context.ReportDiagnostic, symbol, symbol is IParameterSymbol p ? p.Type : ((IPropertySymbol)symbol).Type);
        }
    }

    /// <summary>
    /// A minimal API's handler (a lambda or a method group passed to a Map* call) takes its services as parameters, handed
    /// over by the container. Other delegates (a helper's callback, a data source's configuration) are the app's to call.
    /// </summary>
    private static void OnLambda(OperationAnalysisContext context)
    {
        if (IsEndpointHandler(context.Operation))
        {
            foreach (var parameter in ((IAnonymousFunctionOperation)context.Operation).Symbol.Parameters)
            {
                Report(context.ReportDiagnostic, parameter, parameter.Type);
            }
        }
    }

    private static bool IsEndpointHandler(IOperation handler)
    {
        // Through the delegate it becomes, and the conversion to Delegate a Map* overload takes it as.
        var at = handler.Parent;
        while (at is IDelegateCreationOperation or IConversionOperation)
        {
            at = at.Parent;
        }
        return at is IArgumentOperation { Parent: IInvocationOperation map } && map.TargetMethod.Name.StartsWith("Map", StringComparison.Ordinal)
            && (map.TargetMethod.ReducedFrom ?? map.TargetMethod) is { IsExtensionMethod: true } extension && extension.Parameters.Length > 0
            && extension.Parameters[0].Type is var receiver
            && (receiver.ToDisplayString() == "Microsoft.AspNetCore.Routing.IEndpointRouteBuilder"
                || receiver.AllInterfaces.Any(i => i.ToDisplayString() == "Microsoft.AspNetCore.Routing.IEndpointRouteBuilder"));
    }

    /// <summary>
    /// A separate bounded context's DbContext held by the app's own code, in any role: only the library it serves uses it. Where
    /// the app composes, it's named as a registration's type argument (<c>AddDbContext&lt;T&gt;</c>, <c>UseDbContext&lt;T&gt;</c>,
    /// <c>typeof(T)</c>), never held.
    /// </summary>
    private static void OnSeparateContext(SymbolAnalysisContext context)
    {
        var symbol = context.Symbol;
        if (symbol.IsImplicitlyDeclared || symbol.ContainingType is not { } owner || Separate(owner) is not null || DesignTime(owner)
            || symbol.Locations.FirstOrDefault() is not { IsInSource: true } location || Known.IsLeveeGenerated(location.SourceTree))
        {
            return;
        }
        var types = symbol switch
        {
            IMethodSymbol m => m.Parameters.Select(p => p.Type).Append(m.ReturnType),
            IPropertySymbol p => [p.Type],
            IFieldSymbol f => [f.Type],
            _ => [],
        };
        if (types.Select(Separate).FirstOrDefault(t => t is not null) is { } separate)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.SeparateContextReach, location, $"{owner.Name}.{symbol.Name}", separate.Name));
        }
    }

    /// <summary>A local, or a lambda's or local function's parameter or return, holding a separate bounded context's DbContext.</summary>
    private static void OnSeparateContextHeld(OperationAnalysisContext context)
    {
        var (name, types) = context.Operation switch
        {
            IVariableDeclaratorOperation local => (local.Symbol.Name, new[] { local.Symbol.Type }),
            IAnonymousFunctionOperation lambda => ("a lambda", lambda.Symbol.Parameters.Select(p => p.Type).Append(lambda.Symbol.ReturnType).ToArray()),
            ILocalFunctionOperation function => (function.Symbol.Name, function.Symbol.Parameters.Select(p => p.Type).Append(function.Symbol.ReturnType).ToArray()),
            _ => ("", []),
        };
        if (context.ContainingSymbol.ContainingType is { } owner && Separate(owner) is null && !DesignTime(owner) && types.Select(Separate).FirstOrDefault(t => t is not null) is { } separate)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.SeparateContextReach, context.Operation.Syntax.GetLocation(), $"{owner.Name}: {name}", separate.Name));
        }
    }

    private static void OnQueueHeld(SymbolAnalysisContext context)
    {
        var symbol = context.Symbol;
        if (symbol.IsImplicitlyDeclared || symbol.ContainingType is not { } owner
            || symbol.Locations.FirstOrDefault() is not { IsInSource: true } location || Known.IsLeveeGenerated(location.SourceTree))
        {
            return;
        }
        var types = symbol switch
        {
            IMethodSymbol m => m.Parameters.Select(p => p.Type).Append(m.ReturnType),
            IPropertySymbol p => [p.Type],
            IFieldSymbol f => [f.Type],
            _ => [],
        };
        if (types.Select(Queue).FirstOrDefault(t => t is not null) is { } queue)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.JobQueueReach, location, $"{owner.Name}.{symbol.Name}", queue.Name));
        }
    }

    private static void OnQueueHeldLocally(OperationAnalysisContext context)
    {
        var (name, types) = context.Operation switch
        {
            IVariableDeclaratorOperation local => (local.Symbol.Name, new[] { local.Symbol.Type }),
            IAnonymousFunctionOperation lambda => ("a lambda", lambda.Symbol.Parameters.Select(p => p.Type).Append(lambda.Symbol.ReturnType).ToArray()),
            ILocalFunctionOperation function => (function.Symbol.Name, function.Symbol.Parameters.Select(p => p.Type).Append(function.Symbol.ReturnType).ToArray()),
            _ => ("", []),
        };
        if (context.ContainingSymbol.ContainingType is { } owner && types.Select(Queue).FirstOrDefault(t => t is not null) is { } queue)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.JobQueueReach, context.Operation.Syntax.GetLocation(), $"{owner.Name}: {name}", queue.Name));
        }
    }

    private static bool OxbowClient(INamedTypeSymbol type) =>
        type.Name is "IOxbowClient" or "IOxbowNpgsqlClient" && type.ContainingNamespace?.ToDisplayString() == "Oxbow";

    /// <summary>Oxbow's client, which queries and changes jobs on its own data source, or one wrapped (Lazy&lt;T&gt;, Func&lt;T&gt;).</summary>
    private static INamedTypeSymbol? Queue(ITypeSymbol? type) => type switch
    {
        INamedTypeSymbol named when OxbowClient(named) || named.AllInterfaces.Any(OxbowClient) => named,
        INamedTypeSymbol { IsGenericType: true } generic => generic.TypeArguments.Select(Queue).FirstOrDefault(c => c is not null),
        IArrayTypeSymbol array => Queue(array.ElementType),
        _ => null,
    };

    /// <summary>A DbContext marked as a separate bounded context's, or one wrapped (Task&lt;T&gt;, Lazy&lt;T&gt;, IDbContextFactory&lt;T&gt;).</summary>
    private static INamedTypeSymbol? Separate(ITypeSymbol? type) => type switch
    {
        INamedTypeSymbol named when Derives(named, "Microsoft.EntityFrameworkCore.DbContext")
            && named.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "Levee.EntityFrameworkCore.SeparateContextAttribute") => named,
        INamedTypeSymbol { IsGenericType: true } generic => generic.TypeArguments.Select(Separate).FirstOrDefault(c => c is not null),
        IArrayTypeSymbol array => Separate(array.ElementType),
        _ => null,
    };

    /// <summary>EF's design-time factory: dotnet ef's to call, by reflection, to make a context for its tooling.</summary>
    private static bool DesignTime(INamedTypeSymbol? type) => type?.AllInterfaces.Any(i => i.Name == "IDesignTimeDbContextFactory") == true;

    private static bool Injected(ISymbol symbol) => symbol.GetAttributes().Any(a => a.AttributeClass?.Name is
        "FromServicesAttribute" or "FromKeyedServicesAttribute" or "InjectAttribute");

    private static void Report(Action<Diagnostic> report, ISymbol symbol, ITypeSymbol type)
    {
        if (Connection(type) is { } connection && symbol.Locations.FirstOrDefault() is { IsInSource: true } location
            && !Known.IsLeveeGenerated(location.SourceTree))
        {
            report(Diagnostic.Create(Descriptors.SideConnection, location, $"{symbol.Name}, a {connection.Name} the container hands it,"));
        }
    }

    /// <summary>A connection or data source type, or one wrapped (Lazy&lt;T&gt;, IEnumerable&lt;T&gt;, Func&lt;T&gt;).</summary>
    private static INamedTypeSymbol? Connection(ITypeSymbol? type) => type switch
    {
        INamedTypeSymbol named when Derives(named, "System.Data.Common.DbConnection") || Derives(named, "System.Data.Common.DbDataSource") => named,
        INamedTypeSymbol { IsGenericType: true } generic => generic.TypeArguments.Select(Connection).FirstOrDefault(c => c is not null),
        IArrayTypeSymbol array => Connection(array.ElementType),
        _ => null,
    };
}
