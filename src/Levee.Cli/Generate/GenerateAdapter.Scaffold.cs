using System.Globalization;
using System.Text;

namespace Levee.Cli;

internal static partial class GenerateAdapter
{
    /// <summary>The files of one vendor's adapter of one port, written as the provider docs' own integration is.</summary>
    private sealed class Scaffold(string name, Port port, string adaptersNamespace, string? testsNamespace, Acting acts, bool billed, bool xunitImported)
    {
        private static readonly string[] AdapterUsings = ["Levee", "Levee.Http", "Microsoft.Extensions.Configuration", "Microsoft.Extensions.DependencyInjection"];

        private static readonly string[] TestUsings =
            ["System.Net", "Levee.Generated", "Levee.Testing", "Microsoft.Extensions.Configuration", "Microsoft.Extensions.DependencyInjection"];

        public string Namespace => adaptersNamespace;

        public string AdapterName { get; } = Snake(name);

        /// <summary>The address the one Host's settings are given where nothing of the vendor's is there: one that resolves nowhere.</summary>
        public string Placeholder => $"https://{AdapterName.Replace('_', '-')}.example/";

        private string Api => $"{name}Api";

        public string AdapterClass => $"{name}{Bare(port.Name)}";

        public string Vendor => name;

        private string Field => char.ToLowerInvariant(name[0]) + name[1..];

        private static string Action(PortMethod method) => Snake(Verb(method));

        private static string Verb(PortMethod method) => GenerateAdapter.Verb(method.Name);

        private string Answer(PortMethod method) => $"{name}{Verb(method)}Response";

        private bool Keyed => acts is Acting.ByKey or Acting.Once;

        /// <summary>The send id as a key is text: a Guid's as interpolation writes it, which the culture can't change.</summary>
        private static string Text(PortParameter id, string name) => id.Clr == "System.String" ? name : $"$\"{{{name}}}\"";

        private string Unmapped(PortMethod method) => Literal($"{name}'s answer isn't mapped into {method.Result.Replace("global::", "", StringComparison.Ordinal)} yet.");

        /// <summary>Every type the files name of Levee's, .NET's and the test's, each written in full where the port's namespaces shadow it.</summary>
        public static readonly string[] Named =
        [
            "Levee.Result", "Levee.Error", "Levee.LeveeErrors", "Levee.AdapterAttribute", "Levee.AdapterSetupAttribute", "Levee.IAdapters", "Levee.SettingsAttribute",
            "Levee.SecretAttribute",
            "Levee.Http.ProviderAttribute", "Levee.Http.ProviderActionAttribute", "Levee.Http.Acts", "Levee.Http.ProviderClient", "Levee.Http.ProviderRequest",
            "System.Threading.Tasks.Task", "System.Threading.Tasks.ValueTask", "System.Threading.CancellationToken", "System.Uri", "System.InvalidOperationException",
            "System.IAsyncDisposable", "System.Func", "System.Net.Http.DelegatingHandler", "System.Net.Http.HttpRequestMessage", "System.Net.Http.HttpResponseMessage",
            "System.Net.Http.HttpMethod", "System.Net.HttpStatusCode", "System.Collections.Generic.Dictionary", "Microsoft.Extensions.DependencyInjection.IServiceCollection",
            "Microsoft.Extensions.DependencyInjection.ServiceCollection", "Microsoft.Extensions.DependencyInjection.ServiceProvider",
            "Microsoft.Extensions.Configuration.IConfiguration", "Microsoft.Extensions.Configuration.ConfigurationBuilder", "Levee.Testing.VendorWire",
            "Levee.Testing.BilledSendRecorder", "Levee.SendIdAttribute", "Levee.Landing", "Levee.Testing.OnceRecorder", "Levee.Testing.AdapterOperation", "System.Guid",
            "Levee.Http.StandInAttribute", "Levee.Http.StandInAnswer", "Levee.Http.StandInRequest", "Levee.Http.Vendor",
        ];

        /// <summary>A type of <see cref="Named"/> as the files write it: by its simple name (an attribute's without its suffix), unless it's shadowed.</summary>
        private string Q(string full)
        {
            var written = full.EndsWith("Attribute", StringComparison.Ordinal) ? full[..^"Attribute".Length] : full;
            return port.Shadowed.Contains(full) ? $"global::{written}" : written[(written.LastIndexOf('.') + 1)..];
        }

        public string Adapter()
        {
            var usings = AdapterUsings
                .Concat(acts == Acting.Once ? ["System.Net"] : [])
                .Concat(port.Namespaces.Where(n => n != adaptersNamespace))
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
            var text = new StringBuilder();
            foreach (var u in usings)
            {
                text.Append(CultureInfo.InvariantCulture, $"using {u};\n");
            }
            var (task, ct, result) = (Q("System.Threading.Tasks.Task"), Q("System.Threading.CancellationToken"), Q("Levee.Result"));
            text.Append(CultureInfo.InvariantCulture, $$"""

                namespace {{adaptersNamespace}};

                /// <summary>{{name}}'s API as {{name}} writes it: its records and its actions, read strictly, seen nowhere past this project.</summary>
                [{{Q("Levee.Http.ProviderAttribute")}}({{Literal(AdapterName)}})]
                internal sealed class {{Api}}({{Q("Levee.Http.ProviderClient")}}<{{Api}}> {{Field}})
                {
                """);
            text.Append('\n');
            text.Append(string.Join("\n", port.Methods.Select(ClientAction)));
            text.Append("}\n\n");
            foreach (var m in port.Methods)
            {
                text.Append(CultureInfo.InvariantCulture, $"internal sealed record {Answer(m)}();\n\n");
            }
            text.Append(StandIn());
            var selected = port.Selected || port.Many ? $"[{Q("Levee.AdapterAttribute")}({Literal(AdapterName)})]\n" : "";
            text.Append(CultureInfo.InvariantCulture, $$"""
                /// <summary>{{port.Name}} by {{name}}, its answers mapped into the app's own types.</summary>
                {{selected}}internal sealed class {{AdapterClass}}({{Api}} {{Field}}) : {{port.Name}}
                {
                """);
            text.Append('\n');
            text.Append(string.Join("\n", port.Methods.Select(m =>
            {
                var cancellation = m.Parameters.FirstOrDefault(p => p.Cancellation)?.Name ?? $"{ct}.None";
                var handed = Keyed ? $"{m.SendId!.Name}, {cancellation}" : cancellation;
                return $$"""
                        public async {{m.Returns}} {{m.Name}}({{string.Join(", ", m.Parameters.Select(p => $"{(p.SendId ? $"[{Q("Levee.SendIdAttribute")}] " : "")}{p.Type} {p.Name}"))}}) =>
                            (await {{Field}}.{{m.Name}}({{handed}})).Bind<{{m.Result}}>(answer =>
                                {{Q("Levee.Error")}}.Unavailable({{Q("Levee.LeveeErrors")}}.NotImplemented, {{Unmapped(m)}}));

                    """;
            })));
            text.Append("}\n\n");
            var (services, configuration) = (Q("Microsoft.Extensions.DependencyInjection.IServiceCollection"), Q("Microsoft.Extensions.Configuration.IConfiguration"));
            var (request, response) = (Q("System.Net.Http.HttpRequestMessage"), Q("System.Net.Http.HttpResponseMessage"));
            // Asked for only where the port's setting chooses this adapter, so a deployment that doesn't use the vendor sets neither.
            var (chosen, where) = port.SelectedBy is { } setting && !port.Many
                ? ($", Adapter = typeof({AdapterClass})", $", needed only wherever {setting} is {AdapterName}")
                : ("", "");
            text.Append(CultureInfo.InvariantCulture, $$"""
                /// <summary>{{name}}'s address and API key, checked with every other setting as the Host starts{{where}}.</summary>
                [{{Q("Levee.SettingsAttribute")}}({{Literal(name)}}{{chosen}})]
                internal sealed partial record {{name}}Settings({{Q("System.Uri")}} Url, [property: {{Q("Levee.SecretAttribute")}}] string Key);

                internal static class {{name}}Setup
                {
                    /// <summary>
                    /// {{name}}'s typed client, registered wherever the app composes: its address and key from {{name}}Settings, and its calls'
                    /// timeouts and retries from <c>{{name}}:Calls</c>.
                    /// </summary>
                    [{{Q("Levee.AdapterSetupAttribute")}}]
                    internal static void Add{{name}}({{services}} services, {{configuration}}? configuration)
                    {
                        services.AddTransient<{{name}}Key>();
                        services.AddLeveeProvider<{{Api}}, {{name}}Settings>(settings => settings.Url, options => configuration?.GetSection("{{name}}:Calls").Bind(options))
                            .AddHttpMessageHandler<{{name}}Key>();
                    }
                }

                internal sealed class {{name}}Key({{name}}Settings settings) : {{Q("System.Net.Http.DelegatingHandler")}}
                {
                    protected override {{task}}<{{response}}> SendAsync({{request}} request, {{ct}} cancellationToken)
                    {
                        request.Headers.Authorization = new("Bearer", settings.Key);
                        return base.SendAsync(request, cancellationToken);
                    }
                }

                """);
            return Files.Lf(text.ToString());
        }

        /// <summary>
        /// The provider's stand-in, which answers its actions in Development: each answered by what <c>dotnet levee dev --record</c>
        /// saved until the app writes its answers, and a once action's read of whether it landed answering absent.
        /// </summary>
        private string StandIn()
        {
            var (answer, request, vendor) = (Q("Levee.Http.StandInAnswer"), Q("Levee.Http.StandInRequest"), Q("Levee.Http.Vendor"));
            var members = port.Methods.Select(m =>
            {
                var member = m.Name.EndsWith("Async", StringComparison.Ordinal) ? m.Name[..^"Async".Length] : m.Name;
                var typed = $"        public {answer}<{Answer(m)}> {member}({request} request) => {vendor}.Recorded();\n";
                return acts == Acting.Once ? typed + $"\n        public {answer} {Verb(m)}Landed({request} request) => {vendor}.NotFound();\n" : typed;
            });
            return $$"""
                /// <summary>
                /// {{name}} in Development, each action answered as {{name}} would answer it, so no handler branches on the environment:
                /// Vendor.Recorded() replays what dotnet levee dev --record {{AdapterName}} saved; write the answers (a record, or a
                /// Vendor failure) as the app needs them.
                /// </summary>
                [{{Q("Levee.Http.StandInAttribute")}}(typeof({{Api}}))]
                internal sealed class {{name}}StandIn : I{{Api}}StandIn
                {

                """ + string.Join("\n", members) + "}\n\n";
        }

        /// <summary>
        /// The typed client's action for <paramref name="m"/>: a read gets, an action that acts posts, a keyed or once one keyed
        /// on the send id the port hands it, and a once one with the read of whether an earlier send landed.
        /// </summary>
        private string ClientAction(PortMethod m)
        {
            var (task, ct, result, request) = (Q("System.Threading.Tasks.Task"), Q("System.Threading.CancellationToken"), Q("Levee.Result"), Q("Levee.Http.ProviderRequest"));
            var (attribute, billing) = ($"[{Q("Levee.Http.ProviderActionAttribute")}(", $"{(billed ? ", Billed = true" : "")})]");
            if (!Keyed)
            {
                return $$"""
                        {{attribute}}{{Literal(Action(m))}}, {{Q("Levee.Http.Acts")}}.{{acts}}{{billing}}
                        public {{task}}<{{result}}<{{Answer(m)}}>> {{m.Name}}({{ct}} ct) =>
                            {{Field}}.SendAsync<{{Answer(m)}}>({{request}}.{{(acts == Acting.Reads ? "Get" : "Post")}}({{Literal(Action(m))}}), ct);

                    """;
            }
            var id = m.SendId!;
            var (sendId, landed) = ($"[{Q("Levee.SendIdAttribute")}] {id.Type} {id.Name}", $"{Verb(m)}LandedAsync");
            var send = $"{request}.Post({Literal(Action(m))}).WithIdempotencyKey({Text(id, id.Name)})";
            var action = $$"""
                    {{attribute}}{{Literal(Action(m))}}, {{Q("Levee.Http.Acts")}}.{{acts}}{{billing}}
                    public {{task}}<{{result}}<{{Answer(m)}}>> {{m.Name}}({{sendId}}, {{ct}} ct) =>
                        {{Field}}.SendAsync<{{Answer(m)}}>({{send}}, {{(acts == Acting.Once ? $"c => {landed}({id.Name}, c), " : "")}}ct);

                """;
            if (acts != Acting.Once)
            {
                return action;
            }
            var (landing, status) = ($"{Q("Levee.Landing")}<{Answer(m)}>", Q("System.Net.HttpStatusCode"));
            var path = id.Clr == "System.String" ? $"{{{Q("System.Uri")}.EscapeDataString({id.Name})}}" : $"{{{id.Name}}}";
            return action + "\n" + $$"""
                    {{attribute}}{{Literal(Action(m) + "_landed")}}, {{Q("Levee.Http.Acts")}}.Reads{{billing}}
                    public {{task}}<{{result}}<{{landing}}>> {{landed}}({{sendId}}, {{ct}} ct) =>
                        {{Field}}.SendAsync<{{landing}}>({{request}}.Get($"{{Action(m)}}/{{path}}"), reply => reply.Status switch
                        {
                            {{status}}.OK => reply.Read<{{Answer(m)}}>().Map(answer => {{Q("Levee.Landing")}}.Of(answer)),
                            {{status}}.NotFound => {{landing}}.Absent,
                            _ => {{landing}}.Unknown,
                        }, ct);

                """;
        }

        public string Test()
        {
            var usings = TestUsings
                .Concat(port.Many || billed || acts == Acting.Once ? ["Levee"] : [])
                .Concat(xunitImported ? [] : ["Xunit"])
                .Concat(port.Namespaces)
                .Append(adaptersNamespace)
                .Where(n => n.Length > 0 && n != testsNamespace)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(n => n.StartsWith("System", StringComparison.Ordinal) ? 0 : 1).ThenBy(n => n, StringComparer.Ordinal);
            var resolve = port.Many
                ? $"GetRequiredService<{Q("Levee.IAdapters")}<{port.Name}>>().Get({Literal(AdapterName)})"
                : $"GetRequiredService<{port.Name}>()";
            var selection = port.SelectedBy is { } setting ? $"\n            [{Literal(setting)}] = {Literal(AdapterName)}," : "";
            var (task, ct, provider) = (Q("System.Threading.Tasks.Task"), Q("System.Threading.CancellationToken"), Q("Microsoft.Extensions.DependencyInjection.ServiceProvider"));
            var text = new StringBuilder();
            foreach (var u in usings)
            {
                text.Append(CultureInfo.InvariantCulture, $"using {u};\n");
            }
            text.Append(CultureInfo.InvariantCulture, $$"""

                namespace {{testsNamespace}};

                /// <summary>
                /// {{port.Name}} through its {{name}} adapter, as the app composes it, over a fake of {{name}}'s wire: everything above the
                /// wire (the typed client, its retries, its reading of {{name}}'s answers, the adapter's mapping) is what runs in production.
                /// </summary>
                public sealed class {{name}}Tests : {{Q("System.IAsyncDisposable")}}
                {
                    private readonly {{provider}} _services;

                    // Each send takes the next answer queued here, in order, and is kept to assert; a send with none left is thrown.
                    private readonly {{Q("Levee.Testing.VendorWire")}} _wire;
                {{(billed ? $"\n    // What Levee recorded of each billed send: in memory, where the app's database keeps it.\n    private readonly {Q("Levee.Testing.BilledSendRecorder")} _billed;\n" : "")}}{{(acts == Acting.Once ? $"\n    // Each once marker, in memory, where the app's database keeps it.\n    private readonly {Q("Levee.Testing.OnceRecorder")} _once;\n" : "")}}
                    public {{name}}Tests()
                    {
                        var configuration = new {{Q("Microsoft.Extensions.Configuration.ConfigurationBuilder")}}().AddInMemoryCollection(new {{Q("System.Collections.Generic.Dictionary")}}<string, string?>
                        {{{selection}}
                            ["{{name}}:Url"] = "https://{{AdapterName.Replace('_', '-')}}.test/",
                            ["{{name}}:Key"] = "key-1",
                            ["{{name}}:Calls:RetryDelay"] = "00:00:00",{{(acts == Acting.Once ? $"\n            // A send again waits it out from the first's hand-off: long enough that the one asked right after lands inside it on a\n            // loaded machine, short enough to wait out.\n            [\"{name}:Calls:TotalTimeout\"] = \"00:00:02\",\n            [\"{name}:Calls:AttemptTimeout\"] = \"00:00:02\"," : "")}}
                        }).Build();
                        var services = new {{Q("Microsoft.Extensions.DependencyInjection.ServiceCollection")}}().AddLogging();
                        // On its own line, so the wire's receiver is a ServiceCollection before the build has generated AddLeveeOperations.
                        services.AddLeveeOperations(configuration);
                        _wire = services.AddLeveeVendorWire({{Literal(AdapterName)}});{{(billed ? "\n        _billed = services.AddLeveeBilledSendRecorder();" : "")}}{{(acts == Acting.Once ? "\n        _once = services.AddLeveeOnceRecorder();" : "")}}
                        _services = services.BuildServiceProvider();
                    }

                    private static {{ct}} Ct => TestContext.Current.CancellationToken;

                    public {{Q("System.Threading.Tasks.ValueTask")}} DisposeAsync() => _services.DisposeAsync();

                    private async {{task}}<T> AskAsync<T>({{Q("System.Func")}}<{{port.Name}}, {{task}}<T>> ask)
                    {
                        await using var scope = _services.CreateAsyncScope();
                        return await ask(scope.ServiceProvider.{{resolve}});
                    }

                    private static T Unwritten<T>(string what) => throw new {{Q("System.InvalidOperationException")}}($"Write {what}.");

                """);
            text.Append('\n');
            text.Append(string.Join("\n", port.Methods.Select(Facts)));
            text.Append("}\n");
            return Files.Lf(text.ToString());
        }

        /// <summary>
        /// A read sent as a test sends it; an action that acts inside <c>AdapterOperation.Enter()</c>, as an External operation's
        /// handler sends it, under a send id where it keys; a once one's resend after no answer, too, which takes its landed
        /// read's 404 for none.
        /// </summary>
        private string Facts(PortMethod m)
        {
            var (task, status, method) = (Q("System.Threading.Tasks.Task"), Q("System.Net.HttpStatusCode"), Q("System.Net.Http.HttpMethod"));
            var id = Keyed ? m.SendId : null;
            var arguments = string.Join(", ", m.Parameters.Select(p => p.Cancellation ? "Ct" : p == id ? "sendId" : "default!"));
            var ask = $"await AskAsync(port => port.{m.Name}({arguments}){(m.ValueTask ? ".AsTask()" : "")})";
            var sendId = id is null ? "" : $"\n        var sendId = {(id.Clr == "System.String" ? "\"send-1\"" : $"{Q("System.Guid")}.CreateVersion7()")};";
            var enter = acts == Acting.Reads ? ""
                : $"\n        // Sent from an External operation's handler, as production sends it.\n        using var handler = {Q("Levee.Testing.AdapterOperation")}.Enter();";
            var asserted = (acts == Acting.ByKey ? $"\n        Assert.Equal({Text(id!, "sendId")}, sent.SendId);" : "")
                + (billed ? "\n        Assert.Equal(BilledOutcome.Answered, Assert.Single(_billed.Sends).Outcome);" : "")
                + (acts == Acting.Once ? $"\n        var mark = Assert.Single(_once.Marks);\n        Assert.Equal(({Text(id!, "sendId")}, \"landed\"), (mark.Key, mark.State));" : "");
            var acted = $$"""
                    [Fact]
                    public async {{task}} {{Verb(m)}}_answers_what_{{name}}_answered()
                    {
                        // The answer as {{name}}'s documentation shows it, for the arguments below, and what it means in the app's own type:
                        // red until both are written and the adapter maps the one to the other.
                        _wire.AnswersJson({{status}}.OK, "{}");
                        {{m.Result}} expected = Unwritten<{{m.Result}}>({{Literal($"the {m.Result.Replace("global::", "", StringComparison.Ordinal)} {name}'s answer above means")}});{{sendId}}{{enter}}

                        var answered = {{ask}};

                        Assert.True(answered.IsSuccess, answered.Error?.Message);
                        Assert.Equal(expected, answered.Value);
                        var sent = Assert.Single(_wire.Sent);
                        Assert.Equal(({{method}}.{{(acts == Acting.Reads ? "Get" : "Post")}}, {{Literal(Action(m))}}), (sent.Method, sent.Path));
                        Assert.True(sent.Carries("Authorization", "Bearer key-1"));{{asserted}}
                    }

                """;
            if (acts != Acting.Once)
            {
                return acted;
            }
            var path = $"$\"{Action(m)}/{{sendId}}\"";
            return acted + "\n" + $$"""
                    [Fact]
                    public async {{task}} {{Verb(m)}}_unanswered_is_sent_again_only_once_its_read_finds_none()
                    {
                        // An unanswered send may have landed, so the next reads first: a 404 there is none, as the landed read takes it. The
                        // first may still reach {{name}} until the call's whole timeout has passed since it was handed over: only then is it sent again.
                        _wire.Answers({{status}}.ServiceUnavailable).Answers({{status}}.NotFound).Answers({{status}}.NotFound).AnswersJson({{status}}.OK, "{}");{{sendId}}{{enter}}

                        var unanswered = {{ask}};
                        var early = {{ask}};
                        await {{task}}.Delay({{Q("System.TimeSpan")}}.FromSeconds(2.1), Ct);
                        var resent = {{ask}};

                        Assert.False(unanswered.IsSuccess);
                        Assert.Equal({{Q("Levee.LeveeErrors")}}.EffectInFlight, early.Error?.Code);
                        Assert.True(resent.IsSuccess, resent.Error?.Message);
                        Assert.Equal([({{method}}.Post, {{Literal(Action(m))}}), ({{method}}.Get, {{path}}), ({{method}}.Get, {{path}}), ({{method}}.Post, {{Literal(Action(m))}})],
                            _wire.Sent.Select(s => (s.Method, s.Path)));
                        Assert.Equal("landed", Assert.Single(_once.Marks).State);
                    }

                """;
        }

        /// <param name="placeholder">Where <see cref="Placeholder"/> stands as the vendor's address in the one Host's appsettings.json.</param>
        public IEnumerable<string> Left(string file, bool tested, AddressPlaceholder placeholder)
        {
            yield return $"{Api} ({file}): each action's request (its method, path and query) and its answer's members, as {name} documents them, "
                + "and Naming if they aren't camelCase; an answer it documents beyond 2xx (a 404, a refusal) is read with SendAsync's reply overload.";
            foreach (var m in port.Methods)
            {
                yield return $"{AdapterClass}.{m.Name}: what {port.Name}'s arguments send {name}, and its answer mapped into {m.Result}; "
                    + $"an answer {m.Result} can't hold is {name} breaking its contract (Error.Conflict(LeveeErrors.ProviderUnexpectedResponse, ...)).";
            }
            switch (acts)
            {
                case Acting.Idempotently:
                    yield return $"That each of {Api}'s actions lands {name} in the same state however often it's sent; one that doesn't is Acts.ByKey or Acts.Once.";
                    break;
                case Acting.ByKey:
                    yield return $"Where {name} reads each action's key, if not the Idempotency-Key header (KeyHeader, KeyQuery or KeyMember).";
                    break;
                case Acting.Once:
                    foreach (var m in port.Methods)
                    {
                        yield return $"{Api}.{Verb(m)}LandedAsync: how {name} finds a send by its send id; a 404 is none (Landing<T>.Absent, sent again) only where "
                            + $"{name} documents that read as complete, and Landing<T>.Unknown otherwise.";
                    }
                    break;
            }
            if (acts != Acting.Reads)
            {
                var m = port.Methods[0];
                yield return $"Whether an action delivers to a person or another system (a mail, a text, a webhook): if it does, [Delivers(DeliveryChannel.<YourChannel>)] "
                    + $"beside its [ProviderAction], the body it posts a record of {name}'s, its member taken out of {name}StandIn (a delivery is captured, never stood in), "
                    + $"and its capture in {name}Setup, services.AddLeveeDelivery<{Api}, <YourBody>, {Answer(m)}>(nameof({Api}.{m.Name}), body => new DevDelivery([body.<YourRecipient>]), "
                    + $"body => new {Answer(m)}(...)), every type argument written.";
            }
            yield return $"{name}Key: how {name} authenticates, if not with a bearer key.";
            yield return $"{name}:Url and {name}:Key, {(port.SelectedBy is { } s && !port.Many ? $"wherever {s} is {AdapterName}" : "in each deployment")}: the address "
                + $"{name}'s documentation gives{placeholder switch
                {
                    AddressPlaceholder.Planned => $", for the placeholder --write writes in the Host's appsettings.json ({Placeholder}, which resolves nowhere)",
                    AddressPlaceholder.Written => $", for the placeholder written in the Host's appsettings.json ({Placeholder}, which resolves nowhere)",
                    AddressPlaceholder.There => $", for the placeholder the Host's appsettings.json holds ({Placeholder}, which resolves nowhere)",
                    _ => "",
                }}; the key in the environment "
                + $"({name}__Key) or the secret store the configuration reads, in Development with dotnet user-secrets, never a committed appsettings file (LEVEE037); "
                + $"{name}:Calls tunes its timeouts and retries.";
            if (!billed)
            {
                yield return $"Whether {name} bills each call: if it does, Billed = true on its actions (--billed writes it).";
            }
            if (tested)
            {
                yield return $"{name}Tests: the arguments each asks with, {name}'s answer to them, and the value that answer means (expected); each is red until both are written and the mapping makes the one the other.";
            }
        }
    }
}
