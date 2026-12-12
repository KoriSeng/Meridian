using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Meridian.Auth.Oidc;

public static class OidcServiceCollectionExtensions
{
    /// <summary>
    /// Configures JWT bearer authentication using
    /// <see cref="JwtBearerDefaults.AuthenticationScheme"/>. Inbound claim
    /// mapping is disabled so <c>sub</c>, <c>tenant_id</c>, <c>roles</c> and
    /// <c>name</c> remain exactly as issued.
    /// </summary>
    public static IServiceCollection AddMeridianOidcAuth(
        this IServiceCollection services,
        IConfiguration configuration,
        Action<JwtBearerOptions>? configureJwtBearer = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<MeridianOidcOptions>()
            .Bind(configuration.GetSection(MeridianOidcOptions.SectionName));

        services.AddHttpContextAccessor();
        services.AddSingleton<
            ICurrentActorAccessor,
            HttpContextCurrentActorAccessor>();

        var configured = new MeridianOidcOptions();
        configuration.GetSection(MeridianOidcOptions.SectionName).Bind(configured);
        var mapping = configured.ClaimMapping ?? new OidcClaimMappingOptions();

        services
            .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                options.MapInboundClaims = false;
                options.RequireHttpsMetadata = configured.RequireHttpsMetadata;

                if (!string.IsNullOrWhiteSpace(configured.Authority))
                {
                    options.Authority = configured.Authority;
                }

                if (!string.IsNullOrWhiteSpace(configured.Audience))
                {
                    options.Audience = configured.Audience;
                    options.TokenValidationParameters.ValidAudience =
                        configured.Audience;
                    options.TokenValidationParameters.ValidateAudience = true;
                }
                else
                {
                    options.TokenValidationParameters.ValidateAudience = false;
                }

                if (configured.ValidIssuers is { Count: > 0 })
                {
                    options.TokenValidationParameters.ValidIssuers =
                        configured.ValidIssuers;
                    options.TokenValidationParameters.ValidateIssuer = true;
                }
                else if (!string.IsNullOrWhiteSpace(configured.Authority))
                {
                    options.TokenValidationParameters.ValidateIssuer = true;
                }
                else
                {
                    options.TokenValidationParameters.ValidateIssuer = false;
                }

                options.TokenValidationParameters.NameClaimType = mapping.Subject;
                options.TokenValidationParameters.RoleClaimType = mapping.Roles;
                options.TokenValidationParameters.ValidateIssuerSigningKey = true;

                configureJwtBearer?.Invoke(options);
            });

        services.AddAuthorization();
        return services;
    }
}