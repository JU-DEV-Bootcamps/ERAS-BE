using System.Diagnostics;

namespace Eras.Api.Errors;

/// <summary>
/// The one error pipeline of the API (ADR-0018): every error response is Problem Details (RFC 9457) with a
/// <c>traceId</c> that matches the server log.
/// </summary>
public static class ProblemDetailsSetup
{
    public const string TraceIdKey = "traceId";

    /// <summary>Registers Problem Details with the <c>traceId</c> extension and the global exception handler.</summary>
    public static IServiceCollection AddErasProblemDetails(this IServiceCollection Services)
    {
        Services.AddProblemDetails(Options =>
            Options.CustomizeProblemDetails = Context =>
                Context.ProblemDetails.Extensions.TryAdd(TraceIdKey, TraceIdOf(Context.HttpContext)));
        Services.AddExceptionHandler<ErasExceptionHandler>();
        return Services;
    }

    /// <summary>
    /// Turns exceptions and bodiless error responses into Problem Details. Call it before authentication and the
    /// controllers, so a 401 challenge or a bare 404 also gets a body.
    /// </summary>
    public static IApplicationBuilder UseErasProblemDetails(this IApplicationBuilder App)
    {
        App.UseExceptionHandler();
        App.UseStatusCodePages();
        return App;
    }

    /// <summary>The id of the request, as ASP.NET Core writes it in Problem Details by default.</summary>
    public static string TraceIdOf(HttpContext Context) => Activity.Current?.Id ?? Context.TraceIdentifier;
}
