namespace Levee.Cli.Tests;

/// <summary>
/// Run alone: a test that sets a variable of the process's own environment sets it for every Host another test builds and
/// every process another test starts while it runs.
/// </summary>
[CollectionDefinition(nameof(ProcessEnvironmentAlone), DisableParallelization = true)]
public sealed class ProcessEnvironmentAlone;
