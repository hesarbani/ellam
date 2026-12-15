namespace Application;

// A provider acceptance is not a delivery receipt. Unknown outcomes must never be
// automatically retried unless the provider guarantees idempotency for the same key.
public enum DeliveryOutcome { Accepted, RejectedPermanent, RetryableBeforeSubmission, Unknown }

public sealed record DeliveryRequest(
    string IdempotencyKey, string Recipient, string Content, string Channel);

public sealed record DeliveryResult(DeliveryOutcome Outcome, string? ProviderReference = null, string? ErrorCode = null);

public interface IDeliveryProvider
{
    string Name { get; }
    bool SupportsIdempotentSubmission { get; }
    Task<DeliveryResult> SubmitAsync(DeliveryRequest request, CancellationToken cancellationToken);
}
