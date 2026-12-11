using Eras.Api.Errors;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Eras.Api.Tests.Errors;

/// <summary>
/// For tests that call a controller action directly: gives the controller what <c>Problem(...)</c> needs, and reads
/// the Problem Details of an error result.
/// </summary>
internal static class ProblemResults
{
    private static readonly ProblemDetailsFactory Factory = BuildFactory();

    /// <summary>Gives the controller an HTTP context (unless it has one) and the API's Problem Details factory.</summary>
    public static T WithProblemDetails<T>(this T Controller) where T : ControllerBase
    {
        if (Controller.ControllerContext.HttpContext is null)
        {
            Controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        }

        Controller.ProblemDetailsFactory = Factory;
        return Controller;
    }

    /// <summary>Asserts that the result is Problem Details with the status (and detail, when given) and returns it.</summary>
    public static ProblemDetails AssertProblem(object? Result, int Status, string? Detail = null)
    {
        IActionResult? actionResult = Result switch
        {
            IConvertToActionResult convertible => convertible.Convert(),
            IActionResult action => action,
            _ => null,
        };
        var objectResult = Assert.IsAssignableFrom<ObjectResult>(actionResult);
        ProblemDetails problem = Assert.IsAssignableFrom<ProblemDetails>(objectResult.Value);
        Assert.Equal(Status, objectResult.StatusCode);
        Assert.Equal(Status, problem.Status);
        if (Detail is not null)
        {
            Assert.Equal(Detail, problem.Detail);
        }

        return problem;
    }

    private static ProblemDetailsFactory BuildFactory()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMvcCore();
        services.AddErasProblemDetails();
        return services.BuildServiceProvider().GetRequiredService<ProblemDetailsFactory>();
    }
}
