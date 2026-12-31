using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using ModelContextProtocol.AspNetCore.Authentication;
using ModelContextProtocol.Authentication;

namespace Mcp;

/// <summary>Who may use the server from the internet. Resource is https://&lt;host&gt;/mcp, no trailing slash.</summary>
public sealed record AccessSettings(string TenantId, string ClientId, string AllowedObjectId, Uri Resource)
{
    private static readonly string[] Keys = ["Auth:TenantId", "Auth:ClientId", "Auth:AllowedObjectId", "Auth:Resource"];

    /// <summary>Returns null when no setting exists. A partial or invalid configuration stops the startup.</summary>
    public static AccessSettings? Read(IConfiguration configuration)
    {
        var missing = Keys.Where(key => string.IsNullOrWhiteSpace(configuration[key])).ToList();
        if (missing.Count == Keys.Length)
        {
            return null;
        }
        if (missing.Count > 0)
        {
            throw new InvalidOperationException($"Incomplete authentication settings, missing: {string.Join(", ", missing)}.");
        }
        return Uri.TryCreate(configuration["Auth:Resource"], UriKind.Absolute, out var resource)
            && resource.Scheme == Uri.UriSchemeHttps
            && resource.PathAndQuery == "/mcp"
            ? new AccessSettings(configuration["Auth:TenantId"]!, configuration["Auth:ClientId"]!, configuration["Auth:AllowedObjectId"]!, resource)
            : throw new InvalidOperationException("Auth:Resource must be https://<host>/mcp without a trailing slash.");
    }
}

/// <summary>Entra ID sign-in for one user.</summary>
public static class EntraAccess
{
    public const string OwnerPolicy = "Owner";
    private const string Scope = "mcp.access";

    public static void AddEntraAccess(this IServiceCollection services, AccessSettings access)
    {
        var issuer = $"https://login.microsoftonline.com/{access.TenantId}/v2.0";
        services
            .AddAuthentication(options =>
            {
                options.DefaultScheme = JwtBearerDefaults.AuthenticationScheme;
                options.DefaultChallengeScheme = McpAuthenticationDefaults.AuthenticationScheme;
            })
            .AddJwtBearer(options =>
            {
                options.Authority = issuer;
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidIssuer = issuer,
                    ValidAudience = access.ClientId, // v2 tokens carry the API's client id, not the resource URL
                    ValidAlgorithms = [SecurityAlgorithms.RsaSha256]
                };
            })
            .AddMcp(options => options.ResourceMetadata = new ProtectedResourceMetadata
            {
                Resource = access.Resource.AbsoluteUri,
                // Entra's OAuth 2.1 profile: unlike the v2.0 metadata it advertises S256, which ChatGPT requires.
                AuthorizationServers = { $"https://login.microsoftonline.com/{access.TenantId}/oauth21/2026-08" },
                ScopesSupported = { $"{access.Resource.AbsoluteUri}/{Scope}" }
            });
        services.AddAuthorizationBuilder()
            .AddPolicy(OwnerPolicy, policy => policy
                .RequireAuthenticatedUser()
                .RequireClaim("oid", access.AllowedObjectId)
                .RequireAssertion(context => context.User.FindAll("scp").Any(claim => claim.Value.Split(' ').Contains(Scope))));
    }
}
