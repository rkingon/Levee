namespace Levee;

/// <summary>
/// The operations an MCP projection exposes, by tool name, as it exposes them: what Levee.Identity names the access word of
/// when a delegate's token wasn't consented to a tool it calls.
/// </summary>
internal interface IProjectedTools
{
    OperationDescriptor? Find(string tool);
}
