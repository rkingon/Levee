using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Levee.Analyzers;

public sealed partial class OperationGenerator
{
    private static bool IsSecret(AttributeData attribute) => attribute.AttributeClass?.ToDisplayString() == "Levee.SecretAttribute";

    /// <summary>The path to the first [Secret] member of a contract type, at any depth and in any declared subtype, or null.</summary>
    /// <param name="whole">Inside a value its own converter writes: the wire's redaction can't see which members it writes, so
    /// every one it holds counts, by the rule <c>LeveeJson.FindSecret</c> counts them by (<c>SecretHolding</c>).</param>
    internal static string? SecretIn(ITypeSymbol type, HashSet<ITypeSymbol> walk, string path, bool whole = false)
    {
        if (!walk.Add(type) || type is not INamedTypeSymbol named)
        {
            return type is IArrayTypeSymbol array ? SecretIn(array.ElementType, walk, path, whole) : null;
        }
        whole |= named.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "Levee.ValueObjectAttribute" || JsonAttribute(a, "JsonConverterAttribute"));
        // The BCL's own types hold no [Secret]; their type arguments may. A record of the app's carries a type argument only
        // through a member typed by it, which its members, substituted, already show.
        foreach (var argument in Bcl(named) || whole ? named.TypeArguments : [])
        {
            if (SecretIn(argument, walk, path, whole) is { } inArgument)
            {
                return inArgument;
            }
        }
        // A declared polymorphic base may arrive as any of its derived types, each on the wire as itself.
        foreach (var derived in whole ? [] : named.GetAttributes().Where(a => a.AttributeClass?.ToDisplayString() == "System.Text.Json.Serialization.JsonDerivedTypeAttribute"))
        {
            if (derived.ConstructorArguments.FirstOrDefault().Value is ITypeSymbol subtype && SecretIn(subtype, walk, path) is { } inDerived)
            {
                return inDerived;
            }
        }
        // A collection of the app's own (a named List<Leaf>) carries its items by what it derives from and implements.
        // Only a collection's items travel: an operation's or a subscription's own result types (IOperation<T>) don't.
        foreach (var carried in whole ? [] : Bases(named).Concat(named.AllInterfaces).Where(t => t.ContainingNamespace?.ToDisplayString() is { } ns
            && (ns == "System.Collections.Generic" || ns.StartsWith("System.Collections.", StringComparison.Ordinal))).SelectMany(t => t.TypeArguments))
        {
            if (SecretIn(carried, walk, path) is { } inItems)
            {
                return inItems;
            }
        }
        // An interface's members include those it inherits; a class's, its bases'.
        IEnumerable<INamedTypeSymbol> declaring = named.TypeKind == TypeKind.Interface ? named.AllInterfaces.Prepend(named) : Bases(named).Prepend(named);
        foreach (var t in declaring.Where(t => !Bcl(t)))
        {
            if (Unseen(t, walk, path, whole) is { } unseen)
            {
                return unseen;
            }
            foreach (var member in t.GetMembers())
            {
                if ((whole ? Held(member) : Wired(member)) is not { } memberType)
                {
                    continue;
                }
                var at = path.Length == 0 ? member.Name : $"{path}.{member.Name}";
                if (MarkedSecret(named, member))
                {
                    return at;
                }
                if (SecretIn(memberType, walk, at, whole) is { } nested)
                {
                    return nested;
                }
            }
        }
        return null;
    }

    /// <summary>A member of <paramref name="type"/> marked [Secret] on itself, or on the interface member it implements.</summary>
    internal static bool MarkedSecret(INamedTypeSymbol type, ISymbol member) =>
        member.GetAttributes().Any(IsSecret) || (member is IPropertySymbol property && type.AllInterfaces
            .SelectMany(i => i.GetMembers().OfType<IPropertySymbol>())
            .Any(i => i.GetAttributes().Any(IsSecret) && SymbolEqualityComparer.Default.Equals(type.FindImplementationForInterfaceMember(i), property)));

    internal static HashSet<ITypeSymbol> Walked() => new(SymbolEqualityComparer.Default);

    /// <summary>
    /// What a type compiled elsewhere holds where this compilation can't look (a reference assembly keeps only what another
    /// assembly may touch), as its own generator published it (<c>LeveeHeldSecret</c>): where a secret is, and the type
    /// arguments its unseen members carry, walked here. An assembly built before Levee published what it hides is refused on
    /// its own (<see cref="Unpublished(IEnumerable{ITypeSymbol})"/>), not answered here.
    /// </summary>
    private static string? Unseen(INamedTypeSymbol type, HashSet<ITypeSymbol> walk, string path, bool whole)
    {
        if (!type.DeclaringSyntaxReferences.IsEmpty)
        {
            return null;
        }
        var definition = type.OriginalDefinition;
        var held = type.ContainingAssembly?.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "Levee.LeveeHeldSecretAttribute"
            && a.ConstructorArguments.Length == 4 && a.ConstructorArguments[0].Value is INamedTypeSymbol published
            && SymbolEqualityComparer.Default.Equals(published.OriginalDefinition, definition));
        if (held is null)
        {
            return null;
        }
        if (held.ConstructorArguments[whole ? 2 : 1].Value is string at)
        {
            return path.Length == 0 ? at : $"{path}.{at}";
        }
        var arguments = InScope(type, t => t.TypeArguments).ToList();
        foreach (var ordinal in held.ConstructorArguments[3].Values.Select(v => v.Value).OfType<int>().Where(o => o < arguments.Count))
        {
            if (SecretIn(arguments[ordinal], walk, path, whole) is { } carried)
            {
                return carried;
            }
        }
        return null;
    }

    /// <summary>
    /// What a type has for each type parameter in its scope, its containing types' first (<c>Outer&lt;T&gt;.Slot</c>'s members may
    /// be typed by <c>T</c>): the order <c>LeveeHeldSecret</c> numbers them in, published and read back.
    /// </summary>
    private static IEnumerable<T> InScope<T>(INamedTypeSymbol type, Func<INamedTypeSymbol, IEnumerable<T>> own) =>
        (type.ContainingType is { } holder ? InScope(holder, own) : []).Concat(own(type));

    /// <summary>What a roled assembly's generator publishes on it (<c>LeveeRole</c>'s <c>Metadata</c>); -1 for one Levee didn't build.</summary>
    private static int Published(IAssemblySymbol assembly) =>
        assembly.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == Known.RoleAttribute) is { } role
            ? role.NamedArguments.FirstOrDefault(n => n.Key == "Metadata").Value.Value as int? ?? 0
            : -1;

    /// <summary>
    /// The first roled assembly the types reach that was built before its generator published what it hides, or null: what
    /// such an assembly hides no compilation against it can see, so whether a key keeps an answer reaching it can't be said.
    /// A pass of its own over everything the types reach (type arguments, subtypes, bases, items, members), apart from
    /// <see cref="SecretIn"/>, which stops at the first secret it finds.
    /// </summary>
    private static IAssemblySymbol? Unpublished(IEnumerable<ITypeSymbol> types)
    {
        var seen = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        var pending = new Stack<ITypeSymbol>(types);
        while (pending.Count > 0)
        {
            var type = pending.Pop();
            if (!seen.Add(type))
            {
                continue;
            }
            if (type is IArrayTypeSymbol array)
            {
                pending.Push(array.ElementType);
                continue;
            }
            if (type is not INamedTypeSymbol named)
            {
                continue;
            }
            if (named.DeclaringSyntaxReferences.IsEmpty && named.ContainingAssembly is { } assembly && Published(assembly) is < HeldSecretsMetadata and >= 0)
            {
                return assembly;
            }
            foreach (var argument in InScope(named, t => t.TypeArguments))
            {
                pending.Push(argument);
            }
            foreach (var derived in named.GetAttributes().Where(a => JsonAttribute(a, "JsonDerivedTypeAttribute")))
            {
                if (derived.ConstructorArguments.FirstOrDefault().Value is ITypeSymbol subtype)
                {
                    pending.Push(subtype);
                }
            }
            foreach (var related in Bases(named).Concat(named.AllInterfaces))
            {
                pending.Push(related);
            }
            foreach (var member in Bcl(named) ? [] : named.GetMembers())
            {
                if ((Held(member) ?? Wired(member)) is { } memberType)
                {
                    pending.Push(memberType);
                }
            }
        }
        return null;
    }

    /// <summary>
    /// A type of this assembly whose members another assembly can't see (neither public nor protected: a reference assembly
    /// drops them) hold a secret, by the rule <see cref="SecretIn"/> counts members by, each way: as the wire writes the type,
    /// and as a converter writes it whole. Published for <see cref="Unseen"/> in the generator compiling against it, with the
    /// type parameters in its scope those members are typed by. Hidden members reaching an assembly that publishes nothing
    /// (<paramref name="unpublished"/>) leave it unsaid.
    /// </summary>
    private static string? HeldUnseen(INamedTypeSymbol type, out IAssemblySymbol? unpublished)
    {
        unpublished = null;
        if (type.IsImplicitlyDeclared || !NamedAtAssembly(type))
        {
            return null;
        }
        var unseen = type.GetMembers().Where(m => m.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal)).ToList();
        var typed = unseen.Select(m => Held(m) ?? Wired(m)).OfType<ITypeSymbol>().ToList();
        if (Unpublished(typed) is { } reached)
        {
            unpublished = reached;
            return null;
        }
        string? Found(Func<ISymbol, ITypeSymbol?> holds, bool whole)
        {
            foreach (var member in unseen)
            {
                if (holds(member) is not { } memberType)
                {
                    continue;
                }
                if (member.GetAttributes().Any(IsSecret))
                {
                    return member.Name;
                }
                if (SecretIn(memberType, Walked(), member.Name, whole) is { } nested)
                {
                    return nested;
                }
            }
            return null;
        }
        var wired = Found(Wired, whole: false);
        var written = Found(Held, whole: true);
        var carried = InScope(type, t => t.TypeParameters).Select((p, ordinal) => (p, ordinal)).Where(x => typed.Any(t => Mentions(t, x.p))).Select(x => x.ordinal).ToList();
        return wired is null && written is null && carried.Count == 0
            ? null
            : $"[assembly: global::Levee.LeveeHeldSecret(typeof({Unbound(type)}), {Optional(wired)}, {Optional(written)}{string.Concat(carried.Select(o => $", {o}"))})]";
    }

    private static string Optional(string? value) => value is null ? "null" : Literal(value);

    /// <summary>
    /// Whether an assembly attribute can name the type: no private or protected type holds it, and it isn't file-local, which
    /// no other file names (nor another assembly reaches, so it has nothing to publish).
    /// </summary>
    private static bool NamedAtAssembly(INamedTypeSymbol type)
    {
        for (var t = type; t is not null; t = t.ContainingType)
        {
            if (t.IsFileLocal || t.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>The type as <c>typeof</c> names it with its type parameters left open (<c>Outer&lt;&gt;.Row</c>).</summary>
    private static string Unbound(INamedTypeSymbol type)
    {
        var escaped = SyntaxFacts.GetKeywordKind(type.Name) == SyntaxKind.None ? type.Name : "@" + type.Name;
        var name = type.TypeParameters.Length == 0 ? escaped : $"{escaped}<{new string(',', type.TypeParameters.Length - 1)}>";
        return type.ContainingType is { } holder ? $"{Unbound(holder)}.{name}"
            : type.ContainingNamespace is { IsGlobalNamespace: false } ns ? $"{ns.ToDisplayString(Global)}.{name}" : $"global::{name}";
    }

    private static bool Mentions(ITypeSymbol type, ITypeParameterSymbol parameter) => type switch
    {
        ITypeParameterSymbol p => SymbolEqualityComparer.Default.Equals(p, parameter),
        IArrayTypeSymbol array => Mentions(array.ElementType, parameter),
        INamedTypeSymbol named => named.TypeArguments.Any(a => Mentions(a, parameter)),
        _ => false,
    };

    private static bool Bcl(INamedTypeSymbol type) => type.ContainingNamespace is { IsGlobalNamespace: false } ns && !SecretHolding.Walks(ns.ToDisplayString());

    /// <summary>The member's type if a value written whole holds it where anything may read it, by the rule the dispatcher keeps answers by (SecretHolding).</summary>
    private static ITypeSymbol? Held(ISymbol member)
    {
        var included = member.GetAttributes().Any(a => JsonAttribute(a, "JsonIncludeAttribute"));
        return member switch
        {
            IPropertySymbol p when SecretHolding.Holds(property: true, instance: !p.IsStatic, declaredByCompiler: p.IsImplicitlyDeclared, indexer: p.IsIndexer,
                publicRead: p.GetMethod is { DeclaredAccessibility: Accessibility.Public }, included) => p.Type,
            IFieldSymbol f when SecretHolding.Holds(property: false, instance: !f.IsStatic, declaredByCompiler: f.IsImplicitlyDeclared, indexer: false,
                publicRead: f.DeclaredAccessibility == Accessibility.Public, included) => f.Type,
            _ => null,
        };
    }
}
