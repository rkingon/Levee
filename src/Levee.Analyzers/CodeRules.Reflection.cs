using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

public sealed partial class CodeRules
{
    // Type's lookups (and System.Reflection.TypeExtensions' of the same names), RuntimeReflectionExtensions', TypeInfo's, and
    // what makes an instance from a Type.
    private static readonly ImmutableHashSet<string> ReflectionMembers = ImmutableHashSet.Create(
        "GetMethod", "GetMethods", "GetProperty", "GetProperties", "GetField", "GetFields", "GetMember", "GetMembers", "GetEvent", "GetEvents",
        "GetConstructor", "GetConstructors", "GetNestedType", "GetNestedTypes", "GetInterface", "GetInterfaces", "GetDefaultMembers", "FindMembers",
        "InvokeMember", "GetRuntimeMethod", "GetRuntimeMethods", "GetRuntimeProperty", "GetRuntimeProperties", "GetRuntimeField", "GetRuntimeFields",
        "GetRuntimeEvent", "GetRuntimeEvents", "GetDeclaredMethod", "GetDeclaredMethods", "GetDeclaredProperty", "GetDeclaredField", "GetDeclaredEvent",
        "GetDeclaredNestedType", "CreateInstance", "GetUninitializedObject");

    private static readonly ImmutableHashSet<string> ReflectionProperties = ImmutableHashSet.Create(
        "DeclaredMembers", "DeclaredMethods", "DeclaredProperties", "DeclaredFields", "DeclaredConstructors", "DeclaredEvents", "DeclaredNestedTypes",
        "TypeInitializer");

    /// <summary>An operation of a type known only at run time, handed to the Dispatcher through dynamic.</summary>
    private static void OnByName(OperationAnalysisContext context)
    {
        if (context.Operation is IDynamicInvocationOperation { Operation: IDynamicMemberReferenceOperation { Instance.Type: INamedTypeSymbol receiver } member }
            && IsLevee(receiver, "Dispatcher"))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.ByName, context.Operation.Syntax.GetLocation(), $"Dispatcher.{member.MemberName} is called through dynamic"));
        }
    }

    /// <summary>What the generator writes on an assembly, which the composition and <c>dotnet levee catalog</c> read as its word.</summary>
    private static readonly ImmutableHashSet<string> GeneratedAttributes = ImmutableHashSet.Create(Known.RoleAttribute, Known.RegistrationAttribute,
        Known.HandlesAttribute, Known.AdaptsAttribute, "Levee.LeveeRefusesAttribute", LeveeModules.TakesAttribute, "Levee.LeveeContractAttribute", "Levee.LeveeServesAttribute",
        "Levee.LeveeHeldSecretAttribute", "Levee.LeveeEventAttribute", "Levee.LeveeProcessAttribute", "Levee.LeveeSettingsAttribute", "Levee.LeveeCredentialAttribute",
        "Levee.LeveeMapsAttribute", "Levee.LeveeSentAttribute", "Levee.LeveeAssertedAttribute", "Levee.LeveeAnsweredAttribute",
        ModuleModels.ModelAttribute, ModuleModels.MapsAttribute, LeveeModules.ModuleAttribute, LeveeModules.ComposedAttribute, LeveeModules.ComposesAttribute, LeveeModules.HostAttribute);

    /// <summary>
    /// One of the generator's assembly attributes written by hand: what an assembly handles, adapts, refuses or serves, or
    /// an operation's contract or a product event's shape as the published catalog shows it, claimed where no rule checked it.
    /// </summary>
    private static void OnGeneratedAttributeWritten(SyntaxNodeAnalysisContext context)
    {
        var attribute = (AttributeSyntax)context.Node;
        if (!Known.IsLeveeGenerated(attribute.SyntaxTree)
            && context.SemanticModel.GetSymbolInfo(attribute, context.CancellationToken).Symbol is IMethodSymbol { ContainingType: { } type }
            && GeneratedAttributes.Contains(type.ToDisplayString()))
        {
            context.ReportDiagnostic(Diagnostic.Create(type.Name == "LeveeSettingsAttribute" ? Descriptors.SettingsByHand : Descriptors.CatalogByHand,
                attribute.GetLocation(), $"[{type.Name.Replace("Attribute", "")}]"));
        }
    }

    /// <summary>
    /// OperationAttribute is only ever written on a contract. Named anywhere else (a type argument, as in
    /// OfType&lt;OperationAttribute&gt;(); a pattern, a cast, typeof, an alias), it's the key of the catalog's names read back
    /// by reflection, whatever reflection API reads them.
    /// </summary>
    private static void OnOperationAttributeNamed(SyntaxNodeAnalysisContext context)
    {
        var name = (IdentifierNameSyntax)context.Node;
        if (name.Identifier.ValueText != "OperationAttribute" || Known.IsLeveeGenerated(name.SyntaxTree)
            || name.Ancestors().Any(a => a is AttributeSyntax or CrefSyntax)
            || context.SemanticModel.GetSymbolInfo(name, context.CancellationToken).Symbol is not INamedTypeSymbol type || !IsLevee(type, "OperationAttribute"))
        {
            return;
        }
        var named = name.Parent is QualifiedNameSyntax qualified && qualified.Right == name ? qualified : (SyntaxNode)name;
        context.ReportDiagnostic(Diagnostic.Create(Descriptors.ByName, named.GetLocation(), $"{named} is named outside an attribute, to read [Operation] by reflection"));
    }

    // What LEVEE005 guards as service location, by the types that do it.
    private static readonly ImmutableHashSet<string> LocatorTypes = ImmutableHashSet.Create(
        "System.IServiceProvider", "Microsoft.Extensions.DependencyInjection.IServiceScopeFactory", "Microsoft.Extensions.DependencyInjection.IServiceScope",
        "Microsoft.Extensions.DependencyInjection.IKeyedServiceProvider", "Microsoft.Extensions.DependencyInjection.ISupportRequiredService",
        "Microsoft.Extensions.DependencyInjection.ActivatorUtilities", "Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions",
        "Microsoft.Extensions.DependencyInjection.ServiceProviderKeyedServiceExtensions", "Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions");

    /// <summary>
    /// Reflection into one of Levee's types, anywhere (LEVEE020), or into what locates services, outside where the app composes
    /// (LEVEE005): the same lookup by another route. True when it reported.
    /// </summary>
    private static bool OnReflected(OperationAnalysisContext context, Role role, string member, Denotation? into)
    {
        if (into is { Levee: true } levee)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.Reflected, context.Operation.Syntax.GetLocation(), member, levee.Name));
            return true;
        }
        if (into is { } locator && LocatorTypes.Contains(locator.Full) && !Roles.Composes(role))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.ServiceLocation, context.Operation.Syntax.GetLocation(), $"{member} on {locator.Name}, by reflection,"));
            return true;
        }
        return false;
    }

    /// <summary>Of what a variable may hold, the one that tells most: Levee's, then a locator, then any.</summary>
    private static Denotation? Telling(List<Denotation?> held) =>
        held.FirstOrDefault(d => d?.Levee == true) ?? held.FirstOrDefault(d => d is { } t && LocatorTypes.Contains(t.Full)) ?? held.FirstOrDefault(d => d is not null);

    /// <summary>A type an expression statically names: its full name, its short one, and whether it's one of Levee's.</summary>
    private readonly record struct Denotation(string Full, string Name, bool Levee);

    private static Denotation? Of(ITypeSymbol? type) =>
        type is INamedTypeSymbol named
            ? new Denotation(named.OriginalDefinition.ToDisplayString(), named.Name,
                named.ContainingAssembly?.Name is { } assembly && (assembly == "Levee" || assembly.StartsWith("Levee.", StringComparison.Ordinal)))
            : null;

    /// <summary>A type named by its assembly-qualified or full name, as Type.GetType and [UnsafeAccessorType] take it.</summary>
    private static Denotation? Of(string? name) =>
        name?.Split(',')[0].Trim() is { Length: > 0 } full
            ? new Denotation(full, full.Substring(full.LastIndexOfAny(['.', '+']) + 1), full.StartsWith("Levee.", StringComparison.Ordinal))
            : null;

    /// <summary>The type a reflection lookup is made on, or an instance made from: its receiver, an extension's, or the Type an activator takes.</summary>
    private static Denotation? Reflected(IInvocationOperation invocation)
    {
        var method = invocation.TargetMethod;
        if (method.ContainingType.ToDisplayString() is "System.Activator" or "System.Runtime.CompilerServices.RuntimeHelpers")
        {
            return method.TypeArguments.Select(Of).FirstOrDefault(t => t is not null)
                ?? Denoted(invocation.Arguments.FirstOrDefault(a => a.Value.Type?.ToDisplayString() == "System.Type")?.Value, 0);
        }
        return Denoted(invocation.Instance ?? (method.IsExtensionMethod ? invocation.Arguments.FirstOrDefault()?.Value : null), 0);
    }

    /// <summary>
    /// The type a Type-valued expression statically names: typeof(T); x.GetType() of one; Type.GetType("..."); its
    /// GetTypeInfo(); or a local, or a field initialized in the same file, that holds one. What it can't follow (a parameter, a
    /// field set elsewhere, a name built at run time) is the trust model's.
    /// </summary>
    private static Denotation? Denoted(IOperation? value, int depth)
    {
        while (value is IConversionOperation conversion)
        {
            value = conversion.Operand;
        }
        switch (value)
        {
            case ITypeOfOperation typeOf:
                return Of(typeOf.TypeOperand);
            case IInvocationOperation { TargetMethod: { Name: "GetType", IsStatic: false }, Instance: { } instance, Arguments.Length: 0 }:
                return Of(instance.Type);
            case IInvocationOperation { TargetMethod: { Name: "GetType", IsStatic: true } named } byName when named.ContainingType.ToDisplayString() == "System.Type":
                return Of(byName.Arguments.FirstOrDefault()?.Value.ConstantValue.Value as string);
            case IInvocationOperation { TargetMethod.Name: "GetTypeInfo" or "AsType" } info:
                return Denoted(info.Instance ?? info.Arguments.FirstOrDefault()?.Value, depth);
            case ILocalReferenceOperation local when depth < 4:
                var root = value;
                while (root.Parent is not null)
                {
                    root = root.Parent;
                }
                return Telling([.. root.Descendants()
                    .Select(o => o switch
                    {
                        IVariableDeclaratorOperation d when SymbolEqualityComparer.Default.Equals(d.Symbol, local.Local) => d.Initializer?.Value,
                        ISimpleAssignmentOperation { Target: ILocalReferenceOperation target } a when SymbolEqualityComparer.Default.Equals(target.Local, local.Local) => a.Value,
                        _ => null,
                    })
                    .Select(v => v is null ? null : Denoted(v, depth + 1))]);
            case IFieldReferenceOperation field when depth < 4 && value.SemanticModel is { } model:
                return Telling([.. field.Field.DeclaringSyntaxReferences
                    .Where(r => r.SyntaxTree == model.SyntaxTree)
                    .Select(r => (r.GetSyntax() as Microsoft.CodeAnalysis.CSharp.Syntax.VariableDeclaratorSyntax)?.Initializer?.Value)
                    .Select(v => v is null ? null : Denoted(model.GetOperation(v), depth + 1))]);
            default:
                return null;
        }
    }

    /// <summary>An [UnsafeAccessor] onto one of Levee's types: a call into what it keeps internal, with no lookup to see.</summary>
    private static void OnUnsafeAccessor(SymbolAnalysisContext context)
    {
        var method = (IMethodSymbol)context.Symbol;
        if (method.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "System.Runtime.CompilerServices.UnsafeAccessorAttribute")
            is not { } accessor)
        {
            return;
        }
        static Denotation? Named(ImmutableArray<AttributeData> attributes) =>
            Of(attributes.FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "System.Runtime.CompilerServices.UnsafeAccessorTypeAttribute")?
                .ConstructorArguments.FirstOrDefault().Value as string);
        // Its target is the type it constructs (UnsafeAccessorKind.Constructor, 0), or else its first parameter's.
        var target = accessor.ConstructorArguments.FirstOrDefault().Value is 0
            ? Named(method.GetReturnTypeAttributes()) ?? Of(method.ReturnType)
            : method.Parameters.FirstOrDefault() is { } first ? Named(first.GetAttributes()) ?? Of(first.Type) : null;
        if (target is { Levee: true } levee && method.Locations.FirstOrDefault() is { IsInSource: true } location)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.Reflected, location, $"[UnsafeAccessor] {method.Name}", levee.Name));
        }
    }
}
