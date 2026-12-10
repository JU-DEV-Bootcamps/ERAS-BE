using System.Text.Json;

using Eras.Error.Bussiness;
using Eras.Error.Critical;

using Microsoft.AspNetCore.Http;

namespace Eras.Api.Tests.Errors;

/// <summary>How the global exception handler answers each family of exceptions (ADR-0018).</summary>
public class ErasExceptionHandlerTests
{
    private const string GeneralMessage = "An internal error has occurred. Please contact your administrator.";

    [Fact]
    public async Task BusinessException_UsesItsStatusAndFriendlyMessageAsync()
    {
        JsonElement problem = await ProblemOfAsync(new BussinessException("Name already used", 409), 409);

        Assert.Equal("Name already used", problem.GetProperty("detail").GetString());
        Assert.False(problem.TryGetProperty("code", out _));
    }

    [Fact]
    public async Task NotFoundException_Returns404WithItsMessageAsync()
    {
        JsonElement problem = await ProblemOfAsync(new NotFoundException("Student not found"), 404);

        Assert.Equal("Student not found", problem.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task ErrorCodeException_AddsTheCodeAsync()
    {
        JsonElement problem = await ProblemOfAsync(UserManualsException.ManifestMissing("manifest.json", "/manuals"), 500);

        Assert.Equal("manuals_manifest_missing", problem.GetProperty("code").GetString());
        Assert.Equal("The list of user manuals is not available.", problem.GetProperty("detail").GetString());
        Assert.DoesNotContain("/manuals", problem.GetRawText());
    }

    [Fact]
    public async Task CriticalErasException_KeepsItsGenericMessageAsync()
    {
        JsonElement problem = await ProblemOfAsync(new CriticalException(new InvalidOperationException("db down")), 500);

        Assert.Equal(GeneralMessage, problem.GetProperty("detail").GetString());
        Assert.DoesNotContain("db down", problem.GetRawText());
    }

    [Theory]
    [InlineData(typeof(KeyNotFoundException), 404)]
    [InlineData(typeof(UnauthorizedAccessException), 401)]
    [InlineData(typeof(ArgumentException), 400)]
    [InlineData(typeof(ArgumentNullException), 400)]
    public async Task FrameworkException_KeepsItsUsualStatusWithoutExceptionTextAsync(Type ExceptionType, int Status)
    {
        var exception = (Exception)Activator.CreateInstance(ExceptionType, "secret internal text")!;

        JsonElement problem = await ProblemOfAsync(exception, Status);

        Assert.False(problem.TryGetProperty("detail", out _));
        Assert.DoesNotContain("secret internal text", problem.GetRawText());
    }

    [Fact]
    public async Task AnyOtherException_Returns500GenericWithoutInternalsAsync()
    {
        JsonElement problem = await ProblemOfAsync(new InvalidOperationException("select * from users"), 500);

        Assert.Equal("An unexpected error occurred", problem.GetProperty("title").GetString());
        Assert.Equal(GeneralMessage, problem.GetProperty("detail").GetString());
        string raw = problem.GetRawText();
        Assert.DoesNotContain("select * from users", raw);
        Assert.DoesNotContain("InvalidOperationException", raw);
    }

    private static async Task<JsonElement> ProblemOfAsync(Exception Exception, int Status)
    {
        HttpResponse response = await ExceptionResponses.HandleAsync(Exception);

        Assert.Equal(Status, response.StatusCode);
        Assert.Equal("application/problem+json", response.ContentType);
        response.Body.Seek(0, SeekOrigin.Begin);
        using JsonDocument document = await JsonDocument.ParseAsync(response.Body);
        JsonElement problem = document.RootElement.Clone();
        Assert.Equal(Status, problem.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(problem.GetProperty("title").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(problem.GetProperty("traceId").GetString()));
        return problem;
    }
}
