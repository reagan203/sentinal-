namespace PaymentsApi.Services;

public sealed record PaymentRequest(Guid Id, decimal Amount, string Currency);

public sealed record PaymentResult(Guid Id, string Status);

public sealed class FeatureFlags
{
    public bool LeakConnections { get; set; }
}
