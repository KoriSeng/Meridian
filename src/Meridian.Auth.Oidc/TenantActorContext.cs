using Meridian.Abstractions.Activities;

namespace Meridian.Auth.Oidc;

/// <summary>
/// The authenticated tenant and actor derived exclusively from the validated
/// <see cref="System.Security.Claims.ClaimsPrincipal"/>.
/// </summary>
public sealed record TenantActorContext(Guid TenantId, ActorContext Actor)
{
    public string Subject => Actor.Subject;

    public IReadOnlyList<string> Roles => Actor.Roles;

    public string? DisplayName => Actor.DisplayName;
}