using System.Text;
using Microsoft.CodeAnalysis;

namespace Levee.Analyzers;

public sealed partial class OperationGenerator
{
    /// <summary>
    /// In a Host referencing the Host side of a module of Levee's own: <c>AddLeveeHost</c> and <c>MapLeveeHost</c>, which activate
    /// and map each side it references with what the Host chooses for it (<c>LeveeHostOptions</c>). Only a Host gets them, so a
    /// worker sharing the Composition, or a Tool referencing a Host side for its owner verbs, serves none of it.
    /// </summary>
    private static void HostActivation(SourceProductionContext context, Compilation compilation, Role role)
    {
        if (role != Role.Host || compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Builder.WebApplicationBuilder") is null
            || ServedSides(compilation) is not { Count: > 0 } sides)
        {
            return;
        }
        var identity = sides.FirstOrDefault(s => s.Package == IdentityHost);
        var keys = sides.FirstOrDefault(s => s.Package == ApiAccessHost);
        var inbound = sides.FirstOrDefault(s => s.Package == InboundHost);
        var options = new StringBuilder();
        var add = new StringBuilder();
        var map = new StringBuilder();
        const string Builder = "global::Microsoft.AspNetCore.Authentication.AuthenticationBuilder";
        if (identity is { Entry: var identityEntry, Options: var identityOptions })
        {
            options.AppendLine($$"""
                        internal global::System.Action<{{identityOptions}}>? IdentityOptions { get; private set; }

                        internal global::System.Action<{{Builder}}>? IdentityAuthentication { get; private set; }

                        /// <summary>
                        /// Levee.Identity's sign-in as this Host serves it: its options (its methods, paths and pages), and what's added on its
                        /// authentication (an external login's scheme, <c>auth => auth.AddGoogle(...)</c>).
                        /// </summary>
                        public LeveeHostOptions Identity(global::System.Action<{{identityOptions}}> configure, global::System.Action<{{Builder}}>? authentication = null)
                        {
                            global::System.ArgumentNullException.ThrowIfNull(configure);
                            IdentityOptions = configure;
                            IdentityAuthentication = authentication;
                            return this;
                        }

                """);
            add.AppendLine($"            var authentication = {identityEntry}.AddLeveeIdentity(builder.Services, builder.Configuration, builder.Environment, options.IdentityOptions);")
                .AppendLine("            options.IdentityAuthentication?.Invoke(authentication);");
            map.AppendLine($"            {identity.Map}.MapLeveeIdentity(app);");
        }
        if (keys is { Entry: var keysEntry })
        {
            options.AppendLine("""
                        internal bool ApiKeysDefault { get; private set; }

                        /// <summary>
                        /// API keys this Host reads: with Levee.Identity, on its authentication, its default scheme sending a key here; without it,
                        /// the Host's default scheme left as the Host sets it, unless <paramref name="asDefault"/> makes keys the default.
                        /// </summary>
                        public LeveeHostOptions ApiKeys(bool asDefault = false)
                        {
                            ApiKeysDefault = asDefault;
                            return this;
                        }

                """);
            add.AppendLine(identity is not null
                ? $"            {keysEntry}.AddLeveeApiKeys(authentication);"
                : $"            {keysEntry}.AddLeveeApiKeys(options.ApiKeysDefault ? global::Microsoft.Extensions.DependencyInjection.AuthenticationServiceCollectionExtensions.AddAuthentication(builder.Services, {keysEntry}.Scheme) : global::Microsoft.Extensions.DependencyInjection.AuthenticationServiceCollectionExtensions.AddAuthentication(builder.Services));");
        }
        if (inbound is { Entry: var inboundEntry })
        {
            const string Endpoints = "global::Microsoft.AspNetCore.Routing.IEndpointRouteBuilder";
            const string Conventions = "global::Microsoft.AspNetCore.Builder.IEndpointConventionBuilder";
            options.AppendLine($$"""
                        internal global::System.Collections.Generic.List<global::System.Action<{{Endpoints}}>> Webhooks { get; } = new();

                        /// <summary>
                        /// A vendor's deliveries to <paramref name="pattern"/>, naming the connection (<c>{connection}</c>), mapped by
                        /// <c>MapLeveeHost</c>: each source this Host serves, any subset of those the app registers; <paramref name="conventions"/>
                        /// applied to its route.
                        /// </summary>
                        public LeveeHostOptions Webhook<TSource>(string pattern, global::System.Action<{{Conventions}}>? conventions = null)
                            where TSource : class
                        {
                            Webhooks.Add(endpoints =>
                            {
                                var route = {{inboundEntry}}.MapLeveeWebhook<TSource>(endpoints, pattern);
                                conventions?.Invoke(route);
                            });
                            return this;
                        }

                        /// <summary>As the other, for the connections of one of its source's roots, the one named <paramref name="root"/>.</summary>
                        public LeveeHostOptions Webhook<TSource>(string pattern, string root, global::System.Action<{{Conventions}}>? conventions = null)
                            where TSource : class
                        {
                            Webhooks.Add(endpoints =>
                            {
                                var route = {{inboundEntry}}.MapLeveeWebhook<TSource>(endpoints, pattern, root);
                                conventions?.Invoke(route);
                            });
                            return this;
                        }

                """);
            map.AppendLine("            foreach (var webhook in options.Webhooks)")
                .AppendLine("            {")
                .AppendLine("                webhook(app);")
                .AppendLine("            }");
        }
        var source = new StringBuilder()
            .AppendLine("// <auto-generated/>")
            .AppendLine("#nullable enable")
            .Append(OwnNamespace(compilation, role, out var ns))
            .AppendLine($"namespace {ns}")
            .AppendLine("{")
            .AppendLine("    /// <summary>What this Host serves of the modules of Levee's own whose Host side it references: each one's choices.</summary>")
            .AppendLine("    " + Known.GeneratedCode)
            .AppendLine("    internal sealed class LeveeHostOptions")
            .AppendLine("    {")
            .AppendLine("        internal bool Mapped { get; set; }")
            .AppendLine()
            .Append(options)
            .AppendLine("    }")
            .AppendLine()
            .AppendLine("    /// <summary>")
            .AppendLine("    /// The Host sides of Levee's modules this Host references, activated and mapped as its references say: " + string.Join(", ", sides.Select(s => s.Package)) + ".")
            .AppendLine("    /// </summary>")
            .AppendLine("    " + Known.GeneratedCode)
            .AppendLine("    internal static class LeveeHost")
            .AppendLine("    {")
            .AppendLine("        /// <summary>Activates each, once, where the Host registers its services, with what <paramref name=\"configure\"/> chooses.</summary>")
            .AppendLine("        public static global::Microsoft.AspNetCore.Builder.WebApplicationBuilder AddLeveeHost(this global::Microsoft.AspNetCore.Builder.WebApplicationBuilder builder,")
            .AppendLine("            global::System.Action<LeveeHostOptions>? configure = null)")
            .AppendLine("        {")
            .AppendLine("            global::System.ArgumentNullException.ThrowIfNull(builder);")
            .AppendLine("            if (global::System.Linq.Enumerable.Any(builder.Services, d => d.ServiceType == typeof(LeveeHostOptions)))")
            .AppendLine("            {")
            .AppendLine("                throw new global::System.InvalidOperationException(\"AddLeveeHost ran twice on one Host's services, so each Host side it activates would be activated twice. Fix: call builder.AddLeveeHost(o => o.<YourSide>(<YourChoices>)) once, every side's choices in it.\");")
            .AppendLine("            }")
            .AppendLine("            var options = new LeveeHostOptions();")
            .AppendLine("            configure?.Invoke(options);")
            .AppendLine("            global::Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton(builder.Services, options);")
            // MapLeveeHost runs after UseAuthentication and UseAuthorization, which a Host serving no scheme of its own wouldn't otherwise register for.
            .AppendLine("            global::Microsoft.Extensions.DependencyInjection.AuthenticationServiceCollectionExtensions.AddAuthentication(builder.Services);")
            .AppendLine("            global::Microsoft.Extensions.DependencyInjection.PolicyServiceCollectionExtensions.AddAuthorization(builder.Services);")
            .Append(add)
            .AppendLine("            return builder;")
            .AppendLine("        }")
            .AppendLine()
            .AppendLine("        /// <summary>Maps what each serves, after <c>app.UseAuthentication()</c> and <c>app.UseAuthorization()</c>; no operations needed.</summary>")
            .AppendLine("        public static global::Microsoft.AspNetCore.Builder.WebApplication MapLeveeHost(this global::Microsoft.AspNetCore.Builder.WebApplication app)")
            .AppendLine("        {")
            .AppendLine("            global::System.ArgumentNullException.ThrowIfNull(app);")
            .AppendLine("            var options = (LeveeHostOptions?)app.Services.GetService(typeof(LeveeHostOptions))")
            .AppendLine("                ?? throw new global::System.InvalidOperationException(\"MapLeveeHost maps what AddLeveeHost didn't activate. Fix: builder.AddLeveeHost(o => o.<YourSide>(<YourChoices>)) where the Host registers its services.\");")
            .AppendLine("            if (options.Mapped)")
            .AppendLine("            {")
            .AppendLine("                throw new global::System.InvalidOperationException(\"MapLeveeHost ran twice on one Host, so each route it maps would be mapped twice. Fix: call app.MapLeveeHost() once.\");")
            .AppendLine("            }")
            .AppendLine("            options.Mapped = true;")
            .Append(map)
            .AppendLine("            return app;")
            .AppendLine("        }")
            .AppendLine("    }")
            .AppendLine("}");
        context.AddSource("Levee.Host.g.cs", source.ToString());
    }

    private const string IdentityHost = "Levee.Identity.Host";
    private const string ApiAccessHost = "Levee.ApiAccess.Host";
    private const string InboundHost = "Levee.Inbound.Host";

    /// <summary>A Host side the generated activation serves: its package, the type declaring its activation, the one declaring its mapping, and its options' type.</summary>
    internal sealed record ServedSide(string Package, string Entry, string Map, string? Options);

    /// <summary>
    /// The Host sides of Levee's own modules <paramref name="compilation"/> references that the generated activation serves: those
    /// whose entry points are Levee's to call (an app's Host part, or a test's module side, takes the Host's caller and stays its own call).
    /// </summary>
    internal static List<ServedSide> ServedSides(Compilation compilation)
    {
        List<ServedSide> sides = [];
        foreach (var assembly in compilation.SourceModule.ReferencedAssemblySymbols.Where(a => LeveeModules.HostOf(a) is not null))
        {
            var methods = AllTypes(assembly.GlobalNamespace).Where(t => t.IsStatic && t.DeclaredAccessibility == Accessibility.Public)
                .SelectMany(t => t.GetMembers().OfType<IMethodSymbol>()).Where(m => m.IsExtensionMethod && m.DeclaredAccessibility == Accessibility.Public).ToList();
            static string Of(IMethodSymbol method) => method.ContainingType.ToDisplayString(Global);
            switch (assembly.Name)
            {
                case IdentityHost when methods.FirstOrDefault(m => m.Name == "AddLeveeIdentity") is { } activate
                    && methods.FirstOrDefault(m => m.Name == "MapLeveeIdentity") is { } mapping:
                    var configure = activate.Parameters.LastOrDefault()?.Type as INamedTypeSymbol;
                    sides.Add(new(IdentityHost, Of(activate), Of(mapping), configure is { TypeArguments.Length: 1 } ? configure.TypeArguments[0].ToDisplayString(Global) : null));
                    break;
                case ApiAccessHost when methods.FirstOrDefault(m => m.Name == "AddLeveeApiKeys") is { } keys:
                    sides.Add(new(ApiAccessHost, Of(keys), Of(keys), null));
                    break;
                case InboundHost when methods.FirstOrDefault(m => m.Name == "MapLeveeWebhook") is { } webhook:
                    sides.Add(new(InboundHost, Of(webhook), Of(webhook), null));
                    break;
            }
        }
        return [.. sides.OrderBy(s => s.Package, StringComparer.Ordinal)];
    }
}
