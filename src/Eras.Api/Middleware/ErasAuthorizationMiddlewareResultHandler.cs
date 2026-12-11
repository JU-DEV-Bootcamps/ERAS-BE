using System.Security.Claims;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Mvc;

namespace Eras.Api.Middleware;

/// <summary>
/// Wraps the default authorization result handler to: (1) return a clear Problem Details body
/// on 403 (insufficient role) instead of an empty response (ADR-0018), and (2) log every denied
/// access attempt for auditing, per the RBAC epic's requirements.
/// Authentication failures (401 - no/invalid token) are left to the default handler.
/// </summary>
public sealed class ErasAuthorizationMiddlewareResultHandler : IAuthorizationMiddlewareResultHandler
{
    public const string ForbiddenDetail = "You do not have permission to access this resource.";

    private readonly AuthorizationMiddlewareResultHandler _defaultHandler = new();
    private readonly IProblemDetailsService _problemDetailsService;
    private readonly ILogger<ErasAuthorizationMiddlewareResultHandler> _logger;

    public ErasAuthorizationMiddlewareResultHandler(
        IProblemDetailsService ProblemDetailsService,
        ILogger<ErasAuthorizationMiddlewareResultHandler> Logger)
    {
        _problemDetailsService = ProblemDetailsService;
        _logger = Logger;
    }

    public async Task HandleAsync(
        RequestDelegate Next,
        HttpContext Context,
        AuthorizationPolicy Policy,
        PolicyAuthorizationResult AuthorizeResult)
    {
        if (!AuthorizeResult.Forbidden)
        {
            await _defaultHandler.HandleAsync(Next, Context, Policy, AuthorizeResult);
            return;
        }

        string userId = Context.User.FindFirst("sub")?.Value
            ?? Context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value
            ?? "unknown";
        string email = Context.User.FindFirst("email")?.Value ?? "unknown";
        string? endpointName = Context.GetEndpoint()?.DisplayName;

        _logger.LogWarning(
            "Unauthorized access attempt: user {UserId} ({Email}) was denied {Method} {Path} ({Endpoint}).",
            userId,
            email,
            Context.Request.Method,
            Context.Request.Path,
            endpointName ?? "unknown endpoint");

        Context.Response.StatusCode = StatusCodes.Status403Forbidden;
        // TryWriteAsync: a client that accepts no JSON still gets the 403, with no body, instead of an exception.
        await _problemDetailsService.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = Context,
            ProblemDetails = new ProblemDetails
            {
                Status = StatusCodes.Status403Forbidden,
                Detail = ForbiddenDetail,
            },
        });
    }
}
