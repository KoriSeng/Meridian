using System.Security.Claims;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;

namespace Meridian.Auth.DevStub;

public sealed record DevTokenResult(
    string AccessToken,
    DateTimeOffset ExpiresAt,
    Guid TenantId,
    string Subject,
    IReadOnlyList<string> Roles,
    string? DisplayName);

/// <summary>Mints signed RS256 development JWTs.</summary>
public sealed class DevStubTokenService
{
    private readonly DevStubOptions _options;
    private readonly DevStubSigningKeyProvider _signingKeyProvider;

    public DevStubTokenService(
        DevStubOptions options,
        DevStubSigningKeyProvider signingKeyProvider)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(signingKeyProvider);

        _options = options;
        _signingKeyProvider = signingKeyProvider;
    }

    public DevTokenResult Mint(DevTokenRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var persona = DevStubPersonas.Find(request.Persona);
        if (request.Persona is not null && persona is null)
        {
            throw new ArgumentException(
                $"Unknown development persona '{request.Persona}'.",
                nameof(request));
        }

        var tenantId = request.TenantId ?? persona?.TenantId;
        var subject = request.Subject ?? persona?.Subject;
        var roles = request.Roles ?? persona?.Roles?.ToArray();
        var displayName = request.DisplayName ?? persona?.DisplayName;

        if (tenantId is null || tenantId == Guid.Empty)
        {
            throw new ArgumentException(
                "A non-empty tenantId is required.",
                nameof(request));
        }

        if (string.IsNullOrWhiteSpace(subject))
        {
            throw new ArgumentException("A subject is required.", nameof(request));
        }

        roles ??= [];

        var now = DateTime.UtcNow;
        var expires = now.Add(_options.TokenLifetime);
        var claims = new List<Claim>
        {
            new("tenant_id", tenantId.Value.ToString()),
            new("sub", subject),
            new("name", displayName ?? subject),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N"))
        };

        var payload = new JwtPayload(
            _options.Issuer,
            _options.Audience,
            claims,
            now,
            expires);
        payload["roles"] = roles;

        var token = new JwtSecurityToken(
            new JwtHeader(_signingKeyProvider.SigningCredentials),
            payload);

        var accessToken = new JwtSecurityTokenHandler().WriteToken(token);
        return new DevTokenResult(
            accessToken,
            new DateTimeOffset(expires, TimeSpan.Zero),
            tenantId.Value,
            subject,
            roles,
            displayName);
    }
}