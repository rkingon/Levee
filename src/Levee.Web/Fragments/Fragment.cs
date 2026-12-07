using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Http;

namespace Levee.Web;

/// <summary>
/// A component that loads what it shows before it renders: <see cref="LoadAsync"/> runs first, and the markup renders once,
/// reading <see cref="Data"/>, loaded and never null. Static rendering renders a component that awaits in
/// <c>OnInitializedAsync</c> once before the await ends, so markup reading what it loads would read it unloaded; here no
/// render starts until the load has ended, which is why the async lifecycle methods are sealed. A failed load ends the
/// render as <see cref="FragmentFailure.OrFail{T}(Result{T})"/> does; a post fragment's validation failure is its form's
/// <see cref="Refused"/>, answered 422. What a live page's stream pushes renders through the same load.
/// </summary>
/// <typeparam name="TData">What the markup shows: an operation's result, or a record the load makes of several.</typeparam>
[Brief("A part of a page that shows what the platform answers, which htmx fetches, posts to or refreshes",
    Shape = "A Razor component: @inherits Fragment<IReadOnlyList<NoteView>>, protected override Task<Result<IReadOnlyList<NoteView>>> LoadAsync(CancellationToken ct) => Platform.SendAsync(new ListNotes(Tenant), ct); the markup reads Data, loaded before the one render, never null. A failure is answered as .OrFail() is; a post fragment's validation failure (or return Refuse(\"text\", \"...\")) is its form's Refused, 422. Never an awaiting OnInitializedAsync (LEVEE036); a component that sends nothing works in OnInitialized.",
    Index = "`@inherits Fragment<TData>`, `LoadAsync`, the markup reading `Data`",
    Doc = "docs/web.md#Fragments")]
public abstract class Fragment<TData> : ComponentBase where TData : notnull
{
    private static readonly ConcurrentDictionary<Type, bool> Posts = new();

    private Task? _loading;
    private TData? _data;
    private bool _loaded;

    /// <summary>The request it renders for, as a component rendered statically has it: its caller, its response, its cancellation.</summary>
    [CascadingParameter]
    protected HttpContext Http { get; set; } = null!;

    /// <summary>The live region it's the first paint of, or the stream rendering it to push: told what it loaded.</summary>
    [CascadingParameter]
    private FragmentLoad? LeveeLoad { get; set; }

    /// <summary>What <see cref="LoadAsync"/> answered, for the markup to read: it renders only once it's loaded.</summary>
    protected TData Data => _loaded
        ? _data!
        : throw new InvalidOperationException(Refused is null
            ? $"{GetType().Name} read its Data before LoadAsync answered: read it in the markup, or in OnInitialized and OnParametersSet, which run after the load."
            : $"{GetType().Name}'s post was refused, so it has no Data: show the form again under @if (Refused is not null), and Data otherwise.");

    /// <summary>
    /// The form a post fragment was refused for, answered 422 (as <see cref="FragmentFailure.Refuse(HttpContext, Error)"/>
    /// answers it): its load's validation failure, the platform's or <see cref="Refuse"/>'s. Null otherwise, and then
    /// <see cref="Data"/> is loaded.
    /// </summary>
    protected FormRefusal? Refused { get; private set; }

    /// <summary>
    /// Gets what the markup shows, before it renders: sent through the <c>LeveeClient</c> as the page's caller, its route's
    /// values and a post's fields already set. A failure ends the render as <c>.OrFail()</c> does; in a post fragment
    /// (<see cref="FragmentMethod.Post"/>) a validation failure refuses its form instead (<see cref="Refused"/>).
    /// </summary>
    /// <param name="ct">The request's: cancelled when the browser goes.</param>
    protected abstract Task<Result<TData>> LoadAsync(CancellationToken ct);

    /// <summary>
    /// The web's own refusal of a post's field, for <see cref="LoadAsync"/> to return
    /// (<c>return Refuse("text", "Write something first.");</c>): the form's <see cref="Refused"/>, as the platform's
    /// validation failure is.
    /// </summary>
    protected static Error Refuse(string field, string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(field);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        return Error.Validation(LeveeErrors.InvalidInput, message,
            new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal) { [field] = [message] });
    }

    /// <summary>
    /// Sets the parameters, loads once, and only then runs the lifecycle that renders: a parameter set again (a parent that
    /// rendered twice) waits for the same load rather than send again or render before it.
    /// </summary>
    public sealed override async Task SetParametersAsync(ParameterView parameters)
    {
        // A ParameterView is valid only until the first await.
        parameters.SetParameterProperties(this);
        await (_loading ??= LoadOnceAsync());
        await base.SetParametersAsync(ParameterView.Empty);
    }

    /// <summary>Sealed: an await here would render the markup before it ended, which <see cref="LoadAsync"/> is for.</summary>
    protected sealed override Task OnInitializedAsync() => Task.CompletedTask;

    /// <summary>Sealed, as <see cref="OnInitializedAsync"/> is.</summary>
    protected sealed override Task OnParametersSetAsync() => Task.CompletedTask;

    private async Task LoadOnceAsync()
    {
        var loaded = await LoadAsync(Http?.RequestAborted ?? CancellationToken.None);
        if (loaded.IsSuccess)
        {
            _data = loaded.Value;
            _loaded = true;
            LeveeLoad?.Loaded(GetType(), _data);
            return;
        }
        if (loaded.Error is { Kind: ErrorKind.Validation } refused && Http is not null && Posts.GetOrAdd(GetType(), IsPost))
        {
            Refused = Http.Refuse(refused);
            return;
        }
        throw new FragmentFailedException(loaded.Error!);
    }

    private static bool IsPost(Type type) => type.GetCustomAttribute<FragmentAttribute>()?.Method == FragmentMethod.Post;
}
