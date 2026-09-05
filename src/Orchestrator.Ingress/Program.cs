using Orchestrator.Application;
using Orchestrator.Infrastructure;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddOrchestratorInfrastructure(builder.Configuration);
builder.Services.AddOrchestratorTelemetry(builder.Configuration, "orchestrator-ingress");
builder.Services.AddHostedService<IngressWorker>();
var app = builder.Build();
await app.Services.GetRequiredService<PostgresJobStore>().EnsureCreatedAsync(app.Lifetime.ApplicationStopping);
app.MapGet("/health", () => Results.Ok(new { status = "healthy" }));
app.MapGet("/ready", () => Results.Ok(new { status = "ready" }));
app.Run();
