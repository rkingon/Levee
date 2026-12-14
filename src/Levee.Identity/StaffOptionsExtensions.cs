using Levee.Identity;

namespace Levee;

public static class StaffOptionsExtensions
{
    /// <summary>
    /// Declares that Levee keeps the platform's staff (<see cref="IStaff"/>): granted by address or email domain in the
    /// platform's write, matched as each person signs in through Levee.Identity's Host side, and held as each staff token is
    /// used. Levee.Identity's, a module of Levee's own the app composes by referencing it from the project that declares its context.
    /// </summary>
    public static LeveeOptions Staff(this LeveeOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Module<StaffOptions>().Declared = true;
        return options;
    }
}
