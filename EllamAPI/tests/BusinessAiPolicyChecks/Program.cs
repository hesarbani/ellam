using Application;

var id = Guid.NewGuid();
var job = new BusinessAiAutomationSnapshot(id, 2, 3, "OpenAI", "model", true);
var state = new BusinessAiAutomationState(id, 2, 3, "OpenAI", "model", true, true, true);
if (!BusinessAiAutomationPolicy.MayProcess(job, state)) throw new Exception("Approved configuration rejected.");
void Reject(BusinessAiAutomationSnapshot s, BusinessAiAutomationState c) { if (BusinessAiAutomationPolicy.MayProcess(s, c)) throw new Exception("Policy failed closed."); }
Reject(job, state with { Enabled = false });
Reject(job, state with { SourceApproved = false });
Reject(job, state with { SourceRevision = 3 });
Reject(job, state with { SourceId = Guid.NewGuid() });
Reject(job, state with { PolicyRevision = 4 });
Reject(job, state with { Provider = "Ollama" });
Reject(job, state with { Model = "other" });
Reject(job, state with { ExternalTransferAuthorized = false });
Reject(job with { ExternalTransferAuthorized = false }, state);
Reject(job with { Provider = "unknown" }, state with { Provider = "unknown" });
if (!BusinessAiAutomationPolicy.MayProcess(job with { Provider = "Ollama", ExternalTransferAuthorized = false }, state with { Provider = "Ollama", ExternalTransferAuthorized = false })) throw new Exception("Local analysis unexpectedly required external consent.");
Console.WriteLine("BusinessAiPolicyChecks passed.");
