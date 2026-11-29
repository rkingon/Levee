// fires: LEVEE119
// role: Application
using Levee;

namespace Examples.Wrong.Levee119;

internal static class Imports
{
    // begin-snippet: levee119-wrong
    public static void Imported(OperationContext context, int count) =>
        context.Track(new { Event = "Notes Imported", Count = count });
    // end-snippet
}
