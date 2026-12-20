using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE240: a plan, a flag and a tenant's settings are records the app declares, never names it improvises. What names one
/// (a gate, a plan's flags, <c>IPlans</c>' reads and writes, <c>IFlags</c>' read) names a type that's declared as one; and each is a public sealed
/// record in a project that declares an operation, so the Host finds it where it finds the operations, and nowhere else.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class PlanAnalyzer : DiagnosticAnalyzer
{
    private const string Plan = "Levee.PlanAttribute";
    private const string Flag = "Levee.FlagAttribute";
    private const string Settings = "Levee.TenantSettingsAttribute";
    private const string Gated = "Levee.GatedAttribute";

    // Each read or write of IPlans or IFlags by type, and the kind of record its type argument is.
    private static readonly ImmutableDictionary<string, string> ByType = ImmutableDictionary.CreateRange(new Dictionary<string, string>
    {
        ["IsOnAsync"] = Flag,
        ["SettingsAsync"] = Settings,
        ["SetSettingsAsync"] = Settings,
    });

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(Descriptors.PlanUndeclared, Descriptors.PlanMisdeclared, Descriptors.PlanBesideNoOperation);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var role = Roles.Of(start.Options);
            if (role == Role.None || start.Compilation.GetTypeByMetadataName("Levee.IPlans") is not { } plans)
            {
                return;
            }
            var flags = start.Compilation.GetTypeByMetadataName("Levee.IFlags");
            var declared = new ConcurrentQueue<(INamedTypeSymbol Type, string Kind)>();
            var operations = 0;
            start.RegisterSymbolAction(c =>
            {
                var type = (INamedTypeSymbol)c.Symbol;
                // One the catalog lists: an abstract base implementing IOperation puts no assembly among the catalog's.
                if (!type.IsAbstract && type.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == Known.OperationAttribute))
                {
                    Interlocked.Increment(ref operations);
                }
                foreach (var attribute in type.GetAttributes())
                {
                    var name = attribute.AttributeClass?.ToDisplayString();
                    switch (name)
                    {
                        case Plan or Flag or Settings:
                            var kind = Kind(name);
                            declared.Enqueue((type, kind));
                            if (Misdeclared(type, role) is { } why)
                            {
                                c.ReportDiagnostic(Diagnostic.Create(Descriptors.PlanMisdeclared, type.Locations.FirstOrDefault() ?? Location.None,
                                    type.Name, kind, why, Placeholder(kind)));
                            }
                            if (name == Plan)
                            {
                                foreach (var named in attribute.NamedArguments.Where(a => a.Key == "Flags").SelectMany(a => a.Value.Kind == TypedConstantKind.Array ? a.Value.Values : []))
                                {
                                    Named(c.ReportDiagnostic, attribute, type.Name, $"[Plan(Flags = [typeof({Shown(named.Value)})])]", named.Value as ITypeSymbol, Flag);
                                }
                            }
                            break;
                        case Gated:
                            Named(c.ReportDiagnostic, attribute, type.Name, $"[Gated(typeof({Shown(attribute.ConstructorArguments.FirstOrDefault().Value)}))]",
                                attribute.ConstructorArguments.FirstOrDefault().Value as ITypeSymbol, Flag);
                            break;
                    }
                }
            }, SymbolKind.NamedType);
            start.RegisterOperationAction(c => Known.Unless(c, () =>
            {
                var invocation = (IInvocationOperation)c.Operation;
                if (invocation.TargetMethod is { TypeArguments.Length: 1 } method && ByType.TryGetValue(method.Name, out var kind)
                    && (SymbolEqualityComparer.Default.Equals(method.ContainingType, plans) || SymbolEqualityComparer.Default.Equals(method.ContainingType, flags)))
                {
                    var argument = method.TypeArguments[0];
                    if (argument.TypeKind != TypeKind.Error && !Declares(argument, kind))
                    {
                        c.ReportDiagnostic(Diagnostic.Create(Descriptors.PlanUndeclared, invocation.Syntax.GetLocation(),
                            $"{method.ContainingType.Name}.{method.Name}<{argument.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}>", Shown(argument), Kind(kind),
                            argument is ITypeParameterSymbol ? "a type parameter, which the build can't follow to what it is" : $"which isn't a [{Kind(kind)}] record",
                            Placeholder(Kind(kind))));
                    }
                }
            }), OperationKind.Invocation);
            start.RegisterCompilationEndAction(end =>
            {
                if (Volatile.Read(ref operations) > 0)
                {
                    return;
                }
                foreach (var (type, kind) in declared.OrderBy(d => d.Type.Locations.FirstOrDefault()?.SourceTree?.FilePath, StringComparer.Ordinal)
                    .ThenBy(d => d.Type.Locations.FirstOrDefault()?.SourceSpan.Start))
                {
                    end.ReportDiagnostic(Diagnostic.Create(Descriptors.PlanBesideNoOperation, type.Locations.FirstOrDefault() ?? Location.None, type.Name, kind));
                }
            });
        });
    }

    private static void Named(Action<Diagnostic> report, AttributeData attribute, string on, string what, ITypeSymbol? named, string kind)
    {
        if (named is null || named.TypeKind == TypeKind.Error || Declares(named, kind))
        {
            return;
        }
        var location = attribute.ApplicationSyntaxReference?.GetSyntax().GetLocation() ?? Location.None;
        report(Diagnostic.Create(Descriptors.PlanUndeclared, location, $"{on}'s {what}", named.Name, Kind(kind), $"which isn't a [{Kind(kind)}] record", Placeholder(Kind(kind))));
    }

    private static bool Declares(ITypeSymbol type, string kind) => type.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == kind);

    private static string Kind(string attribute) => attribute switch
    {
        Plan => "Plan",
        Flag => "Flag",
        _ => "TenantSettings",
    };

    private static string Placeholder(string kind) => kind switch
    {
        "Plan" => "<your.plan>",
        "Flag" => "<your.flag>",
        _ => "<your.settings>",
    };

    private static string Shown(object? value) => value is ITypeSymbol type ? type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat) : "<YourFlag>";

    /// <summary>Why <paramref name="type"/> isn't declared where and as the Host finds one, or null.</summary>
    private static string? Misdeclared(INamedTypeSymbol type, Role role)
    {
        if (!(role == Role.Contracts || Roles.IsTest(role)))
        {
            return $"it's declared in {role}, and the operations it's for, and whoever sends them, read it from Contracts";
        }
        if (!type.IsRecord || type.TypeKind != TypeKind.Class || !type.IsSealed || type.IsGenericType || type.DeclaredAccessibility != Accessibility.Public
            || type.ContainingType is not null)
        {
            return "it isn't a public sealed record, top-level and not generic, which the platform's writes and the partition's reads name by its type";
        }
        return null;
    }
}
