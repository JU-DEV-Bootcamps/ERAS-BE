using System.Net;
using System.Text.Json;

using Eras.Application.Features.FeatureFlags;
using Eras.Application.Features.Students.Queries.GetStudentDetails;
using Eras.Application.Models.Response.Common;
using Eras.Domain.Entities;
using Eras.Error.Bussiness;

using MediatR;

using Moq;

namespace Eras.Api.Tests.Errors;

/// <summary>
/// The error responses of the API, through the real pipeline: status, content type and the Problem Details members.
/// </summary>
public sealed class ProblemDetailsPipelineTests : IAsyncLifetime
{
    private const string GeneralMessage = "An internal error has occurred. Please contact your administrator.";

    private ErrorPipelineHost _host = null!;

    public async Task InitializeAsync() => _host = await ErrorPipelineHost.StartAsync();

    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    [Trait("Change", "722-return-errors-as-problem-details")]
    [Trait("AC", "722-return-errors-as-problem-details/AC-1")]
    public async Task CreateEvaluation_DuplicateName_Returns400ProblemDetailsAsync()
    {
        // GIVEN an officer and an existing evaluation named "Main"
        MediatorThrows(new ExistingEvaluationNameException("Main"));
        const string body = """{"name":"Main","startDate":"2026-01-01T00:00:00","endDate":"2026-02-01T00:00:00","configurationId":1}""";

        // WHEN they create another evaluation named "Main"
        HttpResponseMessage response = await SendAsync(HttpMethod.Post, "api/v1/evaluations/parent-1", body, ErrorPipelineHost.Officer);

        // THEN 400 Problem Details with the friendly message as detail and a traceId
        JsonElement problem = await AssertProblemDetailsAsync(response, HttpStatusCode.BadRequest);
        Assert.Equal("Evaluation with Name Main already exists", problem.GetProperty("detail").GetString());
    }

    [Fact]
    [Trait("Change", "722-return-errors-as-problem-details")]
    [Trait("AC", "722-return-errors-as-problem-details/AC-2")]
    public async Task GetStudent_UnknownId_Returns404ProblemDetailsAsync()
    {
        // GIVEN an administrator and no student with the id 999999
        _host.Mock<IMediator>()
            .Setup(Mediator => Mediator.Send(It.IsAny<GetStudentDetailsQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CreateCommandResponse<Student>(null, "Student not found", false));

        // WHEN they request the student 999999
        HttpResponseMessage response = await SendAsync(HttpMethod.Get, "api/v1/students/999999", null, ErrorPipelineHost.Administrator);

        // THEN 404 Problem Details that says the student was not found
        JsonElement problem = await AssertProblemDetailsAsync(response, HttpStatusCode.NotFound);
        Assert.Equal("Student not found", problem.GetProperty("detail").GetString());
    }

    [Fact]
    [Trait("Change", "722-return-errors-as-problem-details")]
    [Trait("AC", "722-return-errors-as-problem-details/AC-5")]
    public async Task CreateFeatureFlag_DuplicateName_Returns409ProblemDetailsAsync()
    {
        // GIVEN an administrator and an existing feature flag named "dark-mode"
        _host.Mock<IMediator>()
            .Setup(Mediator => Mediator.Send(It.IsAny<CreateFeatureFlagCommand>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Feature flag dark-mode already exists."));
        const string body = """{"name":"dark-mode","description":"Dark theme","isEnabled":false,"audit":{}}""";

        // WHEN they create another feature flag named "dark-mode"
        HttpResponseMessage response = await SendAsync(HttpMethod.Post, "api/v1/feature-flags", body, ErrorPipelineHost.Administrator);

        // THEN 409 Problem Details with the conflict message
        JsonElement problem = await AssertProblemDetailsAsync(response, HttpStatusCode.Conflict);
        Assert.Equal("Feature flag dark-mode already exists.", problem.GetProperty("detail").GetString());
    }

    [Fact]
    [Trait("Change", "722-return-errors-as-problem-details")]
    [Trait("AC", "722-return-errors-as-problem-details/AC-3")]
    public async Task ProtectedEndpoint_NoToken_Returns401ProblemDetailsAsync()
    {
        // GIVEN a request with no bearer token / WHEN it calls a protected endpoint
        HttpResponseMessage response = await SendAsync(HttpMethod.Get, "api/v1/students");

        // THEN 401 Problem Details with a title and a traceId
        await AssertProblemDetailsAsync(response, HttpStatusCode.Unauthorized);
    }

    [Fact]
    [Trait("Change", "722-return-errors-as-problem-details")]
    [Trait("AC", "722-return-errors-as-problem-details/AC-4")]
    public async Task GetAllAssessments_Professional_Returns403ProblemDetailsAsync()
    {
        // GIVEN a signed-in professional / WHEN they request the list of all assessments (administrators only)
        HttpResponseMessage response = await SendAsync(HttpMethod.Get, "api/v1/assessments", null, ErrorPipelineHost.Professional);

        // THEN 403 Problem Details with the permission message and a traceId
        JsonElement problem = await AssertProblemDetailsAsync(response, HttpStatusCode.Forbidden);
        Assert.Equal("You do not have permission to access this resource.", problem.GetProperty("detail").GetString());
    }

    [Fact]
    [Trait("Change", "722-return-errors-as-problem-details")]
    [Trait("AC", "722-return-errors-as-problem-details/AC-6")]
    public async Task CreateService_MissingName_Returns400WithErrorsPerFieldAsync()
    {
        // GIVEN an administrator / WHEN they create a service with the required name missing
        HttpResponseMessage response = await SendAsync(
            HttpMethod.Post, "api/v1/ju_services", """{"id":1,"name":""}""", ErrorPipelineHost.Administrator);

        // THEN 400 Problem Details whose errors name the field with its message
        JsonElement problem = await AssertProblemDetailsAsync(response, HttpStatusCode.BadRequest);
        JsonElement messages = problem.GetProperty("errors").GetProperty("Name");
        Assert.Contains(messages.EnumerateArray(), Message => Message.GetString() == "JUService name is required.");
    }

    [Fact]
    [Trait("Change", "722-return-errors-as-problem-details")]
    [Trait("AC", "722-return-errors-as-problem-details/AC-7")]
    public async Task UnexpectedException_Returns500GenericAndLogsSameTraceIdAsync()
    {
        // GIVEN an endpoint whose processing throws an unexpected exception
        const string internalText = "connection refused at db:5432";
        MediatorThrows(new InvalidOperationException(internalText));

        // WHEN a client calls it
        HttpResponseMessage response = await SendAsync(HttpMethod.Get, "api/v1/cohorts", null, ErrorPipelineHost.Administrator);

        // THEN 500 Problem Details with the generic detail and no internal details
        JsonElement problem = await AssertProblemDetailsAsync(response, HttpStatusCode.InternalServerError);
        Assert.Equal(GeneralMessage, problem.GetProperty("detail").GetString());
        string raw = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(internalText, raw);
        Assert.DoesNotContain("InvalidOperationException", raw);
        Assert.DoesNotContain(" at ", raw);

        // AND the log has the full exception with the same traceId
        string traceId = problem.GetProperty("traceId").GetString()!;
        Assert.Contains(_host.Logs.Entries, Entry =>
            Entry.Exception?.Message == internalText
            && Entry.Values.TryGetValue("TraceId", out object? logged)
            && Equals(logged, traceId));
    }

    [Fact]
    [Trait("Change", "722-return-errors-as-problem-details")]
    [Trait("AC", "722-return-errors-as-problem-details/AC-8")]
    public async Task DownloadManual_UnknownId_Returns404WithCodeAsync()
    {
        // GIVEN no manual declared with the identifier "missing-manual"
        MediatorThrows(UserManualsException.NotFound("missing-manual"));

        // WHEN a signed-in user downloads it
        HttpResponseMessage response = await SendAsync(
            HttpMethod.Get, "api/v1/manuals/missing-manual/download", null, ErrorPipelineHost.Professional);

        // THEN 404 Problem Details that keeps the error code
        JsonElement problem = await AssertProblemDetailsAsync(response, HttpStatusCode.NotFound);
        Assert.Equal("manuals_not_found", problem.GetProperty("code").GetString());
        Assert.Equal("This user manual does not exist.", problem.GetProperty("detail").GetString());
    }

    /// <summary>Any request sent through the mediator throws the given exception.</summary>
    private void MediatorThrows(Exception Exception) =>
        _host.Mock<IMediator>()
            .Setup(Mediator => Mediator.Send(It.IsAny<IRequest<It.IsAnyType>>(), It.IsAny<CancellationToken>()))
            .Throws(Exception);

    private Task<HttpResponseMessage> SendAsync(HttpMethod Method, string Url, string? Body = null, params string[] Roles) =>
        _host.Client.SendAsync(ErrorPipelineHost.Request(Method, Url, Body, Roles));

    /// <summary>Asserts the status, the Problem Details content type, a title and a traceId, and returns the body.</summary>
    internal static async Task<JsonElement> AssertProblemDetailsAsync(HttpResponseMessage Response, HttpStatusCode Status)
    {
        Assert.Equal(Status, Response.StatusCode);
        Assert.Equal("application/problem+json", Response.Content.Headers.ContentType?.MediaType);

        using JsonDocument document = JsonDocument.Parse(await Response.Content.ReadAsStringAsync());
        JsonElement problem = document.RootElement.Clone();
        Assert.Equal((int)Status, problem.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(problem.GetProperty("title").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(problem.GetProperty("traceId").GetString()));
        return problem;
    }
}
