using Domain;

namespace EllamAPI;

internal static class SmsPolicy
{
    internal static bool Enabled(string? setting) => bool.TryParse(setting, out var enabled) && enabled;

    internal static bool ValidDestination(string value)
    {
        var digits = value.StartsWith('+') ? value[1..] : value;
        if (!digits.All(char.IsAsciiDigit) || digits.Length is < 8 or > 15) return false;
        if (value.StartsWith('+')) return digits[0] != '0';
        return digits.Length == 11 && digits.StartsWith("09", StringComparison.Ordinal)
            || digits.Length == 12 && digits.StartsWith("989", StringComparison.Ordinal);
    }

    internal static string Canonical(string? value)
    {
        var digits = new string((value ?? "").Where(char.IsDigit)
            .Select(c => (char)('0' + (int)char.GetNumericValue(c))).ToArray());
        if (value?.TrimStart().StartsWith('+') == true) return digits;
        if (digits.StartsWith("00", StringComparison.Ordinal)) return digits[2..];
        if (digits.Length == 11 && digits.StartsWith("09", StringComparison.Ordinal)) return "98" + digits[1..];
        if (digits.Length == 10 && digits[0] == '9') return "98" + digits;
        return digits;
    }

    internal static bool SamePhone(string? phone, string recipient) =>
        !string.IsNullOrWhiteSpace(phone) && Canonical(phone) == Canonical(recipient);

    internal static bool OwnsPhone(string? phone, string recipient) =>
        !string.IsNullOrWhiteSpace(phone) && phone.All(c => char.IsDigit(c) || c is ' ' or '-' or '(' or ')' or '+') &&
        !phone.Trim()[1..].Contains('+') && SamePhone(phone, recipient);

    internal static bool Matches(CommunicationMessage draft, string actor, Guid? contactId,
        string recipient, string subject, string content, DateTimeOffset now) =>
        draft.Direction == "Outbound" && draft.Status == "Draft" && draft.CreatedBy == actor &&
        draft.ContactId == contactId && draft.Sender == recipient && draft.Subject == subject &&
        draft.Content == content && draft.CreatedAt > now.AddMinutes(-10);
}
