namespace EllamAPI;

// Apply the same boundary to tests of the connection and to every model request,
// including calls made with settings saved before the local-only policy.
internal sealed class InternalModelHandler : HttpClientHandler
{
    internal InternalModelHandler()
    {
        AllowAutoRedirect = false;
        UseProxy = false;
        UseCookies = false;
    }
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (request.RequestUri is not { IsAbsoluteUri: true } uri ||
            !BusinessPageAiAnalyzer.IsPrivateOllamaAddress(uri.GetLeftPart(UriPartial.Authority)))
            throw new HttpRequestException("اتصال مدل فقط به سرویس داخلی مجاز است.");
        return base.SendAsync(request, token);
    }
}
