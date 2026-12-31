using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Levee.Identity.Pages.Account;

/// <summary>
/// Where a member answers a third-party client's request: the client by the name it gave and the host it's known by, where it
/// returns to, how it became known (neither way verifies who runs it), the partitions it could act in (theirs, and those under a
/// parent of theirs, a page at a time) and, at the one chosen, what it would be allowed and what's left out (each access word,
/// by its line, grouped by what's before its first dot). The answer goes back to the authorization endpoint with the request it
/// was asked for, answered once, and grants exactly what the page showed. Staff select its words, starting from what they last
/// granted the client there. Choosing where, the next page, selecting a group or every word, and counting post to this page,
/// which answers nothing.
/// </summary>
[Authorize(AuthenticationSchemes = "Identity.Application")]
internal sealed partial class ConsentModel(UserManager<IdentityUser> users, ThirdPartyStore store, ThirdPartyResources resources, Dispatcher dispatcher,
    IOpenIddictApplicationManager applications, PartitionNames names, ParentNames parentNames, Delegates delegates, ConsentChoices choices, LeveeIdentityOptions options,
    Microsoft.Extensions.Logging.ILogger<ConsentModel> log) : PageModel, IStatedPage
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

    /// <summary>For a member, the words asked that their roles at the chosen partition don't grant.</summary>
    public IReadOnlyList<ConsentWord> Omitted { get; private set; } = [];

    /// <summary>For a member, where it could act on this page, in the reach's order: the client's connection and the choice first.</summary>
    public IReadOnlyList<ConsentChoice> Choices { get; private set; } = [];

    /// <summary>The choice whose words the page shows; none until the member picks one, where a whole parent may be offered.</summary>
    public string? Chosen { get; private set; }

    /// <summary>The selection that shows the radio's choice on this same page; and the next page's, where there's more.</summary>
    public string Show { get; private set; } = "";

    public string? More { get; private set; }

    /// <summary>An answer came back: what it would grant at the partition chosen had changed since the page was shown.</summary>
    public bool Changed { get; private set; }

    /// <summary>The words by their group, in the groups' order.</summary>
    public IEnumerable<IGrouping<string, ConsentWord>> Groups => Words.GroupBy(w => w.Group).OrderBy(g => g.Key, StringComparer.Ordinal);

    /// <summary>Staff connect it again: what they last granted is selected, anything else marked new.</summary>
    public bool Remembered { get; private set; }

    /// <summary>The writes this page shows, sealed to its consent, posted back with the answer.</summary>
    public string Shown { get; private set; } = "";

    public IReadOnlyList<string> Partitions => [.. Choices.Select(c => c.Key)];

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

    // A member's selection: show:<page> or more:<page>, the page's start as the reach's cursor, sealed; anything else the first page.
    private const string ShowCommand = "show:";

    private const string MoreCommand = "more:";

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
        (Id, Asked) = (asked.Id, asked.Request);
        ClientName = await applications.GetDisplayNameAsync(application, HttpContext.RequestAborted) ?? asked.ClientId;
        ClientHost = kind == ThirdParty.Metadata ? new Uri(asked.ClientId).Host : "registered client " + asked.ClientId;
        RedirectHost = back.Authority;
        Loopback = back.IsLoopback || back.Host == "localhost";
        Registered = kind != ThirdParty.Metadata;
        ResourceName = resource.Mark.Name;
        var writes = lines.Where(l => delegates.Mutates(l.Word)).Select(l => l.Word).ToHashSet(StringComparer.Ordinal);
        if (!Staff)
        {
            await MemberAsync(user.Id, asked, application, resource, lines.Select(l => (l.Word, l.Line!)).ToList(), writes, posted is not null);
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

    private async Task MemberAsync(string subject, ConsentRequest asked, object application, Resource resource, IReadOnlyList<(string Word, string Line)> lines,
        HashSet<string> writes, bool selecting)
    {
        var ct = HttpContext.RequestAborted;
        // From here on answered by no Host of an earlier release, whose answer would grant what this page leaves out.
        if (!asked.Request.ContainsKey(ThirdParty.ReachField))
        {
            await store.MarkReachAsync(asked.Id, subject, ct);
        }
        var command = selecting ? (string?)Request.Form[ThirdParty.SelectField] : null;
        var start = Cursor(command);
        // A parent's choice comes sealed to this consent; one that doesn't open chooses nothing, never a partition of its text.
        var chosen = ConsentShown.Kept(HttpContext, asked.Id, selecting ? (string?)Request.Form[ThirdParty.PartitionField] : (string?)Request.Query[ThirdParty.PartitionField]);
        var parents = options.ThirdParty?.Parents == true;
        Changed = !selecting && Request.Query[ThirdParty.ChangedMarker] == "1";
        var applicationId = (await applications.GetIdAsync(application, ct))!;
        ConsentReach reach;
        IReadOnlySet<string>? held = null;
        try
        {
            var offer = delegates.Offered(asked);
            var connected = await delegates.ConnectedAsync(subject, application, resource.Id, offer, ct);
            reach = await choices.ReadAsync(subject, chosen is null ? connected : [chosen, .. connected], start, offer, ct, parents);
            ParentLabels = await parentNames.OfAsync(subject, [.. reach.Choices.Where(c => c.Level == ScopeLevel.Parent).Select(c => c.Parent!)], ct);
            Choices = [.. Labelled(reach.Choices)];
            // Where a whole parent may be offered, the member picks: only what they connected this client to before is chosen for them.
            Chosen = Choices.FirstOrDefault(c => c.Key == chosen)?.Key
                ?? (parents ? connected.FirstOrDefault(Partitions.Contains) : Choices.Count > 0 ? Choices[0].Key : null);
            if (ThirdParty.ChosenParent(Chosen) is { } parent)
            {
                held = await dispatcher.ParentMemberGrantsAsync(subject, parent, ct);
            }
            else if (Chosen is not null)
            {
                held = await dispatcher.MemberGrantsAsync(subject, Chosen, ct);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Refused = "Your memberships couldn't be read; try again.";
            return;
        }
        if (Choices.Count == 0)
        {
            Refused = "You're a member of no partition a client could act in.";
            return;
        }
        if (Chosen is not null)
        {
            Words = [.. lines.Where(l => held?.Contains(l.Word) == true).Select(l => new ConsentWord(l.Word, l.Line, writes.Contains(l.Word), selected: true, isNew: false))];
            Omitted = [.. lines.Where(l => held?.Contains(l.Word) != true).Select(l => new ConsentWord(l.Word, l.Line, writes.Contains(l.Word), selected: false, isNew: false))];
        }
        var partitionNames = await names.OfAsync(subject, [.. Partitions.Where(k => ThirdParty.ChosenParent(k) is null)], ct);
        Names = new Dictionary<string, string>(partitionNames.Concat(Choices.Where(c => c.Level == ScopeLevel.Parent)
            .Select(c => KeyValuePair.Create(c.Key, ParentLabels.GetValueOrDefault(c.Parent!, ParentNames.Unnamed)))), StringComparer.Ordinal);
        Show = ShowCommand + (start is null ? "" : ConsentShown.Seal(HttpContext, start));
        More = reach.Next is { } next ? MoreCommand + ConsentShown.Seal(HttpContext, next) : null;
        Shown = ConsentShown.Seal(HttpContext, new MemberShown(Id, applicationId, [.. Words.Select(w => w.Word)],
            [.. Words.Where(w => w.Mutates).Select(w => w.Word)], [.. Partitions], Chosen));
    }

    /// <summary>What each parent offered is called by the app's read; one it doesn't name is absent.</summary>
    private IReadOnlyDictionary<string, string> ParentLabels { get; set; } = new Dictionary<string, string>();

    /// <summary>Whether the chosen key is a whole parent's: the page says the client acts in all of it.</summary>
    public bool ChosenIsParent => ThirdParty.ChosenParent(Chosen) is not null;

    /// <summary>
    /// The choices the page can tell apart: every partition, and each parent by a label no other parent offered shares (its name,
    /// or, for the one parent the app names none of, said plainly); parents sharing one are offered none of them as a whole, since
    /// nothing would tell them apart without their keys.
    /// </summary>
    private IEnumerable<ConsentChoice> Labelled(IReadOnlyList<ConsentChoice> offered)
    {
        var shared = offered.Where(c => c.Level == ScopeLevel.Parent).GroupBy(c => ParentLabels.GetValueOrDefault(c.Parent!, ParentNames.Unnamed), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1).SelectMany(g => g).Select(c => c.Key).ToHashSet(StringComparer.Ordinal);
        if (shared.Count > 0)
        {
            LogIndistinctParents(log, shared.Count);
        }
        return offered.Where(c => !shared.Contains(c.Key));
    }

    [Microsoft.Extensions.Logging.LoggerMessage(Microsoft.Extensions.Logging.LogLevel.Warning, "A member belongs to {Count} organizations the consent page would call by one name, "
        + "the app's or none, so it offers none of them as a whole: nothing would tell them apart without their keys. "
        + "Fix: name each apart, o.ThirdPartyClients(t => t.ParentConnections().ParentNames(org => new <YourNameOrganization>(org))), its read answering a name no other of the member's organizations has.")]
    private static partial void LogIndistinctParents(Microsoft.Extensions.Logging.ILogger logger, int count);

    // Where a page of the member's reach starts: the cursor a selection carries, none for the first page or one that doesn't open.
    private ReachCursor? Cursor(string? command) => command switch
    {
        { } c when c.StartsWith(ShowCommand, StringComparison.Ordinal) => ConsentShown.Cursor(HttpContext, c[ShowCommand.Length..]),
        { } c when c.StartsWith(MoreCommand, StringComparison.Ordinal) => ConsentShown.Cursor(HttpContext, c[MoreCommand.Length..]),
        _ => null,
    };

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
        Words, [.. Choices.OrderByDescending(c => c.Key == Chosen).Select(c => new ConsentPartition(Wire(c.Key), Names.GetValueOrDefault(c.Key, c.Key), c.Direct, c.Parent, c.Key == Chosen, c.Level))],
        Refused is null && Asked.Count > 0
            ? AppPages.Form(HttpContext, Action, [.. Posted, (ThirdParty.ConsentField, Id.ToString()), (ThirdParty.ShownField, (string?)Shown)])
            : null,
        Consents, Staff, Refused is null && Staff ? AppPages.Form(HttpContext, SelectAction, (ThirdParty.ShownField, Shown)) : null,
        Omitted,
        Refused is null && !Staff ? AppPages.Form(HttpContext, SelectAction, (ThirdParty.SelectField, Show)) : null,
        Refused is null && !Staff && More is not null ? AppPages.Form(HttpContext, SelectAction, (ThirdParty.SelectField, More), (ThirdParty.PartitionField, Chosen is null ? null : Wire(Chosen))) : null,
        Changed);

    /// <summary>What a choice's radio posts: a partition's key, a parent's sealed to this consent.</summary>
    public string Wire(string key) => ConsentShown.Wire(HttpContext, Id, key);

    /// <summary>The request posted back with the answer: the client's own fields, never those the provider keeps beside them.</summary>
    public IEnumerable<(string Name, string? Value)> Posted => Asked.Where(a => !ThirdParty.Added(a.Key)).Select(a => (a.Key, (string?)a.Value));
}
