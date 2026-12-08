using HelixTool.Core.AzDO;

namespace HelixTool.Mcp;

/// <summary>
/// HTTP-mode wrapper around the server's shared AzDO credential (AZDO_TOKEN / Azure CLI):
/// it is only used for requests authenticated via HLX_API_KEY. Other requests are anonymous.
/// </summary>
public sealed class ApiKeyGatedAzdoTokenAccessor : IAzdoTokenAccessor
{
    private readonly IAzdoTokenAccessor _inner;
    private readonly IHttpContextAccessor _httpContextAccessor;

    public ApiKeyGatedAzdoTokenAccessor(IAzdoTokenAccessor inner, IHttpContextAccessor httpContextAccessor)
    {
        _inner = inner;
        _httpContextAccessor = httpContextAccessor;
    }

    private bool IsAuthenticated => McpHttpSecurity.IsApiKeyAuthenticated(_httpContextAccessor.HttpContext);

    public Task<AzdoCredential?> GetAccessTokenAsync(CancellationToken cancellationToken = default)
        => IsAuthenticated
            ? _inner.GetAccessTokenAsync(cancellationToken)
            : Task.FromResult<AzdoCredential?>(null);

    public Task<AzdoAuthStatus> AuthStatusAsync(CancellationToken cancellationToken = default)
        => IsAuthenticated
            ? _inner.AuthStatusAsync(cancellationToken)
            : Task.FromResult(new AzdoAuthStatus
            {
                IsAuthenticated = false,
                Warnings =
                [
                    $"HTTP MCP server credentials are only used for requests authenticated with {ApiKeyMiddleware.EnvVarName}; this request is anonymous."
                ]
            });

    public void InvalidateCachedCredential()
    {
        if (IsAuthenticated)
            _inner.InvalidateCachedCredential();
    }
}
