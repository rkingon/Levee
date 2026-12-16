namespace Levee.Identity;

internal static class StaffChecks
{
    private const string Area = "Security";

    public static readonly RunTimeCheck Undeclared = new(Area,
        "{0} asked IStaff to {1}, and AddLeveeOperations doesn't declare staff, so no grant would match anyone. "
        + "Fix: declare it where the app composes its operations, builder.Services.AddLeveeOperations(builder.Configuration, o => o.Staff()).");

    public static readonly RunTimeCheck OutsideHandler = new(Area,
        "IStaff was asked to {0} outside an operation's handler (an access policy, an admission, a task left running), where no unit of work holds it to a write. "
        + "Fix: grant, revoke and list staff in the handler of the platform's operation, awaited before it returns.");

    public static readonly RunTimeCheck OutsidePlatform = new(Area,
        "{0} asked IStaff to {1} {2}: staff are the platform's to grant. Fix: {3}.");

    public static readonly RunTimeCheck ListCached = new(Area,
        "{0} listed staff from a [Cached] read, and a grant's match is recorded as someone signs in, outside any write's generation, so a kept answer would go stale. "
        + "Fix: take [Cached] off the read.");
}
