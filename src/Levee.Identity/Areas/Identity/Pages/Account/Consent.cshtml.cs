using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Levee.Identity.Pages.Account;

/// <summary>
/// Where a member answers a third-party client's request: the client by the name it gave and the host it's known by, where it
/// returns to, how it became known (neither way verifies who runs it), what it would be allowed (each access word, by its
/// line) and the partition it would act in. The answer goes back to the authorization endpoint with the request it was asked for, answered once.
/// </summary>
internal sealed class ConsentModel(UserManager<IdentityUser> users, ThirdPartyStore store, ThirdPartyResources resources, Dispatcher dispatcher,
    IOpenIddictApplicationManager applications, PartitionNames names) : PageModel
{
    private const string Unanswerable = "That request isn't one waiting for your answer. Start again from the app.";

    public Guid Id { get; private set; }

    public string? Refused { get; private set; }

    public string ClientName { get; private set; } = "";

    public string ClientHost { get; private set; } = "";

    public string RedirectHost { get; private set; } = "";

    public bool Loopback { get; private set; }

    /// <summary>It registered itself here (dynamic registration), rather than being known by its metadata document.</summary>
    public bool Registered { get; private set; }

    public string ResourceName { get; private set; } = "";

    public IReadOnlyDictionary<string, string> Asked { get; private set; } = new Dictionary<string, string>();

    public IReadOnlyList<(string Word, string Line)> Words { get; private set; } = [];

    public IReadOnlyList<string> Partitions { get; private set; } = [];

    /// <summary>What each partition is called, its key where the app names none; the key is what's posted.</summary>
    public IReadOnlyDictionary<string, string> Names { get; private set; } = new Dictionary<string, string>();

    public string Action => Asked.Count == 0 ? "" : HttpContext.Request.PathBase + "/" + IdentityEndpoints.Authorize;

    public string Consents => HttpContext.Request.PathBase + ThirdParty.ConsentsPage;

    public async Task<IActionResult> OnGetAsync(Guid id)
    {
        // Never inside another site's frame, where a click could be borrowed.
        Response.Headers.XFrameOptions = "DENY";
        Response.Headers.ContentSecurityPolicy = "frame-ancestors 'none'";
        // Asked of the person a sign-in carrying a guest proved, where it does: their consent is its last step.
        var moving = GuestMoveFlow.Named(HttpContext);
        if (moving is null && !(await HttpContext.AuthenticateAsync(IdentityConstants.ApplicationScheme)).Succeeded)
        {
            return Challenge(IdentityConstants.ApplicationScheme);
        }
        if (await PersonAsync(id, moving) is not { } user || await store.AskedAsync(id, user.Id, HttpContext.RequestAborted, moving) is not { } asked
            || await applications.FindByClientIdAsync(asked.ClientId, HttpContext.RequestAborted) is not { } application
            || !asked.Request.TryGetValue(Parameters.RedirectUri, out var redirect) || !Uri.TryCreate(redirect, UriKind.Absolute, out var back)
            || !asked.Request.TryGetValue(Parameters.Resource, out var named) || resources.Find(named) is not { } resource)
        {
            Refused = Unanswerable;
            return Page();
        }
        // The words as they were resolved when the consent was asked: exactly what the answer grants, so each must still be offered and described.
        var words = asked.Request.GetValueOrDefault(ThirdParty.WordsField)?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];
        var lines = words.Select(w => (Word: w, Line: resource.Mark.Access.Contains(w, StringComparer.Ordinal) ? dispatcher.Line(w) : null)).ToList();
        if (lines.Count == 0 || lines.Any(l => l.Line is null))
        {
            Refused = Unanswerable;
            return Page();
        }
        var kind = ThirdParty.Kind(await applications.GetPropertiesAsync(application, HttpContext.RequestAborted));
        (Id, Asked, Partitions) = (asked.Id, asked.Request, asked.Partitions);
        ClientName = await applications.GetDisplayNameAsync(application, HttpContext.RequestAborted) ?? asked.ClientId;
        ClientHost = kind == ThirdParty.Metadata ? new Uri(asked.ClientId).Host : "registered client " + asked.ClientId;
        RedirectHost = back.Authority;
        Loopback = back.IsLoopback || back.Host == "localhost";
        Registered = kind != ThirdParty.Metadata;
        ResourceName = resource.Mark.Name;
        Words = [.. lines.Select(l => (l.Word, l.Line!))];
        Names = await names.OfAsync(user.Id, Partitions, HttpContext.RequestAborted);
        return Page();
    }

    private async Task<IdentityUser?> PersonAsync(Guid id, string? moving)
    {
        if (moving is null)
        {
            return await users.GetUserAsync(User);
        }
        // The move this page names, for the authorization request its ask was made for.
        var ct = HttpContext.RequestAborted;
        if (await HttpContext.RequestServices.GetRequiredService<GuestMoveStore>().FindAsync(moving, ct) is not { } move
            || await store.AskedAsync(id, move.Member, ct, moving) is not { } asked)
        {
            return null;
        }
        return await HttpContext.RequestServices.GetRequiredService<GuestMoveFlow>().CallerAsync(HttpContext, GuestMoveFlow.Authorize(asked.Request
            .Select(p => new KeyValuePair<string, Microsoft.Extensions.Primitives.StringValues>(p.Key, p.Value))), ct, moving) is var (_, person) ? person : null;
    }
}
