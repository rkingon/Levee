namespace Levee.Cli.Tests;

/// <summary>
/// The classes whose apps reference Levee's own projects and build them, one at a time: each builds those projects into the
/// same outputs, and two at once fail each other, one copying an assembly the other is reading (MSB3248) or clearing a folder
/// the other writes (MSB3231). Each waits on <see cref="LeveePackages"/>' pack first, which reads those outputs.
/// </summary>
[CollectionDefinition(nameof(LeveeProjectsBuilt))]
public sealed class LeveeProjectsBuilt;
