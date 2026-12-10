using Inventory.Api;
using Inventory.Api.Audit;
using Inventory.Api.Auth;
using Inventory.Api.Catalogue;
using Inventory.Api.Contracts;
using Inventory.Api.Health;
using Inventory.Api.Jobs;
using Inventory.Api.Opening;
using Inventory.Api.OpenApi;
using Inventory.Api.Stock;
using Inventory.Api.Transactions;
using Inventory.Api.Users;
using Inventory.Infrastructure.Catalogue;
using Inventory.Infrastructure.Identity;
using Inventory.Infrastructure.Jobs;
using Inventory.Infrastructure.Opening;
using Inventory.Infrastructure.Persistence;
using Inventory.Infrastructure.Transactions;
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

builder.Services.AddInventoryProblemDetails();
builder.Services.AddInventoryOpenApi();
builder.Services.AddInventoryPersistence(services =>
    DatabaseConnections.Runtime(services.GetRequiredService<IConfiguration>()));
builder.Services.AddInventoryIdentity(enableCredentialTokens: true);
builder.Services.AddInventoryCatalogue();
builder.Services.AddInventoryTransactions();
builder.Services.AddInventoryOpening();
builder.Services.AddInventoryJobs();
builder.AddStaffAuthentication();
builder.Services.AddScoped<AccountSecurityChanges>();
builder.Services.AddScoped<SchemaReadiness>();
builder.Services.AddHealthChecks().AddCheck<DatabaseHealthCheck>(
    "postgresql", tags: ["ready"], timeout: TimeSpan.FromSeconds(3));

var app = builder.Build();

app.UseInventoryProblemDetails();
app.UseStaffAuthentication();
var api = app.MapGroup("/api/v1");
api.MapStaffAuthentication();
api.MapDemoIdentity(app);
api.MapStaffAccountReads();
api.MapStaffAccountWrites();
api.MapAuditReads();
api.MapCatalogue();
api.MapSuppliers();
api.MapOperationRecovery();
api.MapOpening();
api.MapStock();
api.MapStockReports();
api.MapReportExports();
api.MapJobs();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowPublicEndpoint();
}

app.MapGet("/health/live", () => TypedResults.Ok(new HealthResponse("Healthy")))
    .AllowPublicEndpoint()
    .WithName("GetLiveness")
    .WithTags("Health")
    .ProducesApiProblems();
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
