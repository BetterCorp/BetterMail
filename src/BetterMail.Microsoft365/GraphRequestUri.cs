namespace BetterMail.Microsoft365;

internal static class GraphRequestUri
{
    private static readonly Uri BaseUri = new("https://graph.microsoft.com/v1.0/");

    internal static Uri Resolve(string endpoint)
    {
        // Continuation links and persisted cursors are data, not authority to
        // choose where an account's bearer token is sent.
        if (!Uri.TryCreate(BaseUri, endpoint, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !string.Equals(uri.Host, BaseUri.Host, StringComparison.OrdinalIgnoreCase) ||
            uri.Port != 443 || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0)
            throw new InvalidOperationException("Microsoft Graph returned an untrusted request destination.");

        return uri;
    }
}
