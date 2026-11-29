using System.ComponentModel;
using Examples.Kernel;
using Levee;

namespace Examples.Contracts;

// begin-snippet: value-object-contract
[Operation("devices.find", "member", Summary = "The device with a serial number.", Errors = ["devices.unknown"])]
public sealed record FindDevice(string Tenant, [property: Description("As printed on the device.")] SerialNumber Serial)
    : IOperation<DeviceView>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public sealed record DeviceView(SerialNumber Serial, EmailAddress Owner);
// end-snippet
