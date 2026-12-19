using Domain;
using EllamAPI;

static void Check(bool state, string description)
{
    if (!state) throw new Exception(description);
}
Check(!SmsPolicy.Enabled(null) && !SmsPolicy.Enabled("yes") && !SmsPolicy.Enabled("false"), "default closed");
Check(SmsPolicy.ValidDestination("+989000000000") && SmsPolicy.ValidDestination("09000000000"), "single number");
foreach (var value in new[] { "++989000000000", "09000000000,09000000001", "+00989000000000", "", "۱۲۳۴۵۶۷۸" })
    Check(!SmsPolicy.ValidDestination(value), "invalid number");
Check(SmsPolicy.SamePhone("۰۹۰۰-۰۰۰-۰۰۰۰", "+989000000000"), "suppressed Persian local phone");
Check(SmsPolicy.SamePhone("00989000000000", "09000000000"), "suppressed international phone");
Check(!SmsPolicy.OwnsPhone("x09000000000", "+989000000000"), "ambiguous contact");
Check(!SmsPolicy.OwnsPhone("09000000000", "+9000000000"), "foreign prefix");
Check(!SmsPolicy.OwnsPhone("09000000001", "+989000000000"), "different contact");
var now = DateTimeOffset.UtcNow;
var id = Guid.NewGuid();
var draft = new CommunicationMessage {
    ContactId = id, Direction = "Outbound", Status = "Draft", CreatedBy = "actor",
    Sender = "09000000000", Subject = "subject", Content = "message", CreatedAt = now
};
bool Allowed() => SmsPolicy.Matches(draft, "actor", id, "09000000000", "subject", "message", now);
Check(Allowed(), "prepared");
foreach (var status in new[] { "Closed", "Sending", "Failed", "Sent" })
{
    draft.Status = status;
    Check(!Allowed(), "stopped or claimed");
}
draft.Status = "Draft";
draft.CreatedAt = now.AddMinutes(-10);
Check(!Allowed(), "expired");
draft.CreatedAt = now;
draft.CreatedBy = "another";
Check(!Allowed(), "another user");
draft.CreatedBy = "actor";
draft.ContactId = Guid.NewGuid();
Check(!Allowed(), "another contact");
draft.ContactId = id;
draft.Content = "changed";
Check(!Allowed(), "tampered message");
Console.WriteLine("Independent SMS policy checks passed offline.");
