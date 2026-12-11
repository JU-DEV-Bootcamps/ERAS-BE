using Eras.Api.Errors;

using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Eras.Api.Tests.Errors;

/// <summary>
/// Runs an exception through the API's global exception handler, the way the pipeline does, and gives back the
/// response it writes. For tests that call a controller action directly.
/// </summary>
internal static class ExceptionResponses
{
    public static async Task<HttpResponse> HandleAsync(Exception Exception)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddErasProblemDetails();
        ServiceProvider provider = services.BuildServiceProvider();

        var context = new DefaultHttpContext { RequestServices = provider };
        context.Response.Body = new MemoryStream();
        IExceptionHandler handler = provider.GetServices<IExceptionHandler>().Single();
        await handler.TryHandleAsync(context, Exception, CancellationToken.None);
        return context.Response;
    }
}
