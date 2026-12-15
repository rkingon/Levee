using Levee.Web;
using Microsoft.AspNetCore.Http;

namespace Levee;

internal static partial class ConsentRoutes
{
    private static partial Type? RefusedPage(HttpContext http) => LeveeWebPages.Of(http.RequestServices).ConsentRefusedPage;
}
