using Examples.Application;
using Examples.Contracts;
using Examples.Kernel;

namespace Examples.Adapters;

internal sealed class NoDevices : IDevices
{
    public Task<DeviceView?> FindAsync(SerialNumber serial, CancellationToken ct) => Task.FromResult<DeviceView?>(null);
}
