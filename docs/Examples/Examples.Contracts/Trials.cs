using Levee;

namespace Examples.Contracts;

[Operation("trials.offer", "anyone", Summary = "The trial a sign-up starts: how long it lasts, and what the page says of it.", Unscoped = true)]
public sealed record GetTrialOffer : IOperation<TrialOfferView>;

public sealed record TrialOfferView(int Days, string? Banner);
