using System.Net;
using System.Text.Json.Serialization;
using Levee;
using Levee.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Sample.Application;
using Sample.Domain;

namespace Sample.Adapters;

/// <summary>Lingo's translation API as Lingo writes it: its records and its action, read strictly, seen nowhere past this project.</summary>
[Provider("lingo", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed class LingoApi(ProviderClient<LingoApi> lingo)
{
    /// <summary>A translation changes nothing at Lingo: sent again, it translates again, and any operation may ask for one.</summary>
    [ProviderAction("translate", Acts.Reads)]
    public Task<Result<LingoTranslation>> TranslateAsync(LingoTranslate request, CancellationToken ct) =>
        lingo.SendAsync(ProviderRequest.Post("v1/translations", request), reply => reply.Status switch
        {
            HttpStatusCode.OK => reply.Read<LingoTranslation>(),
            // A language Lingo doesn't translate into is the caller's to hear, not a failure of Lingo's.
            HttpStatusCode.UnprocessableEntity => reply.Read<LingoRefusal>().Bind<LingoTranslation>(refusal => refusal.Code == "unsupported_target"
                ? Error.Validation("translation.unsupported", "Notes can't be translated into that language.")
                : reply.Unexpected($"a refusal Lingo doesn't document, {refusal.Code}")),
            _ => reply.Unexpected(),
        }, ct);
}

internal sealed record LingoTranslate(string Text, string TargetLang);

internal sealed record LingoTranslation(string TranslatedText, string DetectedSourceLang);

/// <summary>What the action reads of Lingo's refusal: its code. Lingo's text for people isn't the app's to repeat.</summary>
internal sealed record LingoRefusal(string Code);

/// <summary>
/// Lingo in Development: a translation that says what it was asked into, so a translated note is told from its text, and
/// the language Lingo doesn't translate into (<c>xx</c>) refused as Lingo refuses it.
/// </summary>
[StandIn(typeof(LingoApi))]
internal sealed class LingoStandIn : ILingoApiStandIn
{
    public StandInAnswer Translate(StandInRequest request) => request.Body<LingoTranslate>() is var asked && asked.TargetLang == "xx"
        ? Vendor.Refuses(HttpStatusCode.UnprocessableEntity, new LingoRefusal("unsupported_target"))
        : StandInAnswer.Json(HttpStatusCode.OK, new LingoTranslation($"[{asked.TargetLang}] {asked.Text}", "en"));
}

/// <summary>Translations by Lingo, its answer mapped into the app's own note text.</summary>
[Adapter("lingo")]
internal sealed class LingoTranslations(LingoApi lingo) : ITranslations
{
    public async Task<Result<NoteText>> TranslateAsync(NoteText text, Language language, CancellationToken ct) =>
        (await lingo.TranslateAsync(new LingoTranslate(text.Value, language.Code), ct))
            .Bind(translation => NoteText.From(translation.TranslatedText) is { IsSuccess: true } translated
                ? translated
                // Lingo's record allows an empty text; a note's doesn't, so the answer broke what Lingo promises it translates.
                : Error.Conflict(LeveeErrors.ProviderUnexpectedResponse, "Lingo answered an empty translation."));
}

/// <summary>No translator: a deployment without one answers so, and nothing else changes.</summary>
[Adapter("none")]
internal sealed class NoTranslations : ITranslations
{
    public Task<Result<NoteText>> TranslateAsync(NoteText text, Language language, CancellationToken ct) =>
        Task.FromResult<Result<NoteText>>(Error.NotFound("translation.off", "Notes aren't translated here."));
}

/// <summary>
/// Lingo's address and key, needed only where Lingo translates (<c>Sample:Translations</c> is <c>lingo</c>), so a deployment
/// without a translator sets neither. Checked with every other setting as the Host starts.
/// </summary>
[Settings("Lingo", Adapter = typeof(LingoTranslations))]
internal sealed partial record LingoSettings(Uri Url, [property: Secret] string Key);

internal static class LingoSetup
{
    /// <summary>Lingo's typed client, registered wherever the app composes, its calls' timeouts and retries from <c>Lingo:Calls</c>.</summary>
    [AdapterSetup]
    internal static void AddLingo(IServiceCollection services, IConfiguration configuration)
    {
        services.AddTransient<LingoKey>();
        services.AddLeveeProvider<LingoApi, LingoSettings>(settings => settings.Url, options => configuration.GetSection("Lingo:Calls").Bind(options))
            .AddHttpMessageHandler<LingoKey>();
    }
}

internal sealed class LingoKey(LingoSettings settings) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Headers.Authorization = new("Bearer", settings.Key);
        return base.SendAsync(request, cancellationToken);
    }
}
