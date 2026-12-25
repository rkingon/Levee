using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE145: a meter is declared (<c>[Meter]</c>) on an adapter-side class (an Adapter's, an Infrastructure's, a test's), well
/// formed and once; <c>IUsage.RecordAsync</c> reports, where its name is known to the build, only a meter the class reporting it
/// (or one it's nested in) declares; and nothing reports usage outside those projects, where no class can declare one. A name
/// computed at run time is held there, to every meter the composition declares.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class MeterAnalyzer : DiagnosticAnalyzer
{
    private const string Meter = "Levee.MeterAttribute";
    private const string Usage = "Levee.IUsage";

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(Descriptors.MeterUndeclared, Descriptors.MeterOutsideAdapter, Descriptors.MeterMalformed);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var role = Roles.Of(start.Options);
            if (role == Role.None || start.Compilation.GetTypeByMetadataName(Usage) is not { } usage)
            {
                return;
            }
            var declares = role is Role.Adapter or Role.Infrastructure || Roles.IsTest(role);
            start.RegisterSymbolAction(c => OnType(c, role, declares), SymbolKind.NamedType);
            start.RegisterOperationAction(c => Known.Unless(c, () => OnInvocation(c, usage, role, declares)), OperationKind.Invocation);
            if (!declares)
            {
                start.RegisterOperationAction(c => Known.Unless(c, () => OnReference(c, usage, role)), OperationKind.MethodReference);
            }
        });
    }

    private static void OnType(SymbolAnalysisContext context, Role role, bool declares)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var attribute in type.GetAttributes().Where(a => a.AttributeClass?.ToDisplayString() == Meter && a.ConstructorArguments.Length == 2))
        {
            var at = attribute.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation() ?? type.Locations.FirstOrDefault() ?? Location.None;
            var name = attribute.ConstructorArguments[0].Value as string ?? "";
            var unit = attribute.ConstructorArguments[1].Value as string;
            if (!declares)
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.MeterOutsideAdapter, at, type.Name, $"declares the meter '{name}'", role));
                continue;
            }
            var wrong = !MeterNames.IsName(name) ? "with a name that isn't lowercase words of letters, digits and underscores separated by dots, at most 128 characters"
                : !MeterNames.IsUnit(unit) ? $"in the unit '{unit}', which isn't printable ASCII without spaces, at most 32 characters"
                : !seen.Add(name) ? "twice"
                : null;
            if (wrong is not null)
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.MeterMalformed, at, type.Name, name, wrong));
            }
        }
    }

    private static void OnInvocation(OperationAnalysisContext context, INamedTypeSymbol usage, Role role, bool declares)
    {
        var call = (IInvocationOperation)context.Operation;
        if (call.TargetMethod.Name != "RecordAsync" || !SymbolEqualityComparer.Default.Equals(call.TargetMethod.ContainingType, usage))
        {
            return;
        }
        var reporter = context.ContainingSymbol.ContainingType;
        if (!declares)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.MeterOutsideAdapter, call.Syntax.GetLocation(), reporter?.Name ?? context.ContainingSymbol.Name,
                "reports usage", role));
            return;
        }
        if (call.Arguments.FirstOrDefault(a => a.Parameter?.Name == "meter")?.Value is not { } meter || reporter is null)
        {
            return;
        }
        var declared = new HashSet<string>(StringComparer.Ordinal);
        for (var t = reporter; t is not null; t = t.ContainingType)
        {
            foreach (var attribute in t.GetAttributes().Where(a => a.AttributeClass?.ToDisplayString() == Meter && a.ConstructorArguments.Length == 2))
            {
                if (attribute.ConstructorArguments[0].Value is string name)
                {
                    declared.Add(name);
                }
            }
        }
        foreach (var (name, at) in Names(meter).Where(n => !declared.Contains(n.Name)))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.MeterUndeclared, at.Syntax.GetLocation(), reporter.Name, name));
        }
    }

    /// <summary>A delegate made of <c>RecordAsync</c> reports usage as surely as a call does, wherever it's invoked.</summary>
    private static void OnReference(OperationAnalysisContext context, INamedTypeSymbol usage, Role role)
    {
        var reference = (IMethodReferenceOperation)context.Operation;
        if (reference.Method.Name == "RecordAsync" && SymbolEqualityComparer.Default.Equals(reference.Method.ContainingType, usage))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.MeterOutsideAdapter, reference.Syntax.GetLocation(),
                context.ContainingSymbol.ContainingType?.Name ?? context.ContainingSymbol.Name, "reports usage", role));
        }
    }

    /// <summary>Every name an expression can be: a constant, either side of a conditional or a coalescing, a switch's arms.</summary>
    private static IEnumerable<(string Name, IOperation At)> Names(IOperation operation) => operation switch
    {
        { ConstantValue: { HasValue: true, Value: string value } } => [(value, operation)],
        IConditionalOperation conditional => Names(conditional.WhenTrue).Concat(conditional.WhenFalse is { } no ? Names(no) : []),
        ICoalesceOperation coalesce => Names(coalesce.Value).Concat(Names(coalesce.WhenNull)),
        ISwitchExpressionOperation choice => choice.Arms.SelectMany(a => Names(a.Value)),
        IConversionOperation conversion => Names(conversion.Operand),
        _ => [],
    };
}
