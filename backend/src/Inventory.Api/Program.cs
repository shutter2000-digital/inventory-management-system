using Inventory.Api;
using Inventory.Api.Auth;
using Inventory.Api.Health;
using Inventory.Infrastructure.Identity;
using Inventory.Infrastructure.Persistence;
using Microsoft.Extensions.Diagnostics.HealthChecks;

if (args.Any(OperatorCommands.Recognizes))
{
    if (args.Length != 1)
    {
        Console.Error.WriteLine("Run one operator command and supply configuration through the environment.");
        Environment.ExitCode = 1;
        return;
    }

    Environment.ExitCode = await OperatorCommands.RunAsync(args[0]);
    return;
}

var builder = WebApplication.CreateBuilder(args);

builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(options => options.IncludeScopes = true);

builder.Services.AddProblemDetails(options =>
{
    options.CustomizeProblemDetails = context =>
    {
        context.ProblemDetails.Extensions.TryAdd("code", context.ProblemDetails.Status switch
        {
            StatusCodes.Status404NotFound => "resource.notFound",
            StatusCodes.Status500InternalServerError => "server.unexpected",
            StatusCodes.Status503ServiceUnavailable => "server.unavailable",
            _ => "request.failed"
        });
        context.ProblemDetails.Extensions["traceId"] =
            System.Diagnostics.Activity.Current?.Id ?? context.HttpContext.TraceIdentifier;
    };
});
builder.Services.AddOpenApi();
builder.Services.AddInventoryPersistence(services =>
    DatabaseConnections.Runtime(services.GetRequiredService<IConfiguration>()));
builder.Services.AddInventoryIdentity();
builder.AddStaffAuthentication();
builder.Services.AddScoped<AccountSecurityChanges>();
builder.Services.AddScoped<SchemaReadiness>();
builder.Services.AddHealthChecks().AddCheck<DatabaseHealthCheck>(
    "postgresql", tags: ["ready"], timeout: TimeSpan.FromSeconds(3));

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseStaffAuthentication();
app.MapStaffAuthentication();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowPublicEndpoint();
}

app.MapGet("/health/live", () => TypedResults.Ok(new HealthResponse("Healthy")))
    .AllowPublicEndpoint()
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
}).AllowPublicEndpoint().ExcludeFromDescription();

await app.RunAsync();

public partial class Program;
