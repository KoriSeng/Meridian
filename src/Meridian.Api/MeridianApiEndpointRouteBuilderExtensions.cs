using System.Diagnostics;
using System.Text.Json;
using Meridian.Abstractions.Activities;
using Meridian.Auth.Oidc;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Meridian.Api;

public static class MeridianApiEndpointRouteBuilderExtensions
{
    public static IEndpointRouteBuilder MapMeridianApi(
        this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.MapGet("/health", () => Results.Json(new { status = "ok" }))
            .AllowAnonymous();

        var api = app.MapGroup("/api/v1").RequireAuthorization();

        api.AddEndpointFilter(async (context, next) =>
        {
            var request = context.HttpContext.Request;
            using var activity = MeridianApiTelemetry.ActivitySource.StartActivity(
                $"{request.Method} {request.Path}",
                ActivityKind.Server);
            activity?.SetTag("http.request.method", request.Method);
            activity?.SetTag("url.path", request.Path.Value);

            try
            {
                return await next(context).ConfigureAwait(false);
            }
            catch (UnauthorizedAccessException exception)
            {
                return Results.Problem(
                    title: "Unauthorized",
                    detail: exception.Message,
                    statusCode: StatusCodes.Status401Unauthorized,
                    type: "https://meridian.dev/problems/unauthorized");
            }
        });

        api.MapGet("/activities", (
            [FromServices] IActivityRegistry activityRegistry,
            [FromServices] MeridianApiService service) =>
            service.GetActivities(activityRegistry));

        api.MapPost("/workflows", async (
            JsonElement body,
            [FromServices] ICurrentActorAccessor actorAccessor,
            [FromServices] MeridianApiService service,
            CancellationToken cancellationToken) =>
            await service.CreateWorkflowAsync(
                actorAccessor.Current,
                body,
                cancellationToken).ConfigureAwait(false));

        api.MapPost("/workflows/{key}/versions/{version:int}/publish", async (
            string key,
            int version,
            [FromServices] ICurrentActorAccessor actorAccessor,
            [FromServices] MeridianApiService service,
            CancellationToken cancellationToken) =>
            await service.PublishWorkflowAsync(
                actorAccessor.Current,
                key,
                version,
                cancellationToken).ConfigureAwait(false));

        api.MapGet("/workflows/{key}/versions/{version:int}", async (
            string key,
            int version,
            [FromServices] ICurrentActorAccessor actorAccessor,
            [FromServices] MeridianApiService service,
            CancellationToken cancellationToken) =>
            await service.GetWorkflowAsync(
                actorAccessor.Current,
                key,
                version,
                cancellationToken).ConfigureAwait(false));

        api.MapPost("/forms", async (
            JsonElement body,
            [FromServices] ICurrentActorAccessor actorAccessor,
            [FromServices] MeridianApiService service,
            CancellationToken cancellationToken) =>
            await service.UpsertFormAsync(
                actorAccessor.Current,
                body,
                cancellationToken).ConfigureAwait(false));

        api.MapGet("/forms", async (
            [FromServices] ICurrentActorAccessor actorAccessor,
            [FromServices] MeridianApiService service,
            CancellationToken cancellationToken) =>
            await service.ListFormsAsync(
                actorAccessor.Current,
                cancellationToken).ConfigureAwait(false));

        api.MapGet("/forms/{key}/versions/{version:int}", async (
            string key,
            int version,
            [FromServices] ICurrentActorAccessor actorAccessor,
            [FromServices] MeridianApiService service,
            CancellationToken cancellationToken) =>
            await service.GetFormAsync(
                actorAccessor.Current,
                key,
                version,
                cancellationToken).ConfigureAwait(false));

        api.MapPost("/runs", async (
            JsonElement body,
            [FromServices] ICurrentActorAccessor actorAccessor,
            [FromServices] MeridianApiService service,
            CancellationToken cancellationToken) =>
            await service.CreateRunAsync(
                actorAccessor.Current,
                body,
                cancellationToken).ConfigureAwait(false));

        api.MapGet("/runs/{runId:guid}", async (
            Guid runId,
            [FromServices] ICurrentActorAccessor actorAccessor,
            [FromServices] MeridianApiService service,
            CancellationToken cancellationToken) =>
            await service.GetRunAsync(
                actorAccessor.Current,
                runId,
                cancellationToken).ConfigureAwait(false));

        api.MapGet("/runs/{runId:guid}/audit", async (
            Guid runId,
            [FromServices] ICurrentActorAccessor actorAccessor,
            [FromServices] MeridianApiService service,
            CancellationToken cancellationToken) =>
            await service.GetRunAuditAsync(
                actorAccessor.Current,
                runId,
                cancellationToken).ConfigureAwait(false));

        api.MapPost("/runs/{runId:guid}/tasks/{nodeId}/submit", async (
            Guid runId,
            string nodeId,
            JsonElement body,
            [FromServices] ICurrentActorAccessor actorAccessor,
            [FromServices] MeridianApiService service,
            CancellationToken cancellationToken) =>
            await service.SubmitTaskAsync(
                actorAccessor.Current,
                runId,
                nodeId,
                body,
                cancellationToken).ConfigureAwait(false));

        api.MapGet("/submissions/{id:guid}", async (
            Guid id,
            [FromServices] ICurrentActorAccessor actorAccessor,
            [FromServices] MeridianApiService service,
            CancellationToken cancellationToken) =>
            await service.GetSubmissionAsync(
                actorAccessor.Current,
                id,
                cancellationToken).ConfigureAwait(false));

        return app;
    }
}
