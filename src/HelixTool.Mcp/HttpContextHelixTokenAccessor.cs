using HelixTool.Core;
using HelixTool.Core.Helix;
using Microsoft.AspNetCore.Http;

namespace HelixTool.Mcp;

/// <summary>
/// Extracts Helix token from the HTTP Authorization header.
/// Supports "Bearer {token}" and "token {token}" formats (case-insensitive scheme).
/// Falls back to the server's HELIX_ACCESS_TOKEN env var only for requests authenticated via
/// HLX_API_KEY; unauthenticated requests without an Authorization header get no token.
/// </summary>
public sealed class HttpContextHelixTokenAccessor : IHelixTokenAccessor
{
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly string? _fallbackToken;

    public HttpContextHelixTokenAccessor(IHttpContextAccessor httpContextAccessor)
    {
        _httpContextAccessor = httpContextAccessor;
        _fallbackToken = Environment.GetEnvironmentVariable("HELIX_ACCESS_TOKEN");
    }

    public string? GetAccessToken()
    {
        var context = _httpContextAccessor.HttpContext;
        var fallbackToken = McpHttpSecurity.IsApiKeyAuthenticated(context) ? _fallbackToken : null;
        var authHeader = context?.Request.Headers.Authorization.ToString();
        if (!string.IsNullOrEmpty(authHeader))
        {
            var spaceIdx = authHeader.IndexOf(' ');
            if (spaceIdx > 0)
            {
                var scheme = authHeader[..spaceIdx];
                if (scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase) ||
                    scheme.Equals("token", StringComparison.OrdinalIgnoreCase))
                {
                    var value = authHeader[(spaceIdx + 1)..].Trim();
                    return string.IsNullOrEmpty(value) ? null : value;
                }
            }
            // Unknown scheme or no space — fall back to env var
            return fallbackToken;
        }
        return fallbackToken;
    }
}
