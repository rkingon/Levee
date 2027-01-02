using System.Net;
using System.Text.RegularExpressions;
using Levee.Generated;
using Levee.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Levee.Tests;

/// <summary>A vendor with a read and a delivery, stood in by its configuration where the Host isn't Development.</summary>
[Provider("staged_parts", Dev = DevUses.StandIn)]
internal sealed class StagedParts(ProviderClient<StagedParts> vendor)
{
    [ProviderAction("parts.read", Acts.Reads)]
    public Task<Result<StagedPart>> PartAsync(string part, CancellationToken ct) => vendor.SendAsync<StagedPart>(ProviderRequest.Get($"parts/{part}"), ct);

    [ProviderAction("notes.send", Acts.ByKey), Delivers(DeliveryChannel.Email)]
    public Task<Result<Unit>> NoteAsync(StagedNote note, string key, CancellationToken ct) =>
        vendor.SendAsync<Unit>(ProviderRequest.Post("notes", note).WithIdempotencyKey(key), ct);
}

/// <summary>A mailer registered as Acme Mail's example registers it: its key on each send that reaches the vendor, every send a delivery.</summary>
[Provider("staged_mail", Dev = DevUses.Sandbox)]
internal sealed class StagedMail(ProviderClient<StagedMail> mail)
{
    [ProviderAction("messages.send", Acts.ByKey), Delivers(DeliveryChannel.Email)]
    public Task<Result<Unit>> SendAsync(StagedNote note, string key, CancellationToken ct) =>
        mail.SendAsync<Unit>(ProviderRequest.Post("messages", note).WithIdempotencyKey(key), ct);

    [ProviderAction("messages.text", Acts.ByKey), Delivers(DeliveryChannel.Email)]
    public Task<Result<Unit>> TextAsync(StagedMessage message, string key, CancellationToken ct) =>
        mail.SendAsync<Unit>(ProviderRequest.Post("messages", message).WithIdempotencyKey(key), ct);
}

/// <summary>A vendor authenticated by client credentials, its client a key record of its own.</summary>
[Provider("staged_tokens", Dev = DevUses.StandIn)]
internal sealed class StagedTokens(ProviderClient<StagedTokens> vendor)
{
    [ProviderAction("notes.send", Acts.ByKey), Delivers(DeliveryChannel.Email)]
    public Task<Result<Unit>> NoteAsync(StagedNote note, string key, CancellationToken ct) =>
        vendor.SendAsync<Unit>(ProviderRequest.Post("notes", note).WithIdempotencyKey(key), ct);
}

/// <summary>A vendor whose client-credentials client the app projects from its own settings record.</summary>
[Provider("staged_projected", Dev = DevUses.StandIn)]
internal sealed class StagedProjected(ProviderClient<StagedProjected> vendor)
{
    [ProviderAction("notes.send", Acts.ByKey), Delivers(DeliveryChannel.Email)]
    public Task<Result<Unit>> NoteAsync(StagedNote note, string key, CancellationToken ct) =>
        vendor.SendAsync<Unit>(ProviderRequest.Post("notes", note).WithIdempotencyKey(key), ct);
}

[Provider("staged_case", Dev = DevUses.Off)]
internal sealed class StagedLower(ProviderClient<StagedLower> vendor)
{
    [ProviderAction("pings.send", Acts.Idempotently)]
    public Task<Result<Unit>> PingAsync(CancellationToken ct) => vendor.SendAsync<Unit>(ProviderRequest.Put("pings/1", new StagedPart("p", 1m)), ct);
}

[Provider("Staged_Case", Dev = DevUses.Off)]
internal sealed class StagedUpper(ProviderClient<StagedUpper> vendor)
{
    [ProviderAction("pings.send", Acts.Idempotently)]
    public Task<Result<Unit>> PingAsync(CancellationToken ct) => vendor.SendAsync<Unit>(ProviderRequest.Put("pings/1", new StagedPart("p", 1m)), ct);
}

internal sealed record StagedPart(string Number, decimal Price);

internal sealed record StagedNote(string To, [property: Secret] string Code);

/// <summary>A vendor's own message record, as an adapter writes it: nothing on it marked secret or personal.</summary>
internal sealed record StagedMessage(string To, string Text);

[Settings("StagedMail", KeyOf = typeof(StagedMail))]
internal sealed partial record StagedMailKey([property: Secret] string Key);

[Settings("StagedTokens")]
internal sealed record StagedTokensSettings(Uri? TokenUrl);

[Settings("StagedTokens", KeyOf = typeof(StagedTokens))]
internal sealed partial record StagedTokensClient(string? ClientId, [property: Secret] string? Secret);

[Settings("StagedProjected")]
internal sealed partial record StagedProjectedSettings(Uri? TokenUrl, string? ClientId, [property: Secret] string? ClientSecret, [property: Secret] string? Signing);

/// <summary>
/// Each provider's way by configuration (<c>Levee:Providers:&lt;name&gt;:Uses</c>) where the Host is neither Development nor
/// Production: a provider Levee answers itself there behaves as in Development, one left Real reaches its vendor, and
/// Production refuses any but Real.
/// </summary>
[Collection(nameof(DevCaptureAlone))]
public sealed class ConfiguredStandInTests : IDisposable
{
    private readonly Transport _transport = new();
    private readonly Logs _logs = new();

    public void Dispose()
    {
        _transport.Dispose();
        _logs.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly StagedNote Welcome = new("ada@example.com", "123456");

    private static readonly SettingsRecord MailKey = new(typeof(StagedMailKey), "StagedMail", [new Setting("Key", typeof(string), true, true)],
        v => new StagedMailKey((string)v[0]!)) { KeyOf = typeof(StagedMail) };

    private static readonly SettingsRecord TokensSettings = new(typeof(StagedTokensSettings), "StagedTokens", [new Setting("TokenUrl", typeof(Uri), false, false)],
        v => new StagedTokensSettings((Uri?)v[0]));

    private static readonly SettingsRecord TokensClient = new(typeof(StagedTokensClient), "StagedTokens",
        [new Setting("ClientId", typeof(string), false, false), new Setting("Secret", typeof(string), false, true)],
        v => new StagedTokensClient((string?)v[0], (string?)v[1])) { KeyOf = typeof(StagedTokens) };

    private static readonly SettingsRecord ProjectedSettings = new(typeof(StagedProjectedSettings), "StagedProjected",
        [new Setting("TokenUrl", typeof(Uri), false, false), new Setting("ClientId", typeof(string), false, false), new Setting("ClientSecret", typeof(string), false, true),
            new Setting("Signing", typeof(string), false, true)],
        v => new StagedProjectedSettings((Uri?)v[0], (string?)v[1], (string?)v[2], (string?)v[3]));

    private static Dictionary<string, string?> Uses(string provider, string uses, string? scenario = null) => new()
    {
        [$"Levee:Providers:{provider}:Uses"] = uses,
        [$"Levee:Providers:{provider}:Scenario"] = scenario,
    };

    [Fact]
    public async Task A_provider_configured_StandIn_in_staging_is_answered_by_its_stand_in_and_reaches_nothing()
    {
        await using var host = await StartedAsync("Staging", Parts, Uses("staged_parts", "StandIn"));

        var part = await Charging(() => host.Services.GetRequiredService<StagedParts>().PartAsync("p-1", Ct));

        Assert.Equal(new StagedPart("p-1", 4.5m), part.Value);
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task A_configured_scenario_is_the_stand_in_its_name_declares_and_its_attempt_says_so()
    {
        await using var host = await StartedAsync("Staging", Parts, Uses("staged_parts", "standin", "expensive"));

        var part = await Charging(() => host.Services.GetRequiredService<StagedParts>().PartAsync("p-1", Ct));

        Assert.Equal(900m, part.Value.Price);
        Assert.Empty(_transport.Sent);
        Assert.Single(_logs.Written, m => m.StartsWith("staged_parts parts.read attempt 1 answered 200 (", StringComparison.Ordinal)
            && m.Contains(" bytes) by its stand-in's scenario 'expensive' in ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_answer_a_handler_of_the_apps_makes_in_place_of_Levees_is_never_told_as_Levees()
    {
        await using var host = await StartedAsync("Staging", s => s.AddLeveeProvider<StagedParts>(http => http.BaseAddress = new Uri("https://parts.test/v1/"))
            .AddHttpMessageHandler(() => new Masks("""{"number":"p-1","price":2}""")).ConfigurePrimaryHttpMessageHandler(() => _transport), Uses("staged_parts", "Off"));

        var part = await Charging(() => host.Services.GetRequiredService<StagedParts>().PartAsync("p-1", Ct));

        Assert.Equal(2m, part.Value.Price);
        var attempt = Assert.Single(_logs.Written, m => m.StartsWith("staged_parts parts.read attempt 1 answered 200 (", StringComparison.Ordinal));
        Assert.DoesNotContain(" by ", attempt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_staging_Host_says_as_it_starts_which_providers_Levee_answers_and_how()
    {
        await using var host = await StartedAsync("Staging", s =>
        {
            Parts(s);
            Mail(s);
        }, new(Uses("staged_parts", "StandIn", "expensive")) { ["Levee:Providers:staged_mail:Uses"] = "Drop" });

        Assert.Contains("Levee answers these providers itself here (Levee:Providers): staged_mail (Drop), staged_parts (StandIn, scenario 'expensive'); "
            + "every other provider reaches its vendor", _logs.Written.Select(m => m.TrimEnd()));
    }

    [Theory]
    [InlineData("Staging")]
    [InlineData("Production")]
    public async Task A_Host_whose_every_provider_reaches_its_vendor_says_so_as_it_starts(string environment)
    {
        await using var host = await StartedAsync(environment, Parts, []);

        Assert.Contains("Levee answers no provider itself here (Levee:Providers): every provider reaches its vendor", _logs.Written.Select(m => m.TrimEnd()));
    }

    [Fact]
    public async Task A_provider_configured_nothing_reaches_its_vendor_whatever_it_declares_for_Development()
    {
        _transport.Then(HttpStatusCode.OK, """{"number":"p-1","price":2}""");
        await using var host = await StartedAsync("Staging", Parts, []);

        var part = await Charging(() => host.Services.GetRequiredService<StagedParts>().PartAsync("p-1", Ct));

        Assert.Equal(2m, part.Value.Price);
        Assert.Single(_transport.Sent);
    }

    [Fact]
    public async Task One_provider_stood_in_beside_another_left_Real_which_sends_its_deliveries_with_its_key()
    {
        _transport.Then(HttpStatusCode.Accepted);
        await using var host = await StartedAsync("Staging", s =>
        {
            Parts(s);
            Mail(s);
        }, new(Uses("staged_parts", "StandIn")) { ["Levee:Providers:staged_mail:Uses"] = "Real", ["StagedMail:Key"] = "staging-key" });

        var noted = await Charging(() => host.Services.GetRequiredService<StagedParts>().NoteAsync(Welcome, "note-1", Ct));
        var mailed = await Charging(() => host.Services.GetRequiredService<StagedMail>().SendAsync(Welcome, "mail-1", Ct));

        Assert.True(noted.IsSuccess);
        Assert.True(mailed.IsSuccess);
        var sent = Assert.Single(_transport.Sent);
        Assert.Equal(("/messages", "Bearer staging-key"), (sent.Uri.AbsolutePath, sent.Auth));
    }

    [Fact]
    public async Task A_delivery_of_a_provider_Levee_answers_is_captured_never_sent_and_logged_with_nothing_of_it()
    {
        await using var host = await StartedAsync("Staging", Parts, Uses("staged_parts", "StandIn"));

        var noted = await Charging(() => host.Services.GetRequiredService<StagedParts>().NoteAsync(Welcome, "note-1", Ct));

        Assert.True(noted.IsSuccess);
        Assert.Empty(_transport.Sent);
        Assert.Contains("staged_parts notes.send captured, never sent, as Levee answers staged_parts itself here (Levee:Providers:staged_parts:Uses)",
            _logs.Written.Select(m => m.TrimEnd()));
        Assert.DoesNotContain(_logs.Written, m => m.Contains("ada@example.com", StringComparison.Ordinal) || m.Contains("123456", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_captured_delivery_whose_vendor_record_marks_nothing_logs_neither_its_recipient_nor_its_text()
    {
        await using var host = await StartedAsync("Staging", Mail, Uses("staged_mail", "StandIn"));

        var sent = await Charging(() => host.Services.GetRequiredService<StagedMail>().TextAsync(new StagedMessage("ada@example.com", "Your code is 330160."), "text-1", Ct));

        Assert.True(sent.IsSuccess);
        var logged = Assert.Single(_logs.Written, m => m.Contains("captured, never sent", StringComparison.Ordinal));
        Assert.Equal("staged_mail messages.text captured, never sent, as Levee answers staged_mail itself here (Levee:Providers:staged_mail:Uses)", logged.TrimEnd());
        Assert.DoesNotContain(_logs.Written, m => m.Contains("ada@example.com", StringComparison.Ordinal) || m.Contains("330160", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_send_dropped_outside_Development_is_logged_with_nothing_of_it()
    {
        await using var host = await StartedAsync("Staging", s => s.AddLeveeProvider<StagedLower>(http => http.BaseAddress = new Uri("https://lower.test/"))
            .ConfigurePrimaryHttpMessageHandler(() => _transport), new() { ["Levee:Providers:staged_case:Uses"] = "Drop" });

        var pinged = await Charging(() => host.Services.GetRequiredService<StagedLower>().PingAsync(Ct));

        Assert.True(pinged.IsSuccess);
        Assert.Empty(_transport.Sent);
        Assert.Contains("staged_case pings.send dropped, never sent (Levee:Providers:staged_case:Uses = Drop)", _logs.Written.Select(m => m.TrimEnd()));
        Assert.DoesNotContain(_logs.Written, m => m.Contains("pings/1", StringComparison.Ordinal) || m.Contains("PUT", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_provider_configured_Drop_answers_as_sent_logged_and_one_configured_Off_fails_as_the_vendor_down()
    {
        await using var dropped = await StartedAsync("Staging", Mail, Uses("staged_mail", "Drop"));
        await using var off = await StartedAsync("Staging", Parts, Uses("staged_parts", "Off"));

        var hit = await Charging(() => dropped.Services.GetRequiredService<StagedMail>().SendAsync(Welcome, "mail-1", Ct));
        var down = await Charging(() => off.Services.GetRequiredService<StagedParts>().PartAsync("p-1", Ct));

        Assert.True(hit.IsSuccess);
        Assert.Equal(LeveeErrors.ProviderUnavailable, down.Error!.Code);
        Assert.Empty(_transport.Sent);
        Assert.Contains(_logs.Written, m => m.StartsWith("staged_mail messages.send captured, never sent", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("nobody", "StandIn", null, "The configuration names Levee:Providers:nobody, and the Host registers no provider named nobody (staged_parts)")]
    [InlineData("staged_parts", "Sandbox", null, "Levee:Providers:staged_parts:Uses is 'Sandbox', which isn't a way a provider is answered")]
    [InlineData("staged_parts", "StandIn", "slwo", "Levee:Providers:staged_parts:Scenario is 'slwo', and StagedParts declares 'expensive'")]
    [InlineData("staged_parts", "Real", "expensive", "Levee:Providers:staged_parts:Scenario is 'expensive', and staged_parts isn't answered by its stand-in (Uses is Real)")]
    public async Task A_configured_way_the_Host_cant_answer_by_refuses_the_start(string provider, string uses, string? scenario, string message)
    {
        var refused = await Assert.ThrowsAsync<OptionsValidationException>(() => StartedAsync("Staging", Parts, Uses(provider, uses, scenario)));

        Assert.Contains(message, refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix:", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_provider_configured_StandIn_with_no_stand_in_refuses_the_start()
    {
        var refused = await Assert.ThrowsAsync<OptionsValidationException>(() => StartedAsync("Staging", s => Parts(s, standIn: false), Uses("staged_parts", "StandIn")));

        Assert.Contains("Levee:Providers:staged_parts:Uses is StandIn, and StagedParts has no stand-in", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("StandIn", null, "Levee:Providers:staged_parts:Uses = StandIn")]
    [InlineData("Real", "expensive", "Levee:Providers:staged_parts:Scenario = expensive")]
    public async Task Production_refuses_any_provider_configured_other_than_Real_or_with_a_scenario(string uses, string? scenario, string named)
    {
        var refused = await Assert.ThrowsAsync<OptionsValidationException>(() => StartedAsync("Production", Parts, Uses("staged_parts", uses, scenario)));

        Assert.Contains($"The Host runs in Production, and its configuration sets a provider's way:\n  {named}\nIn Production", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Staging_settings_copied_into_Production_are_refused_as_themselves_before_a_key_they_leave_unset()
    {
        var refused = await Assert.ThrowsAsync<OptionsValidationException>(() => StartedAsync("Production", Mail,
            new(Uses("staged_mail", "StandIn", "slow")) { ["Levee:Providers:zip_lookup:Uses"] = "Off" }, run: "staged_mail=off"));

        Assert.Contains("The Host runs in Production, and its configuration sets a provider's way:\n  Levee:Providers:staged_mail:Uses = StandIn"
            + "\n  Levee:Providers:staged_mail:Scenario = slow\n  Levee:Providers:zip_lookup:Uses = Off\nIn Production every provider reaches its vendor.",
            refused.Message, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(refused.Message, "Fix:"));
        Assert.DoesNotContain("StagedMail:Key", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Host_that_checks_no_settings_on_start_refuses_Production_by_its_configuration_alone()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => StartedAsync("Production", Parts, Uses("staged_parts", "StandIn"), run: "staged_parts=off",
            validated: false));

        Assert.StartsWith("The Host runs in Production, and its configuration sets a provider's way:\n  Levee:Providers:staged_parts:Uses = StandIn\n", refused.Message,
            StringComparison.Ordinal);
        Assert.Single(Regex.Matches(refused.Message, "Fix:"));
    }

    [Fact]
    public async Task A_mistyped_way_is_refused_as_itself_before_the_key_it_would_need()
    {
        var refused = await Assert.ThrowsAsync<OptionsValidationException>(() => StartedAsync("Staging", Mail, Uses("staged_mail", "Fake")));

        Assert.Contains("Levee:Providers:staged_mail:Uses is 'Fake', which isn't a way a provider is answered", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("StagedMail:Key", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_provider_left_Real_without_its_key_is_refused_for_the_key()
    {
        var refused = await Assert.ThrowsAsync<OptionsValidationException>(() => StartedAsync("Staging", Mail, Uses("staged_mail", "Real")));

        Assert.Contains("The app's settings aren't what their records declare", refused.Message, StringComparison.Ordinal);
        Assert.Contains("StagedMail:Key", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Production_Host_built_and_never_started_never_answers_by_its_configuration()
    {
        _transport.Then(HttpStatusCode.OK, """{"number":"p-1","price":2}""");
        using var built = Built("Production", Parts, Uses("staged_parts", "StandIn"));

        var part = await Charging(() => built.GetRequiredService<StagedParts>().PartAsync("p-1", Ct));

        Assert.Equal(2m, part.Value.Price);
        Assert.Single(_transport.Sent);
    }

    [Fact]
    public async Task A_runs_choices_handed_to_a_staging_Host_refuse_its_start()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => StartedAsync("Staging", Parts, [], run: "staged_parts=off"));

        Assert.Contains("The Host is handed LEVEE_DEV_PROVIDERS in Staging, outside Development", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_ordinary_key_registration_starts_with_no_key_where_Levee_answers_its_provider()
    {
        await using var host = await StartedAsync("Staging", Mail, Uses("staged_mail", "StandIn"));

        Assert.True((await Charging(() => host.Services.GetRequiredService<StagedMail>().SendAsync(Welcome, "mail-1", Ct))).IsSuccess);
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task A_key_configured_for_a_provider_Levee_answers_refuses_the_start_naming_its_key_alone()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => StartedAsync("Staging", Mail,
            new(Uses("staged_mail", "StandIn")) { ["StagedMail:Key"] = "sk-live-sentinel" }));

        Assert.Contains("staged_mail is answered by Levee itself here (Levee:Providers:staged_mail:Uses is StandIn), and its key is configured for it (StagedMailKey)",
            refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: unset StagedMail:Key in this environment's configuration", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-live-sentinel", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, null, null)]
    [InlineData("client-1", null, "StagedTokens:ClientId")]
    [InlineData(null, "secret-1", "StagedTokens:Secret")]
    public async Task A_keyed_client_configured_in_either_member_refuses_the_start_and_none_starts_with_no_token_had(string? id, string? secret, string? named)
    {
        var settings = new Dictionary<string, string?>(Uses("staged_tokens", "StandIn"))
        {
            ["StagedTokens:TokenUrl"] = "https://auth.test/oauth/token", ["StagedTokens:ClientId"] = id, ["StagedTokens:Secret"] = secret,
        };
        void Register(IServiceCollection s)
        {
            s.AddLeveeProvider<StagedTokens>(http => http.BaseAddress = new Uri("https://tokens.test/"), o => o.RetryDelay = TimeSpan.Zero)
                .AddLeveeClientCredentials<StagedTokensSettings, StagedTokensClient>(t => t.TokenUrl!, c => c.ClientId, c => c.Secret)
                .ConfigurePrimaryHttpMessageHandler(() => _transport);
            s.AddHttpClient("Levee.Http:Levee.Tests.StagedTokens:client_credentials").ConfigurePrimaryHttpMessageHandler(() => _transport);
            s.AddLeveeDelivery<StagedTokens, StagedNote>(nameof(StagedTokens.NoteAsync), n => new DevDelivery([n.To]));
        }
        if (named is not null)
        {
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => StartedAsync("Staging", Register, settings));
            Assert.Contains($"its client's key is configured for it (StagedTokensClient): a credential has no place where nothing is sent to its vendor. Fix: unset {named}",
                refused.Message, StringComparison.Ordinal);
            return;
        }
        await using var host = await StartedAsync("Staging", Register, settings);

        Assert.True((await Charging(() => host.Services.GetRequiredService<StagedTokens>().NoteAsync(Welcome, "note-1", Ct))).IsSuccess);
        Assert.Empty(_transport.Sent);
    }

    [Theory]
    [InlineData(null, null, null, null)]
    [InlineData("client-1", null, null, "StagedProjected:ClientId")]
    [InlineData(null, "secret-sentinel", null, "StagedProjected:ClientSecret")]
    [InlineData(null, null, "signing-secret", null)]
    public async Task A_projected_client_configured_in_a_member_it_reads_refuses_the_start_and_an_unrelated_secret_doesnt(string? id, string? secret, string? signing,
        string? named)
    {
        var settings = new Dictionary<string, string?>(Uses("staged_projected", "StandIn"))
        {
            ["StagedProjected:TokenUrl"] = "https://auth.test/oauth/token", ["StagedProjected:ClientId"] = id, ["StagedProjected:ClientSecret"] = secret,
            ["StagedProjected:Signing"] = signing,
        };
        void Register(IServiceCollection s) => Projected(s, p => new ClientCredentials(p.TokenUrl!, p.ClientId!, p.ClientSecret!));
        if (named is not null)
        {
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => StartedAsync("Staging", Register, settings));
            Assert.Contains($"its client is configured for it (StagedProjectedSettings): a credential has no place where nothing is sent to its vendor. Fix: unset {named}",
                refused.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("secret-sentinel", refused.Message, StringComparison.Ordinal);
            return;
        }
        await using var host = await StartedAsync("Staging", Register, settings);

        Assert.True((await Charging(() => host.Services.GetRequiredService<StagedProjected>().NoteAsync(Welcome, "note-1", Ct))).IsSuccess);
    }

    [Fact]
    public async Task A_projected_clients_fallback_member_configured_alone_refuses_the_start()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => StartedAsync("Staging",
            s => Projected(s, p => new ClientCredentials(p.TokenUrl!, p.ClientId!, p.ClientSecret ?? p.Signing!)),
            new(Uses("staged_projected", "StandIn")) { ["StagedProjected:TokenUrl"] = "https://auth.test/oauth/token", ["StagedProjected:Signing"] = "legacy-secret" }));

        Assert.Contains("its client is configured for it (StagedProjectedSettings): a credential has no place where nothing is sent to its vendor. Fix: unset StagedProjected:Signing",
            refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_projected_client_that_changes_a_member_it_reads_refuses_the_start()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => StartedAsync("Staging",
            s => Projected(s, p => new ClientCredentials(p.TokenUrl!, p.ClientId!, $"prefix-{p.ClientSecret}")), Uses("staged_projected", "StandIn")));

        Assert.Contains("Levee can't read (it reads the client's id or its secret from one of the record's members, changed)", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Drop_configured_for_a_provider_whose_action_answers_something_refuses_the_start()
    {
        var refused = await Assert.ThrowsAsync<OptionsValidationException>(() => StartedAsync("Staging", Parts, Uses("staged_parts", "Drop")));

        Assert.Contains("Levee:Providers:staged_parts:Uses is Drop, and StagedParts.PartAsync answers StagedPart", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_section_naming_two_providers_apart_only_by_case_refuses_the_start()
    {
        var refused = await Assert.ThrowsAsync<OptionsValidationException>(() => StartedAsync("Staging", s =>
        {
            s.AddLeveeProvider<StagedLower>(http => http.BaseAddress = new Uri("https://lower.test/"));
            s.AddLeveeProvider<StagedUpper>(http => http.BaseAddress = new Uri("https://upper.test/"));
        }, new() { ["Levee:Providers:staged_case:Uses"] = "Off" }));

        Assert.Contains("Levee:Providers:staged_case names Staged_Case and staged_case, whose names differ only by case", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_projected_client_whose_members_cant_be_told_refuses_the_start_with_the_keyed_overload_as_its_fix()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => StartedAsync("Staging",
            s => Projected(s, p => new ClientCredentials(p.TokenUrl!, "fixed-client", "fixed-secret")), Uses("staged_projected", "StandIn")));

        Assert.Contains("its client-credentials client is made by a projection of StagedProjectedSettings Levee can't read "
            + "(it doesn't read the client's id and its secret each as one of the record's members, unchanged)", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: name the client's members, AddLeveeClientCredentials<StagedProjectedSettings, YourKey>", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Development_answers_by_each_providers_declaration_and_the_run_never_by_its_configuration()
    {
        await using var host = await StartedAsync("Development", Parts, Uses("staged_parts", "Off"));

        var part = await Charging(() => host.Services.GetRequiredService<StagedParts>().PartAsync("p-1", Ct));

        Assert.Equal(4.5m, part.Value.Price);
        Assert.Empty(_transport.Sent);
    }

    private void Parts(IServiceCollection services) => Parts(services, standIn: true);

    private void Parts(IServiceCollection services, bool standIn)
    {
        services.AddLeveeProvider<StagedParts>(http => http.BaseAddress = new Uri("https://parts.test/v1/"), o => o.RetryDelay = TimeSpan.Zero)
            .ConfigurePrimaryHttpMessageHandler(() => _transport);
        if (standIn)
        {
            StandInRegistry.Add<StagedParts>(services, typeof(StagedPartsStandIn), null,
                (_, _, request) => (StandInAnswer<StagedPart>)new StagedPart(request.Path["parts/".Length..], 4.5m));
            StandInRegistry.Add<StagedParts>(services, typeof(StagedPartsExpensive), "expensive",
                (_, _, request) => (StandInAnswer<StagedPart>)new StagedPart(request.Path["parts/".Length..], 900m));
        }
        services.AddLeveeDelivery<StagedParts, StagedNote>(nameof(StagedParts.NoteAsync), n => new DevDelivery([n.To]) { Text = n.Code, CodeBearing = true });
    }

    private sealed class StagedPartsStandIn;

    private sealed class StagedPartsExpensive;

    // As Acme Mail's example registers it: its key on each send that reaches the vendor, its capture what's shown of it.
    private void Mail(IServiceCollection services)
    {
        services.AddLeveeProvider<StagedMail>(http => http.BaseAddress = new Uri("https://mail.test/"), o => o.RetryDelay = TimeSpan.Zero)
            .AddLeveeKey(ProviderKey.Bearer<StagedMailKey>(key => key.Key))
            .ConfigurePrimaryHttpMessageHandler(() => _transport);
        services.AddLeveeDelivery<StagedMail, StagedNote>(nameof(StagedMail.SendAsync), n => new DevDelivery([n.To]) { Text = n.Code });
        services.AddLeveeDelivery<StagedMail, StagedMessage>(nameof(StagedMail.TextAsync), m => new DevDelivery([m.To]) { Text = m.Text });
    }

    private void Projected(IServiceCollection services, Func<StagedProjectedSettings, ClientCredentials> client)
    {
        services.AddLeveeProvider<StagedProjected>(http => http.BaseAddress = new Uri("https://projected.test/"), o => o.RetryDelay = TimeSpan.Zero)
            .AddLeveeClientCredentials(client)
            .ConfigurePrimaryHttpMessageHandler(() => _transport);
        services.AddLeveeDelivery<StagedProjected, StagedNote>(nameof(StagedProjected.NoteAsync), n => new DevDelivery([n.To]));
    }

    private static readonly SettingsRecord[] Records = [MailKey, TokensSettings, TokensClient, ProjectedSettings];

    private HostApplicationBuilder Builder(string environment, Action<IServiceCollection> register, Dictionary<string, string?> settings, string? run, bool validated = true)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = environment, DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(settings);
        builder.Logging.AddProvider(_logs).SetMinimumLevel(LogLevel.Trace);
        SettingsBinding.Add(builder.Services, builder.Configuration, Records);
        builder.Services.AddSingleton(new DevProviderVariables(name => name == DevProviders.Variable ? run : null));
        builder.Services.AddSingleton<IVendorKeyring>(FixedVendorKeyring.Testing);
        // As the unit of work's package composes a Host: every setting checked as its options are validated on start, then
        // Levee's start checks as the Host starts.
        if (validated)
        {
            builder.Services.AddSingleton<IValidateOptions<Validated>>(s => new SettingsValidation(s));
            builder.Services.AddOptions<Validated>().ValidateOnStart();
        }
        builder.Services.AddHostedService<ProviderStartChecks>();
        register(builder.Services);
        return builder;
    }

    private sealed class Validated;

    private sealed class SettingsValidation(IServiceProvider services) : IValidateOptions<Validated>
    {
        public ValidateOptionsResult Validate(string? name, Validated options) =>
            global::Levee.Configured.Problems(services, System.Reflection.Assembly.GetEntryAssembly()) is { Count: > 0 } problems
                ? ValidateOptionsResult.Fail(problems)
                : ValidateOptionsResult.Success;
    }

    private ServiceProvider Built(string environment, Action<IServiceCollection> register, Dictionary<string, string?> settings) =>
        (ServiceProvider)Builder(environment, register, settings, run: null).Build().Services;

    /// <summary>A Host started as an app's is: its settings validated, then its start checks run.</summary>
    private async Task<Started> StartedAsync(string environment, Action<IServiceCollection> register, Dictionary<string, string?> settings, string? run = null,
        bool validated = true)
    {
        var host = Builder(environment, register, settings, run, validated).Build();
        try
        {
            await host.StartAsync(Ct);
        }
        catch
        {
            host.Dispose();
            throw;
        }
        return new Started(host);
    }

    private static async Task<T> Charging<T>(Func<Task<T>> send)
    {
        using (AmbientOperation.Enter(new OperationContext(new Member("ada", "acme"), LeveeComposition.Catalog.Find("probe.charge")!, new WorkScope("acme", ReadOnly: false),
            DateTimeOffset.UnixEpoch)))
        {
            return await send();
        }
    }

    private sealed class Started(IHost host) : IAsyncDisposable
    {
        public IServiceProvider Services => host.Services;

        public async ValueTask DisposeAsync()
        {
            await host.StopAsync();
            host.Dispose();
        }
    }
}
