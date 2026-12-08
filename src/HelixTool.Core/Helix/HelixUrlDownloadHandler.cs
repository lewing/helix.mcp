namespace HelixTool.Core.Helix;

/// <summary>Creates a handler that leaves direct-download redirects for HelixService to validate.</summary>
internal static class HelixUrlDownloadHandler
{
    internal static HttpMessageHandler Create()
        => new HttpClientHandler { AllowAutoRedirect = false };
}
