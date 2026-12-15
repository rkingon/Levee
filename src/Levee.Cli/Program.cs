// First: the runtime sets its signal handling up once, as anything here first touches the console.
Levee.Cli.Interrupts.Heard();
return await Levee.Cli.Cli.RunAsync(args, Console.Out, Console.Error, Directory.GetCurrentDirectory(),
    Console.IsInputRedirected || Console.IsOutputRedirected ? null : Console.In);
