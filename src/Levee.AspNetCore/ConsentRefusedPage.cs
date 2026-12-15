using Levee.AspNetCore;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Levee;

internal static partial class ConsentRoutes
{
    private static partial Type? RefusedPage(HttpContext http) => http.RequestServices.GetService<LeveeHostPages>()?.ConsentRefusedPage;
}
