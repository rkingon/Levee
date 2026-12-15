using System.Net;
using Levee.Generated;
using Levee.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Levee.Tests;

/// <summary>A vendor of deliveries, as an app declares one: each send captured in Development, never sent.</summary>
[Provider("mail", Dev = DevUses.StandIn)]
internal sealed class Mailer(ProviderClient<Mailer> mail)
{
    [ProviderAction("messages.send", Acts.ByKey), Delivers(DeliveryChannel.Email)]
    public Task<Result<Unit>> SendAsync(MailMessage message, string key, CancellationToken ct) =>
        mail.SendAsync<Unit>(ProviderRequest.Post("messages", message).WithIdempotencyKey(key), ct);

    [ProviderAction("texts.send", Acts.ByKey), Delivers(DeliveryChannel.Sms)]
    public Task<Result<TextSent>> TextAsync(TextMessage text, string key, CancellationToken ct) =>
        mail.SendAsync<TextSent>(ProviderRequest.Post("texts", text).WithIdempotencyKey(key), ct);

    [ProviderAction("pushes.send", Acts.ByKey), Delivers(DeliveryChannel.Push)]
    public Task<Result<Unit>> PushAsync(MailMessage message, string key, CancellationToken ct) =>
        mail.SendAsync<Unit>(ProviderRequest.Post("pushes", message).WithIdempotencyKey(key), ct);

    public int SdkCalls;

    [ProviderAction("faxes.send", Acts.ByKey), Delivers(DeliveryChannel.Other)]
    public Task<Result<Unit>> FaxAsync(string key, CancellationToken ct) =>
        mail.SendAsync((vendorKey, t) =>
        {
            Interlocked.Increment(ref SdkCalls);
            return Task.FromResult(Result<Unit>.Success(Unit.Value));
        }, key, ct);
}

/// <summary>The same deliveries, let through to the vendor in Development.</summary>
[Provider("mail_real", Dev = DevUses.Real, Because = "a test of what passes through")]
internal sealed class RealMailer(ProviderClient<RealMailer> mail)
{
    [ProviderAction("messages.send", Acts.ByKey), Delivers(DeliveryChannel.Email)]
    public Task<Result<Unit>> SendAsync(MailMessage message, string key, CancellationToken ct) =>
        mail.SendAsync<Unit>(ProviderRequest.Post("messages", message).WithIdempotencyKey(key), ct);
}

/// <summary>A delivery marked on a method that isn't an action: refused as the client is registered.</summary>
[Provider("mail_unmarked")]
internal sealed class UnmarkedMailer(ProviderClient<UnmarkedMailer> mail)
{
    [Delivers(DeliveryChannel.Email)]
    public Task<Result<Unit>> SendAsync(MailMessage message, CancellationToken ct) => mail.SendAsync<Unit>(ProviderRequest.Post("messages", message), ct);
}

internal sealed record MailMessage(IReadOnlyList<string> To, string Subject, string Text);

internal sealed record TextMessage(string To, string Body);

internal sealed record TextSent(string Sid);

internal sealed record OtherBody(string To);

[Collection(nameof(DevCaptureAlone))]
public sealed class DevDeliveryTests : IDisposable
{
    private readonly Transport _transport = new();
    private readonly Logs _logs = new();
    private readonly RecordingSink _sink = new();

    public void Dispose()
    {
        _transport.Dispose();
        _logs.Dispose();
        _sink.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly MailMessage Welcome = new(["ada@example.com"], "Welcome", "Hello, Ada.");

    [Fact]
    public async Task A_declared_delivery_is_answered_and_recorded_and_never_sent()
    {
        var mail = Mailer(s => s.AddLeveeDelivery<Mailer, MailMessage>(nameof(Levee.Tests.Mailer.SendAsync), m => new DevDelivery(m.To) { Subject = m.Subject, Text = m.Text }));

        var sent = await Charging(() => mail.SendAsync(Welcome, "welcome-1", Ct));

        Assert.True(sent.IsSuccess);
        Assert.Empty(_transport.Sent);
        var send = Assert.Single(_sink.Sends);
        Assert.Equal((DevChannel.Email, "mail", "messages.send", "Welcome", "Hello, Ada.", false), (send.Channel, send.Provider, send.Action, send.Subject, send.Text, send.CodeBearing));
        Assert.Equal(new[] { "ada@example.com" }, send.To);
        Assert.Equal(32, send.CallId.Length);
    }

    [Fact]
    public async Task A_delivery_that_reads_an_answer_is_answered_its_declared_record()
    {
        var mail = Mailer(s => s.AddLeveeDelivery<Mailer, TextMessage, TextSent>(nameof(Levee.Tests.Mailer.TextAsync), t => new DevDelivery([t.To]) { Text = t.Body },
            t => new TextSent($"dev-{t.To}")));

        var sent = await Charging(() => mail.TextAsync(new TextMessage("+15550100", "Your table is ready."), "table-1", Ct));

        Assert.Equal("dev-+15550100", sent.Value.Sid);
        Assert.Equal(DevChannel.Sms, Assert.Single(_sink.Sends).Channel);
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task A_keyed_repeat_is_one_delivery_answered_the_first_answer()
    {
        var answers = 0;
        var mail = Mailer(s => s.AddLeveeDelivery<Mailer, TextMessage, TextSent>(nameof(Levee.Tests.Mailer.TextAsync), t => new DevDelivery([t.To]) { Text = t.Body },
            _ => new TextSent($"dev-{++answers}")));
        var text = new TextMessage("+15550100", "Your table is ready.");

        var first = await Charging(() => mail.TextAsync(text, "table-1", Ct));
        var again = await Charging(() => mail.TextAsync(text, "table-1", Ct));
        var other = await Charging(() => mail.TextAsync(text, "table-2", Ct));

        Assert.Equal(first.Value.Sid, again.Value.Sid);
        Assert.NotEqual(first.Value.Sid, other.Value.Sid);
        Assert.Equal(2, _sink.Sends.Count);
        Assert.Equal(2, _sink.Sends.Select(s => s.Id).Distinct().Count());
    }

    [Fact]
    public async Task A_delivery_with_no_capture_is_refused_before_anything_leaves()
    {
        var mail = Mailer();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Charging(() => mail.SendAsync(Welcome, "welcome-1", Ct)));

        Assert.StartsWith("mail messages.send is a delivery ([Delivers]) with no capture registered", refused.Message, StringComparison.Ordinal);
        Assert.Contains("services.AddLeveeDelivery<Mailer, <YourBody>>(nameof(Mailer.SendAsync)", refused.Message, StringComparison.Ordinal);
        Assert.Empty(_transport.Sent);
        Assert.Empty(_sink.Sends);
    }

    [Fact]
    public async Task An_sdk_delivery_is_refused_before_its_sdk_call()
    {
        var mail = Mailer(s => s.AddLeveeDelivery<Mailer, OtherBody>(nameof(Levee.Tests.Mailer.FaxAsync), b => new DevDelivery([b.To])));

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Charging(() => mail.FaxAsync("fax-1", Ct)));

        Assert.StartsWith("mail faxes.send is a delivery ([Delivers]) made through the vendor's SDK", refused.Message, StringComparison.Ordinal);
        Assert.Equal(0, mail.SdkCalls);
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task A_capture_for_another_body_is_refused_before_anything_leaves()
    {
        var mail = Mailer(s => s.AddLeveeDelivery<Mailer, OtherBody>(nameof(Levee.Tests.Mailer.SendAsync), b => new DevDelivery([b.To])));

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Charging(() => mail.SendAsync(Welcome, "welcome-1", Ct)));

        Assert.StartsWith("mail messages.send's capture reads a OtherBody, and the action sent a MailMessage", refused.Message, StringComparison.Ordinal);
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task A_capture_naming_no_recipient_is_refused_and_one_naming_many_keeps_the_first_sixteen()
    {
        var mail = Mailer(s => s
            .AddLeveeDelivery<Mailer, MailMessage>(nameof(Levee.Tests.Mailer.SendAsync), m => new DevDelivery(m.To))
            .AddLeveeDelivery<Mailer, MailMessage>(nameof(Levee.Tests.Mailer.PushAsync), m => new DevDelivery(m.To)));

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Charging(() => mail.SendAsync(Welcome with { To = [] }, "welcome-1", Ct)));
        var many = await Charging(() => mail.PushAsync(Welcome with { To = [.. Enumerable.Range(1, 17).Select(i => $"device-{i}")] }, "push-1", Ct));

        Assert.StartsWith("mail messages.send's capture names no recipients", refused.Message, StringComparison.Ordinal);
        Assert.True(many.IsSuccess);
        Assert.Equal(DevShapes.Recipients, Assert.Single(_sink.Sends).To.Count);
    }

    [Fact]
    public async Task A_delivery_the_capture_marks_code_bearing_is_listed_without_its_bodies()
    {
        var mail = Mailer(s => s.AddLeveeDelivery<Mailer, MailMessage>(nameof(Levee.Tests.Mailer.SendAsync),
            m => new DevDelivery(m.To) { Subject = m.Subject, Text = m.Text, CodeBearing = true }));

        await Charging(() => mail.SendAsync(Welcome, "link-1", Ct));

        var send = Assert.Single(_sink.Sends);
        Assert.True(send.CodeBearing);
        Assert.Equal((null, null, null), (send.Listed().Subject, send.Listed().Text, send.Listed().Html));
        Assert.Equal("Hello, Ada.", send.Text);
    }

    [Fact]
    public async Task A_delivery_an_operation_sent_by_a_code_bearing_one_makes_is_code_bearing()
    {
        var mail = Mailer(s => s.AddSingleton(new CodeBearingOperation(typeof(BoxedChoice)))
            .AddLeveeDelivery<Mailer, MailMessage>(nameof(Levee.Tests.Mailer.SendAsync), m => new DevDelivery(m.To) { Subject = m.Subject, Text = m.Text }));
        var sending = new OperationContext(new Member("ada", "acme"), LeveeComposition.Catalog.Find("probe.boxed_choice")!, new WorkScope("acme", ReadOnly: false),
            DateTimeOffset.UnixEpoch);

        using (AmbientOperation.Enter(new OperationContext(new Member("ada", "acme"), LeveeComposition.Catalog.Find("probe.charge")!,
            new WorkScope("acme", ReadOnly: false), DateTimeOffset.UnixEpoch) { SentBy = sending }))
        {
            await mail.SendAsync(Welcome, "code-1", Ct);
        }

        var send = Assert.Single(_sink.Sends);
        Assert.True(send.CodeBearing);
        Assert.Equal((null, null), (send.Listed().Subject, send.Listed().Text));
    }

    [Fact]
    public void An_operation_sign_in_or_membership_sends_is_code_bearing()
    {
        var levee = new LeveeOptions().Membership(m => m.Invitations(i => new SpentQuota(i.Address, TimeSpan.Zero)));
        using var services = new ServiceCollection().AddSingleton(levee).BuildServiceProvider();
        var codes = new CodeBearingOperations([new CodeBearingOperation(typeof(BoxedChoice))], services);

        Assert.True(codes.Bears(typeof(BoxedChoice)));
        Assert.True(codes.Bears(typeof(SpentQuota)));
        Assert.False(codes.Bears(typeof(MailMessage)));
        Assert.False(codes.Bears(null));
    }

    [Fact]
    public async Task With_no_collector_a_delivery_is_still_captured_and_logged_once()
    {
        var mail = Mailer(s => s.AddLeveeDelivery<Mailer, MailMessage>(nameof(Levee.Tests.Mailer.SendAsync), m => new DevDelivery(m.To)), sink: false);

        await Charging(() => mail.SendAsync(Welcome, "welcome-1", Ct));
        await Charging(() => mail.SendAsync(Welcome, "welcome-2", Ct));

        Assert.Empty(_transport.Sent);
        Assert.Single(_logs.Entries, e => e.Message.Contains("mail messages.send was captured", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Outside_Development_a_delivery_goes_to_its_vendor()
    {
        _transport.Then(HttpStatusCode.Accepted);
        var mail = Mailer(s => s.AddLeveeDelivery<Mailer, MailMessage>(nameof(Levee.Tests.Mailer.SendAsync), m => new DevDelivery(m.To)), environment: "Production");

        var sent = await Charging(() => mail.SendAsync(Welcome, "welcome-1", Ct));

        Assert.True(sent.IsSuccess);
        Assert.Single(_transport.Sent);
        Assert.Empty(_sink.Sends);
    }

    [Fact]
    public async Task A_provider_let_through_sends_its_deliveries_to_the_vendor()
    {
        _transport.Then(HttpStatusCode.Accepted);
        var services = Services(s =>
        {
            s.AddLeveeProvider<RealMailer>(http => http.BaseAddress = new Uri("https://mail.test/v1/"), o => o.RetryDelay = TimeSpan.Zero)
                .ConfigurePrimaryHttpMessageHandler(() => _transport);
            s.AddLeveeDelivery<RealMailer, MailMessage>(nameof(RealMailer.SendAsync), m => new DevDelivery(m.To));
        });

        var sent = await Charging(() => services.GetRequiredService<RealMailer>().SendAsync(Welcome, "welcome-1", Ct));

        Assert.True(sent.IsSuccess);
        Assert.Single(_transport.Sent);
        Assert.Empty(_sink.Sends);
    }

    [Fact]
    public void A_capture_names_a_declared_delivery_once()
    {
        var services = new ServiceCollection();

        var undeclared = Assert.Throws<ArgumentException>(() => services.AddLeveeDelivery<Mailer, MailMessage>("ToString", m => new DevDelivery(m.To)));
        services.AddLeveeDelivery<Mailer, MailMessage>(nameof(Levee.Tests.Mailer.SendAsync), m => new DevDelivery(m.To));
        var twice = Assert.Throws<InvalidOperationException>(() => services.AddLeveeDelivery<Mailer, MailMessage>(nameof(Levee.Tests.Mailer.SendAsync), m => new DevDelivery(m.To)));

        Assert.StartsWith("AddLeveeDelivery names Mailer.ToString, which isn't one of Mailer's actions marked [Delivers]", undeclared.Message, StringComparison.Ordinal);
        Assert.StartsWith("Mailer.SendAsync's capture is registered twice", twice.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_delivery_that_isnt_an_action_is_refused_as_its_client_is_registered()
    {
        var refused = Assert.Throws<InvalidOperationException>(() =>
            new ServiceCollection().AddLeveeProvider<UnmarkedMailer>(http => http.BaseAddress = new Uri("https://mail.test/v1/")));

        Assert.StartsWith("UnmarkedMailer.SendAsync is marked [Delivers] and isn't one of UnmarkedMailer's actions", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_captures_keyed_identity_names_one_send_on_every_Host()
    {
        var first = new DevDeliveries.Captures(2).Take("mail\nmessages.send\nkey\nk1", keyed: true, answer: null);
        var elsewhere = new DevDeliveries.Captures(2).Take("mail\nmessages.send\nkey\nk1", keyed: true, answer: null);
        var unkeyed = new DevDeliveries.Captures(2).Take("mail\nmessages.send\ncall\nc1", keyed: false, answer: null);

        Assert.Equal(first.Id, elsewhere.Id);
        Assert.NotEqual(first.Id, unkeyed.Id);
        Assert.Equal(32, first.Id.Length);
    }

    private Mailer Mailer(Action<IServiceCollection>? more = null, bool sink = true, string environment = "Development") =>
        Services(s =>
        {
            s.AddLeveeProvider<Mailer>(http => http.BaseAddress = new Uri("https://mail.test/v1/"), o => o.RetryDelay = TimeSpan.Zero)
                .ConfigurePrimaryHttpMessageHandler(() => _transport);
            more?.Invoke(s);
        }, sink, environment).GetRequiredService<Mailer>();

    private ServiceProvider Services(Action<IServiceCollection> more, bool sink = true, string environment = "Development")
    {
        var services = new ServiceCollection().AddLogging(l => l.AddProvider(_logs).SetMinimumLevel(LogLevel.Trace));
        services.AddSingleton<IHostEnvironment>(new Environment(environment));
        services.AddSingleton(new DevProviderVariables(_ => null));
        services.AddSingleton<IVendorKeyring>(FixedVendorKeyring.Testing);
        if (sink)
        {
            services.AddSingleton<DevSink>(_sink);
        }
        more(services);
        return services.BuildServiceProvider();
    }

    private static async Task<T> Charging<T>(Func<Task<T>> send)
    {
        using (AmbientOperation.Enter(new OperationContext(new Member("ada", "acme"), LeveeComposition.Catalog.Find("probe.charge")!, new WorkScope("acme", ReadOnly: false),
            DateTimeOffset.UnixEpoch)))
        {
            return await send();
        }
    }

    private sealed class Environment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "Levee.Tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
