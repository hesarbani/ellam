using Application;

var source = Guid.NewGuid();
var field = new ExtractedFieldInput("phone", "02112345678", "+982112345678", "phone: 02112345678", "html", .8m);
var valid = new ExtractedEntityInput(source, 1, "https://example.com/a", "business", "local-123", [field]);
if (!ExtractedEntityValidation.IsValid(valid)) throw new Exception("Valid observation rejected.");
ExtractedEntityInput[] invalid = [valid with { SourceEntityKey = "" }, valid with { EntityType = "" }, valid with { SourceRevision = 0 }, valid with { Fields = [field with { Evidence = "no source quote" }] }, valid with { Fields = [field with { Confidence = 1.01m }] }, valid with { Fields = [field with { Name = "PHONE" }] }, valid with { Fields = [field with { Method = "" }] }, valid with { Fields = [field with { Confidence = .1111m }] }];
foreach (var entry in invalid) if (ExtractedEntityValidation.IsValid(entry)) throw new Exception("Invalid observation accepted.");
Console.WriteLine("Extracted entity validation checks passed.");
