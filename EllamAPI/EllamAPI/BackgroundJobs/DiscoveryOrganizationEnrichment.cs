using Application;
using Domain;

namespace EllamAPI.BackgroundJobs;

// A later observation can fill gaps, but must never replace an existing value:
// the existing value may have been edited by a user since the previous crawl.
public static class DiscoveryOrganizationEnrichment
{
    // Validate independent observations separately: an invalid email or image URL
    // must not discard an otherwise valid discovered business.
    public static Organization? Create(string name, string sourceUrl, Guid sourceId, PreviewObservation observation, Guid? categoryId)
    {
        if (CatalogCommands.Validate(new OrganizationInput(name, null, null, null, sourceUrl)) is not null) return null;
        var business = new Organization { Name = name.Trim(), SourceId = sourceId, SourceUrl = sourceUrl, SourceObservedAt = DateTimeOffset.UtcNow };
        FillMissing(business, observation, categoryId);
        return business;
    }

    public static void FillMissing(Organization business, PreviewObservation observation, Guid? categoryId)
    {
        static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        static bool Valid(OrganizationInput value) => CatalogCommands.Validate(value) is null;
        var category = Clean(observation.Category);
        var city = Clean(observation.City);
        var province = Clean(observation.Province);
        var phone = observation.Phones.Select(OrganizationPhoneObservations.Normalize).FirstOrDefault(x => x is not null);
        var website = Clean(observation.Website);
        var email = Clean(observation.Email);
        var address = Clean(observation.Address);
        var image = Clean(observation.ImageUrl);
        const string name = "validation";

        if (string.IsNullOrWhiteSpace(business.Category) && category is not null && Valid(new(name, category, null, null, null))) business.Category = category;
        if (string.IsNullOrWhiteSpace(business.City) && city is not null && Valid(new(name, null, city, null, null))) business.City = city;
        if (string.IsNullOrWhiteSpace(business.Province) && province is not null && Valid(new(name, null, null, null, null, Province: province))) business.Province = province;
        if (business.CategoryId is null && categoryId is not null && (string.IsNullOrWhiteSpace(business.Category) || string.Equals(business.Category, category, StringComparison.Ordinal))) business.CategoryId = categoryId;
        if (string.IsNullOrWhiteSpace(business.BusinessPhone) && phone is not null && Valid(new(name, null, null, phone, null))) business.BusinessPhone = phone;
        if (string.IsNullOrWhiteSpace(business.Website) && website is not null && Valid(new(name, null, null, null, null, Website: website))) business.Website = website;
        if (string.IsNullOrWhiteSpace(business.Email) && email is not null && Valid(new(name, null, null, null, null, Email: email))) business.Email = email;
        if (string.IsNullOrWhiteSpace(business.Address) && address is not null && Valid(new(name, null, null, null, null, Address: address))) business.Address = address;
        if (string.IsNullOrWhiteSpace(business.ImageUrl) && image is not null && Valid(new(name, null, null, null, null, ImageUrl: image))) business.ImageUrl = image;
        if (business.Latitude is null && business.Longitude is null && observation.Latitude is not null && observation.Longitude is not null && Valid(new(name, null, null, null, null, Latitude: observation.Latitude, Longitude: observation.Longitude)))
        {
            business.Latitude = observation.Latitude;
            business.Longitude = observation.Longitude;
        }
    }
}
