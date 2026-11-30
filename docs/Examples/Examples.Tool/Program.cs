using Examples.Tool;

await OwnerWork.RunAsync(
    Environment.GetEnvironmentVariable("ConnectionStrings__Owner")
        ?? throw new InvalidOperationException("ConnectionStrings__Owner is the schema owner's connection: the Tool runs as the owner, never the app's role."),
    Environment.GetEnvironmentVariable("Roles__App") ?? "app", Environment.GetEnvironmentVariable("Roles__Jobs") ?? "jobs", args, CancellationToken.None);
