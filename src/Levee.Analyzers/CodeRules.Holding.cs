using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

public sealed partial class CodeRules
{
    /// <summary>What's wrong with a type a job keeps, as LEVEE104 judges an operation's: outside the contract language, it's read back as something else.</summary>
    private static string? Stored(ITypeSymbol type, Compilation compilation) =>
        OperationGenerator.Shapeless(type, new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default), "", input: true, compilation, stored: true) is { } shapeless
            ? $"its {shapeless.Path} {shapeless.Problem}"
            : null;

    /// <summary>
    /// A process holding the Dispatcher: whatever it sends steps out of its starter's identity and scope. And its input, which
    /// its job keeps and reads back on every run, in the contract language.
    /// </summary>
    private static void OnProcess(SymbolAnalysisContext context)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        var processes = type.AllInterfaces.Where(i => Known.Is(i, "IProcess", 1)).ToList();
        if (processes.Count == 0)
        {
            return;
        }
        // Every input it's registered for. A generic base's input is judged where it's closed, by each process that names it.
        if (type.Locations.FirstOrDefault() is { IsInSource: true } at)
        {
            foreach (var input in processes.Select(p => p.TypeArguments[0]).Where(i => i is not ITypeParameterSymbol))
            {
                if (Stored(input, context.Compilation) is { } problem)
                {
                    context.ReportDiagnostic(Diagnostic.Create(Descriptors.StoredShape, at, $"{type.Name}'s input {input.Name}", problem));
                }
            }
        }
        var held = type.InstanceConstructors.SelectMany(c => c.Parameters).Select(p => ((ISymbol)p, p.Type))
            .Concat(type.GetMembers().OfType<IFieldSymbol>().Where(f => !f.IsImplicitlyDeclared).Select(f => ((ISymbol)f, f.Type)))
            .Concat(type.GetMembers().OfType<IPropertySymbol>().Select(p => ((ISymbol)p, p.Type)));
        foreach (var (symbol, heldType) in held)
        {
            if (Holds(heldType, "Dispatcher") && symbol.Locations.FirstOrDefault() is { IsInSource: true } location && !Known.IsLeveeGenerated(location.SourceTree))
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.ProcessSends, location, type.Name));
                return;
            }
        }
    }

    /// <summary>
    /// A handler holding a clock reads a time that isn't its operation's: injected, it's TimeProvider.System in production,
    /// the wall clock by another name. An adapter's or a process's clock, taken the same way, is theirs to hold.
    /// </summary>
    private static void OnHandlerClock(SymbolAnalysisContext context, Role role)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        var handler = type.AllInterfaces.Any(i => Known.Is(i, "IOperationHandler", 2) || Known.Is(i, "ISubscriptionHandler", 2)
            || Known.Is(i, "IResumableSubscriptionHandler", 2));
        // In Application a clock is a process's alone: a helper holding one hands the wall clock to whatever handler takes it.
        var helper = !handler && role == Role.Application && type.TypeKind is TypeKind.Class or TypeKind.Struct && !type.AllInterfaces.Any(i => Known.Is(i, "IProcess", 1))
            && Clock(type) is null;
        if (!handler && !helper)
        {
            return;
        }
        var held = type.InstanceConstructors.Where(c => !c.IsImplicitlyDeclared).SelectMany(c => c.Parameters).Select(p => ((ISymbol)p, p.Type))
            .Concat(type.GetMembers().OfType<IFieldSymbol>().Where(f => !f.IsImplicitlyDeclared && !f.IsStatic).Select(f => ((ISymbol)f, f.Type)))
            .Concat(type.GetMembers().OfType<IPropertySymbol>().Where(p => !p.IsStatic).Select(p => ((ISymbol)p, p.Type)));
        foreach (var (symbol, heldType) in held)
        {
            if (Clock(heldType) is { } clock && symbol.Locations.FirstOrDefault() is { IsInSource: true } location && !Known.IsLeveeGenerated(location.SourceTree))
            {
                context.ReportDiagnostic(Diagnostic.Create(handler ? Descriptors.HandlerClock : Descriptors.HelperClock, location, type.Name, clock.Name));
                return;
            }
        }
    }

    /// <summary>
    /// TimeProvider or NodaTime's IClock (or what implements it), a port or delegate that answers a time at once without
    /// being handed one (a port wrapping TimeProvider is the wall clock by another name, whatever else it's asked: a time
    /// zone, a calendar), or one wrapped (Lazy&lt;T&gt;, an array). A vendor's time is awaited; a time worked out from another
    /// is handed that one.
    /// </summary>
    private static INamedTypeSymbol? Clock(ITypeSymbol type) => type switch
    {
        INamedTypeSymbol named when Derives(named.OriginalDefinition, "System.TimeProvider")
            || named.OriginalDefinition.AllInterfaces.Prepend(named.OriginalDefinition).Any(i => i.ToDisplayString() == "NodaTime.IClock") => named,
        INamedTypeSymbol { TypeKind: TypeKind.Delegate, DelegateInvokeMethod: { } invoke } named when TellsTime(invoke) => named,
        INamedTypeSymbol { TypeKind: TypeKind.Interface } named when Known.IsPort(named) && named.AllInterfaces.Prepend(named).SelectMany(i => i.GetMembers()).Any(m => m switch
        {
            IMethodSymbol { MethodKind: MethodKind.Ordinary } method => TellsTime(method),
            IPropertySymbol property => IsTime(property.Type) && !property.Parameters.Any(p => IsTime(p.Type)),
            _ => false,
        }) => named,
        INamedTypeSymbol { IsGenericType: true } generic => generic.TypeArguments.Select(Clock).FirstOrDefault(c => c is not null),
        IArrayTypeSymbol array => Clock(array.ElementType),
        _ => null,
    };

    private static bool TellsTime(IMethodSymbol method) => IsTime(method.ReturnType) && !method.Parameters.Any(p => IsTime(p.Type));

    private static bool IsTime(ITypeSymbol type) =>
        (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } n ? n.TypeArguments[0] : type).ToDisplayString() is
            "System.DateTime" or "System.DateTimeOffset" or "System.DateOnly" or "System.TimeOnly" or "NodaTime.Instant" or "NodaTime.ZonedDateTime"
            or "NodaTime.OffsetDateTime" or "NodaTime.LocalDateTime" or "NodaTime.LocalDate" or "NodaTime.LocalTime";

    /// <summary>Levee's <paramref name="name"/>, or one wrapped (Lazy&lt;T&gt;, Func&lt;T&gt;, an array).</summary>
    private static bool Holds(ITypeSymbol type, string name) => type switch
    {
        INamedTypeSymbol named when IsLevee(named, name) => true,
        INamedTypeSymbol { IsGenericType: true } generic => generic.TypeArguments.Any(t => Holds(t, name)),
        IArrayTypeSymbol array => Holds(array.ElementType, name),
        _ => false,
    };

    /// <summary>A principal made in the app's core or an adapter: who an operation runs as is decided where the app composes.</summary>
    private static void OnPrincipalMade(OperationAnalysisContext context, Role role)
    {
        if (context.Operation.Type is INamedTypeSymbol type && Derives(type, "Levee.Principal"))
        {
            context.ReportDiagnostic(role switch
            {
                Role.Projection => Diagnostic.Create(Descriptors.ProjectionCaller, context.Operation.Syntax.GetLocation(), $"{type.Name} is made"),
                Role.HostPart => Diagnostic.Create(Descriptors.HostPartCaller, context.Operation.Syntax.GetLocation(), $"{type.Name} is made"),
                _ => Diagnostic.Create(Descriptors.PrincipalMade, context.Operation.Syntax.GetLocation(), type.Name, role),
            });
        }
    }

    /// <summary>A Host part's endpoint taking a principal as a parameter: ASP.NET binds it from the request, which so names its own caller.</summary>
    private static void OnEndpointCaller(OperationAnalysisContext context)
    {
        var parameters = context.Operation switch
        {
            IAnonymousFunctionOperation lambda => lambda.Symbol.Parameters,
            IMethodReferenceOperation group => group.Method.Parameters,
            _ => [],
        };
        if (parameters.IsEmpty || !IsEndpointHandler(context.Operation))
        {
            return;
        }
        foreach (var parameter in parameters)
        {
            if (BoundPrincipal(parameter, parameter.Type) is { } principal)
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.HostPartCaller, context.Operation.Syntax.GetLocation(),
                    $"An endpoint's {parameter.Name}, a {principal.Name} ASP.NET binds from the request,"));
            }
        }
    }

    /// <summary>
    /// A Host part's controller action or Razor Page handler taking a principal as a parameter, or its type a property of one:
    /// MVC finds both by convention, never through a Map* call, and binds them from the request as an endpoint's parameter.
    /// Judged on each type MVC routes to, over every method and property it exposes there, an inherited one too.
    /// </summary>
    private static void OnHandlerCaller(SymbolAnalysisContext context)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (Known.IsLeveeGenerated(type.Locations.FirstOrDefault()?.SourceTree))
        {
            return;
        }
        // A type both conventions route to is judged by each, and each member told once.
        var told = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        if (Controller(type))
        {
            JudgeRouted(context, told, type, type, "action", Action);
        }
        if (PageHandlers(type))
        {
            JudgeRouted(context, told, type, type, "handler", Handler);
        }
        // A page whose model (@model) is another assembly's: Razor routes to that model's handlers, which no type here declares.
        if (Derives(type, "Microsoft.AspNetCore.Mvc.RazorPages.Page")
            && type.GetMembers("Model").OfType<IPropertySymbol>().FirstOrDefault()?.Type is INamedTypeSymbol model
            && !model.Locations.Any(l => l.IsInSource) && PageHandlers(model))
        {
            JudgeRouted(context, told, type, model, "handler", Handler);
        }
    }

    private static void JudgeRouted(SymbolAnalysisContext context, HashSet<ISymbol> told, INamedTypeSymbol at, INamedTypeSymbol routed, string kind,
        Func<IMethodSymbol, bool> routes)
    {
        // Where its own source can't be pointed at (another assembly's member), the type that exposes it.
        void Report(ISymbol member, string what, INamedTypeSymbol principal)
        {
            if (told.Add(member) && (member.Locations.FirstOrDefault(l => l.IsInSource) ?? at.Locations.FirstOrDefault(l => l.IsInSource)) is { } location)
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.HostPartCaller, location, $"{what}, a {principal.Name} ASP.NET binds from the request,"));
            }
        }
        var overridden = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        // A base of another assembly's included, as MVC lists its members; what ASP.NET's own bases declare is no action or handler.
        for (var type = routed; type is not null && type.SpecialType != SpecialType.System_Object && !FrameworkBases.Contains(type.ToDisplayString()); type = type.BaseType)
        {
            foreach (var member in type.GetMembers().Where(m => !m.IsStatic))
            {
                for (var over = member switch { IMethodSymbol m => m.OverriddenMethod, IPropertySymbol p => p.OverriddenProperty, _ => (ISymbol?)null };
                     over is not null; over = over switch { IMethodSymbol m => m.OverriddenMethod, IPropertySymbol p => p.OverriddenProperty, _ => null })
                {
                    overridden.Add(over.OriginalDefinition);
                }
                if (overridden.Contains(member.OriginalDefinition))
                {
                    continue;
                }
                if (member is IMethodSymbol method && routes(method))
                {
                    foreach (var parameter in method.Parameters)
                    {
                        if (BoundPrincipal(parameter, parameter.Type) is { } principal)
                        {
                            Report(parameter, $"The {kind} {routed.Name}.{method.Name}'s {parameter.Name}", principal);
                        }
                    }
                }
                // OnPrincipalHeld refuses a principal property the app declares; this, one it inherits closed over one, of another
                // assembly's, or a delegate a binder of its own makes from the request.
                else if (member is IPropertySymbol property && BoundPrincipal(property, property.Type) is { } principal
                    && (property.Type.TypeKind == TypeKind.Delegate || HeldPrincipal(property.OriginalDefinition.Type) is null || !property.Locations.Any(l => l.IsInSource)))
                {
                    Report(property, $"{routed.Name}.{property.Name}", principal);
                }
            }
        }
    }

    /// <summary>
    /// A principal a request can name. A delegate isn't bound from one, but by a binder of its own: otherwise it's the caller
    /// hook the Host supplies.
    /// </summary>
    private static INamedTypeSymbol? BoundPrincipal(ISymbol symbol, ITypeSymbol type) =>
        type.TypeKind == TypeKind.Delegate && !symbol.GetAttributes().Any(a => a.AttributeClass?.AllInterfaces.Any(i =>
            i.ToDisplayString() == "Microsoft.AspNetCore.Mvc.ModelBinding.IBinderTypeProviderMetadata") == true)
            ? null
            : HeldPrincipal(type);

    private static readonly HashSet<string> FrameworkBases =
    [
        "Microsoft.AspNetCore.Mvc.ControllerBase", "Microsoft.AspNetCore.Mvc.Controller", "Microsoft.AspNetCore.Mvc.RazorPages.PageModel",
        "Microsoft.AspNetCore.Mvc.RazorPages.Page", "Microsoft.AspNetCore.Mvc.RazorPages.PageBase", "Microsoft.AspNetCore.Mvc.Razor.RazorPageBase",
    ];

    /// <summary>A type MVC routes to as a controller: public, top-level, concrete, and named or marked one.</summary>
    private static bool Controller(INamedTypeSymbol type) =>
        type is { TypeKind: TypeKind.Class, ContainingType: null, DeclaredAccessibility: Accessibility.Public, IsAbstract: false, IsGenericType: false }
        && !Marked(type, "Microsoft.AspNetCore.Mvc.NonControllerAttribute")
        && (type.Name.EndsWith("Controller", StringComparison.OrdinalIgnoreCase) || Marked(type, "Microsoft.AspNetCore.Mvc.ControllerAttribute"));

    /// <summary>A type Razor Pages takes a page's handlers from: its model, or the page itself.</summary>
    private static bool PageHandlers(INamedTypeSymbol type) =>
        type is { TypeKind: TypeKind.Class, IsAbstract: false }
        && (Derives(type, "Microsoft.AspNetCore.Mvc.RazorPages.PageModel") || Derives(type, "Microsoft.AspNetCore.Mvc.RazorPages.Page")
            || Marked(type, "Microsoft.AspNetCore.Mvc.RazorPages.Infrastructure.PageModelAttribute"));

    private static bool Action(IMethodSymbol method) => Routed(method) && !Marked(method, "Microsoft.AspNetCore.Mvc.NonActionAttribute");

    /// <summary>On, then the verb it answers (OnPost, OnGetAsync, OnPostSweep): On or OnAsync alone names none.</summary>
    private static bool Handler(IMethodSymbol method) =>
        Routed(method) && !Marked(method, "Microsoft.AspNetCore.Mvc.RazorPages.NonHandlerAttribute")
        && method.Name.StartsWith("On", StringComparison.Ordinal)
        && method.Name.Length - (method.Name.EndsWith("Async", StringComparison.Ordinal) ? "Async".Length : 0) > "On".Length;

    private static bool Routed(IMethodSymbol method) =>
        method is { MethodKind: MethodKind.Ordinary, DeclaredAccessibility: Accessibility.Public, IsStatic: false, IsAbstract: false, IsGenericMethod: false };

    /// <summary>Carries <paramref name="attribute"/>, its own or, as MVC reads one, inherited from a base.</summary>
    private static bool Marked(ISymbol symbol, string attribute)
    {
        for (ISymbol? at = symbol; at is not null; at = at is INamedTypeSymbol type ? type.BaseType : (at as IMethodSymbol)?.OverriddenMethod)
        {
            if (at.GetAttributes().Any(a => Derives(a.AttributeClass, attribute)))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// A principal held in the core or an adapter, handed over by the container or whoever made it: what holds one sends as
    /// it, not as the caller its context names, and the process or handler that holds the holder escapes its starter's scope.
    /// </summary>
    private static void OnPrincipalHeld(SymbolAnalysisContext context, Role role)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        var held = type.InstanceConstructors.Where(c => !c.IsImplicitlyDeclared).SelectMany(c => c.Parameters).Select(p => ((ISymbol)p, p.Type))
            .Concat(type.GetMembers().OfType<IFieldSymbol>().Where(f => !f.IsImplicitlyDeclared).Select(f => ((ISymbol)f, f.Type)))
            .Concat(type.GetMembers().OfType<IPropertySymbol>().Select(p => ((ISymbol)p, p.Type)));
        foreach (var (symbol, heldType) in held)
        {
            // A Projection or a Host part keeps the caller hook its Host supplies: a delegate asked per request, never a principal.
            if (role is Role.Projection or Role.HostPart && heldType.TypeKind == TypeKind.Delegate)
            {
                continue;
            }
            if (HeldPrincipal(heldType) is { } principal && symbol.Locations.FirstOrDefault() is { IsInSource: true } location && !Known.IsLeveeGenerated(location.SourceTree))
            {
                context.ReportDiagnostic(role switch
                {
                    Role.Projection => Diagnostic.Create(Descriptors.ProjectionCaller, location, $"{type.Name}.{symbol.Name} holds a {principal.Name}"),
                    Role.HostPart => Diagnostic.Create(Descriptors.HostPartCaller, location, $"{type.Name}.{symbol.Name} holds a {principal.Name}"),
                    _ => Diagnostic.Create(Descriptors.PrincipalHeld, location, $"{type.Name}.{symbol.Name}", principal.Name, role),
                });
                return;
            }
        }
    }

    /// <summary>
    /// A principal type, or one wrapped (Lazy&lt;T&gt;, Func&lt;T&gt;, an array, a collection: List&lt;T&gt; or a class deriving
    /// from one, which MVC binds element by element). A delegate holds only what it hands back: one that takes a principal
    /// (Action&lt;Principal&gt;) is given the caller's, and gives none.
    /// </summary>
    private static INamedTypeSymbol? HeldPrincipal(ITypeSymbol type)
    {
        var held = new Held();
        List<ISymbol> reached;
        do
        {
            held.Pass();
            reached = held.Reach(type);
        }
        while (held.Grew);
        return reached.OfType<INamedTypeSymbol>().FirstOrDefault();
    }

    /// <summary>
    /// What a type hands back: the principal types, and the type parameters whose arguments it hands back. Each definition's is
    /// read once, as its own type parameters (or a containing type's: <c>Box&lt;T&gt;.Next</c> returns T), and grown pass by pass
    /// to the least that holds: a signature that hands back itself (delegate Next Next()) or a larger instance of itself
    /// (delegate Grows&lt;T[]&gt; Grows&lt;T&gt;()) is read as a finite definition, never by building the types it reaches.
    /// </summary>
    private sealed class Held
    {
        private readonly Dictionary<INamedTypeSymbol, List<ISymbol>> _definitions = new(SymbolEqualityComparer.Default);

        private readonly HashSet<INamedTypeSymbol> _read = new(SymbolEqualityComparer.Default);

        /// <summary>Whether a definition's estimate grew this pass, so what read it earlier may have missed some.</summary>
        public bool Grew { get; private set; }

        public void Pass()
        {
            _read.Clear();
            Grew = false;
        }

        public List<ISymbol> Reach(ITypeSymbol type)
        {
            switch (type)
            {
                case INamedTypeSymbol named when Derives(named.OriginalDefinition, "Levee.Principal"):
                    return [named];
                case ITypeParameterSymbol parameter:
                    return [parameter];
                case IArrayTypeSymbol array:
                    return Reach(array.ElementType);
                case INamedTypeSymbol named:
                    var reached = new List<ISymbol>();
                    var direct = named.TypeKind != TypeKind.Delegate;
                    if (direct)
                    {
                        foreach (var argument in named.TypeArguments)
                        {
                            Add(reached, Reach(argument));
                        }
                    }
                    foreach (var symbol in Definition(named.OriginalDefinition).ToList())
                    {
                        // Its own type arguments, reached above already: read again, a nest of lists doubles at each level.
                        if (symbol is not ITypeParameterSymbol parameter)
                        {
                            Add(reached, [symbol]);
                        }
                        else if (!(direct && SymbolEqualityComparer.Default.Equals(parameter.ContainingSymbol, named.OriginalDefinition))
                            && Argument(named, parameter) is { } argument)
                        {
                            Add(reached, Reach(argument));
                        }
                    }
                    return reached;
                default:
                    return [];
            }
        }

        private List<ISymbol> Definition(INamedTypeSymbol definition)
        {
            if (!_definitions.TryGetValue(definition, out var held))
            {
                _definitions[definition] = held = [];
            }
            if (!_read.Add(definition))
            {
                return held;
            }
            var outputs = definition is { TypeKind: TypeKind.Delegate, DelegateInvokeMethod: { } invoke }
                ? invoke.Parameters.Where(p => p.RefKind is RefKind.Out or RefKind.Ref).Select(p => p.Type).Prepend(invoke.ReturnType)
                : definition.AllInterfaces.Where(i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T).Select(i => i.TypeArguments[0]);
            foreach (var output in outputs.ToList())
            {
                // Set apart from the read, which may set it for a definition it reaches.
                if (Add(held, Reach(output)))
                {
                    Grew = true;
                }
            }
            return held;
        }

        private static ITypeSymbol? Argument(INamedTypeSymbol named, ITypeParameterSymbol parameter)
        {
            for (var at = named; at is not null; at = at.ContainingType)
            {
                if (SymbolEqualityComparer.Default.Equals(at.OriginalDefinition, parameter.ContainingSymbol))
                {
                    return at.TypeArguments[parameter.Ordinal];
                }
            }
            return null;
        }

        private static bool Add(List<ISymbol> to, List<ISymbol> more)
        {
            var added = false;
            foreach (var symbol in more)
            {
                if (!to.Contains(symbol, SymbolEqualityComparer.Default))
                {
                    to.Add(symbol);
                    added = true;
                }
            }
            return added;
        }
    }
}
