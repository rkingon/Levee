using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Levee.Identity.Pages.Account;

/// <summary>
/// Where a member answers a third-party client's request: the client by the name it gave and the host it's known by, where it
/// returns to, how it became known (neither way verifies who runs it), what it would be allowed (each access word, by its
/// line, grouped by what's before its first dot) and the partition it would act in. The answer goes back to the authorization
/// endpoint with the request it was asked for, answered once. Staff select its words, starting from what they last granted the
/// client there; selecting a group or every word, and counting, post to this page, which answers nothing.
/// </summary>
[Authorize(AuthenticationSchemes = "Identity.Application")]
internal sealed class ConsentModel(UserManager<IdentityUser> users, ThirdPartyStore store, ThirdPartyResources resources, Dispatcher dispatcher,
    IOpenIddictApplicationManager applications, PartitionNames names, Delegates delegates) : PageModel, IStatedPage
{
    /// <summary>Staff connect it for themselves: each word theirs to select, none in a partition.</summary>
    public bool Staff { get; private set; }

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

    public IReadOnlyList<ConsentWord> Words { get; private set; } = [];

    /// <summary>The words by their group, in the groups' order.</summary>
    public IEnumerable<IGrouping<string, ConsentWord>> Groups => Words.GroupBy(w => w.Group).OrderBy(g => g.Key, StringComparer.Ordinal);

    /// <summary>Staff connect it again: what they last granted is selected, anything else marked new.</summary>
    public bool Remembered { get; private set; }

    /// <summary>The writes this page shows, sealed to its consent, posted back with the answer.</summary>
    public string Shown { get; private set; } = "";

    public IReadOnlyList<string> Partitions { get; private set; } = [];

    /// <summary>What each partition is called, its key where the app names none; the key is what's posted.</summary>
    public IReadOnlyDictionary<string, string> Names { get; private set; } = new Dictionary<string, string>();

    public string Action => Asked.Count == 0 ? "" : HttpContext.Request.PathBase + IdentityEndpoints.Paths(HttpContext).Authorize;

    /// <summary>Where a selection posts: this page's own handler, wherever the Host moved it.</summary>
    public string SelectAction => Url.Page("Consent", "Select", new { id = Id }) ?? "";

    public string Consents => HttpContext.Request.PathBase + SignInPages.Of(HttpContext).Consents;

    public async Task<IActionResult> OnGetAsync(Guid id)
    {
        await ShowAsync(id, posted: null);
        return Page();
    }

    /// <summary>
    /// Every word or none, a group's or none of it, or the count again: the boxes as they were posted, changed so, shown again. The
    /// consent is read, never answered; its id is the address's alone, since the form also carries the client's own parameters.
    /// </summary>
    public async Task<IActionResult> OnPostSelectAsync()
    {
        await ShowAsync(Guid.TryParse((string?)Request.Query["id"], out var id) ? id : Guid.Empty, Request.Form[ThirdParty.WordField].OfType<string>().ToHashSet(StringComparer.Ordinal));
        return Page();
    }

    private async Task ShowAsync(Guid id, IReadOnlySet<string>? posted)
    {
        // Never inside another site's frame, where a click could be borrowed: a policy of its own beside the Host's, each enforced.
        Response.Headers.XFrameOptions = "DENY";
        Response.Headers.ContentSecurityPolicy = Microsoft.Extensions.Primitives.StringValues.Concat(Response.Headers.ContentSecurityPolicy, "frame-ancestors 'none'");
        if (await PresentedCookie.AccountAsync(HttpContext, users) is not { } user || await store.AskedAsync(id, user.Id, HttpContext.RequestAborted) is not { } asked
            || await applications.FindByClientIdAsync(asked.ClientId, HttpContext.RequestAborted) is not { } application
            || !asked.Request.TryGetValue(Parameters.RedirectUri, out var redirect) || !Uri.TryCreate(redirect, UriKind.Absolute, out var back)
            || !asked.Request.TryGetValue(Parameters.Resource, out var named) || resources.Find(named) is not { } resource)
        {
            Refused = Unanswerable;
            return;
        }
        // The words as they were resolved when the consent was asked: exactly what the answer grants, so each must still be offered and described.
        var words = asked.Request.GetValueOrDefault(ThirdParty.WordsField)?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];
        Staff = asked.Request.ContainsKey(ThirdParty.StaffField);
        var offered = Staff ? resource.Staff : resource.Mark.Access;
        var lines = words.Select(w => (Word: w, Line: offered.Contains(w, StringComparer.Ordinal) ? dispatcher.Line(w) : null)).ToList();
        if (lines.Count == 0 || lines.Any(l => l.Line is null))
        {
            Refused = Unanswerable;
            return;
        }
        var kind = ThirdParty.Kind(await applications.GetPropertiesAsync(application, HttpContext.RequestAborted));
        (Id, Asked, Partitions) = (asked.Id, asked.Request, asked.Partitions);
        ClientName = await applications.GetDisplayNameAsync(application, HttpContext.RequestAborted) ?? asked.ClientId;
        ClientHost = kind == ThirdParty.Metadata ? new Uri(asked.ClientId).Host : "registered client " + asked.ClientId;
        RedirectHost = back.Authority;
        Loopback = back.IsLoopback || back.Host == "localhost";
        Registered = kind != ThirdParty.Metadata;
        ResourceName = resource.Mark.Name;
        var writes = lines.Where(l => delegates.Mutates(l.Word)).Select(l => l.Word).ToHashSet(StringComparer.Ordinal);
        if (!Staff)
        {
            Words = [.. lines.Select(l => new ConsentWord(l.Word, l.Line!, writes.Contains(l.Word), selected: true, isNew: false))];
            Names = await names.OfAsync(user.Id, Partitions, HttpContext.RequestAborted);
            return;
        }
        // Remembered only for this staff member, grant, client and resource: never another's choice, or one made under another grant.
        var applicationId = (await applications.GetIdAsync(application, HttpContext.RequestAborted))!;
        var remembered = Guid.TryParse(asked.Request[ThirdParty.StaffField], out var grant)
            ? await store.RememberedAsync(user.Id, grant, applicationId, resource.Id, HttpContext.RequestAborted)
            : null;
        Remembered = remembered is not null;
        // A word remembered as a read that writes now is the person's to tick again; so is a box posted ticked while it read.
        var vouched = posted is null ? null : ConsentShown.Of(HttpContext, Id, applicationId);
        var selected = posted is null
            ? lines.Where(l => remembered is null ? !writes.Contains(l.Word) : remembered.Granted.Contains(l.Word) && (!writes.Contains(l.Word) || remembered.Writes.Contains(l.Word)))
                .Select(l => l.Word).ToHashSet(StringComparer.Ordinal)
            : Selection(lines.Select(l => l.Word), posted.Where(w => !writes.Contains(w) || vouched!.Contains(w)));
        Words = [.. lines.Select(l => new ConsentWord(l.Word, l.Line!, writes.Contains(l.Word), selected.Contains(l.Word),
            isNew: remembered is not null && !remembered.Granted.Contains(l.Word)))];
        Shown = ConsentShown.Seal(HttpContext, Id, applicationId, writes);
    }

    // What a selection posted asks: every word, none, a group's or none of a group's, or the boxes as they were (a count, or no
    // one command). Only words offered are ever selected.
    private HashSet<string> Selection(IEnumerable<string> offered, IEnumerable<string> ticked)
    {
        var words = offered.ToList();
        var selected = ticked.Where(words.Contains).ToHashSet(StringComparer.Ordinal);
        if (Request.Form[ThirdParty.SelectField] is not [{ } command])
        {
            return selected;
        }
        var parts = command.Split(':', 2);
        if (parts[0] is not ("all" or "none"))
        {
            return selected;
        }
        var group = parts.Length == 2 ? parts[1] : null;
        foreach (var word in words.Where(w => group is null || ConsentWord.GroupOf(w) == group))
        {
            if (parts[0] == "all")
            {
                selected.Add(word);
            }
            else
            {
                selected.Remove(word);
            }
        }
        return selected;
    }

    public object State() => new ConsentState(Refused, ClientName, ClientHost, RedirectHost, Loopback, Registered, ResourceName,
        Words, [.. Partitions.Select(p => new ConsentPartition(p, Names.GetValueOrDefault(p, p)))],
        Refused is null && Asked.Count > 0
            ? AppPages.Form(HttpContext, Action, [.. Asked.Select(a => (a.Key, (string?)a.Value)), (ThirdParty.ConsentField, Id.ToString()),
                .. Staff ? [(ThirdParty.ShownField, (string?)Shown)] : Array.Empty<(string, string?)>()])
            : null,
        Consents, Staff, Refused is null && Staff ? AppPages.Form(HttpContext, SelectAction, (ThirdParty.ShownField, Shown)) : null);
}
