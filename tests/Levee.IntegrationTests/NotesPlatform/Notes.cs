using Levee.Http;

namespace Levee.IntegrationTests.NotesPlatform;

/// <summary>The Sample as another platform calls it, its other half written by <c>dotnet levee connect</c>'s writer (<see cref="PublishedCatalogTests"/>).</summary>
[Provider("notes", Platform = true, Dev = DevUses.Off)]
internal sealed partial class NotesApi(ProviderClient<NotesApi> platform);
