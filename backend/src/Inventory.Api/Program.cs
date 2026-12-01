using Inventory.Api.Health;
using Inventory.Infrastructure.Persistence;
using Microsoft.Extensions.Diagnostics.HealthChecks;

if (args is ["--migrate"])
{
    var configuration = Host.CreateApplicationBuilder().Configuration;
    await InventoryPersistence.ApplyMigrationsAsync(
        configuration.GetConnectionString(InventoryPersistence.MigrationConnectionName));
    return;
}

var builder = WebApplication.CreateBuilder(args);

builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(options => options.IncludeScopes = true);

builder.Services.AddProblemDetails(options =>
{
    options.CustomizeProblemDetails = context =>
    {
        context.ProblemDetails.Extensions["code"] = context.ProblemDetails.Status switch
        {
            StatusCodes.Status404NotFound => "resource.notFound",
            StatusCodes.Status500InternalServerError => "server.unexpected",
            StatusCodes.Status503ServiceUnavailable => "server.unavailable",
            _ => "request.failed"
        };
        context.ProblemDetails.Extensions["traceId"] =
            System.Diagnostics.Activity.Current?.Id ?? context.HttpContext.TraceIdentifier;
    };
});
builder.Services.AddOpenApi();
builder.Services.AddInventoryPersistence(services => services.GetRequiredService<IConfiguration>()
    .GetConnectionString(InventoryPersistence.RuntimeConnectionName));
builder.Services.AddScoped<SchemaReadiness>();
builder.Services.AddHealthChecks().AddCheck<DatabaseHealthCheck>(
    "postgresql", tags: ["ready"], timeout: TimeSpan.FromSeconds(3));

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.MapGet("/health/live", () => TypedResults.Ok(new HealthResponse("Healthy")))
    .WithName("GetLiveness")
    .WithTags("Health");
app.MapGet("/health/ready", async (HttpContext context,
    HealthCheckService healthChecks,
    CancellationToken cancellationToken) =>
{
    context.Response.Headers.CacheControl = "no-store";
    var readiness = await healthChecks.CheckHealthAsync(check => check.Tags.Contains("ready"), cancellationToken);
    var statusCode = readiness.Status == HealthStatus.Healthy
        ? StatusCodes.Status200OK
        : StatusCodes.Status503ServiceUnavailable;
    return TypedResults.Json(new HealthResponse(readiness.Status.ToString()), statusCode: statusCode);
}).ExcludeFromDescription();

await app.RunAsync();

public partial class Program;
