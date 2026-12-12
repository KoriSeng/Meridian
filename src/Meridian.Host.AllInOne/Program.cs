using Meridian.Abstractions.Activities;
using Meridian.Api;
using Meridian.Auth.DevStub;
using Meridian.Auth.Oidc;
using Meridian.Forms;
using Meridian.Host.AllInOne;
using Meridian.Messaging.RabbitMq;
using Meridian.Persistence.Postgres;
using Meridian.Worker;

var builder = WebApplication.CreateBuilder(args);

var connectionString =
    MeridianApiConfiguration.GetPostgresConnectionString(builder.Configuration);
var adminConnectionString =
    MeridianApiConfiguration.GetAdminConnectionString(builder.Configuration);

if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException(
        "Meridian.Host.AllInOne requires a PostgreSQL connection string " +
        "(ConnectionStrings:Meridian).");
}

builder.Services.AddMeridianPostgresPersistence(
    connectionString,
    adminConnectionString);
builder.Services.AddMeridianForms();
builder.Services.AddMeridianApi(builder.Configuration);
builder.Services.AddMeridianRabbitMq(builder.Configuration);
builder.Services.AddMeridianWorker(builder.Configuration);
builder.Services.AddMeridianActivity<SanctionsCheckActivity>();

DevStubSigningKeyProvider? devStubSigningKey = null;
if (builder.Environment.IsDevelopment())
{
    builder.Services.AddCors(options =>
        options.AddPolicy(
            "DevFrontend",
            policy => policy.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod()));
    devStubSigningKey = new DevStubSigningKeyProvider();
    builder.Services.AddSingleton(devStubSigningKey);
    builder.Services.AddMeridianAuthDevStub(builder.Configuration);
}

builder.Services.AddMeridianOidcAuth(
    builder.Configuration,
    jwt =>
    {
        if (devStubSigningKey is null)
        {
            return;
        }

        var devStubOptions = new DevStubOptions();
        builder.Configuration
            .GetSection(DevStubOptions.SectionName)
            .Bind(devStubOptions);

        jwt.RequireHttpsMetadata = false;
        jwt.TokenValidationParameters.IssuerSigningKey =
            devStubSigningKey.SigningKey;
        jwt.TokenValidationParameters.ValidIssuer = devStubOptions.Issuer;
        jwt.TokenValidationParameters.ValidateIssuer = true;
        jwt.TokenValidationParameters.ValidAudience = devStubOptions.Audience;
        jwt.TokenValidationParameters.ValidateAudience = true;
    });

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseCors("DevFrontend");
}

app.UseAuthentication();
app.UseAuthorization();

if (app.Environment.IsDevelopment())
{
    app.MapMeridianAuthDevStubEndpoints();
    await VendorOnboardingSeeder.SeedAsync(app.Services);
}

app.MapMeridianApi();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

await app.RunAsync();

public partial class Program;
