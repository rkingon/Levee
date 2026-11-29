using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Levee;
using Levee.Generated;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Sample.Adapters;
using Sample.Application;
using Sample.Domain;

namespace Sample.Tests;

/// <summary>Lingo over the wire, faked: it answers in turn, the last answer repeating, and keeps what it was sent.</summary>
internal sealed class FakeLingo : HttpMessageHandler
{
    private readonly ConcurrentQueue<(HttpStatusCode Status, string Body)> _answers = new();
    private (HttpStatusCode Status, string Body) _last;

    public ConcurrentQueue<(string Uri, string? Bearer, string Body)> Sent { get; } = new();

    public FakeLingo Answers(HttpStatusCode status, string body)
    {
        _answers.Enqueue((status, body));
        return this;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Sent.Enqueue((request.RequestUri!.ToString(), request.Headers.Authorization?.ToString(), await request.Content!.ReadAsStringAsync(cancellationToken)));
        var (status, body) = _answers.TryDequeue(out var next) ? _last = next : _last;
        return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }
}

/// <summary>
/// The translations port through its Lingo adapter, as the app composes it, over a fake of Lingo's wire: everything above the
/// wire (the typed client, its retries, its reading of Lingo's answers, the adapter's mapping) is what runs in production.
/// </summary>
public sealed class TranslationTests : IDisposable
{
    private readonly FakeLingo _lingo = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _lingo.Dispose();

    private async Task<Result<NoteText>> TranslateAsync(string text, string language, string translator = "lingo", int roots = 1)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Sample:BannedWords"] = "none",
            ["Sample:Translations"] = translator,
            ["Lingo:Url"] = "https://lingo.test/",
            ["Lingo:Key"] = "key-1",
            ["Lingo:Calls:RetryDelay"] = "00:00:00",
        }).Build();
        var services = new ServiceCollection().AddLogging();
        for (var root = 0; root < roots; root++)
        {
            services.AddLeveeOperations(configuration);
        }
        services.ConfigureHttpClientDefaults(http => http.ConfigurePrimaryHttpMessageHandler(() => _lingo));
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ITranslations>().TranslateAsync(NoteText.From(text).Value, Language.From(language).Value, Ct);
    }

    [Fact]
    public async Task A_note_is_translated_by_Lingo_with_its_key()
    {
        _lingo.Answers(HttpStatusCode.OK, """{"translated_text":"Bonjour","detected_source_lang":"en"}""");

        var translated = await TranslateAsync("Hello", "FR");

        Assert.Equal("Bonjour", translated.Value.Value);
        Assert.Equal(("https://lingo.test/v1/translations", "Bearer key-1", """{"text":"Hello","target_lang":"fr"}"""), Assert.Single(_lingo.Sent));
    }

    [Fact]
    public async Task A_language_Lingo_doesnt_translate_into_is_the_callers_to_hear()
    {
        _lingo.Answers(HttpStatusCode.UnprocessableEntity, """{"code":"unsupported_target","message":"No Klingon."}""");

        var translated = await TranslateAsync("Hello", "tl");

        Assert.Equal((ErrorKind.Validation, "translation.unsupported"), (translated.Error!.Kind, translated.Error.Code));
    }

    [Theory]
    [InlineData("""{"translated_text":"   ","detected_source_lang":"en"}""")]
    [InlineData("""{"detected_source_lang":"en"}""")]
    [InlineData("""{"translated_text":"Bonjour"}""")]
    public async Task An_answer_that_breaks_Lingos_contract_is_unexpected(string answer)
    {
        _lingo.Answers(HttpStatusCode.OK, answer);

        var translated = await TranslateAsync("Hello", "fr");

        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, translated.Error!.Code);
    }

    [Fact]
    public async Task Lingo_failing_is_tried_again_since_a_translation_is_safe_to_repeat()
    {
        _lingo.Answers(HttpStatusCode.BadGateway, "").Answers(HttpStatusCode.OK, """{"translated_text":"Hallo","detected_source_lang":"en"}""");

        var translated = await TranslateAsync("Hello", "de");

        Assert.Equal("Hallo", translated.Value.Value);
        Assert.Equal(2, _lingo.Sent.Count);
    }

    [Fact]
    public async Task Lingo_is_set_up_once_however_many_roots_compose_one_collection()
    {
        _lingo.Answers(HttpStatusCode.OK, """{"translated_text":"Bonjour","detected_source_lang":"en"}""");

        var translated = await TranslateAsync("Hello", "fr", roots: 2);

        Assert.Equal("Bonjour", translated.Value.Value);
    }

    [Fact]
    public async Task A_deployment_without_a_translator_answers_so_and_sends_nothing()
    {
        var translated = await TranslateAsync("Hello", "fr", translator: "none");

        Assert.Equal("translation.off", translated.Error!.Code);
        Assert.Empty(_lingo.Sent);
    }
}
