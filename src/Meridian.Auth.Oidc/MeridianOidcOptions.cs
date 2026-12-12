namespace Meridian.Auth.Oidc;

/// <summary>Configuration bound from <c>Meridian:Auth</c>.</summary>
public sealed class MeridianOidcOptions
{
    public const string SectionName = "Meridian:Auth";

    public string? Authority { get; set; }

    public string? Audience { get; set; }

    public bool RequireHttpsMetadata { get; set; } = true;

    public List<string> ValidIssuers { get; set; } = [];

    public OidcClaimMappingOptions ClaimMapping { get; set; } = new();
}

/// <summary>Declarative mapping from JWT claims to Meridian actor fields.</summary>
public sealed class OidcClaimMappingOptions
{
    public string TenantId { get; set; } = "tenant_id";

    public string Subject { get; set; } = "sub";

    public string Roles { get; set; } = "roles";

    public string DisplayName { get; set; } = "name";
}