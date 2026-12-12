using System.Security.Claims;
using System.Text.Json;
using Meridian.Abstractions.Activities;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace Meridian.Auth.Oidc;

/// <summary>
/// <see cref="ICurrentActorAccessor"/> backed by the validated
/// <see cref="ClaimsPrincipal"/> on <see cref="HttpContext"/>. Tenant, subject,
/// roles and display name are read only from claims.
/// </summary>
public sealed class HttpContextCurrentActorAccessor : ICurrentActorAccessor
{
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly IOptions<MeridianOidcOptions> _options;

    public HttpContextCurrentActorAccessor(
        IHttpContextAccessor httpContextAccessor,
        IOptions<MeridianOidcOptions> options)
    {
        ArgumentNullException.ThrowIfNull(httpContextAccessor);
        ArgumentNullException.ThrowIfNull(options);

        _httpContextAccessor = httpContextAccessor;
        _options = options;
    }

    public TenantActorContext Current => ResolveCurrent();

    public TenantActorContext GetCurrent() => ResolveCurrent();

    public bool TryGetCurrent(out TenantActorContext? actor)
    {
        try
        {
            actor = ResolveCurrent();
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            actor = null;
            return false;
        }
    }

    private TenantActorContext ResolveCurrent()
    {
        var httpContext = _httpContextAccessor.HttpContext
            ?? throw new UnauthorizedAccessException(
                "No HTTP context is available for the current request.");

        var principal = httpContext.User;
        if (principal?.Identity?.IsAuthenticated is not true)
        {
            throw new UnauthorizedAccessException(
                "The request does not carry an authenticated principal.");
        }

        var mapping = _options.Value.ClaimMapping;
        var tenantValue = FirstValue(principal, mapping.TenantId);
        if (string.IsNullOrWhiteSpace(tenantValue) ||
            !Guid.TryParse(tenantValue, out var tenantId) ||
            tenantId == Guid.Empty)
        {
            throw new UnauthorizedAccessException(
                $"The authenticated principal is missing a valid " +
                $"'{mapping.TenantId}' claim.");
        }

        var subject = FirstValue(principal, mapping.Subject)
            ?? FirstValue(principal, ClaimTypes.NameIdentifier)
            ?? FirstValue(principal, "sub");
        if (string.IsNullOrWhiteSpace(subject))
        {
            throw new UnauthorizedAccessException(
                $"The authenticated principal is missing a " +
                $"'{mapping.Subject}' claim.");
        }

        var roles = ExtractRoles(principal, mapping.Roles);
        var displayName = FirstValue(principal, mapping.DisplayName)
            ?? principal.Identity?.Name;

        return new TenantActorContext(
            tenantId,
            new ActorContext(subject, roles, displayName));
    }

    private static string? FirstValue(ClaimsPrincipal principal, string claimType)
    {
        if (string.IsNullOrWhiteSpace(claimType))
        {
            return null;
        }

        foreach (var claim in principal.FindAll(claimType))
        {
            if (!string.IsNullOrWhiteSpace(claim.Value))
            {
                return claim.Value;
            }
        }

        return null;
    }

    private static IReadOnlyList<string> ExtractRoles(
        ClaimsPrincipal principal,
        string configuredRoleClaim)
    {
        var claimTypes = new HashSet<string>(StringComparer.Ordinal)
        {
            configuredRoleClaim,
            "roles",
            "role",
            ClaimTypes.Role
        };

        var roles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var claimType in claimTypes)
        {
            if (string.IsNullOrWhiteSpace(claimType))
            {
                continue;
            }

            foreach (var claim in principal.FindAll(claimType))
            {
                AddRoleValues(roles, claim.Value);
            }
        }

        return roles.ToArray();
    }

    private static void AddRoleValues(HashSet<string> roles, string? rawValue)
    {
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return;
        }

        var value = rawValue.Trim();
        if (value.StartsWith('[') && TryAddJsonArray(roles, value))
        {
            return;
        }

        if (value.Contains(' ', StringComparison.Ordinal))
        {
            foreach (var part in value.Split(
                         ' ',
                         StringSplitOptions.RemoveEmptyEntries |
                         StringSplitOptions.TrimEntries))
            {
                roles.Add(part);
            }

            return;
        }

        roles.Add(value);
    }

    private static bool TryAddJsonArray(HashSet<string> roles, string value)
    {
        try
        {
            using var document = JsonDocument.Parse(value);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            foreach (var item in document.RootElement.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    var role = item.GetString();
                    if (!string.IsNullOrWhiteSpace(role))
                    {
                        roles.Add(role.Trim());
                    }
                }
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}