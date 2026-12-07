namespace Levee;

/// <summary>
/// Marks a parameter as a send id: what names one send the app means at a vendor, made once by the operation that decides
/// to send and carried as it was made to the action that keys on it, so every run of that send carries the same one. On the
/// port method's parameter, the keyed action's, and every method's between (LEVEE130).
/// </summary>
[AttributeUsage(AttributeTargets.Parameter, Inherited = false)]
[Brief("A vendor call that acts once per send the app decides on (a charge each billing period, a message each event that calls for one)",
    Shape = "On the send id's parameter of the port, the keyed action and each method between, each passing its own on as handed; a handler passes operation.SendId.",
    Index = "`[SendId]` where it's carried",
    Doc = "LEVEE130")]
public sealed class SendIdAttribute : Attribute;
