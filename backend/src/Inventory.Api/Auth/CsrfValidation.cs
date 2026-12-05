using Inventory.Api.Contracts;
using Microsoft.AspNetCore.Antiforgery;

namespace Inventory.Api.Auth;

internal static class CsrfValidation
{
    internal static async Task ProtectUnsafeEndpointAsync(HttpContext context, RequestDelegate next)
    {
        if (context.GetEndpoint() is not null && RequiresToken(context.Request.Method))
        {
            var token = context.Request.Headers[AuthConfiguration.CsrfHeader];
            if (token.Count != 1 || string.IsNullOrWhiteSpace(token[0]))
            {
                await Invalid().ExecuteAsync(context);
                return;
            }

            try
            {
                await context.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(context);
            }
            catch (AntiforgeryValidationException)
            {
                await Invalid().ExecuteAsync(context);
                return;
            }
        }

        await next(context);
    }

    internal static bool RequiresToken(string method) =>
        !(HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method) || HttpMethods.IsTrace(method));

    private static IResult Invalid() => ApiProblems.Create(400, ApiErrorCodes.InvalidCsrf, "The antiforgery token is missing or invalid.");
}
