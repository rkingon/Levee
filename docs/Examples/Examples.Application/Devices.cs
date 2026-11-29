using Examples.Contracts;
using Examples.Kernel;
using Levee;

namespace Examples.Application;

[Port]
public interface IDevices
{
    Task<DeviceView?> FindAsync(SerialNumber serial, CancellationToken ct);
}

// begin-snippet: value-object-handler
internal sealed class FindDeviceHandler(IDevices devices) : IOperationHandler<FindDevice, DeviceView>
{
    // The serial is one already: the converter refused anything else before the pipeline began.
    public async Task<Result<DeviceView>> HandleAsync(FindDevice operation, OperationContext context, CancellationToken ct) =>
        await devices.FindAsync(operation.Serial, ct) is { } device
            ? device
            : Error.NotFound("devices.unknown", $"No device has serial number {operation.Serial}.");
}
// end-snippet
