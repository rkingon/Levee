using System.Security.Claims;

namespace Levee;

/// <summary>Which authentication a capture is of, and so which decisions may read it.</summary>
internal enum EvidenceKind
{
    /// <summary>A bearer credential one of Levee's schemes validated: what an entry point maps.</summary>
    Credential,

    /// <summary>The provider's browser session as a route that names <c>Levee.Identity.Session</c> reads it.</summary>
    Session,

    /// <summary>The provider's own sign-in cookie, as the browser presented it: what its pages act for.</summary>
    Browser,

    /// <summary>A sign-in cookie whose sign-in had ended: who it was, for the sign-out that ends in it alone.</summary>
    EndedBrowser,

    /// <summary>An external provider's answer, kept in Identity's external cookie for the callback that reads it.</summary>
    External,
}

/// <summary>
/// One answer of one of Levee's schemes, taken from its handler before the request's authentication service (and so any
/// claims transformation or decorator of the app's) saw it: its claims and properties copied together, and the properties
/// object the answer carries, which is how a result made of it is known. Never handed out: each read is a fresh copy.
/// </summary>
internal sealed class EvidenceCapture
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, object> Bindings = new();
    private static readonly object Captured = new();
    private static readonly object TicketPrincipal = new();

    private readonly ClaimsPrincipal _claims;
    private readonly Dictionary<string, string?> _items;
    private readonly Dictionary<string, object?> _parameters = new(StringComparer.Ordinal);

    public EvidenceCapture(object owner, string scheme, EvidenceKind kind, ClaimsPrincipal claims, IDictionary<string, string?> items, object binding, string? token,
        ValidatedCredential? credential, object? endpoint, IDictionary<string, object?>? parameters = null)
    {
        // What a handler keeps beside its items that a mapping read before (OpenIddict's token principal, the ticket's own): the
        // ticket's principal kept as that, another copied, plain values as they are, anything else not kept.
        foreach (var (key, value) in parameters ?? new Dictionary<string, object?>())
        {
            if (ReferenceEquals(value, claims))
            {
                _parameters[key] = TicketPrincipal;
            }
            else if (value is ClaimsPrincipal principal)
            {
                _parameters[key] = Copy(principal);
            }
            else if (value is null or string or bool or int or long or DateTimeOffset or DateTime or TimeSpan or Guid || value is Enum)
            {
                _parameters[key] = value;
            }
        }
        Owner = owner;
        Scheme = scheme;
        Kind = kind;
        _claims = Copy(claims);
        _items = new(items, StringComparer.Ordinal);
        Binding = binding;
        Token = token;
        Credential = credential;
        Endpoint = endpoint;
        Bindings.AddOrUpdate(binding, Captured);
    }

    /// <summary>
    /// Whether <paramref name="properties"/> is the binding of a capture, whichever request's: an answer carrying it is Levee's,
    /// never the app's own. Only that it was is kept, so nothing of the request outlives it here.
    /// </summary>
    public static bool IsBinding(object? properties) => properties is not null && Bindings.TryGetValue(properties, out _);

    /// <summary>The request whose own scheme answered it: no other request's selection is made of it.</summary>
    public object Owner { get; }

    public string Scheme { get; }

    public EvidenceKind Kind { get; }

    /// <summary>The properties object of the answer it was taken from: a result carrying this very object is made of it.</summary>
    public object Binding { get; }

    /// <summary>The bearer token the answer carried, where it's a token's.</summary>
    public string? Token { get; }

    /// <summary>What a bearer credential was validated as (kind, subject, connection, words, recheck); null for any other kind.</summary>
    public ValidatedCredential? Credential { get; }

    /// <summary>The endpoint the request was routed to as it was validated: a token is taken for one resource's audience.</summary>
    public object? Endpoint { get; }

    public ClaimsPrincipal Claims() => Copy(_claims);

    public Dictionary<string, string?> Items() => new(_items, StringComparer.Ordinal);

    /// <summary>Its parameters, fresh copies, the ticket's own principal where it was one of them <paramref name="user"/>, the view's.</summary>
    public Dictionary<string, object?> Parameters(ClaimsPrincipal user) => _parameters.ToDictionary(p => p.Key,
        p => ReferenceEquals(p.Value, TicketPrincipal) ? user : p.Value is ClaimsPrincipal principal ? Copy(principal) : p.Value, StringComparer.Ordinal);

    public string? Item(string key) => _items.TryGetValue(key, out var value) ? value : null;

    /// <summary>Every identity cloned, each claim with it: nothing of the copy is shared with what it was made from.</summary>
    public static ClaimsPrincipal Copy(ClaimsPrincipal principal) => new(principal.Identities.Select(i => i.Clone()));
}

/// <summary>How one call to the request's authentication service answered.</summary>
internal enum AttemptState
{
    NoResult,
    Succeeded,
    Failed,
}

/// <summary>
/// One call made through the request's authentication service, as Levee's observer of it saw it answered, with every answer
/// of Levee's schemes and every further call made while it ran (a forwarding scheme's): what proves where its answer came from.
/// </summary>
internal sealed class EvidenceAttempt(string? requested, EvidenceAttempt? parent, object owner)
{
    private readonly Lock _gate = new();
    private readonly List<EvidenceCapture> _answered = [];
    private readonly List<string> _failed = [];
    private readonly List<EvidenceAttempt> _inner = [];

    public string? Requested { get; } = requested;

    /// <summary>The scheme the call asked for, the request's default as it ran where it named none.</summary>
    public string? Resolved { get; set; }

    public EvidenceAttempt? Parent { get; } = parent;

    /// <summary>The request the call authenticated: what it answered is that request's alone, whichever call it ran within.</summary>
    public object Owner { get; } = owner;

    /// <summary>Whether it asked for the request's default scheme as that scheme was when it ran: the default authentication.</summary>
    public bool Default { get; set; }

    /// <summary>
    /// Which run of the request's pipeline it ran in, by the features a status page or an error handler sets as it runs the
    /// pipeline again: each run authenticates for its own endpoint.
    /// </summary>
    public (object? ReExecuted, object? Handled) Execution { get; set; }

    public AttemptState State { get; private set; }

    /// <summary>The answer object the service returned: a result that is this very object is this attempt's.</summary>
    public object? Answer { get; private set; }

    public object? Properties { get; private set; }

    public string? TicketScheme { get; private set; }

    public string? Token { get; private set; }

    public void Answered(AttemptState state, object? answer, object? properties, string? ticketScheme, string? token) =>
        (State, Answer, Properties, TicketScheme, Token) = (state, answer, properties, ticketScheme, token);

    public void Captured(EvidenceCapture capture)
    {
        lock (_gate)
        {
            _answered.Add(capture);
        }
    }

    public void Failed(string scheme)
    {
        lock (_gate)
        {
            _failed.Add(scheme);
        }
    }

    public void Inner(EvidenceAttempt attempt)
    {
        lock (_gate)
        {
            _inner.Add(attempt);
        }
    }

    /// <summary>Every capture answered within this attempt, its inner calls' included.</summary>
    public IReadOnlyList<EvidenceCapture> AnsweredWithin()
    {
        lock (_gate)
        {
            return [.. _answered, .. _inner.SelectMany(i => i.AnsweredWithin())];
        }
    }

    /// <summary>
    /// Every capture its scheme's own handler answered: the one it asked for, or the one a forwarding scheme it asked for
    /// called on. A handler of Levee's forwards nowhere, so a capture of another scheme made within a call for one of them is
    /// no answer of the scheme asked for, whatever ran it (a service of the Host's that answers one scheme with another's).
    /// </summary>
    public IReadOnlyList<EvidenceCapture> AnsweredByItsScheme(Func<string?, bool> produces)
    {
        lock (_gate)
        {
            return [.. _answered.Where(c => string.Equals(c.Scheme, Resolved, StringComparison.Ordinal)),
                .. produces(Resolved) ? [] : _inner.SelectMany(i => i.AnsweredByItsScheme(produces))];
        }
    }

    /// <summary>This attempt and every call made within it, however deep.</summary>
    public IReadOnlyList<EvidenceAttempt> Within()
    {
        lock (_gate)
        {
            return [this, .. _inner.SelectMany(i => i.Within())];
        }
    }

    /// <summary>Every one of Levee's schemes that failed within this attempt, its inner calls' included.</summary>
    public IReadOnlyList<string> FailedWithin()
    {
        lock (_gate)
        {
            return [.. _failed, .. _inner.SelectMany(i => i.FailedWithin())];
        }
    }
}

/// <summary>
/// One evaluation of an endpoint's policy, as Levee's evaluator saw it: the schemes the policy named, the calls the evaluator
/// itself made (its participants), whether the evaluator it ran is ASP.NET's own, and the result object it returned.
/// </summary>
internal sealed class EvidenceEvaluation(IReadOnlyList<string> schemes, bool known, bool observed, object? endpoint)
{
    private readonly Lock _gate = new();
    private readonly List<EvidenceAttempt> _participants = [];

    public IReadOnlyList<string> Schemes { get; } = schemes;

    /// <summary>Whether the evaluator was ASP.NET's own, which merges every success of the schemes it names.</summary>
    public bool Known { get; } = known;

    /// <summary>Whether the request's authentication service was Levee's observer as it ran, so its participants are all of its calls.</summary>
    public bool Observed { get; } = observed;

    public object? Endpoint { get; } = endpoint;

    public object? Returned { get; set; }

    /// <summary>Whether authorization decided on what it returned: the endpoint's own evaluation.</summary>
    public bool Authorized { get; set; }

    /// <summary>Whether its policy authenticates as the endpoint's own does, as it was when it ran; null where that couldn't be read.</summary>
    public bool? OfEndpointPolicy { get; init; }

    /// <summary>The run of the request's pipeline it was made in: a status page's or an error handler's run is another.</summary>
    public (object? ReExecuted, object? Handled) Execution { get; set; }

    public void Participant(EvidenceAttempt attempt)
    {
        lock (_gate)
        {
            _participants.Add(attempt);
        }
    }

    public IReadOnlyList<EvidenceAttempt> Participants()
    {
        lock (_gate)
        {
            return [.. _participants];
        }
    }
}

/// <summary>What an entry point maps a request as, decided once for each endpoint it ran.</summary>
internal enum SelectionOutcome
{
    /// <summary>A credential the request presented was refused: 401, never anonymous.</summary>
    Refused,

    /// <summary>What was selected can't be attributed: no one, answered 401, whatever its claims say.</summary>
    NoOne,

    /// <summary>One credential of Levee's: the caller is made of it alone.</summary>
    Proven,

    /// <summary>The app's own authentication: its claims, as the app's mapping reads them, never staff.</summary>
    App,

    /// <summary>No one signed in: anonymous.</summary>
    None,
}

/// <summary>
/// The selection of one endpoint's invocation: its outcome and the facts it maps, decided once. A credential of Levee's is
/// handed out as a fresh copy each time, so nothing a mapper does changes what the next reader is given; the app's own
/// authentication is handed out as it answered (its principal, its result), as it always was.
/// </summary>
internal sealed class EvidenceSelection
{
    private readonly ClaimsPrincipal? _app;

    private readonly bool _copied;

    private EvidenceSelection(SelectionOutcome outcome, EvidenceCapture? capture, ClaimsPrincipal? app, object? appResult, string? why, bool copied = false) =>
        (Outcome, Capture, _app, AppResult, Why, _copied) = (outcome, capture, app, appResult, why, copied);

    public static EvidenceSelection Refused(string why) => new(SelectionOutcome.Refused, null, null, null, why);

    public static EvidenceSelection NoOne(string why) => new(SelectionOutcome.NoOne, null, null, null, why);

    public static EvidenceSelection Proven(EvidenceCapture capture) => new(SelectionOutcome.Proven, capture, null, null, null);

    /// <summary>The app's own: its principal and, where one answered, its authentication's result, both as they are.</summary>
    public static EvidenceSelection App(ClaimsPrincipal user, object? result = null) => new(SelectionOutcome.App, null, user, result, null);

    /// <summary>The app's own vocabulary in a credential Levee validated (Development's form): its claims, a fresh copy each time.</summary>
    public static EvidenceSelection AppOf(EvidenceCapture capture) => new(SelectionOutcome.App, capture, capture.Claims(), null, null, copied: true);

    public static EvidenceSelection None { get; } = new(SelectionOutcome.None, null, null, null, null);

    /// <summary>The app's own authentication's result, its scheme and properties the app's, where one answered.</summary>
    public object? AppResult { get; }

    public SelectionOutcome Outcome { get; }

    public EvidenceCapture? Capture { get; }

    /// <summary>Why a refused or unattributed selection maps no one; the 401's text.</summary>
    public string? Why { get; }

    /// <summary>Whether no mapper runs: the request is answered 401.</summary>
    public bool Stops => Outcome is SelectionOutcome.Refused or SelectionOutcome.NoOne;

    /// <summary>The user a mapper is handed: a fresh copy of the credential's claims, the app's principal, or no one signed in.</summary>
    public ClaimsPrincipal User() => Outcome switch
    {
        SelectionOutcome.Proven => Capture!.Claims(),
        SelectionOutcome.App => _copied ? Capture!.Claims() : _app!,
        _ => new ClaimsPrincipal(new ClaimsIdentity()),
    };
}

/// <summary>
/// What Levee's own authentication of one request answered: its schemes' captures and failures, every call made through its
/// authentication service, its policies' evaluations, and each endpoint's selection, frozen once made. A feature of the request
/// it was made for and held to it: found on another, or after it ended (a context the server reuses, a copy kept since), it
/// holds nothing.
/// </summary>
internal sealed class RequestEvidence(object owner)
{
    private readonly Lock _gate = new();
    private readonly List<EvidenceCapture> _captures = [];
    private readonly List<(string Scheme, EvidenceKind Kind)> _failures = [];
    private readonly List<EvidenceAttempt> _attempts = [];
    private readonly List<EvidenceEvaluation> _evaluations = [];
    private readonly Dictionary<object, EvidenceSelection> _selections = [];
    private readonly Dictionary<object, object> _pending = new(PendingKeys.Instance);
    private volatile bool _ended;

    public bool Holds(object request) => !_ended && ReferenceEquals(request, owner);

    public void End() => _ended = true;

    public bool Ended => _ended;

    public void Captured(EvidenceCapture capture)
    {
        lock (_gate)
        {
            _captures.Add(capture);
        }
    }

    /// <summary>The capture an answer's properties object was taken from, where one was.</summary>
    public EvidenceCapture? CaptureOf(object? properties)
    {
        if (properties is null)
        {
            return null;
        }
        lock (_gate)
        {
            return _captures.LastOrDefault(c => ReferenceEquals(c.Binding, properties));
        }
    }

    public IReadOnlyList<EvidenceCapture> Captures()
    {
        lock (_gate)
        {
            return [.. _captures];
        }
    }

    public void Failed(string scheme, EvidenceKind kind)
    {
        lock (_gate)
        {
            _failures.Add((scheme, kind));
        }
    }

    public IReadOnlyList<(string Scheme, EvidenceKind Kind)> Failures()
    {
        lock (_gate)
        {
            return [.. _failures];
        }
    }

    public void Attempted(EvidenceAttempt attempt)
    {
        lock (_gate)
        {
            _attempts.Add(attempt);
        }
    }

    public IReadOnlyList<EvidenceAttempt> Attempts()
    {
        lock (_gate)
        {
            return [.. _attempts];
        }
    }

    public void Evaluated(EvidenceEvaluation evaluation)
    {
        lock (_gate)
        {
            _evaluations.Add(evaluation);
        }
    }

    public IReadOnlyList<EvidenceEvaluation> Evaluations()
    {
        lock (_gate)
        {
            return [.. _evaluations];
        }
    }

    /// <summary>A producer's facts about an answer it's about to give (a token's hold), taken up by its capture.</summary>
    public void Pend(object key, object facts)
    {
        lock (_gate)
        {
            _pending[key] = facts;
        }
    }

    public T? Pended<T>(object key) where T : class
    {
        lock (_gate)
        {
            return _pending.TryGetValue(key, out var facts) ? facts as T : null;
        }
    }

    /// <summary>
    /// The selection already made for <paramref name="invocation"/> (compared by value: a record of the objects that identify
    /// it), or <paramref name="make"/>'s, kept for every later reader of it.
    /// </summary>
    public EvidenceSelection Select(object invocation, Func<EvidenceSelection> make)
    {
        lock (_gate)
        {
            if (!_selections.TryGetValue(invocation, out var selection))
            {
                _selections[invocation] = selection = make();
            }
            return selection;
        }
    }

    public EvidenceSelection? Selected(object invocation)
    {
        lock (_gate)
        {
            return _selections.TryGetValue(invocation, out var selection) ? selection : null;
        }
    }
}

/// <summary>A pending fact's key: a token by its text, anything else (an answer's properties) by its very object.</summary>
internal sealed class PendingKeys : IEqualityComparer<object>
{
    public static PendingKeys Instance { get; } = new();

    public new bool Equals(object? x, object? y) => x is string a && y is string b ? string.Equals(a, b, StringComparison.Ordinal) : ReferenceEquals(x, y);

    public int GetHashCode(object obj) => obj is string text ? StringComparer.Ordinal.GetHashCode(text) : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
}

/// <summary>
/// The request a projection without HTTP of its own (MCP) is answering, set by Levee's first middleware and ended as that
/// request is: present but ended, the projection runs in a context some request left behind and maps no one; absent, it was
/// never an HTTP request's.
/// </summary>
internal sealed class RequestHandle(object request)
{
    private static readonly AsyncLocal<RequestHandle?> Current = new();
    private volatile object? _request = request;

    /// <summary>The request, until it ends: work that outlives it holds an ended handle, never the request.</summary>
    public object? Request => _request;

    public bool Ended => _request is null;

    public static RequestHandle? Of() => Current.Value;

    public static RequestHandle Begin(object request) => Current.Value = new RequestHandle(request);

    public void End() => _request = null;
}

/// <summary>
/// Where Levee watches authentication, registered once whichever of its packages registers first: the descriptors it put in
/// the service collection, which the Host's start checks are still the last of their kind, so nothing the app registers since
/// decides authentication behind Levee's back.
/// </summary>
internal sealed class EvidenceRegistration(object services)
{
    public object Services { get; } = services;

    public List<object> Observers { get; } = [];

    public List<object> Evaluators { get; } = [];

    /// <summary>The provider's form binding, where Identity's composed: an antiforgery data provider registered after it replaces it.</summary>
    public List<object> Forms { get; } = [];

    /// <summary>What of Levee's the Host composed that observes its authentication, in order, as a start's refusal names it.</summary>
    public List<EvidenceComposed> Composed { get; } = [];

    /// <summary>How each of Levee's observers is made, outermost or not: one wrapped again further in never records.</summary>
    public Dictionary<object, Func<IServiceProvider, bool, object>> Made { get; } = new(ReferenceEqualityComparer.Instance);
}

/// <summary>What Levee's watch over the Host's authentication refuses as the Host starts.</summary>
internal static class EvidenceChecks
{
    public static readonly StartupCheck AuthenticationRegisteredAfter = new("Sign-in",
        "The Host's IAuthenticationService is {0}, registered after Levee's, so what decides which credential a request authenticated with is something "
        + "Levee can't see. Fix: register your own where the Host composes, above {1}, so Levee's wraps it: "
        + "builder.Services.AddScoped<IAuthenticationService, YourAuthenticationService>().");

    public static readonly StartupCheck EvaluatorRegisteredAfter = new("Sign-in",
        "The Host's IPolicyEvaluator is {0}, registered after Levee's, so which of an endpoint's schemes its policy authenticated with is something "
        + "Levee can't see. Fix: leave policy evaluation to ASP.NET Core's, and put what yours adds in middleware or an authorization requirement. "
        + "Registered where the Host composes, above {1}, Levee's wraps it and the Host starts "
        + "(builder.Services.AddTransient<IPolicyEvaluator, YourPolicyEvaluator>()), but a request one of Levee's schemes answers then maps no one "
        + "where it evaluates the endpoint's policy: which scheme answered is read of ASP.NET Core's own evaluator alone.");

    public static readonly StartupCheck FormsRegisteredAfter = new("Sign-in",
        "The Host's IAntiforgeryAdditionalDataProvider is {0}, registered after Levee's, so the provider's forms (its pages', its consent answers' and "
        + "a consent's read by Levee.Identity.Session) are no longer bound to the sign-in they were rendered for: one rendered before the browser signed in "
        + "again would still be accepted. Fix: register yours where the Host composes, above {1}, so Levee keeps your data beside its own: "
        + "builder.Services.AddSingleton<IAntiforgeryAdditionalDataProvider, YourAdditionalDataProvider>().");

    /// <summary>
    /// As the Host writes it: Identity and API keys are parts of one AddLeveeHost call, keys made the default scheme
    /// (<paramref name="keysDefault"/>) by their own argument where Identity isn't served.
    /// </summary>
    public static string Above(IReadOnlyCollection<EvidenceComposed> composed, bool keysDefault = false)
    {
        var keys = keysDefault && !composed.Contains(EvidenceComposed.Identity) ? ".ApiKeys(asDefault: true)" : ".ApiKeys()";
        var host = composed.Where(c => c != EvidenceComposed.Development)
            .Select(c => c == EvidenceComposed.Identity ? ".Identity(...)" : keys).ToList();
        return string.Join(" and ", ((string?[])
        [
            host.Count > 0 ? $"builder.AddLeveeHost(host => host{string.Concat(host)})" : null,
            composed.Contains(EvidenceComposed.Development) ? "builder.Services.AddAuthentication().AddLeveeDevelopment()" : null,
        ]).OfType<string>());
    }
}

/// <summary>What of Levee's observes the Host's authentication.</summary>
internal enum EvidenceComposed
{
    Identity,
    ApiKeys,
    Development,
}

/// <summary>One of Levee's schemes and what its answers are evidence of: null for one that answers nothing itself (a forwarder).</summary>
internal sealed record EvidenceScheme(string Scheme, EvidenceKind? Kind);

/// <summary>
/// One endpoint's invocation, by the very objects that identify it (the endpoint, its policy's evaluation, the result its
/// request holds, the run of its pipeline): one key whichever package asks, so the gate and dispatch read one selection.
/// </summary>
internal sealed class EvidenceInvocation(object? endpoint, object? evaluation, object? result, (object? ReExecuted, object? Handled) run, object? published = null,
    object? user = null, object? latest = null) : IEquatable<EvidenceInvocation>
{
    private readonly object? _endpoint = endpoint;
    private readonly object? _evaluation = evaluation;
    private readonly object? _result = result;
    private readonly (object? ReExecuted, object? Handled) _run = run;
    private readonly object? _published = published;
    private readonly object? _user = user;
    private readonly object? _latest = latest;

    public bool Equals(EvidenceInvocation? other) =>
        other is not null && ReferenceEquals(_endpoint, other._endpoint) && ReferenceEquals(_evaluation, other._evaluation) && ReferenceEquals(_result, other._result)
        && ReferenceEquals(_run.ReExecuted, other._run.ReExecuted) && ReferenceEquals(_run.Handled, other._run.Handled)
        && ReferenceEquals(_published, other._published) && ReferenceEquals(_user, other._user) && ReferenceEquals(_latest, other._latest);

    public override bool Equals(object? obj) => Equals(obj as EvidenceInvocation);

    public override int GetHashCode() => HashCode.Combine(Hash(_endpoint), Hash(_evaluation), Hash(_result), Hash(_run.ReExecuted), Hash(_run.Handled), Hash(_published), Hash(_user), Hash(_latest));

    private static int Hash(object? o) => o is null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o);
}

/// <summary>A Host consent's form or begin, as its endpoint's metadata marks it: the one scheme its session is read by.</summary>
internal sealed record ConsentRouteMetadata(string Scheme);

/// <summary>A route's session, read by the one scheme it names: one key whichever package asks.</summary>
internal sealed record EvidenceNamed(string Scheme);

/// <summary>
/// That the sign-in a cookie names had ended, as its validation found it: who it was is the cookie's as its handler read it,
/// for the sign-out that ends in it.
/// </summary>
internal sealed record EndedSignIn
{
    public const string Key = "ended";
}

/// <summary>A handler of one of Levee's schemes, wrapped so its answers are recorded.</summary>
internal interface ICapturedHandler;

/// <summary>Levee's observer of the request's authentication service, whichever of its packages registered it.</summary>
internal interface IEvidenceObserver
{
    /// <summary>Whether it's the one the request's services answer: only that one records.</summary>
    bool Outermost { get; }
}

/// <summary>
/// The current call through a request's authentication service, which a scheme's answer given within it belongs to: one holder
/// for every package that observes or answers, so an answer recorded by one is within a call another observed.
/// </summary>
internal static class EvidenceAttempts
{
    private static readonly AsyncLocal<Holder?> Running = new();

    public static EvidenceAttempt? Current => Running.Value?.Attempt;

    public static (EvidenceAttempt Attempt, object Token) Begin(string? scheme, object owner)
    {
        var before = Running.Value;
        var holder = new Holder(new EvidenceAttempt(scheme, before?.Attempt, owner), before);
        Running.Value = holder;
        return (holder.Attempt!, holder);
    }

    /// <summary>The call answered: emptied for work it started that outlives it, which then answers within no call.</summary>
    public static void End(object token)
    {
        var holder = (Holder)token;
        holder.Attempt = null;
        Running.Value = holder.Before;
    }

    private sealed class Holder(EvidenceAttempt attempt, Holder? before)
    {
        private volatile EvidenceAttempt? _attempt = attempt;

        public EvidenceAttempt? Attempt
        {
            get => _attempt;
            set => _attempt = value;
        }

        public Holder? Before { get; } = before;
    }
}

/// <summary>The policy evaluation running now, whose evaluator's own calls are its participants.</summary>
internal static class EvidenceEvaluations
{
    private static readonly AsyncLocal<Holder?> Current = new();

    public static EvidenceEvaluation? Running => Current.Value?.Evaluation;

    public static object Begin(EvidenceEvaluation evaluation)
    {
        var holder = new Holder(evaluation, Current.Value);
        Current.Value = holder;
        return holder;
    }

    /// <summary>The evaluation returned: emptied for work it started that outlives it.</summary>
    public static void End(object token)
    {
        var holder = (Holder)token;
        holder.Evaluation = null;
        Current.Value = holder.Before;
    }

    private sealed class Holder(EvidenceEvaluation evaluation, Holder? before)
    {
        private volatile EvidenceEvaluation? _evaluation = evaluation;

        public EvidenceEvaluation? Evaluation
        {
            get => _evaluation;
            set => _evaluation = value;
        }

        public Holder? Before { get; } = before;
    }
}
