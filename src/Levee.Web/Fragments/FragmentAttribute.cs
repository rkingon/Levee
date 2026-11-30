namespace Levee.Web;

/// <summary>
/// Marks a Razor component as a fragment, rendered alone at <see cref="Route"/>: <c>MapLeveeWeb</c> maps it, its route's
/// values bound to the [Parameter]s of the same names (and a post's other [Parameter]s to its form's fields), and the build
/// writes its URL, <c>ProductList.For(shop)</c>, which <see cref="HxRegion"/>, <see cref="HxForm"/> and
/// <see cref="HxButton"/> take. It gets what it shows itself, sending through the <c>LeveeClient</c> in
/// <c>OnInitializedAsync</c>; a failure is <see cref="FragmentFailure.OrFail{T}(Result{T})"/>'s.
/// </summary>
[Brief("A part of a page htmx fetches, posts to or refreshes",
    Shape = "A Razor component marked @attribute [Fragment(\"/{tenant}/notes/list\")] (Method = FragmentMethod.Post for a form's or a button's), each {name} a [Parameter] it declares by that name; it sends through an @inject'ed LeveeClient in OnInitializedAsync, the value .OrFail(), and MapLeveeWeb maps it. The page wires it with Levee.Web's components to the URL the build writes, NoteList.For(tenant): <HxRegion Get=\"@NoteList.For(Tenant)\" Live=\"@NoteEvents.Changed\"> fetches into itself, <HxForm Post=\"@SaveNote.For(Tenant)\"> posts and is answered in its place, <HxButton Post=\"@...\"> sends one thing and morphs its region. No hx-get, hx-post, hx-target, hx-trigger or hx-swap by hand.",
    Index = "`[Fragment(\"/{tenant}/notes/list\")]` on a component; `<HxRegion Get=\"@NoteList.For(tenant)\">`",
    Doc = "docs/web.md#Fragments")]
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class FragmentAttribute(string route) : Attribute
{
    /// <summary>A route template of literal and <c>{name}</c> segments (<c>/{shop}/products/list</c>), each name a [Parameter] of the component.</summary>
    public string Route { get; } = route;

    /// <summary>How it's asked for: <see cref="FragmentMethod.Get"/> by a region, <see cref="FragmentMethod.Post"/> by a form or a button.</summary>
    public FragmentMethod Method { get; set; } = FragmentMethod.Get;
}

/// <summary>How a fragment is asked for.</summary>
public enum FragmentMethod
{
    /// <summary>Fetched by an <see cref="HxRegion"/>: it shows what is.</summary>
    Get,

    /// <summary>Sent by an <see cref="HxForm"/> or an <see cref="HxButton"/>: it does something, then shows what's so after it.</summary>
    Post,
}
