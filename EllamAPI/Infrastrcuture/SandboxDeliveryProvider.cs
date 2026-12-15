using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Application;

namespace Infrastrcuture;

/// <summary>In-process simulator only: no network, no actual message delivery.</summary>
public sealed class SandboxDeliveryProvider : IDeliveryProvider
{
    private readonly ConcurrentDictionary<string, (string Hash, string Reference)> _submissions = new(StringComparer.Ordinal);
    public string Name => "sandbox";
    // State is in-memory and does not survive restart; callers must not use it as
    // a durable idempotency guarantee or register this adapter for real campaigns.
    public bool SupportsIdempotentSubmission => false;

    public Task<DeliveryResult> SubmitAsync(DeliveryRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(request.IdempotencyKey) || request.IdempotencyKey.Length > 200 ||
            string.IsNullOrWhiteSpace(request.Channel) || request.Channel.Length > 100 ||
            string.IsNullOrWhiteSpace(request.Content) || request.Content.Length > 10000 ||
            string.IsNullOrWhiteSpace(request.Recipient) || request.Recipient.Length > 254 ||
            !(request.Recipient.StartsWith("sandbox:", StringComparison.Ordinal) && Guid.TryParseExact(request.Recipient.AsSpan("sandbox:".Length), "N", out _)))
            return Task.FromResult(new DeliveryResult(DeliveryOutcome.RejectedPermanent, ErrorCode: "sandbox_invalid_request"));

        // Length-prefixing prevents ambiguity in the hashed fields. Hashes and
        // simulated references are never exposed as a real provider receipt.
        var fingerprint = $"{request.Recipient.Length}:{request.Recipient}{request.Channel.Length}:{request.Channel}{request.Content.Length}:{request.Content}";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint)));
        var submission = _submissions.GetOrAdd(request.IdempotencyKey, _ => (hash, "sandbox-" + Guid.NewGuid().ToString("N")));
        return Task.FromResult(submission.Hash == hash
            ? new DeliveryResult(DeliveryOutcome.Accepted, submission.Reference)
            : new DeliveryResult(DeliveryOutcome.RejectedPermanent, ErrorCode: "idempotency_key_conflict"));
    }
}
