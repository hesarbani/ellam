# Delivery provider contract

`IDeliveryProvider` separates submission from the selected channel vendor. `Accepted`
means accepted by the provider, not delivered to a recipient. `RejectedPermanent`
must not be retried without correcting the request; `RetryableBeforeSubmission` is
reserved for failures known to have occurred before submission; `Unknown` requires
reconciliation, not blind retry. A vendor adapter must classify timeouts after possible
submission as unknown, unless it can safely reconcile using a durable idempotency key.
Do not log recipient addresses, message bodies, access tokens or vendor secrets.

`SandboxDeliveryProvider` does not use a network and accepts only exact addresses at
`example.invalid`. Its receipt is simulated. It keeps key fingerprints in memory only,
so it does not claim durable idempotency and cannot establish production deduplication.
It is deliberately not registered in the application or attached to campaigns.
Run `dotnet run --project tests/DeliverySandbox/DeliverySandbox.csproj` from the API
root for its isolated tests.

Before a real provider can be enabled, implement and review its adapter, credentials,
vendor-specific sandbox, safe receipt and webhook authentication, durable per-recipient
idempotency and reconciliation, recipient consent and suppression checks, campaign
approval and budget controls, and provider-specific operational documentation. The
provider and authorized sandbox recipients are not yet chosen. Never interpret this
contract or simulator as permission to send real campaigns.
