using Application;

static void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}

var sourceEvidence = "شرایط دسترسی بررسی شد؛ token=super-secret-value و Authorization: Bearer abc.def.signature";
var safe = AuditEvidenceSanitizer.SanitizeEvidence(sourceEvidence)!;
Check(!safe.Contains("super-secret-value", StringComparison.Ordinal), "Token assignment was exposed.");
Check(!safe.Contains("abc.def.signature", StringComparison.Ordinal), "Bearer credential was exposed.");
Check(safe.Contains("[REDACTED]", StringComparison.Ordinal), "Redaction marker missing.");
Check(AuditEvidenceSanitizer.SanitizeEvidence("نشانی و شرایط عمومی دسترسی بررسی شد") == "نشانی و شرایط عمومی دسترسی بررسی شد", "Benign audit evidence changed.");
Check(AuditEvidenceSanitizer.SanitizeEvidence(null) is null, "Null evidence changed.");
Console.WriteLine("Audit evidence redaction checks passed.");
