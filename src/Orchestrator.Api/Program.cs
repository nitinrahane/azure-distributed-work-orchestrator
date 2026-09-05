using System.Text.Json.Serialization;
using Orchestrator.Application;
using Orchestrator.Domain;
using Orchestrator.Infrastructure;

var builder = WebApplication.CreateBuilder(args);
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddOrchestratorInfrastructure(builder.Configuration);
builder.Services.AddOrchestratorTelemetry(builder.Configuration, "orchestrator-api");
var app = builder.Build();
await app.Services.GetRequiredService<PostgresJobStore>().EnsureCreatedAsync(app.Lifetime.ApplicationStopping);

app.MapGet("/health", () => Results.Ok(new { status = "healthy" }));
app.MapGet("/ready", () => Results.Ok(new { status = "ready" }));
app.MapPost("/jobs", async (SubmitJob command, IJobStore store, IIngressPublisher ingress, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(command.TenantId) || string.IsNullOrWhiteSpace(command.IdempotencyKey) || command.Resources.Count is 0 or > 100)
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["request"] = ["tenantId, idempotencyKey, and 1-100 resources are required."] });
    var accepted = await store.CreateAsync(command, ct);
    if (!accepted.Duplicate) await ingress.PublishAsync(command, ct);
    return Results.Json(accepted, statusCode: accepted.Duplicate ? StatusCodes.Status200OK : StatusCodes.Status202Accepted);
});
app.MapGet("/jobs/{jobId:guid}", async (Guid jobId, IJobStore store, CancellationToken ct) =>
    await store.GetJobAsync(jobId, ct) is { } job ? Results.Ok(job) : Results.NotFound());
app.Run();
