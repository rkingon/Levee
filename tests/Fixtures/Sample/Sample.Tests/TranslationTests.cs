using System.Net;
using System.Reflection;
using Levee;
using Levee.Generated;
using Levee.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Sample.Application;
using Sample.Domain;

namespace Sample.Tests;

/// <summary>
/// The translations port through its Lingo adapter, as the app composes it, over a fake of Lingo's wire: everything above the
/// wire (the typed client, its retries, its reading of Lingo's answers, the adapter's mapping) is what runs in production.
/// </summary>
public sealed class TranslationTests : IAsyncDisposable
{
    private readonly ServiceProvider _services;
    private readonly VendorWire _lingo;

    public TranslationTests() => (_services, _lingo) = Compose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _services.DisposeAsync();

    private static (ServiceProvider Services, VendorWire Lingo) Compose(string translator = "lingo", int roots = 1, bool keyed = true)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Sample:BannedWords"] = "none",
            ["Sample:Translations"] = translator,
            ["Lingo:Url"] = keyed ? "https://lingo.test/" : null,
            ["Lingo:Key"] = keyed ? "key-1" : null,
            ["Lingo:Calls:RetryDelay"] = "00:00:00",
        }).Build();
        var services = new ServiceCollection().AddLogging();
        services.AddLeveeOperations(configuration);
        // Another root's registration of the same adapters: the composition runs once, its modules composed once, and each
        // project's generated registration may run again.
        var registration = typeof(Sample.Adapters.SampleDbContext).Assembly.GetCustomAttribute<LeveeRegistrationAttribute>()!.Registration;
        for (var root = 1; root < roots; root++)
        {
            registration.GetMethod("Register", [typeof(IServiceCollection), typeof(IConfiguration)])!.Invoke(null, [services, configuration]);
        }
        var lingo = services.AddLeveeVendorWire("lingo");
        return (services.BuildServiceProvider(), lingo);
    }

    private static async Task<Result<NoteText>> TranslateAsync(ServiceProvider services, string text, string language)
    {
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ITranslations>().TranslateAsync(NoteText.From(text).Value, Language.From(language).Value, Ct);
    }

    [Fact]
    public async Task A_note_is_translated_by_Lingo_with_its_key()
    {
        _lingo.AnswersJson(HttpStatusCode.OK, """{"translated_text":"Bonjour","detected_source_lang":"en"}""");

        var translated = await TranslateAsync(_services, "Hello", "FR");

        Assert.Equal("Bonjour", translated.Value.Value);
        var sent = Assert.Single(_lingo.Sent);
        Assert.Equal((HttpMethod.Post, "v1/translations", """{"text":"Hello","target_lang":"fr"}"""), (sent.Method, sent.Path, sent.Body));
        Assert.True(sent.Carries("Authorization", "Bearer key-1"));
    }

    [Fact]
    public async Task A_language_Lingo_doesnt_translate_into_is_the_callers_to_hear()
    {
        _lingo.AnswersJson(HttpStatusCode.UnprocessableEntity, """{"code":"unsupported_target","message":"No Klingon."}""");

        var translated = await TranslateAsync(_services, "Hello", "tl");

        Assert.Equal((ErrorKind.Validation, "translation.unsupported"), (translated.Error!.Kind, translated.Error.Code));
    }

    [Theory]
    [InlineData("""{"translated_text":"   ","detected_source_lang":"en"}""")]
    [InlineData("""{"detected_source_lang":"en"}""")]
    [InlineData("""{"translated_text":"Bonjour"}""")]
    public async Task An_answer_that_breaks_Lingos_contract_is_unexpected(string answer)
    {
        _lingo.AnswersJson(HttpStatusCode.OK, answer);

        var translated = await TranslateAsync(_services, "Hello", "fr");

        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, translated.Error!.Code);
    }

    [Fact]
    public async Task Lingo_failing_is_tried_again_since_a_translation_is_safe_to_repeat()
    {
        _lingo.Answers(HttpStatusCode.BadGateway).AnswersJson(HttpStatusCode.OK, """{"translated_text":"Hallo","detected_source_lang":"en"}""");

        var translated = await TranslateAsync(_services, "Hello", "de");

        Assert.Equal("Hallo", translated.Value.Value);
        Assert.Equal([1, 2], _lingo.Sent.Select(s => s.Attempt));
    }

    [Fact]
    public async Task Lingo_down_for_every_attempt_is_the_callers_to_try_again()
    {
        _lingo.Answers(HttpStatusCode.ServiceUnavailable).EveryTime();

        var translated = await TranslateAsync(_services, "Hello", "de");

        Assert.Equal((LeveeErrors.ProviderUnavailable, true), (translated.Error!.Code, translated.Error.Transient));
        Assert.All(_lingo.Sent, s => Assert.Equal("translate", s.Action));
    }

    [Fact]
    public async Task Lingos_rate_limit_is_the_callers_to_wait_out_and_never_waited_out_here()
    {
        _lingo.Answers(HttpStatusCode.TooManyRequests, retryAfter: TimeSpan.FromSeconds(20));

        var translated = await TranslateAsync(_services, "Hello", "fr");

        Assert.Equal((LeveeErrors.ProviderRateLimited, TimeSpan.FromSeconds(20)), (translated.Error!.Code, translated.Error.RetryAfter));
        Assert.Single(_lingo.Sent);
    }

    [Fact]
    public async Task Lingo_is_set_up_once_however_many_roots_compose_one_collection()
    {
        var (services, lingo) = Compose(roots: 2);
        await using var _ = services;
        lingo.AnswersJson(HttpStatusCode.OK, """{"translated_text":"Bonjour","detected_source_lang":"en"}""");

        var translated = await TranslateAsync(services, "Hello", "fr");

        Assert.Equal("Bonjour", translated.Value.Value);
    }

    [Fact]
    public async Task Lingo_chosen_without_its_settings_is_refused_naming_each_before_anything_is_sent()
    {
        var (services, lingo) = Compose(keyed: false);
        await using var _ = services;

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => TranslateAsync(services, "Hello", "fr"));

        Assert.Contains("Lingo:Url (Lingo__Url), LingoSettings.Url: unset", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Lingo:Key (Lingo__Key), LingoSettings.Key: unset", refused.Message, StringComparison.Ordinal);
        Assert.Empty(lingo.Sent);
    }

    [Fact]
    public async Task A_deployment_without_a_translator_answers_so_and_sends_nothing()
    {
        // Lingo's settings are Lingo's: unchosen, they needn't be set.
        var (services, lingo) = Compose(translator: "none", keyed: false);
        await using var _ = services;

        var translated = await TranslateAsync(services, "Hello", "fr");

        Assert.Equal("translation.off", translated.Error!.Code);
        Assert.Empty(lingo.Sent);
    }
}
