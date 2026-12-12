namespace Meridian.Auth.Oidc;

/// <summary>
/// Resolves the current caller's tenant and actor. Implementations must never
/// read tenant or actor data from headers or request bodies.
/// </summary>
public interface ICurrentActorAccessor
{
    /// <summary>
    /// Gets the current actor, throwing <see cref="UnauthorizedAccessException"/>
    /// when the validated principal is missing required claims.
    /// </summary>
    TenantActorContext Current { get; }

    TenantActorContext GetCurrent();

    bool TryGetCurrent(out TenantActorContext? actor);
}