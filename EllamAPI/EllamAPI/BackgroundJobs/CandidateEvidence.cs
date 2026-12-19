using Application;
using Domain;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EllamAPI.BackgroundJobs;

// Keep the organization at the root for records written by older workers.
internal sealed record CandidateEvidence(string PageUrl, string[] Phones, string[] Images,
    PhoneEvidence[] PhoneEvidence, CategoryEvidence[] CategoryEvidence)
{
    internal static string Serialize(Organization org, PreviewObservation result, string page)
    {
        var phones = Numbers(result.Phones.Prepend(org.BusinessPhone));
        var images = (result.ImageUrls ?? []).Prepend(org.ImageUrl)
            .OfType<string>().Where(url => url.Length <= 1000 && Uri.TryCreate(url,UriKind.Absolute,out var uri)
                && uri.Scheme == "https" && uri.UserInfo.Length == 0).Distinct().Take(12).ToArray();
        var evidence = new CandidateEvidence(page, phones, images,
            (result.PhoneEvidence ?? []).Where(p => phones.Contains(OrganizationPhoneObservations.Normalize(p.Phone))
                && p.Kind is "structured" or "tel" or "source_path" or "detail").Take(100).ToArray(),
            (result.CategoryEvidence ?? []).Where(c => c.Name is {Length: > 0 and <= 200}
                && c.Kind is "structured" or "breadcrumb").Take(20).ToArray());
        var node = JsonSerializer.SerializeToNode(org)!.AsObject();
        node["Evidence"] = JsonSerializer.SerializeToNode(evidence);
        return node.ToJsonString();
    }

    private static string[] Numbers(IEnumerable<string> values) => values.Select(OrganizationPhoneObservations.Normalize)
        .OfType<string>().Distinct().Take(100).ToArray();

    internal static CandidateEvidence Read(string payload, Organization org)
    {
        using var doc = JsonDocument.Parse(payload);
        return doc.RootElement.TryGetProperty("Evidence",out var field) && field.Deserialize<CandidateEvidence>() is {} evidence
            ? evidence : new(org.SourceUrl, Numbers([org.BusinessPhone]), org.ImageUrl is {} image ? [image] : [], [], []);
    }

    internal sealed record Duplicate(Guid Id, string Name, string City, int Revision);
    internal async Task<Duplicate[]> FindDuplicates(EllamDbContext db, CancellationToken ct)
    {
        if (Phones.Length == 0) return [];
        var numbers = Phones.SelectMany(Variants).Distinct().ToArray();
        var ids = db.OrganizationPhones.Where(p => numbers.Contains(p.Number)).Select(p => p.OrganizationId);
        return await db.Organizations.Where(o => o.MergedIntoOrganizationId == null &&
            (ids.Contains(o.Id) || numbers.Contains(o.BusinessPhone))).OrderBy(o => o.Id)
            .Select(o => new Duplicate(o.Id,o.Name,o.City,o.Revision)).Take(6).ToArrayAsync(ct);
    }

    private static IEnumerable<string> Variants(string number)
    {
        yield return number;
        string? local = number switch
        {
            {Length:11} when number.StartsWith('0') => number[1..],
            {Length:13} when number.StartsWith("+98",StringComparison.Ordinal) => number[3..],
            {Length:14} when number.StartsWith("0098",StringComparison.Ordinal) => number[4..],
            _ => null
        };
        if (local == null) yield break;
        yield return "0" + local;
        yield return "+98" + local;
        yield return "0098" + local;
    }
}
