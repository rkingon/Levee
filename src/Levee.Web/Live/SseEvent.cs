using System.Text.RegularExpressions;

namespace Levee.Web;

/// <summary>
/// An event of a live page's stream, by its name: what an <see cref="HxRegion"/> fetches itself again on
/// (<c>Live="@NoteEvents.Changed"</c>), and what the stream's endpoint sends (<c>LiveEvent.Changed(NoteEvents.Changed.Name, key)</c>).
/// Declare each once, so the page and the stream name the same one.
/// </summary>
public readonly partial record struct SseEvent
{
    public SseEvent(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        Name = EventName().IsMatch(name)
            ? name
            : throw new ArgumentException($"'{name}' isn't an event's name: a letter, then letters, digits and -_.: (notes, notes.changed).", nameof(name));
    }

    public string Name { get; }

    public override string ToString() => Name ?? "";

    // What an hx-trigger can name after sse: without quoting, and what a stream's event field carries.
    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_.:-]*$")]
    private static partial Regex EventName();
}
