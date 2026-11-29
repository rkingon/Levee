return await Levee.Cli.Cli.RunAsync(args, Console.Out, Console.Error, Directory.GetCurrentDirectory(),
    Console.IsInputRedirected || Console.IsOutputRedirected ? null : Console.In);
