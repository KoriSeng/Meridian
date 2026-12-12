using Meridian.Api;
using Meridian.Auth.Oidc;
using Meridian.Forms;
using Meridian.Persistence.Postgres;

var builder = WebApplication.CreateBuilder(args);

var connectionString =
    MeridianApiConfiguration.GetPostgresConnectionString(builder.Configuration);
var adminConnectionString =
    MeridianApiConfiguration.GetAdminConnectionString(builder.Configuration);

// Registering the persistence graph even without a configured connection
// keeps design-time host validation happy. No connection is opened and no
// migration runs until a connection string is actually configured.
var persistenceConnectionString = string.IsNullOrWhiteSpace(connectionString)
    ? "Host=127.0.0.1;Port=5432;Database=meridian;" +
      "Username=meridian_app;Password=meridian_app_password"
    : connectionString;
builder.Services.AddMeridianPostgresPersistence(
    persistenceConnectionString,
    adminConnectionString);

builder.Services.AddMeridianForms();
builder.Services.AddMeridianOidcAuth(builder.Configuration);
builder.Services.AddMeridianApi(builder.Configuration);

var app = builder.Build();

// Design-time and local tooling may start without a database.
if (!string.IsNullOrWhiteSpace(connectionString))
{
    var migrationConnection = string.IsNullOrWhiteSpace(adminConnectionString)
        ? connectionString
        : adminConnectionString;
    await new PostgresMigrationRunner(migrationConnection).MigrateAsync();
}

app.UseAuthentication();
app.UseAuthorization();

app.MapMeridianApi();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

await app.RunAsync();

public partial class Program;
