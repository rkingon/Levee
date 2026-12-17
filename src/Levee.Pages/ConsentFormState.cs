namespace Levee.Web;

/// <summary>
/// The page whose form begins a consent at a vendor: the form, its token for the session the begin acts for; or, where the
/// browser came here from another site and its one same-site step didn't hold, a link to take it.
/// </summary>
public sealed class ConsentFormState
{
    internal ConsentFormState(PostTarget? connect, string? @continue) => (Connect, Continue) = (connect, @continue);

    /// <summary>
    /// The form that begins it, <c>&lt;PostForm To="@State.Connect"&gt;&lt;button&gt;Connect&lt;/button&gt;&lt;/PostForm&gt;</c>;
    /// null where <see cref="Continue"/> is the way on.
    /// </summary>
    public PostTarget? Connect { get; }

    /// <summary>
    /// The page's same-site step, for the person to take (a link, never followed by itself: a browser that keeps no cookie
    /// would follow it forever); null where <see cref="Connect"/> is the form.
    /// </summary>
    public string? Continue { get; }
}
