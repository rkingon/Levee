// fires: LEVEE012
// role: Web
using System.Net.Http;
using System.Net.Http.Json;
using Examples.Contracts;

namespace Examples.Wrong.Levee012Web;

internal sealed class PlayerPage(IHttpClientFactory http)
{
    // begin-snippet: levee012-web-wrong
    public Task<PlayerView?> ShowAsync(Guid id, CancellationToken ct) =>
        http.CreateClient("platform").GetFromJsonAsync<PlayerView>($"/players/{id}", ct);
    // end-snippet
}
