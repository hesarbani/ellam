using Application;
using Infrastrcuture;

var provider = new SandboxDeliveryProvider();
var request = new DeliveryRequest("key-1", "sandbox:0123456789abcdef0123456789abcdef", "آزمایش", "Sms");
var results = await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => provider.SubmitAsync(request, default)));
if (results.Any(r => r.Outcome != DeliveryOutcome.Accepted) || results.Select(r => r.ProviderReference).Distinct().Count() != 1)
    throw new Exception("Concurrent idempotency failed.");
if ((await provider.SubmitAsync(request with { Content = "changed" }, default)).ErrorCode != "idempotency_key_conflict")
    throw new Exception("Changed payload with same key was accepted.");
foreach (var recipient in new[] { "real@example.com", "test@example.invalid", "sandbox:not-a-guid", "sandbox:0123456789abcdef0123456789abcdef,real@example.com" })
    if ((await provider.SubmitAsync(request with { Recipient = recipient }, default)).Outcome != DeliveryOutcome.RejectedPermanent)
        throw new Exception("Non-sandbox recipient was accepted.");
if (provider.SupportsIdempotentSubmission) throw new Exception("In-memory simulator must not claim durable idempotency.");
using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
try { await provider.SubmitAsync(request, cancelled.Token); throw new Exception("Cancellation was ignored."); }
catch (OperationCanceledException) { }
Console.WriteLine("Delivery sandbox tests passed; no messages were sent.");
