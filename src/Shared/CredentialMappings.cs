using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Features.Authentication;
using Microsoft.Extensions.DependencyInjection;

namespace Levee;

/// <summary>
/// What a Levee entry point maps a request as: the authentication its endpoint actually used, read from what Levee observed
/// of the request's authentication (§ its attempts and evaluations), decided once for each invocation of the endpoint and
/// handed to the app's mapping as a view of its own.
/// </summary>
internal static class CredentialMappings
{
    /// <summary>Whether the Host registered any of Levee's schemes: without one, entry points map as they always have.</summary>
    public static bool Observed(HttpContext http) => http.RequestServices.GetService<EvidenceRegistration>() is not null;

    /// <summary>The selection of the endpoint the request is running now, made once and kept for every reader of it.</summary>
    public static Task<EvidenceSelection> SelectAsync(HttpContext http)
    {
        var evidence = LeveeEvidence.Of(http);
        var endpoint = http.GetEndpoint();
        var evaluations = Run(http, evidence);
        var evaluation = Own(http, evaluations);
        var feature = http.Features.Get<IAuthenticateResultFeature>()?.AuthenticateResult;
        var result = feature is not null && ReferenceEquals(feature.Principal, http.User) ? feature : null;
        // The user, and the run's latest evaluation, too: one set or made after a selection is another selection's.
        return Task.FromResult(evidence.Select(new EvidenceInvocation(endpoint, evaluation, result, LeveeEvidence.Execution(http), feature, http.User,
            evaluations.LastOrDefault()), () => new Selecting(http, evidence).Make(evaluation, result)));
    }

    /// <summary>
    /// The session a route reads by the one scheme it names (a consent's), made once for the request: Levee's own
    /// <c>Levee.Identity.Session</c> only of its own answer; an app's scheme as the app's own authentication answers it.
    /// </summary>
    public static async Task<EvidenceSelection> SessionAsync(HttpContext http, string scheme)
    {
        var evidence = LeveeEvidence.Of(http);
        if (evidence.Selected(new EvidenceNamed(scheme)) is { } kept)
        {
            return kept;
        }
        var answer = await http.AuthenticateAsync(scheme);
        return evidence.Select(new EvidenceNamed(scheme), () =>
        {
            if (evidence.Attempts().LastOrDefault(a => ReferenceEquals(a.Answer, answer)) is not { } attempt)
            {
                return EvidenceSelection.NoOne(NotSeen);
            }
            return new Selecting(http, evidence).Provenance(attempt) switch
            {
                (Kind.Refused or Kind.AppRefused, _) => EvidenceSelection.Refused(RefusedText),
                (Kind.Levee, { Kind: EvidenceKind.Session } session) => EvidenceSelection.Proven(session),
                (Kind.App, _) when answer.Principal is { } principal => EvidenceSelection.App(principal, answer),
                (Kind.None, _) => EvidenceSelection.None,
                _ => EvidenceSelection.NoOne(NotSession),
            };
        });
    }

    /// <summary>
    /// The evaluation of the endpoint's own policy, as it was when it ran: of this run's evaluations of that policy, the one
    /// whose result the request holds, else the one authorization decided on, else the last. An evaluation the Host makes of
    /// another policy for its own ends, before or after, is never it; none where the endpoint has no policy. Where none was
    /// of it as its provider answers when asked again (a provider answering otherwise each time), the evaluation whose result
    /// the request holds, where authorization decided on it or the policy couldn't be read again at all; else none, and the
    /// default decides.
    /// </summary>
    private static EvidenceEvaluation? Own(HttpContext http, List<EvidenceEvaluation> evaluations)
    {
        var published = http.Features.Get<IAuthenticateResultFeature>()?.AuthenticateResult;
        var own = evaluations.Where(e => e.OfEndpointPolicy == true).ToList();
        if (own.Count > 0)
        {
            return own.LastOrDefault(e => published is not null && ReferenceEquals(e.Returned, published)) ?? own.LastOrDefault(e => e.Authorized) ?? own.LastOrDefault();
        }
        return evaluations.LastOrDefault(e => published is not null && ReferenceEquals(e.Returned, published) && (e.Authorized || e.OfEndpointPolicy is null));
    }

    /// <summary>Every evaluation of the endpoint the request is running now, in the run of its pipeline it's in.</summary>
    private static List<EvidenceEvaluation> Run(HttpContext http, RequestEvidence evidence)
    {
        var (endpoint, execution) = (http.GetEndpoint(), LeveeEvidence.Execution(http));
        return [.. evidence.Evaluations().Where(e => ReferenceEquals(e.Endpoint, endpoint) && LeveeEvidence.SameRun(e.Execution, execution))];
    }

    /// <summary>
    /// The provider's browser session a route's one scheme answered for this request, where one of Levee's did: as the route
    /// read it, or before it ran, as its endpoint's policy authenticated that scheme. Null where the scheme is the app's own.
    /// </summary>
    public static EvidenceCapture? SessionAnswered(HttpContext http, string scheme)
    {
        if (LeveeEvidence.Existing(http) is not { } evidence)
        {
            return null;
        }
        if (evidence.Selected(new EvidenceNamed(scheme)) is { } kept)
        {
            return kept is { Outcome: SelectionOutcome.Proven, Capture.Kind: EvidenceKind.Session } ? kept.Capture : null;
        }
        var selecting = new Selecting(http, evidence);
        return Run(http, evidence).Where(e => e.Schemes.Contains(scheme))
            .SelectMany(e => e.Participants()).Where(p => p.Requested == scheme).Select(p => selecting.Provenance(p))
            .LastOrDefault(p => p is (Kind.Levee, { Kind: EvidenceKind.Session })).Capture;
    }

    /// <summary>
    /// What a projection without HTTP of its own (MCP) maps its message as: the selection of the request it answers. Null where
    /// it's no HTTP request's of this Host (stdio, in-process), which maps as it always has; no one where it's an HTTP message
    /// whose request is gone, isn't the one running it, or is a stream's GET (legacy SSE) rather than the message's own POST.
    /// </summary>
    public static async Task<EvidenceSelection?> ForProjectionAsync(IServiceProvider services, bool carriesUser)
    {
        if (services.GetService<EvidenceRegistration>() is null)
        {
            return null;
        }
        if (RequestHandle.Of() is not { } handle)
        {
            return carriesUser ? EvidenceSelection.NoOne(NotSeen) : null;
        }
        if (handle.Ended || handle.Request is not HttpContext http || LeveeEvidence.Existing(http) is { Ended: true })
        {
            return EvidenceSelection.NoOne(NotSeen);
        }
        return HttpMethods.IsPost(http.Request.Method) ? await SelectAsync(http) : EvidenceSelection.NoOne(NotItsOwn);
    }

    /// <summary>
    /// Runs the app's mapping on a view of the request whose user is the selection's alone (the credential's claims, the
    /// app's principal as selected, or no one), never on the request itself, which nothing here changes.
    /// </summary>
    public static ValueTask<Principal?> MapAsync(HttpContext http, EvidenceSelection selection, Func<HttpContext, ValueTask<Principal?>> mapper)
    {
        var user = selection.User();
        // A credential of Levee's reaches the mapping as its scheme answered it, its properties (an expiry, its token, OpenIddict's
        // token principal) a fresh copy.
        var authenticated = new Authenticated(user, selection.Outcome switch
        {
            SelectionOutcome.Proven or SelectionOutcome.App when selection.Capture is { } capture =>
                AuthenticateResult.Success(new AuthenticationTicket(user, new AuthenticationProperties(capture.Items(), capture.Parameters(user)), capture.Scheme)),
            SelectionOutcome.App => selection.AppResult as AuthenticateResult,
            _ => null,
        });
        var view = new DefaultHttpContext(new View(http.Features, authenticated));
        return new CredentialMapping(selection, user).RunAsync(() => mapper(view));
    }

    private const string NotSeen = "The request's authentication wasn't one Levee could see answered.";
    private const string NotItsOwn = "The credential presented is another request's, or can't be told apart from another one's.";
    private const string NotSession = "The route's session isn't one its scheme answered for this browser.";
    private const string RefusedText = "The credential presented isn't one the platform accepts.";

    private enum Kind
    {
        None,
        Refused,
        AppRefused,
        Levee,
        App,
        Unprovable,
        Lost,
    }

    /// <summary>One selection being made: the request and what Levee observed of it.</summary>
    private sealed class Selecting(HttpContext http, RequestEvidence evidence)
    {
        /// <summary>
        /// The selection, never the anonymous caller where the request's user is one Levee's scheme answered, or its result
        /// bears anything of Levee's: what's set in the place of what the endpoint evaluated is no one, whatever it answered.
        /// </summary>
        public EvidenceSelection Make(EvidenceEvaluation? evaluation, AuthenticateResult? result)
        {
            var chosen = Choose(evaluation, result);
            return chosen.Outcome == SelectionOutcome.None && (AnsweredByLevee(http.User) || Published() is { } published && Markers(published))
                ? EvidenceSelection.NoOne(NotItsOwn) : chosen;
        }

        private AuthenticateResult? Published() => http.Features.Get<IAuthenticateResultFeature>()?.AuthenticateResult;

        private EvidenceSelection Choose(EvidenceEvaluation? evaluation, AuthenticateResult? result)
        {
            // Levee's refusal in any evaluation of the endpoint's run stands: one the Host made for its own ends, before or after
            // the endpoint's own, erases none of it. One naming no scheme hands on the default's, refusal included.
            var run = Run(http, evidence);
            if (run.Any(e => e.Participants().Any(p => Provenance(p).Kind == Kind.Refused))
                || run.Any(e => e.Schemes.Count == 0) && DefaultAttempts().Any(a => Provenance(a).Kind == Kind.Refused))
            {
                return EvidenceSelection.Refused(RefusedText);
            }
            if (evaluation is { Schemes.Count: > 0 })
            {
                var participants = evaluation.Participants();
                var returned = evaluation.Returned as AuthenticateResult;
                if (!evaluation.Observed || !evaluation.Known)
                {
                    return participants.Any(p => Provenance(p).Kind is not (Kind.App or Kind.None or Kind.AppRefused)) || DefaultInvolvesLevee()
                        || returned is { Succeeded: true } && Markers(returned)
                        ? EvidenceSelection.NoOne(NotSeen)
                        : returned is { Succeeded: true, Principal: { } merged } && ReferenceEquals(returned, result) ? EvidenceSelection.App(merged, returned)
                        : EvidenceSelection.None;
                }
                // The evaluation's result is the request's only while the request still holds it.
                if (returned is { Succeeded: true } && !ReferenceEquals(returned, result))
                {
                    return participants.Any(p => Provenance(p).Kind is not (Kind.App or Kind.None or Kind.AppRefused)) || result is not null && Markers(result)
                        ? EvidenceSelection.NoOne(NotItsOwn) : UserSet();
                }
                return Decide(participants, returned, named: true);
            }
            // A policy naming no scheme authenticates nothing: what it returns is the request's default authentication, or a
            // user made of the request's user, whose provenance is the default's. Under an evaluator of the app's, which may
            // have done anything with it, that's no one's where the default is Levee's.
            if (evaluation is { Known: false } custom
                && (DefaultInvolvesLevee() || custom.Participants().Any(p => Provenance(p).Kind is not (Kind.App or Kind.None or Kind.AppRefused))))
            {
                return EvidenceSelection.NoOne(NotSeen);
            }
            return Default(result);
        }

        private EvidenceSelection Default(AuthenticateResult? result)
        {
            var defaults = DefaultAttempts();
            if (result is not null)
            {
                // Only what the default authentication answered is the endpoint's: another scheme's answer the Host called for and
                // put in the request's place is no more its own than a result the app built.
                if (defaults.LastOrDefault(a => ReferenceEquals(a.Answer, result)) is { } answered)
                {
                    // Levee's refusal by the same run's default stands beside the success it then answered.
                    return defaults.Any(a => Provenance(a).Kind == Kind.Refused) ? EvidenceSelection.Refused(RefusedText) : Decide([answered], result, named: false);
                }
                // A result the default didn't answer: the app's own, unless it bears anything of Levee's.
                return Markers(result) || AnsweredByLevee(result.Principal) || DefaultInvolvesLevee()
                    ? EvidenceSelection.NoOne(NotSeen) : EvidenceSelection.App(result.Principal!, result);
            }
            var kinds = defaults.Select(a => Provenance(a).Kind).ToList();
            if (kinds.Contains(Kind.Refused))
            {
                return EvidenceSelection.Refused(RefusedText);
            }
            // The default authenticated one of Levee's credentials and the request no longer holds what it answered: lost.
            if (kinds.Any(k => k is Kind.Levee or Kind.Unprovable or Kind.Lost))
            {
                return EvidenceSelection.NoOne(NotItsOwn);
            }
            // An app scheme's refusal as the request's default stands where no one was set in its place.
            if (kinds.Contains(Kind.AppRefused) && http.User.Identity?.IsAuthenticated != true && !AnsweredByLevee(http.User))
            {
                return EvidenceSelection.Refused(RefusedText);
            }
            return UserSet();
        }

        /// <summary>
        /// A user the app set in the request's place: its own, unless it's the very principal one of Levee's schemes answered,
        /// signed in or not.
        /// </summary>
        private EvidenceSelection UserSet() =>
            AnsweredByLevee(http.User) ? EvidenceSelection.NoOne(NotItsOwn)
            : http.User.Identity?.IsAuthenticated == true ? EvidenceSelection.App(http.User)
            : EvidenceSelection.None;

        /// <summary>Whether <paramref name="principal"/> is the one some call in this request answered, other than the app's own scheme alone.</summary>
        private bool AnsweredByLevee(ClaimsPrincipal? principal) =>
            principal is not null && (evidence.Attempts().SelectMany(a => a.Within())
                .Any(a => a.Answer is AuthenticateResult { Principal: { } answered } && ReferenceEquals(answered, principal) && Provenance(a).Kind is not (Kind.App or Kind.None or Kind.AppRefused))
                // Or one an evaluation made of answers a success of Levee's was among (a policy's merge, a run before this one's
                // included); a refusal beside the app's success contributes nothing to the principal it reuses.
                || evidence.Evaluations().Any(e => e.Returned is AuthenticateResult { Principal: { } merged } && ReferenceEquals(merged, principal)
                    && e.Participants().Any(p => Provenance(p).Kind is Kind.Levee or Kind.Unprovable or Kind.Lost)));

        private EvidenceSelection Decide(IReadOnlyList<EvidenceAttempt> participants, AuthenticateResult? merged, bool named)
        {
            var read = participants.Select(p => (Attempt: p, Read: Provenance(p))).ToList();
            // Levee's refusal stands beside any success; an app scheme's, only where it's the request's default, as it always was.
            if (read.Any(r => r.Read.Kind == Kind.Refused || r.Read.Kind == Kind.AppRefused && !named))
            {
                return EvidenceSelection.Refused(RefusedText);
            }
            if (read.Any(r => r.Read.Kind is Kind.Unprovable or Kind.Lost))
            {
                return EvidenceSelection.NoOne(NotSeen);
            }
            var succeeded = read.Where(r => r.Read.Kind is Kind.Levee or Kind.App).ToList();
            if (succeeded.Count == 0)
            {
                return EvidenceSelection.None;
            }
            if (succeeded.Count > 1)
            {
                return succeeded.Any(r => r.Read.Kind == Kind.Levee) || merged?.Principal is not { } all ? EvidenceSelection.NoOne(NotItsOwn) : EvidenceSelection.App(all, merged);
            }
            var (attempt, (kind, capture)) = succeeded[0];
            if (kind == Kind.App)
            {
                // The app's own, as the endpoint holds it: the result its request carries (a policy's merge of it), else its answer.
                var held = merged is { Succeeded: true } ? merged : (AuthenticateResult)attempt.Answer!;
                return held.Principal is { } own ? EvidenceSelection.App(own, held) : EvidenceSelection.None;
            }
            // A provider page's cookie, an external ticket or a consent's session is no caller of an entry point; a token taken
            // for one resource's audience is taken on that endpoint alone.
            if (capture!.Kind != EvidenceKind.Credential || capture.Endpoint is not null && !ReferenceEquals(capture.Endpoint, http.GetEndpoint()))
            {
                return EvidenceSelection.NoOne(NotItsOwn);
            }
            // A credential naming no kind of Levee's (Development's form, the app's own fields): the app's own claims, as validated.
            return capture.Credential is null ? EvidenceSelection.AppOf(capture) : EvidenceSelection.Proven(capture);
        }

        /// <summary>
        /// Where one call's answer came from, read from what was answered within it alone: this request's own call, answered by
        /// this request's own scheme. A call for another request, or another request's answer within this one's, is never
        /// this request's credential, whichever call of this request's it ran within.
        /// </summary>
        public (Kind Kind, EvidenceCapture? Capture) Provenance(EvidenceAttempt attempt)
        {
            if (!ReferenceEquals(attempt.Owner, http))
            {
                return (Kind.Unprovable, null);
            }
            if (attempt.FailedWithin().Count > 0)
            {
                return (Kind.Refused, null);
            }
            var within = attempt.AnsweredWithin();
            switch (attempt.State)
            {
                case AttemptState.Failed:
                    return within.Count > 0 || Levees(attempt.Resolved) ? (Kind.Refused, null) : (Kind.AppRefused, null);
                case AttemptState.NoResult:
                    return within.Count > 0 ? (Kind.Lost, null) : (Kind.None, null);
            }
            var answer = (AuthenticateResult)attempt.Answer!;
            if (attempt.AnsweredByItsScheme(Produces).LastOrDefault(c => ReferenceEquals(c.Binding, answer.Properties)) is { } capture && ReferenceEquals(capture.Owner, http)
                && answer.Ticket?.AuthenticationScheme == capture.Scheme && attempt.Token == capture.Token)
            {
                return (Kind.Levee, capture);
            }
            return within.Count > 0 || Levees(attempt.Resolved) || Levees(attempt.TicketScheme) || Markers(answer)
                ? (Kind.Unprovable, null)
                : (Kind.App, null);
        }

        /// <summary>
        /// Whether a result bears anything of Levee's: a scheme's name, the properties of an answer of Levee's (any request's), or
        /// a token one of its schemes validated here. A token Levee's scheme refused and the app's own accepted is the app's own
        /// (its JWT beside Levee's default), whether or not the app's handler saves it.
        /// </summary>
        private bool Markers(AuthenticateResult result) =>
            Levees(result.Ticket?.AuthenticationScheme)
            || EvidenceCapture.IsBinding(result.Properties)
            || result.Properties?.GetTokenValue(LeveeEvidence.Token) is { } token && evidence.Captures().Any(c => c.Token == token);

        private bool Produces(string? scheme) =>
            scheme is not null && http.RequestServices.GetServices<EvidenceScheme>().Any(s => s.Kind is not null && string.Equals(s.Scheme, scheme, StringComparison.Ordinal));

        private bool Levees(string? scheme) =>
            scheme is not null && http.RequestServices.GetServices<EvidenceScheme>().Any(s => string.Equals(s.Scheme, scheme, StringComparison.Ordinal));

        private bool DefaultInvolvesLevee() => DefaultAttempts().Any(a => Provenance(a).Kind is not (Kind.App or Kind.None or Kind.AppRefused));

        /// <summary>
        /// The default authentication of the pipeline's run the endpoint is in: a run for another endpoint (the one a status
        /// page or an error handler ran again from) isn't this one's. Where this run authenticated nothing itself, the last run
        /// that did is the one it carries.
        /// </summary>
        private IReadOnlyList<EvidenceAttempt> DefaultAttempts()
        {
            var defaults = evidence.Attempts().Where(a => a.Default).ToList();
            var run = defaults.Count == 0 || defaults.Any(a => LeveeEvidence.SameRun(a.Execution, LeveeEvidence.Execution(http))) ? LeveeEvidence.Execution(http) : defaults[^1].Execution;
            return [.. defaults.Where(a => LeveeEvidence.SameRun(a.Execution, run))];
        }
    }

    /// <summary>
    /// The request's features but its authentication, which is the selection's: whatever else the mapping reads or makes (its
    /// items, a body it buffers, the form) is the request's own, so the route after it finds what the mapping left.
    /// </summary>
    private sealed class View(IFeatureCollection request, Authenticated authenticated) : IFeatureCollection
    {
        private static bool Own(Type type) => type == typeof(IHttpAuthenticationFeature) || type == typeof(IAuthenticateResultFeature);

        public bool IsReadOnly => request.IsReadOnly;

        public int Revision => request.Revision;

        public object? this[Type key]
        {
            get => Own(key) ? authenticated : request[key];
            set
            {
                if (!Own(key))
                {
                    request[key] = value;
                }
            }
        }

        public TFeature? Get<TFeature>() => (TFeature?)this[typeof(TFeature)];

        public void Set<TFeature>(TFeature? instance) => this[typeof(TFeature)] = instance;

        public IEnumerator<KeyValuePair<Type, object>> GetEnumerator() =>
            request.Where(f => !Own(f.Key)).Append(new(typeof(IHttpAuthenticationFeature), authenticated)).Append(new(typeof(IAuthenticateResultFeature), authenticated)).GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>The selection's user, as the view of the request the app's mapping reads shows it.</summary>
    private sealed class Authenticated(ClaimsPrincipal user, AuthenticateResult? result) : IHttpAuthenticationFeature, IAuthenticateResultFeature
    {
        public ClaimsPrincipal? User { get; set; } = user;

        public AuthenticateResult? AuthenticateResult { get; set; } = result;
    }
}
