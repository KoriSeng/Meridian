namespace Meridian.Auth.DevStub;

/// <summary>Development-only token issuer configuration.</summary>
public sealed class DevStubOptions
{
    public const string SectionName = "Meridian:Auth:DevStub";

    public string Issuer { get; set; } = "https://meridian-dev.local";

    public string Audience { get; set; } = "meridian-api";

    public TimeSpan TokenLifetime { get; set; } = TimeSpan.FromHours(8);
}

/// <summary>Optional overrides accepted by <c>POST /dev/token</c>.</summary>
public sealed record DevTokenRequest(
    string? Persona,
    Guid? TenantId,
    string? Subject,
    string[]? Roles,
    string? DisplayName);

public sealed record DevStubPersona(
    string Name,
    Guid TenantId,
    string Subject,
    IReadOnlyList<string> Roles,
    string DisplayName);

/// <summary>The preset personas used by local development and tests.</summary>
public static class DevStubPersonas
{
    public static readonly Guid TenantAId =
        Guid.Parse("11111111-1111-1111-1111-111111111111");

    public static readonly Guid TenantBId =
        Guid.Parse("22222222-2222-2222-2222-222222222222");

    public static readonly IReadOnlyList<DevStubPersona> All = new[]
    {
        new DevStubPersona(
            "tenant-a:submitter",
            TenantAId,
            "user-a-submitter",
            new[] { "procurement.analyst" },
            "Tenant A Submitter"),
        new DevStubPersona(
            "tenant-a:approver",
            TenantAId,
            "user-a-approver",
            new[] { "risk.officer", "procurement.analyst" },
            "Tenant A Approver"),
        new DevStubPersona(
            "tenant-b:admin",
            TenantBId,
            "user-b-admin",
            new[] { "tenant.admin" },
            "Tenant B Admin")
    };

    public static DevStubPersona? Find(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        return All.FirstOrDefault(persona =>
            string.Equals(persona.Name, name, StringComparison.OrdinalIgnoreCase));
    }
}