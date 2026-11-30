namespace Levee.Web;

/// <summary>
/// An event of a live page's stream, by its name: what the stream sends (<c>LiveEvent.Push(NoteEvents.Changed, ...)</c>) and
/// what an <see cref="HxRegion"/> follows (<c>Push="@NoteEvents.Changed"</c>, or <c>Live="@NoteEvents.Changed"</c>). Declare
/// each once, so the page and the stream name the same one.
/// </summary>
public readonly record struct SseEvent
{
    public SseEvent(string name) => Name = HxEventName.Checked(name);

    public string Name { get; }

    public override string ToString() => Name ?? "";
}
