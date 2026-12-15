using System.Text.RegularExpressions;
using Application;

namespace EllamAPI.BackgroundJobs;

// Treat profile output as untrusted page data. A unique name and an independent
// contact/address are required before a profile can classify a business page.
public static class ProfileBusinessMapper
{
    public static PreviewObservation Apply(PreviewObservation original, ProfileExecutionResult execution)
    {
        if (!execution.Applicable || original.IsBusinessDetail) return original;
        var values = (original.ProfileCssValues ?? new Dictionary<string, string[]>())
            .SelectMany(pair => (pair.Value ?? []).Select(value => (Key: pair.Key, Value: value)))
            .Concat(execution.Values.Select(value => (Key: value.Name, Value: value.Value)))
            .GroupBy(value => value.Key, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(value => value.Value).Distinct(StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);
        string? One(string key, int max) => values.TryGetValue(key, out var all) && all is { Length: 1 } && !string.IsNullOrWhiteSpace(all[0]) && all[0].Trim().Length <= max && !all[0].Any(char.IsControl) ? all[0].Trim() : null;
        var name = One("name", 150);
        var address = One("address", 1000);
        var email = One("email", 254);
        if (email is not null && !Regex.IsMatch(email, @"^[^@\s]+@[^@\s]+\.[^@\s]+$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50))) email = null;
        var phoneValues = values.TryGetValue("phone", out var rawPhones) && rawPhones is not null ? rawPhones : [];
        var phones = phoneValues.Where(x => x is { Length: >= 7 and <= 40 } && Regex.IsMatch(x, @"^[+\d۰-۹٠-٩ ()\-.]+$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50)) && x.Count(char.IsDigit) is >= 7 and <= 15).Distinct().Take(10).ToArray();
        var website = One("website", 1000);
        if (website is not null && (!Uri.TryCreate(website, UriKind.Absolute, out var site) || site.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(site.UserInfo))) website = null;
        if (name is null || address is null && email is null && phones.Length == 0) return original;
        var input = new OrganizationInput(name, One("category", 150), One("city", 150), phones.FirstOrDefault() ?? "", original.SourceUrl, null, null, website, email, address, null, null, null);
        if (CatalogCommands.Validate(input) is not null) return original;
        var evidence = new List<ExtractedFieldInput>();
        void Add(string key, string? value) { if (value is not null && value.Length <= 2000) evidence.Add(new(key, value, null, value, "approved_profile", null)); }
        Add("name", name); Add("address", address); Add("email", email); Add("website", website);
        foreach (var phone in phones) Add("phone", phone);
        var entities = new[] { new PreviewStructuredEntity("organization", "approved-profile", evidence.ToArray()) }.Concat(original.StructuredEntities ?? []).Take(8).ToArray();
        return original with { IsBusinessDetail = true, BusinessName = name, Address = address, Email = email, Website = website, Phones = phones, City = One("city", 150), Category = One("category", 150), StructuredEntities = entities };
    }
}
