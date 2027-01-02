using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

public sealed partial class OperationGenerator
{
    private const string StandInAttribute = "Levee.Http.StandInAttribute";
    private const string ProviderClientType = "Levee.Http.ProviderClient`1";

    /// <summary>
    /// One answer a provider's stand-in gives: its member's name, the action it answers, and the type it's typed by (null: the
    /// wire's form); for another Levee platform's operation as <c>connect</c> writes it, the input it's asked with too, and
    /// whether it's a subscription.
    /// </summary>
    internal readonly record struct StandInMember(string Member, string Action, ITypeSymbol? Typed, ITypeSymbol? Input = null, bool Watches = false);

    /// <summary>
    /// Beside each provider of the assembly's, the interface its stand-in implements (<c>I&lt;Client&gt;StandIn</c>): a member
    /// per action (a delivery's left to its capture), so an action without an answer doesn't build, and the dispatch from
    /// an action's name to its member, kept in the interface so nothing of it is the app's to write. Returns the lines the
    /// assembly's registration adds, one per <c>[StandIn]</c> class. Another Levee platform's has every operation the app was
    /// granted, most of them never called in Development, so each of its members answers nothing unless written, and a call
    /// that reaches one is refused by name.
    /// </summary>
    private static List<string> StandIns(SourceProductionContext context, Compilation compilation, Role role, List<INamedTypeSymbol> own)
    {
        var source = new StringBuilder();
        // A test project's providers are its own fakes' (held to no rule, their records anywhere): only a shipping provider has a stand-in's interface.
        // One the generated file can't name (file-local, private nested) has none: nothing outside its file could register it either.
        foreach (var provider in own.Where(t => !Roles.IsTest(role) && t.TypeKind == TypeKind.Class && !t.IsGenericType && Nameable(compilation, t)
            && t.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == ProviderAttribute)))
        {
            var platform = provider.GetAttributes().First(a => a.AttributeClass?.ToDisplayString() == ProviderAttribute).NamedArguments
                .FirstOrDefault(a => a.Key == "Platform").Value.Value is true;
            var members = StandInMembers(compilation, provider, platform);
            var type = provider.ToDisplayString(Global);
            var name = StandInName(provider);
            // Public only where every type it names is: a public provider's internal record would make it inconsistent (CS0050).
            var access = Public(provider) && members.All(m => (m.Typed is null || Public(m.Typed)) && (m.Input is null || Public(m.Input))) ? "public" : "internal";
            var ns = provider.ContainingNamespace.IsGlobalNamespace ? null : provider.ContainingNamespace.ToDisplayString();
            if (ns is not null)
            {
                source.AppendLine($"namespace {ns}").AppendLine("{");
            }
            source.AppendLine($"    /// <summary>What answers for <see cref=\"{type}\"/> in Development: a member per action, its answer sent back through the provider's pipeline as the vendor's.</summary>")
                .AppendLine("    " + Known.GeneratedCode)
                .AppendLine($"    {access} interface {name}")
                .AppendLine("    {");
            foreach (var member in members)
            {
                var answer = member.Typed is { } typed
                    ? $"global::Levee.Http.{(member.Watches ? "StandInItems" : "StandInAnswer")}<{typed.ToDisplayString(Argument)}>"
                    : "global::Levee.Http.StandInAnswer";
                var input = member.Input is { } asked ? $"{asked.ToDisplayString(Argument)} input, " : "";
                source.AppendLine($"        /// <summary>{Xml(member.Action)}, as the vendor would answer it.</summary>")
                    .AppendLine($"        {answer}{(platform ? "?" : "")} {member.Member}({input}global::Levee.Http.StandInRequest request){(platform ? " => null" : "")};")
                    .AppendLine();
            }
            source.AppendLine("        /// <summary>Generated: <typeparamref name=\"TStandIn\"/> registered as the provider's stand-in, or its scenario's.</summary>")
                .AppendLine("        [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]")
                .AppendLine("        public static void AddStandIn<TStandIn>(global::Microsoft.Extensions.DependencyInjection.IServiceCollection services, string? scenario)")
                .AppendLine($"            where TStandIn : class, {name} =>")
                .AppendLine($"            global::Levee.Http.StandInRegistry.Add<{type}>(services, typeof(TStandIn), scenario, static (standIn, action, request) => action switch")
                .AppendLine("            {");
            // An action's name two methods share is refused (LEVEE023); an arm for each would leave the second unreachable, a second error.
            foreach (var member in members.GroupBy(m => m.Action, StringComparer.Ordinal).Select(g => g.First()))
            {
                // Read from where it travels: a watch's input in its query, an operation's as its body.
                var input = member.Input is not { } asked ? ""
                    : member.Watches ? $"global::Levee.Http.StandInRegistry.WatchInput<{asked.ToDisplayString(Argument)}>(request), "
                    : $"request.Body<{asked.ToDisplayString(Argument)}>(), ";
                var call = $"(({name})standIn).{member.Member}({input}request)";
                // A typed answer's conversion takes no null, so one not written is passed on before it.
                source.AppendLine($"                {Literal(member.Action)} => {(platform ? $"{call} is {{ }} answer ? (global::Levee.Http.StandInAnswer)answer : null" : $"(global::Levee.Http.StandInAnswer){call}")},");
            }
            source.AppendLine("                _ => null,").AppendLine("            });").AppendLine("    }");
            if (ns is not null)
            {
                source.AppendLine("}");
            }
        }
        if (source.Length > 0)
        {
            context.AddSource("Levee.StandIns.g.cs", "// <auto-generated/>\n#nullable enable\n" + source);
        }
        var registered = new List<string>();
        foreach (var standIn in own.Where(t => t.TypeKind == TypeKind.Class))
        {
            if (standIn.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == StandInAttribute) is not { } declared
                || declared.ConstructorArguments.FirstOrDefault().Value is not INamedTypeSymbol provider)
            {
                continue;
            }
            var scenario = declared.NamedArguments.FirstOrDefault(a => a.Key == "Scenario").Value.Value as string;
            var ns = provider.ContainingNamespace.IsGlobalNamespace ? "global::" : $"global::{provider.ContainingNamespace.ToDisplayString()}.";
            // A class that doesn't implement the interface fails here (CS0311), where its registration names it.
            registered.Add($"            {ns}{StandInName(provider)}.AddStandIn<{standIn.ToDisplayString(Global)}>(services, {(scenario is null ? "null" : Literal(scenario))});");
        }
        return registered;
    }

    private static string StandInName(INamedTypeSymbol provider) => $"I{provider.Name}StandIn";

    /// <summary>Whether <paramref name="type"/> is seen outside its assembly: it, each type it's nested in, and each it's made of.</summary>
    private static bool Public(ITypeSymbol type) => type switch
    {
        IArrayTypeSymbol array => Public(array.ElementType),
        ITypeParameterSymbol => true,
        INamedTypeSymbol named => named.DeclaredAccessibility == Accessibility.Public
            && (named.ContainingType is null || Public(named.ContainingType))
            && named.TypeArguments.All(Public),
        _ => true,
    };

    private static string Xml(string text) => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    /// <summary>
    /// The provider's actions as its stand-in answers them (<see cref="ProviderActionMethods"/>, a delivery's left to its
    /// capture): each typed by what its one send reads a 2xx as where that's Levee's read (<c>SendAsync&lt;T&gt;(request, ct)</c>,
    /// or the once overload with its landed read) and the interface, beside the provider in its namespace, can name it, and a
    /// platform's operation as <c>connect</c> writes it by its input too (<see cref="Connected"/>); else the wire's form,
    /// which the action's own read, its SDK or its stream takes as the vendor's, and Levee's read too.
    /// </summary>
    internal static List<StandInMember> StandInMembers(Compilation compilation, INamedTypeSymbol provider, bool platform)
    {
        var members = new List<StandInMember>();
        var taken = new HashSet<string>(StringComparer.Ordinal) { "AddStandIn" };
        foreach (var method in ProviderActionMethods.Of(provider))
        {
            if (method.GetAttributes().First(a => a.AttributeClass?.ToDisplayString() == ProviderActionMethods.ActionAttribute).ConstructorArguments.FirstOrDefault().Value is not string action
                || ProviderActionMethods.Has(method, ProviderActionMethods.DeliversAttribute))
            {
                continue;
            }
            var member = method.Name.EndsWith("Async", StringComparison.Ordinal) && method.Name.Length > "Async".Length ? method.Name.Substring(0, method.Name.Length - "Async".Length) : method.Name;
            while (!taken.Add(member))
            {
                member += "_";
            }
            members.Add(platform && Connected(compilation, method) is { } connected
                ? new StandInMember(member, action, connected.Answer, connected.Input, connected.Watches)
                : new StandInMember(member, action, TypedAnswer(compilation, method) is { } typed && Nameable(compilation, typed) ? typed : null));
        }
        return members;
    }

    /// <summary>
    /// Whether the generated file, at the assembly's namespace level and outside any type, can name <paramref name="type"/>:
    /// itself, each type argument, and the type it's nested in as constructed (<c>Box&lt;Wire&gt;.Place</c> names <c>Wire</c>).
    /// A private nested record, a file-local or anonymous one or a type parameter it can't.
    /// </summary>
    private static bool Nameable(Compilation compilation, ITypeSymbol type) => type switch
    {
        ITypeParameterSymbol => false,
        IArrayTypeSymbol array => Nameable(compilation, array.ElementType),
        INamedTypeSymbol named => compilation.IsSymbolAccessibleWithin(named, compilation.Assembly) && !named.IsFileLocal && !named.IsAnonymousType
            && named.TypeArguments.All(t => Nameable(compilation, t))
            && (named.ContainingType is null || Nameable(compilation, named.ContainingType)),
        _ => false,
    };

    /// <summary>
    /// Another Levee platform's operation as <c>connect</c> writes it, and nothing else: its one send
    /// <c>SendAsync(ProviderRequest.Post(name, input), reply =&gt; reply.Answer&lt;T&gt;(...), ct)</c>, keyed or not
    /// (<c>.WithIdempotencyKey(sendId)</c>), or <c>StreamAsync(ProviderRequest.Watch(name, input), reply =&gt; reply.Items&lt;T&gt;(...), ct)</c>;
    /// its input's type and its answer's (a subscription's item), each one the generated file can name. Null for any other.
    /// </summary>
    private static (ITypeSymbol Input, ITypeSymbol Answer, bool Watches)? Connected(Compilation compilation, IMethodSymbol action)
    {
        var client = compilation.GetTypeByMetadataName(ProviderClientType);
        var sends = Bodies(compilation, action).SelectMany(b => b.DescendantsAndSelf().OfType<IInvocationOperation>())
            .Where(i => client is not null && SymbolEqualityComparer.Default.Equals(i.TargetMethod.ContainingType?.OriginalDefinition, client) && i.TargetMethod.Name is "SendAsync" or "StreamAsync")
            .ToList();
        if (sends.Count != 1 || sends[0] is not { TargetMethod: { TypeArguments.Length: 1, Parameters.Length: >= 3 } sent } send
            || !IsHttp(sent.Parameters[0].Type, "ProviderRequest")
            || sent.Parameters[1].Type is not INamedTypeSymbol { Name: "Func", TypeArguments.Length: 2 } read
            || !IsHttp(read.TypeArguments[0], "ProviderReply") || read.TypeArguments[1] is not INamedTypeSymbol { Name: "Result", ContainingNamespace: { Name: "Levee", ContainingNamespace.IsGlobalNamespace: true } }
            || sent.Parameters[2].Type.ToDisplayString() != "System.Threading.CancellationToken")
        {
            return null;
        }
        var watches = sent.Name == "StreamAsync";
        var request = Unwrapped(Argument(send, 0));
        if (!watches && request is IInvocationOperation { TargetMethod: { Name: "WithIdempotencyKey", IsStatic: false } keyed, Instance: { } unkeyed } && IsHttp(keyed.ContainingType, "ProviderRequest"))
        {
            request = Unwrapped(unkeyed);
        }
        if (request is not IInvocationOperation { TargetMethod: { IsStatic: true, TypeArguments.Length: 1, Parameters.Length: 2 } made }
            || !IsHttp(made.ContainingType, "ProviderRequest") || made.Name != (watches ? "Watch" : "Post")
            || made.Parameters[0].Type.SpecialType != SpecialType.System_String || made.OriginalDefinition.Parameters[1].Type is not ITypeParameterSymbol)
        {
            return null;
        }
        // The read is the lambda's one expression, the reply's own platform read of its own parameter.
        if (Unwrapped(Argument(send, 1)) is not IDelegateCreationOperation { Target: IAnonymousFunctionOperation lambda }
            || lambda.Body.Operations.Length != 1 || lambda.Body.Operations[0] is not IReturnOperation { ReturnedValue: { } returned }
            || Unwrapped(returned) is not IInvocationOperation { TargetMethod: { TypeArguments.Length: 1 } answered, Instance: IParameterReferenceOperation reply }
            || !IsHttp(answered.ContainingType, "ProviderReply") || answered.Name != (watches ? "Items" : "Answer")
            || !SymbolEqualityComparer.Default.Equals(reply.Parameter, lambda.Symbol.Parameters.FirstOrDefault()))
        {
            return null;
        }
        var (input, answer) = (made.TypeArguments[0], answered.TypeArguments[0]);
        return Nameable(compilation, input) && Nameable(compilation, answer) ? (input, answer, watches) : null;

        static IOperation? Argument(IInvocationOperation invocation, int ordinal) =>
            invocation.Arguments.FirstOrDefault(a => a.Parameter?.Ordinal == ordinal)?.Value;

        static bool IsHttp(ITypeSymbol? type, string name) => type is INamedTypeSymbol { ContainingNamespace: { Name: "Http", ContainingNamespace: { Name: "Levee", ContainingNamespace.IsGlobalNamespace: true } } } named
            && named.Name == name;
    }

    private static ITypeSymbol? TypedAnswer(Compilation compilation, IMethodSymbol action)
    {
        var client = compilation.GetTypeByMetadataName(ProviderClientType);
        var sends = new List<IMethodSymbol>();
        foreach (var body in Bodies(compilation, action))
        {
            sends.AddRange(body.DescendantsAndSelf().OfType<IInvocationOperation>()
                .Select(i => i.TargetMethod)
                .Where(m => client is not null && SymbolEqualityComparer.Default.Equals(m.ContainingType?.OriginalDefinition, client) && m.Name is "SendAsync" or "StreamAsync"));
        }
        if (sends.Count != 1 || sends[0] is not { Name: "SendAsync", TypeArguments.Length: 1 } send || send.Parameters.Length < 2
            || send.Parameters[0].Type.ToDisplayString() != "Levee.Http.ProviderRequest")
        {
            return null;
        }
        var typed = send.TypeArguments[0];
        // SendAsync<T>(request, ct) and SendAsync<T>(request, landed, ct), each read by Levee's read of T; an overload taking a read of the action's own is the wire's form.
        return send.Parameters[1].Type.ToDisplayString() == "System.Threading.CancellationToken"
            || (send.Parameters[1].Type is INamedTypeSymbol { Name: "Func", TypeArguments.Length: 2 } func && func.TypeArguments[0].ToDisplayString() == "System.Threading.CancellationToken")
            ? typed
            : null;
    }
}
