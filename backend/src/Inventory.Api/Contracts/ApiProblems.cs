using System.Diagnostics;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.WebUtilities;

namespace Inventory.Api.Contracts;

public static class ApiErrorCodes
{
    public const string RequestFailed = "request.failed";
    public const string InvalidRequest = "request.invalid";
    public const string AuthenticationRequired = "auth.required";
    public const string InvalidCredentials = "auth.invalidCredentials";
    public const string Forbidden = "auth.forbidden";
    public const string PasswordChangeRequired = "auth.passwordChangeRequired";
    public const string HttpsRequired = "auth.httpsRequired";
    public const string SignInRateLimited = "auth.rateLimited";
    public const string InvalidCsrf = "csrf.invalid";
    public const string SelfApproval = "approval.selfApproval";
    public const string PrivilegeChangeDenied = "users.privilegeChangeDenied";
    public const string NotFound = "resource.notFound";
    public const string Unexpected = "server.unexpected";
    public const string Unavailable = "server.unavailable";

    // Reserved for the future operation receipt kernel.
    public const string OperationKeyRequired = "operation.keyRequired";
    public const string InvalidOperationKey = "operation.invalidKey";
    public const string OperationKeyConflict = "operation.keyConflict";
}

public sealed record ApiFieldError(string Path, string Code, string Message);

public sealed record ApiProblemDetails(
    [property: JsonRequired] string Type,
    [property: JsonRequired] string Title,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] int Status,
    [property: JsonRequired] string Code,
    [property: JsonRequired] string TraceId,
    string? Detail = null,
    ApiFieldError[]? Errors = null);

public static class ApiProblems
{
    private const string ContentType = "application/problem+json";

    public static IServiceCollection AddInventoryProblemDetails(this IServiceCollection services) =>
        services.AddProblemDetails(options =>
        {
            options.CustomizeProblemDetails = context =>
            {
                var problem = context.ProblemDetails;
                var status = problem.Status ?? context.HttpContext.Response.StatusCode;
                problem.Type ??= "about:blank";
                problem.Title ??= ReasonPhrases.GetReasonPhrase(status);
                problem.Extensions.TryAdd("code", DefaultCode(status));
                problem.Extensions["traceId"] = TraceId(context.HttpContext);
            };
        });

    public static WebApplication UseInventoryProblemDetails(this WebApplication app)
    {
        app.UseExceptionHandler(error => error.Run(context => ForStatus(500).ExecuteAsync(context)));
        app.UseStatusCodePages(status => ForStatus(status.HttpContext.Response.StatusCode).ExecuteAsync(status.HttpContext));
        return app;
    }

    public static IResult Create(int status, string code, string title, string? detail = null,
        IReadOnlyList<ApiFieldError>? errors = null) => new ApiProblemResult(status, code, title, detail, errors);

    public static IResult ForStatus(int status) => Create(status, DefaultCode(status), status switch
    {
        404 => "Resource not found.",
        500 => "An unexpected server error occurred.",
        503 => "The service is unavailable.",
        _ => ReasonPhrases.GetReasonPhrase(status)
    });

    public static IResult InvalidCredentials() => Create(401, ApiErrorCodes.InvalidCredentials, "The credentials could not be verified.");

    public static IResult InvalidRequest(params ApiFieldError[] errors) =>
        Create(400, ApiErrorCodes.InvalidRequest, "Check the submitted request.", errors: errors);

    public static IResult SessionRequired() => Create(401, ApiErrorCodes.AuthenticationRequired, "Sign in to continue.");

    public static RouteHandlerBuilder ProducesApiProblems(this RouteHandlerBuilder endpoint, params int[] statuses)
    {
        foreach (var status in statuses.Append(500).Distinct())
        {
            endpoint.Produces<ApiProblemDetails>(status, ContentType);
        }
        return endpoint;
    }

    private static string DefaultCode(int status) => status switch
    {
        400 => ApiErrorCodes.InvalidRequest,
        401 => ApiErrorCodes.AuthenticationRequired,
        403 => ApiErrorCodes.Forbidden,
        404 => ApiErrorCodes.NotFound,
        500 => ApiErrorCodes.Unexpected,
        503 => ApiErrorCodes.Unavailable,
        _ => ApiErrorCodes.RequestFailed
    };

    private static string TraceId(HttpContext context) => Activity.Current?.TraceId.ToHexString() ?? context.TraceIdentifier;

    private sealed class ApiProblemResult(int status, string code, string title, string? detail,
        IReadOnlyList<ApiFieldError>? errors) : IResult
    {
        public Task ExecuteAsync(HttpContext context)
        {
            var extensions = new Dictionary<string, object?> { ["code"] = code, ["traceId"] = TraceId(context) };
            if (errors is { Count: > 0 })
            {
                extensions["errors"] = errors;
            }

            return Results.Problem(statusCode: status, title: title, detail: detail, extensions: extensions).ExecuteAsync(context);
        }
    }
}
