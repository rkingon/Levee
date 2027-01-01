using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>A send id is made where the send is decided, and carried as made through every method to the key (LEVEE130).</summary>
public sealed class SendIdTests
{
    private static readonly MetadataReference Http = MetadataReference.CreateFromFile(typeof(Levee.Http.ProviderClient<>).Assembly.Location);

    private const string Usings = "using System;\nusing System.Threading;\nusing System.Threading.Tasks;\nusing Levee;\n";

    private static async Task<MetadataReference> Contracts() => (await Probe.CompileAsync("Contracts", Usings + """
        namespace App;
        public sealed record Envelope(string SendId);
        [Operation("mail.send", "member", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
        public sealed record SendMail(Guid Note, string SendId, Envelope Envelope) : IOperation<Unit>;
        """, "App.Contracts", GeneratorTests.Levee)).Reference();

    private static async Task<Probe.Output> Application(string port, string handler, params MetadataReference[] others) =>
        await Probe.CompileAsync("Application", Usings + $$"""
            namespace App;
            [Port]
            public interface IMailer
            {
                Task<Result<Unit>> SendAsync(string to, {{port}} string sendId, CancellationToken ct);
            }
            internal sealed class SendMailHandler(IMailer mailer) : IOperationHandler<SendMail, Unit>
            {
                {{handler}}
            }
            """, "App.Application", [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, await Contracts(), .. others]);

    private static IEnumerable<string> Made(Probe.Output output) =>
        output.Errors.Where(d => d.Id == "LEVEE130").Select(d => d.GetMessage(CultureInfo.InvariantCulture));

    [Theory]
    [InlineData("mailer.SendAsync(\"ada\", operation.SendId, ct)")]
    [InlineData("mailer.SendAsync(\"ada\", operation.Envelope.SendId, ct)")]
    [InlineData("mailer.SendAsync(\"ada\", sendId: operation.SendId, ct: ct)")]
    public async Task A_handler_passes_a_member_of_its_operation(string send)
    {
        var output = await Application("[SendId]",
            $"public Task<Result<Unit>> HandleAsync(SendMail operation, OperationContext context, CancellationToken ct) => {send};");

        Assert.Empty(output.Errors);
    }

    /// <summary>A Guid's text is the same each run, so an app whose operation carries one needn't change its contract to send it.</summary>
    [Theory]
    [InlineData("operation.Note.ToString()")]
    [InlineData("operation.Note.ToString(\"N\")")]
    [InlineData("operation.Note.ToString(\"D\", System.Globalization.CultureInfo.InvariantCulture)")]
    [InlineData("$\"{operation.Note}\"")]
    [InlineData("$\"{operation.Note:N}\"")]
    public async Task A_guid_is_passed_as_its_text(string passed)
    {
        var handler = await Application("[SendId]",
            $"public Task<Result<Unit>> HandleAsync(SendMail operation, OperationContext context, CancellationToken ct) => mailer.SendAsync(\"ada\", {passed}, ct);");
        var helper = await Application("[SendId]", $$"""
            public Task<Result<Unit>> HandleAsync(SendMail operation, OperationContext context, CancellationToken ct) => Mail("ada", operation.Note, ct);

            private Task<Result<Unit>> Mail(string to, [SendId] Guid id, CancellationToken ct) => mailer.SendAsync(to, {{passed.Replace("operation.Note", "id", StringComparison.Ordinal)}}, ct);
            """);

        Assert.Empty(handler.Errors);
        Assert.Empty(helper.Errors);
    }

    [Theory]
    [InlineData("$\"{id}:1\"")]
    [InlineData("$\"{id,40}\"")]
    [InlineData("id.ToString(to)")]
    [InlineData("id.ToString().Trim()")]
    [InlineData("other.ToString()")]
    [InlineData("at.ToString()")]
    [InlineData("$\"{at}\"")]
    [InlineData("Guid.NewGuid().ToString()")]
    public async Task What_isnt_a_handed_guids_text_alone_is_refused(string passed)
    {
        var output = await Application("[SendId]", $$"""
            public Task<Result<Unit>> HandleAsync(SendMail operation, OperationContext context, CancellationToken ct) => Mail("ada", operation.Note, context.Now, operation.Note, ct);

            private Task<Result<Unit>> Mail(string to, [SendId] Guid id, [SendId] DateTimeOffset at, Guid other, CancellationToken ct) => mailer.SendAsync(to, {{passed}}, ct);
            """);

        Assert.Contains(Made(output), m => m.StartsWith($"SendMailHandler.Mail passes {passed} as IMailer.SendAsync's send id sendId", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Box.Guid", "id.ToString()")]
    [InlineData("Box.Guid", "$\"{id}\"")]
    [InlineData("System.Guid<int>", "id.ToString()")]
    public async Task Another_type_named_guid_is_refused(string type, string passed)
    {
        var lookalikes = await Probe.CompileAsync("Contracts", "namespace System { public sealed class Box { public sealed class Guid; } public sealed class Guid<T>; }", "Lookalikes", GeneratorTests.Levee);
        var output = await Application("[SendId]", $$"""
            public Task<Result<Unit>> HandleAsync(SendMail operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);

            private Task<Result<Unit>> Mail(string to, [SendId] {{type}} id, CancellationToken ct) => mailer.SendAsync(to, {{passed}}, ct);
            """, lookalikes.Reference());

        Assert.Contains(Made(output), m => m.StartsWith($"SendMailHandler.Mail passes {passed} as", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_guid_written_before_its_text_is_passed_is_refused()
    {
        var output = await Application("[SendId]", """
            public Task<Result<Unit>> HandleAsync(SendMail operation, OperationContext context, CancellationToken ct) => Mail("ada", operation.Note, ct);

            private Task<Result<Unit>> Mail(string to, [SendId] Guid id, CancellationToken ct)
            {
                id = Guid.NewGuid();
                return mailer.SendAsync(to, id.ToString(), ct);
            }
            """);

        Assert.StartsWith("SendMailHandler.Mail passes on its send id id, which it writes", Assert.Single(Made(output)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("mailer.SendAsync(\"ada\", $\"note-posted:{operation.Note}\", ct)", "$\"note-posted:{operation.Note}\"")]
    [InlineData("mailer.SendAsync(\"ada\", \"note:\" + operation.SendId, ct)", "\"note:\" + operation.SendId")]
    [InlineData("mailer.SendAsync(\"ada\", operation.SendId.Trim(), ct)", "operation.SendId.Trim()")]
    [InlineData("mailer.SendAsync(\"ada\", context.NewId().ToString(), ct)", "context.NewId().ToString()")]
    [InlineData("mailer.SendAsync(\"ada\", \"once\", ct)", "\"once\"")]
    public async Task A_send_id_made_in_the_handler_that_sends_is_refused(string send, string made)
    {
        var output = await Application("[SendId]",
            $"public Task<Result<Unit>> HandleAsync(SendMail operation, OperationContext context, CancellationToken ct) => {send};");

        var refused = Assert.Single(Made(output));
        Assert.StartsWith($"SendMailHandler.HandleAsync passes {made} as IMailer.SendAsync's send id sendId, made in the handler that sends", refused, StringComparison.Ordinal);
        Assert.Contains("Fix: carry it in SendMail, made by the operation that decides to send, and pass operation.<YourSendId>", refused, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_send_id_kept_in_a_local_is_made_there()
    {
        var output = await Application("[SendId]", """
            public Task<Result<Unit>> HandleAsync(SendMail operation, OperationContext context, CancellationToken ct)
            {
                var id = operation.SendId;
                return mailer.SendAsync("ada", id, ct);
            }
            """);

        Assert.StartsWith("SendMailHandler.HandleAsync passes id as IMailer.SendAsync's send id sendId, made in the handler", Assert.Single(Made(output)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_port_parameter_not_marked_holds_nothing_in_Application()
    {
        var output = await Application("",
            "public Task<Result<Unit>> HandleAsync(SendMail operation, OperationContext context, CancellationToken ct) => mailer.SendAsync(\"ada\", $\"note-posted:{operation.Note}\", ct);");

        Assert.Empty(output.Errors);
    }

    [Fact]
    public async Task A_helper_in_Application_passes_on_the_send_id_it_marks()
    {
        var output = await Application("[SendId]", """
            public Task<Result<Unit>> HandleAsync(SendMail operation, OperationContext context, CancellationToken ct) => Mail("ada", operation.SendId, ct);

            private Task<Result<Unit>> Mail(string to, [SendId] string sendId, CancellationToken ct) => mailer.SendAsync(to, sendId, ct);
            """);

        Assert.Empty(output.Errors);
    }

    [Fact]
    public async Task A_helper_in_Application_that_doesnt_mark_its_send_id_is_refused()
    {
        var output = await Application("[SendId]", """
            public Task<Result<Unit>> HandleAsync(SendMail operation, OperationContext context, CancellationToken ct) => Mail("ada", operation.SendId, ct);

            private Task<Result<Unit>> Mail(string to, string key, CancellationToken ct) => mailer.SendAsync(to, key, ct);
            """);

        var refused = Assert.Single(Made(output));
        Assert.StartsWith("SendMailHandler.Mail passes key as IMailer.SendAsync's send id sendId, and it isn't one SendMailHandler.Mail was handed", refused, StringComparison.Ordinal);
        Assert.Contains("Fix: take it as a parameter marked as one, [SendId] string key, and pass it on as handed (a Guid as its text, <yourSendId>.ToString(), where text is taken), never written", refused, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("sendId = sendId.Trim();\nreturn mailer.SendAsync(to, sendId, ct);", "sendId", "writes")]
    [InlineData("Fresh(ref sendId);\nreturn mailer.SendAsync(to, sendId, ct);\nstatic void Fresh(ref string id) => id = Guid.NewGuid().ToString();", "sendId", "writes")]
    [InlineData("Fresh(out sendId);\nreturn mailer.SendAsync(to, sendId, ct);\nstatic void Fresh(out string id) => id = Guid.NewGuid().ToString();", "sendId", "writes")]
    public async Task A_helper_that_rewrites_the_send_id_it_passes_on_is_refused(string body, string parameter, string how)
    {
        var output = await Application("[SendId]", $$"""
            public Task<Result<Unit>> HandleAsync(SendMail operation, OperationContext context, CancellationToken ct) => Mail("ada", operation.SendId, ct);

            private Task<Result<Unit>> Mail(string to, [SendId] string sendId, CancellationToken ct)
            {
                {{body}}
            }
            """);

        Assert.StartsWith($"SendMailHandler.Mail passes on its send id {parameter}, which it {how}", Assert.Single(Made(output)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_helper_that_takes_the_send_id_by_ref_is_refused()
    {
        var output = await Application("[SendId]", """
            public Task<Result<Unit>> HandleAsync(SendMail operation, OperationContext context, CancellationToken ct)
            {
                var id = operation.SendId;
                return Mail("ada", ref id, ct);
            }

            private Task<Result<Unit>> Mail(string to, [SendId] ref string sendId, CancellationToken ct) => mailer.SendAsync(to, sendId, ct);
            """);

        var refused = Made(output).ToList();
        Assert.Contains(refused, m => m.StartsWith("SendMailHandler.Mail passes on its send id sendId, which it takes by ref", StringComparison.Ordinal));
        Assert.Contains(refused, m => m.StartsWith("SendMailHandler.HandleAsync passes id as SendMailHandler.Mail's send id sendId, made in the handler", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_handler_that_rewrites_its_operation_passes_on_no_send_id_it_was_handed()
    {
        var output = await Application("[SendId]", """
            public Task<Result<Unit>> HandleAsync(SendMail operation, OperationContext context, CancellationToken ct)
            {
                operation = operation with { SendId = Guid.NewGuid().ToString() };
                return mailer.SendAsync("ada", operation.SendId, ct);
            }
            """);

        Assert.StartsWith("SendMailHandler.HandleAsync passes operation.SendId as IMailer.SendAsync's send id sendId, made in the handler that sends", Assert.Single(Made(output)),
            StringComparison.Ordinal);
    }

    private static async Task<MetadataReference> Payments(string mark) => (await Probe.CompileAsync("Application", Usings + $$"""
        namespace App;
        [Port]
        public interface IPayments
        {
            Task<Result<Unit>> ChargeAsync(decimal amount, {{mark}} string sendId, CancellationToken ct);
        }
        """, "App.Application", GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration)).Reference();

    /// <summary>The two-method shape: the port's adapter forwards to the typed client's keyed action, each its own method.</summary>
    private static async Task<Probe.Output> Adapter(string mark, string adapter, string action = "[SendId] string sendId") =>
        await Probe.CompileAsync("Adapter", Usings + $$"""
            using Levee.Http;
            using App;
            namespace App.Adapters;
            [Provider("acme", Dev = DevUses.Sandbox)]
            internal sealed class AcmeApi(ProviderClient<AcmeApi> acme)
            {
                [ProviderAction("charges.create", Acts.ByKey)]
                public Task<Result<Unit>> ChargeAsync(decimal amount, {{action}}, CancellationToken ct) =>
                    acme.SendAsync<Unit>(ProviderRequest.Post("charges").WithIdempotencyKey(sendId), ct);
            }
            internal sealed class AcmePayments(AcmeApi acme) : IPayments
            {
                {{adapter}}
            }
            """, "App.Adapters", GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, Http, await Payments(mark));

    [Theory]
    [InlineData("public Task<Result<Unit>> ChargeAsync(decimal amount, string sendId, CancellationToken ct) => acme.ChargeAsync(amount, sendId, ct);")]
    [InlineData("Task<Result<Unit>> IPayments.ChargeAsync(decimal amount, string sendId, CancellationToken ct) => acme.ChargeAsync(amount, sendId, ct);")]
    [InlineData("""
        public Task<Result<Unit>> ChargeAsync(decimal amount, string sendId, CancellationToken ct) => Charge(amount, sendId, ct);

        private Task<Result<Unit>> Charge(decimal amount, [SendId] string id, CancellationToken ct) => acme.ChargeAsync(amount, id, ct);
        """)]
    public async Task An_adapter_forwards_the_send_id_its_port_marks(string adapter)
    {
        var output = await Adapter("[SendId]", adapter);

        Assert.Empty(output.Errors);
    }

    [Fact]
    public async Task An_adapter_whose_port_doesnt_mark_the_send_id_is_refused()
    {
        var output = await Adapter("",
            "public Task<Result<Unit>> ChargeAsync(decimal amount, string sendId, CancellationToken ct) => acme.ChargeAsync(amount, sendId, ct);");

        var refused = Assert.Single(Made(output));
        Assert.StartsWith("AcmePayments.ChargeAsync passes on sendId as AcmeApi.ChargeAsync's send id sendId, and AcmePayments.ChargeAsync implements IPayments.ChargeAsync, which doesn't mark sendId",
            refused, StringComparison.Ordinal);
        Assert.Contains("Fix: mark it on the port's method, [SendId] string sendId on IPayments.ChargeAsync", refused, StringComparison.Ordinal);
    }

    /// <summary>
    /// The port's callers are Application's, held by the port's mark alone: the adapter's own mark on its implementation
    /// reaches none of them, so it's no send id handed.
    /// </summary>
    [Theory]
    [InlineData("public Task<Result<Unit>> ChargeAsync(decimal amount, [SendId] string sendId, CancellationToken ct) => acme.ChargeAsync(amount, sendId, ct);")]
    [InlineData("Task<Result<Unit>> IPayments.ChargeAsync(decimal amount, [SendId] string sendId, CancellationToken ct) => acme.ChargeAsync(amount, sendId, ct);")]
    public async Task An_adapter_that_marks_the_send_id_its_port_doesnt_is_refused_and_passes_once_the_port_marks_it(string adapter)
    {
        var unmarked = await Adapter("", adapter);
        var marked = await Adapter("[SendId]", adapter);

        var refused = Assert.Single(Made(unmarked));
        Assert.Contains("implements IPayments.ChargeAsync, which doesn't mark sendId", refused, StringComparison.Ordinal);
        Assert.Contains("Fix: mark it on the port's method, [SendId] string sendId on IPayments.ChargeAsync", refused, StringComparison.Ordinal);
        Assert.Empty(marked.Errors);
    }

    /// <summary>A typed client that is the port's adapter itself: its key's mark holds the port's callers only if the port marks it too.</summary>
    [Theory]
    [InlineData("", true)]
    [InlineData("[SendId]", false)]
    public async Task A_keyed_action_implementing_a_port_keys_on_a_send_id_only_the_port_marks(string mark, bool fires)
    {
        var output = await Probe.CompileAsync("Adapter", Usings + """
            using Levee.Http;
            using App;
            namespace App.Adapters;
            [Provider("acme", Dev = DevUses.Sandbox)]
            internal sealed class AcmeApi(ProviderClient<AcmeApi> acme) : IPayments
            {
                [ProviderAction("charges.create", Acts.ByKey)]
                public Task<Result<Unit>> ChargeAsync(decimal amount, [SendId] string sendId, CancellationToken ct) =>
                    acme.SendAsync<Unit>(ProviderRequest.Post("charges").WithIdempotencyKey(sendId), ct);
            }
            """, "App.Adapters", GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, Http, await Payments(mark));

        Assert.Equal(fires, output.Errors.Any(d => d.Id == "LEVEE023" && d.GetMessage(CultureInfo.InvariantCulture).Contains("which reads no parameter marked as a send id", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("Func<string, string, CancellationToken, Task<Result<Unit>>> send = mailer.SendAsync;", "IMailer.SendAsync")]
    [InlineData("var send = new Func<string, string, CancellationToken, Task<Result<Unit>>>(mailer.SendAsync);", "IMailer.SendAsync")]
    [InlineData("Func<string, string, CancellationToken, Task<Result<Unit>>> send = (string to, [SendId] string id, CancellationToken c) => mailer.SendAsync(to, id, c);", "a lambda")]
    public async Task A_send_id_made_a_delegate_that_doesnt_mark_it_is_refused(string made, string what)
    {
        var output = await Application("[SendId]", $$"""
            public Task<Result<Unit>> HandleAsync(SendMail operation, OperationContext context, CancellationToken ct)
            {
                {{made}}
                return send("ada", Guid.NewGuid().ToString(), ct);
            }
            """);

        var refused = Assert.Single(Made(output));
        Assert.StartsWith($"SendMailHandler.HandleAsync makes {what} a Func<string, string, CancellationToken, Task<Result<Unit>>>, whose parameter ", refused, StringComparison.Ordinal);
        Assert.Contains("Fix: call ", refused, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_send_id_made_a_delegate_is_refused_and_its_fix_pasted_builds_clean()
    {
        const string Handler = """
            {0}
            public Task<Result<Unit>> HandleAsync(SendMail operation, OperationContext context, CancellationToken ct)
            {
                {1} send = mailer.SendAsync;
                return send("ada", operation.SendId, ct);
            }
            """;
        var output = await Application("[SendId]", Handler.Replace("{0}", "", StringComparison.Ordinal)
            .Replace("{1}", "Func<string, string, CancellationToken, Task<Result<Unit>>>", StringComparison.Ordinal));

        var refused = Assert.Single(Made(output));
        Assert.StartsWith("SendMailHandler.HandleAsync makes IMailer.SendAsync a Func<string, string, CancellationToken, Task<Result<Unit>>>, whose parameter sendId isn't marked as a send id",
            refused, StringComparison.Ordinal);
        var pasted = Regex.Match(refused, @"declare a delegate that marks it, (?<code>delegate .+?\);)").Groups["code"].Value;
        Assert.Equal("delegate Task<Result<Unit>> <YourSender>(string to, [SendId] string sendId, CancellationToken ct);", pasted);
        Assert.Empty((await Application("[SendId]", Handler.Replace("{0}", pasted.Replace("<YourSender>", "Sender", StringComparison.Ordinal), StringComparison.Ordinal)
            .Replace("{1}", "Sender", StringComparison.Ordinal))).Errors);
    }

    [Fact]
    public async Task A_method_that_marks_no_send_id_is_made_a_delegate_freely()
    {
        var output = await Application("", """
            public Task<Result<Unit>> HandleAsync(SendMail operation, OperationContext context, CancellationToken ct)
            {
                Func<string, string, CancellationToken, Task<Result<Unit>>> send = mailer.SendAsync;
                return send("ada", Guid.NewGuid().ToString(), ct);
            }
            """);

        Assert.Empty(output.Errors);
    }

    [Theory]
    [InlineData("acme.ChargeAsync(amount, $\"{sendId}-charge\", ct)", "$\"{sendId}-charge\"")]
    [InlineData("acme.ChargeAsync(amount, Guid.NewGuid().ToString(), ct)", "Guid.NewGuid().ToString()")]
    [InlineData("acme.ChargeAsync(amount, sendId.ToUpperInvariant(), ct)", "sendId.ToUpperInvariant()")]
    public async Task An_adapter_that_makes_a_send_id_while_forwarding_is_refused(string forward, string made)
    {
        var output = await Adapter("[SendId]", $"public Task<Result<Unit>> ChargeAsync(decimal amount, string sendId, CancellationToken ct) => {forward};");

        Assert.StartsWith($"AcmePayments.ChargeAsync passes {made} as AcmeApi.ChargeAsync's send id sendId", Assert.Single(Made(output)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_adapters_helper_that_doesnt_mark_its_send_id_is_refused_and_its_fix_pasted_builds_clean()
    {
        const string Helper = """
            public Task<Result<Unit>> ChargeAsync(decimal amount, string sendId, CancellationToken ct) => Charge(amount, sendId, ct);

            private Task<Result<Unit>> Charge(decimal amount, {0}, CancellationToken ct) => acme.ChargeAsync(amount, id, ct);
            """;
        var output = await Adapter("[SendId]", Helper.Replace("{0}", "string id", StringComparison.Ordinal));

        var refused = Assert.Single(Made(output));
        Assert.StartsWith("AcmePayments.Charge passes id as AcmeApi.ChargeAsync's send id sendId, and it isn't one", refused, StringComparison.Ordinal);
        var pasted = Regex.Match(refused, @"Fix: take it as a parameter marked as one, (?<code>\[SendId\] string id),").Groups["code"].Value;
        Assert.Empty((await Adapter("[SendId]", Helper.Replace("{0}", pasted, StringComparison.Ordinal))).Errors);
    }

    [Fact]
    public async Task An_adapters_helper_that_rewrites_its_send_id_is_refused()
    {
        var output = await Adapter("[SendId]", """
            public Task<Result<Unit>> ChargeAsync(decimal amount, string sendId, CancellationToken ct) => Charge(amount, sendId, ct);

            private Task<Result<Unit>> Charge(decimal amount, [SendId] string id, CancellationToken ct)
            {
                id = id.ToUpperInvariant();
                return acme.ChargeAsync(amount, id, ct);
            }
            """);

        Assert.StartsWith("AcmePayments.Charge passes on its send id id, which it writes", Assert.Single(Made(output)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_adapter_rewriting_the_send_id_its_port_marks_is_refused()
    {
        var output = await Adapter("[SendId]", """
            public Task<Result<Unit>> ChargeAsync(decimal amount, string sendId, CancellationToken ct)
            {
                sendId += "-again";
                return acme.ChargeAsync(amount, sendId, ct);
            }
            """);

        Assert.StartsWith("AcmePayments.ChargeAsync passes on its send id sendId, which it writes", Assert.Single(Made(output)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_keyed_actions_key_reads_a_parameter_marked_as_a_send_id()
    {
        var output = await Adapter("[SendId]",
            "public Task<Result<Unit>> ChargeAsync(decimal amount, string sendId, CancellationToken ct) => acme.ChargeAsync(amount, sendId, ct);",
            action: "string sendId");

        var refused = Assert.Single(output.Errors, d => d.Id == "LEVEE023").GetMessage(CultureInfo.InvariantCulture);
        Assert.StartsWith("AcmeApi.ChargeAsync sends an idempotency key made of sendId, which reads no parameter marked as a send id", refused, StringComparison.Ordinal);
        Assert.Contains("Fix: mark the parameter the key is made of, [SendId] string sendId, and the port's the adapter passes it from", refused, StringComparison.Ordinal);
        var pasted = Regex.Match(refused, @"Fix: mark the parameter the key is made of, (?<code>\[SendId\] string sendId),").Groups["code"].Value;
        Assert.Empty((await Adapter("[SendId]",
            "public Task<Result<Unit>> ChargeAsync(decimal amount, string sendId, CancellationToken ct) => acme.ChargeAsync(amount, sendId, ct);", action: pasted)).Errors);
    }
}
