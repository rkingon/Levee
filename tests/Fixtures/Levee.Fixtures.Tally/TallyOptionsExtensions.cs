using Levee.Fixtures.Tally;

namespace Levee;

public static class TallyOptionsExtensions
{
    /// <summary>Configures the tally, a module of Levee's own the tests compose, where the app composes its operations.</summary>
    public static LeveeOptions Tally(this LeveeOptions options, Action<TallyOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(configure);
        configure(options.Module<TallyOptions>());
        return options;
    }
}
