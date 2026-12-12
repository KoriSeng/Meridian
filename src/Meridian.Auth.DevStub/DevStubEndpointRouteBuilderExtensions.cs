using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Meridian.Auth.DevStub;

public static class DevStubEndpointRouteBuilderExtensions
{
    /// <summary>
    /// Maps the development OIDC discovery, JWKS and token endpoints. Callers
    /// must gate this with <c>IHostEnvironment.IsDevelopment()</c>.
    /// </summary>
    public static IEndpointRouteBuilder MapMeridianAuthDevStubEndpoints(
        this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        endpoints.MapGet("/.well-known/openid-configuration", (
            DevStubOptions options) =>
        {
            var issuer = options.Issuer.TrimEnd('/');
            return Results.Json(new
            {
                issuer,
                jwks_uri = issuer + "/.well-known/jwks.json",
                id_token_signing_alg_values_supported = new[] { "RS256" }
            });
        }).AllowAnonymous();

        endpoints.MapGet("/.well-known/jwks.json", (
            DevStubSigningKeyProvider signingKeyProvider) =>
            Results.Json(signingKeyProvider.GetJwks())).AllowAnonymous();

        endpoints.MapPost("/dev/token", async (
            HttpContext httpContext,
            DevStubTokenService tokenService) =>
        {
            DevTokenRequest? request;
            try
            {
                request = await httpContext.Request
                    .ReadFromJsonAsync<DevTokenRequest>(
                        cancellationToken: httpContext.RequestAborted)
                    .ConfigureAwait(false);
            }
            catch (JsonException)
            {
                return Results.BadRequest(new { error = "invalid_json" });
            }

            if (request is null)
            {
                return Results.BadRequest(new { error = "request_body_required" });
            }

            try
            {
                var token = tokenService.Mint(request);
                return Results.Json(new
                {
                    access_token = token.AccessToken,
                    token = token.AccessToken,
                    token_type = "Bearer",
                    expires_in = (int)(token.ExpiresAt - DateTimeOffset.UtcNow)
                        .TotalSeconds,
                    expires_at = token.ExpiresAt,
                    tenantId = token.TenantId,
                    subject = token.Subject,
                    roles = token.Roles,
                    displayName = token.DisplayName
                });
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new
                {
                    error = "invalid_token_request",
                    detail = exception.Message
                });
            }
        }).AllowAnonymous();

        return endpoints;
    }
}