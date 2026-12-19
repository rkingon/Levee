using System.Text.RegularExpressions;

namespace Levee.Web;

/// <summary>
/// An event a response fires in the browser (<c>HX-Trigger</c>) with no detail: declared once, a static field of the web's
/// or its shared Web project's, raised with <see cref="HtmxResponseExtensions.Trigger(Microsoft.AspNetCore.Http.HttpResponse, HxEvent)"/>,
/// and typed for an element by the <c>ui/.levee/events.d.ts</c> the build writes (<c>addEventListener('notes-cleared', ...)</c>).
/// </summary>
public sealed class HxEvent
{
    public HxEvent(string name) => Name = HxEventName.Checked(name);

    /// <summary>The DOM event's name, as an element listens for it.</summary>
    public string Name { get; }

    public override string ToString() => Name;
}

/// <summary>
/// An event a response fires in the browser (<c>HX-Trigger</c>), carrying a <typeparamref name="TDetail"/> as its
/// <c>detail</c>: declared once, a static field of the web's or its shared Web project's
/// (<c>public static readonly HxEvent&lt;NoteSaved&gt; Saved = new("note-saved");</c>), raised typed with
/// <see cref="HtmxResponseExtensions.Trigger{TDetail}(Microsoft.AspNetCore.Http.HttpResponse, HxEvent{TDetail}, TDetail)"/>,
/// and typed for an element by the <c>ui/.levee/events.d.ts</c> the build writes, so
/// <c>this.on(document, 'note-saved', (e) =&gt; e.detail.text)</c> type-checks. The detail is a record of what TypeScript
/// reads as it is (text, numbers, true or false, lists, records of the same), its members camelCase as they're sent;
/// anything else, the build refuses (LEVEE035).
/// </summary>
[Brief("A browser event a response raises, for an element to hear",
    Shape = "In the web or shared Web project, public static readonly HxEvent<NoteSaved> Saved = new(\"note-saved\"), its detail a record, raised with Http.Response.Trigger(NoteEvents.Saved, new NoteSaved(...)). A toast: Http.Response.Trigger(LeveeEvents.Toast, new ToastDetail(\"Saved.\")).",
    Index = "`HxEvent<TDetail>` declared once, raised with `Response.Trigger(...)`",
    Doc = "docs/web.md#Events a response raises")]
public sealed class HxEvent<TDetail>
{
    public HxEvent(string name) => Name = HxEventName.Checked(name);

    /// <summary>The DOM event's name, as an element listens for it.</summary>
    public string Name { get; }

    public override string ToString() => Name;
}

/// <summary>The events Levee's own runtime and layout elements listen for.</summary>
public static class LeveeEvents
{
    /// <summary>A toast, shown by the layout's <c>&lt;levee-toasts&gt;</c>: <c>Http.Response.Trigger(LeveeEvents.Toast, new ToastDetail("Saved."))</c>.</summary>
    public static readonly HxEvent<ToastDetail> Toast = new("levee:toast");

    /// <summary>A sign-in mid-page's new antiforgery token, which the runtime keeps (<see cref="LeveeAntiforgery.RotateAntiforgery"/>).</summary>
    internal static readonly HxEvent<AntiforgeryDetail> Antiforgery = new("levee:antiforgery");

    /// <summary>A live page's stream ended for good: the browser closes it rather than open it again.</summary>
    internal const string Closed = "levee:closed";

    /// <summary>
    /// A live page's stream whose subscription is done: the browser closes it, saying nothing. Outside what an
    /// <see cref="SseEvent"/> can be named, so no app's own event closes a stream.
    /// </summary>
    internal const string Completed = "levee/completed";
}

/// <summary>What a toast says: its <paramref name="Message"/>, and its <paramref name="Kind"/> as the toast's <c>data-kind</c> (info, success, error).</summary>
public sealed record ToastDetail(string Message, string Kind = "info");

internal sealed record AntiforgeryDetail(string Token, string? Field);

internal static partial class HxEventName
{
    public static string Checked(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Name().IsMatch(name)
            ? name
            : throw new ArgumentException($"'{name}' isn't an event's name: a letter, then letters, digits and -_.: (note-saved, notes.changed).", nameof(name));
    }

    // What an hx-trigger can name, an SSE event field carries, and a TypeScript event map keys without escaping.
    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_.:-]*$")]
    public static partial Regex Name();
}
