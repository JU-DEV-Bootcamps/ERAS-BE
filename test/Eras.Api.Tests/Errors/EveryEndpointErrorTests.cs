using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;

using Eras.Application.Contracts.Infrastructure;
using Eras.Application.Contracts.Services;
using Eras.Application.DTOs;
using Eras.Application.Models.Response;
using Eras.Application.Services;
using Eras.Error.Bussiness;
using Eras.Infrastructure.External.KeycloakClient;

using MediatR;

using Moq;

namespace Eras.Api.Tests.Errors;

/// <summary>
/// Every error path of every endpoint, through the real pipeline (design.md, "Endpoint inventory"). Each endpoint has
/// one row where its dependency throws an unexpected exception (every double is strict, so an unset call throws), and
/// every error the endpoint builds itself has its own row. The two Cosmic Latte errors left to ERAS#715 have no row.
/// </summary>
public sealed class EveryEndpointErrorTests : IAsyncLifetime
{
    private const string GeneralMessage = "An internal error has occurred. Please contact your administrator.";
    private const string Admin = ErrorPipelineHost.Administrator;
    private const string Professional = ErrorPipelineHost.Professional;
    private const string PollUuid = "3f2504e0-4f89-11d3-9a0c-0305e82c3301";
    private const string Files = "<files>";
    private const string NoFiles = "<no files>";

    private static readonly string LongName = new('a', 101);
    private static readonly string MaxName = new('a', 100);

    private ErrorPipelineHost _host = null!;

    public async Task InitializeAsync() => _host = await ErrorPipelineHost.StartAsync();

    public async Task DisposeAsync() => await _host.DisposeAsync();

    /// <summary>The rows, by name: the endpoint number of the inventory, then the path.</summary>
    private static readonly Dictionary<string, ErrorCase> Cases = BuildCases();

    public static IEnumerable<object[]> CaseNames => Cases.Keys.Select(Name => new object[] { Name });

    [Theory]
    [MemberData(nameof(CaseNames))]
    [Trait("Change", "722-return-errors-as-problem-details")]
    [Trait("AC", "722-return-errors-as-problem-details/AC-12")]
    public async Task ErrorPath_ReturnsProblemDetailsAsync(string CaseName)
    {
        ErrorCase errorCase = Cases[CaseName];

        // GIVEN the state that produces this error path
        errorCase.Arrange?.Invoke(_host);

        // WHEN the error is produced
        var request = ErrorPipelineHost.Request(errorCase.Method, errorCase.Url, null, errorCase.Role);
        request.Content = Content(errorCase.Body);
        HttpResponseMessage response = await _host.Client.SendAsync(request);

        // THEN Problem Details with the status of the error, a title and a traceId
        JsonElement problem = await ProblemDetailsPipelineTests.AssertProblemDetailsAsync(response, (HttpStatusCode)errorCase.Status);
        if (errorCase.Detail is not null)
        {
            Assert.Equal(errorCase.Detail, problem.GetProperty("detail").GetString());
        }

        // AND a 500 carries no exception text, and it came from a dependency of the endpoint
        if (errorCase.Status == 500)
        {
            Assert.True(_host.DependencyCalls > 0, "The request did not reach a dependency of the endpoint.");
            Assert.Equal(GeneralMessage, problem.GetProperty("detail").GetString());
            string raw = problem.GetRawText();
            Assert.DoesNotContain("Mock", raw);
            Assert.DoesNotContain("Strict", raw);
            Assert.DoesNotContain("Exception", raw);
        }
    }

    [Fact]
    public void Rows_CoverEveryEndpointOnceForAnUnexpectedException()
    {
        int endpoints = typeof(OpenApiGeneration).Assembly.GetTypes()
            .Where(Type => typeof(Microsoft.AspNetCore.Mvc.ControllerBase).IsAssignableFrom(Type))
            .SelectMany(Type => Type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
            .Count(Method => Method.GetCustomAttributes<Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute>().Any());

        Assert.Equal(111, endpoints);
        Assert.Equal(endpoints, Cases.Keys.Count(Name => Name.EndsWith(" unexpected", StringComparison.Ordinal)));
    }

    private static HttpContent? Content(string? Body)
    {
        if (Body is null)
        {
            return null;
        }

        if (Body is Files or NoFiles)
        {
            var form = new MultipartFormDataContent { { new StringContent("x"), "note" } };
            if (Body == Files)
            {
                form.Add(new ByteArrayContent([1, 2, 3]), "files", "a.pdf");
            }

            return form;
        }

        return new StringContent(Body, System.Text.Encoding.UTF8, "application/json");
    }

    // ---------- arrangements ----------

    /// <summary>Every mediator request answers with the value the factory builds for its response type.</summary>
    private static Action<ErrorPipelineHost> MediatorAnswers(Func<Type, object?> Value) => Host =>
        Host.Mock<IMediator>()
            .Setup(Mediator => Mediator.Send(It.IsAny<IRequest<It.IsAnyType>>(), It.IsAny<CancellationToken>()))
            .Returns(new InvocationFunc(Invocation =>
            {
                Type response = Invocation.Method.ReturnType.GetGenericArguments()[0];
                MethodInfo fromResult = typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(response);
                return fromResult.Invoke(null, [Value(response)])!;
            }));

    /// <summary>Every mediator request, with or without a response, throws the exception.</summary>
    private static Action<ErrorPipelineHost> MediatorThrows(Exception Exception) => Host =>
    {
        Host.Mock<IMediator>()
            .Setup(Mediator => Mediator.Send(It.IsAny<IRequest<It.IsAnyType>>(), It.IsAny<CancellationToken>()))
            .Throws(Exception);
        Host.Mock<IMediator>()
            .Setup(Mediator => Mediator.Send(It.IsAny<AnyRequest>(), It.IsAny<CancellationToken>()))
            .Throws(Exception);
    };

    /// <summary>A failed envelope (BaseResponse and its subclasses) with the given message and no body.</summary>
    private static Action<ErrorPipelineHost> MediatorFails(string Message) => MediatorAnswers(Type =>
    {
        var response = (BaseResponse)RuntimeHelpers.GetUninitializedObject(Type);
        response.Success = false;
        response.Message = Message;
        response.ValidationErrors = [];
        return response;
    });

    private static Action<ErrorPipelineHost> MediatorAnswersNull() => MediatorAnswers(_ => null);

    /// <summary>An empty collection of the response type.</summary>
    private static Action<ErrorPipelineHost> MediatorAnswersEmpty() => MediatorAnswers(Type =>
    {
        Type element = Type.IsArray ? Type.GetElementType()! : Type.GetGenericArguments()[0];
        return Type.IsInterface || Type.IsArray
            ? Array.CreateInstance(element, 0)
            : Activator.CreateInstance(Type);
    });

    /// <summary>The mediator answers an empty configuration, so the Cosmic Latte service is reached.</summary>
    private static Action<ErrorPipelineHost> CosmicLatteFails(Exception Exception) => Host =>
    {
        MediatorAnswers(Type => RuntimeHelpers.GetUninitializedObject(Type))(Host);
        Host.Mock<ICosmicLatteAPIService>()
            .Setup(Service => Service.GetAllPollsPreview(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .ThrowsAsync(Exception);
    };

    private static Action<ErrorPipelineHost> NoEmail() => Host =>
        Host.Mock<ICurrentUserService>().Setup(User => User.Email).Returns((string?)null);

    private static Action<ErrorPipelineHost> SignedIn(Action<ErrorPipelineHost> Then) => Host =>
    {
        Host.Mock<ICurrentUserService>().Setup(User => User.Email).Returns("test@eras.local");
        Host.Mock<ICurrentUserService>().Setup(User => User.Sub).Returns("test-sub");
        Then(Host);
    };

    // ---------- rows ----------

    private static Dictionary<string, ErrorCase> BuildCases()
    {
        var get = HttpMethod.Get;
        var post = HttpMethod.Post;
        var put = HttpMethod.Put;
        var delete = HttpMethod.Delete;
        const string assessment = """{"id":5,"studentIds":[1],"service":"Any","status":"Remitted","createdBy":"auto","interventions":[]}""";
        const string evaluation = """{"id":5,"name":"Main","startDate":"2026-01-01T00:00:00","endDate":"2026-02-01T00:00:00","configurationId":1}""";
        const string featureFlag = """{"name":"dark-mode","description":"Dark theme","isEnabled":false,"audit":{}}""";
        const string service = """{"id":1,"name":"Tutoring"}""";
        const string intervention = """{"updateInterventionDto":{"dateUtc":"2026-01-01T00:00:00Z","activity":"Tutoring","area":"Math","numberOfParticipants":1,"studentIds":[1],"attendance":{},"mode":"InPlace","kind":"Individual","status":"InProgress","riskLevelName":"Low"},"attachmentIdsToRemove":[]}""";

        var rows = new Dictionary<string, ErrorCase>();
        void Unexpected(string Endpoint, HttpMethod Method, string Url, string Role = Admin, string? Body = null) =>
            rows[$"{Endpoint} unexpected"] = new ErrorCase(Method, Url, Role, 500, Body: Body);
        void Path(string Name, HttpMethod Method, string Url, int Status, string? Detail = null, string Role = Admin,
            string? Body = null, Action<ErrorPipelineHost>? Arrange = null) =>
            rows[Name] = new ErrorCase(Method, Url, Role, Status, Detail, Body, Arrange);

        // AssessmentsController
        Unexpected("E1", get, "api/v1/assessments/1");
        Path("E1 L44 not found", get, "api/v1/assessments/1", 404, Arrange: MediatorAnswersNull());
        Unexpected("E2", get, "api/v1/assessments");
        Unexpected("E3", get, "api/v1/assessments/by-student/1");
        Path("E3 L69 not found", get, "api/v1/assessments/by-student/1", 404, Arrange: MediatorAnswersEmpty());
        Unexpected("E4", get, "api/v1/assessments/by-status/Remitted");
        Path("E4 L81 invalid status", get, "api/v1/assessments/by-status/nope", 400, "Invalid remission status 'nope'.");
        Unexpected("E5", post, "api/v1/assessments", Body: assessment);
        Unexpected("E6", put, "api/v1/assessments/5", Body: assessment);
        Path("E6 L110 id missing", put, "api/v1/assessments/5", 400, "Route id must match payload id.",
            Body: assessment.Replace("\"id\":5,", string.Empty));
        Path("E6 L119 conflict", put, "api/v1/assessments/5", 409, "The assessment changed.", Body: assessment,
            Arrange: MediatorThrows(new OperationCanceledException("The assessment changed.")));
        Unexpected("E7", delete, "api/v1/assessments/5");
        Path("E7 L141 not found", delete, "api/v1/assessments/5", 404, Arrange: MediatorThrows(new KeyNotFoundException()));
        Unexpected("E8", get, "api/v1/assessments/5/interventions");
        Unexpected("E9", get, "api/v1/assessments/5/history");
        Unexpected("E10", get, "api/v1/assessments/5/interventions/6/history");
        Unexpected("E11", get, "api/v1/assessments/5/interventions/by-creator/sub-1");
        Unexpected("E12", get, "api/v1/assessments/5/interventions/by-professional/sub-1", Professional);
        Path("E12 L220 forbid", get, "api/v1/assessments/5/interventions/by-professional/sub-1", 403, Role: Professional,
            Arrange: Host => Host.Mock<ICurrentUserService>().Setup(User => User.Sub).Returns("other-sub"));
        Unexpected("E13", post, "api/v1/assessments/interventions", Body: """{"assessmentId":5,"intervention":{"kind":"Individual","dateUtc":"2026-01-01T00:00:00Z","studentIds":[1]}}""");
        Unexpected("E14", put, "api/v1/assessments/5/interventions", Body: "[]");
        Path("E14 L259 conflict", put, "api/v1/assessments/5/interventions", 409, "The assessment changed.", Body: "[]",
            Arrange: MediatorThrows(new OperationCanceledException("The assessment changed.")));
        Unexpected("E15", delete, "api/v1/assessments/5/interventions/6");
        Path("E15 L282 not found", delete, "api/v1/assessments/5/interventions/6", 404, Arrange: MediatorThrows(new KeyNotFoundException()));
        Unexpected("E16", post, "api/v1/assessments/interventions/6/attachments", Body: Files);
        Path("E16 L299 no files", post, "api/v1/assessments/interventions/6/attachments", 400, "No files provided.", Body: NoFiles);
        Path("E16 L315 conflict", post, "api/v1/assessments/interventions/6/attachments", 409, "Too many files.", Body: Files,
            Arrange: MediatorThrows(new InvalidOperationException("Too many files.")));
        Unexpected("E17", get, "api/v1/assessments/interventions/6/attachments/a.pdf");
        Path("E17 L340 not found", get, "api/v1/assessments/interventions/6/attachments/a.pdf", 404,
            Arrange: Host => Host.Mock<IFileStorageService>().Setup(Storage => Storage.ReadAsync(It.IsAny<string>()))
                .ThrowsAsync(new FileNotFoundException()));
        Unexpected("E18", delete, "api/v1/assessments/interventions/6/attachments/a.pdf");
        Path("E18 L373 not found", delete, "api/v1/assessments/interventions/6/attachments/a.pdf", 404,
            Arrange: MediatorThrows(new KeyNotFoundException()));
        Unexpected("E19", put, "api/v1/assessments/5/interventions/6", Body: intervention);
        Path("E19 L395 not found", put, "api/v1/assessments/5/interventions/6", 404, Body: intervention,
            Arrange: MediatorThrows(new KeyNotFoundException()));
        Path("E19 L399 conflict", put, "api/v1/assessments/5/interventions/6", 409, "The intervention changed.", Body: intervention,
            Arrange: MediatorThrows(new OperationCanceledException("The intervention changed.")));
        Unexpected("E20", put, "api/v1/assessments/5/interventions/6/replace-type", Body: intervention);
        Path("E20 L430 not found", put, "api/v1/assessments/5/interventions/6/replace-type", 404, Body: intervention,
            Arrange: MediatorThrows(new KeyNotFoundException()));
        Unexpected("E21", get, "api/v1/assessments/by-creator/sub-1");
        Unexpected("E22", get, "api/v1/assessments/by-professional/sub-1");

        // AttachmentsController
        Unexpected("E23", post, "api/v1/attachments/drafts");
        Unexpected("E24", post, "api/v1/attachments?EntityType=Intervention&EntityId=6", Body: Files);
        Path("E24 L53 no files", post, "api/v1/attachments?EntityType=Intervention&EntityId=6", 400, "No files provided.", Body: NoFiles);
        Unexpected("E25", get, "api/v1/attachments?EntityType=Intervention&EntityId=6");
        Unexpected("E26", get, "api/v1/attachments/6/download");
        Unexpected("E27", delete, "api/v1/attachments/6");

        // AuthController
        Unexpected("E28", post, "api/v1/auth/login", Body: """{"username":"ana","password":"secret"}""");
        Path("E28 L33 login failed", post, "api/v1/auth/login", 401, "Authentication failed.",
            Body: """{"username":"ana","password":"wrong"}""",
            Arrange: Host => Host.Mock<Application.Contracts.Infrastructure.IKeycloakAuthService<TokenResponse>>()
                .Setup(Auth => Auth.LoginAsync(It.IsAny<string>(), It.IsAny<string>()))
                .ThrowsAsync(new BussinessException("Authentication failed.", 401)));

        // CohortsController
        Unexpected("E29", get, "api/v1/cohorts");
        Unexpected("E30", get, "api/v1/cohorts/summary");
        Unexpected("E31", get, "api/v1/cohorts/details");

        // ConfigurationsController
        const string configuration = """{"id":1,"userId":"user-1","configurationName":"Main","baseURL":"https://example.org","encryptedKey":"0123456789abc","serviceProviderId":1,"audit":{}}""";
        const string professional = """{"id":1,"name":"Ana Perez","uuid":"3f2504e0-4f89-11d3-9a0c-0305e82c3301"}""";
        const string provider = """{"serviceProviderName":"Cosmic","serviceProviderLogo":"https://example.org/logo.png","audit":{}}""";
        Unexpected("E32", get, "api/v1/configurations");
        Unexpected("E33", get, "api/v1/configurations/u-1");
        Unexpected("E34", post, "api/v1/configurations", Body: configuration);
        Path("E34 L46 no body", post, "api/v1/configurations", 400, Body: "null");
        Path("E34 L59 failed", post, "api/v1/configurations", 400, "Name already used.", Body: configuration,
            Arrange: MediatorFails("Name already used."));
        Unexpected("E35", put, "api/v1/configurations", Body: configuration);
        Path("E35 L68 no body", put, "api/v1/configurations", 400, Body: "null");
        Path("E35 L79 failed", put, "api/v1/configurations", 400, "Name already used.", Body: configuration,
            Arrange: MediatorFails("Name already used."));
        Unexpected("E36", delete, "api/v1/configurations/1");
        Path("E36 L88 invalid id", delete, "api/v1/configurations/0", 400, "ConfigurationId must be greater than 0");
        Path("E36 L99 failed", delete, "api/v1/configurations/1", 400, "Configuration in use.", Arrange: MediatorFails("Configuration in use."));

        // CosmicLatteController (lines 58 and 192 are ERAS#715)
        const string tooLong = "There was an error during the import: Poll Name exceeds the maximum length of 100 characters.";
        Unexpected("E37", get, "api/v1/cosmic-latte/polls?EvaluationSetName=Main");
        Path("E37 L40 name too long", get, $"api/v1/cosmic-latte/polls?EvaluationSetName={LongName}", 400, tooLong);
        Path("E37 L52 name at the limit", get, $"api/v1/cosmic-latte/polls?EvaluationSetName={MaxName}", 400, tooLong,
            Arrange: CosmicLatteFails(new ArgumentException("Evaluation not found")));
        Path("E37 L54 invalid argument", get, "api/v1/cosmic-latte/polls?EvaluationSetName=Main", 400, "Invalid dates.",
            Arrange: CosmicLatteFails(new ArgumentException("Invalid dates.")));
        Unexpected("E38", get, "api/v1/cosmic-latte/health?ConfigurationId=1");
        Unexpected("E39", post, "api/v1/cosmic-latte/polls/3", Body: "[]");
        Path("E39 L100 invalid argument", post, "api/v1/cosmic-latte/polls/3", 400, "Invalid polls.", Body: "[]",
            Arrange: Host => Host.Mock<IFeatureFlagService>().Setup(Flags => Flags.UseEnhancedEvaluationImport())
                .ThrowsAsync(new ArgumentException("Invalid polls.")));
        Unexpected("E40", post, "api/v1/cosmic-latte/imports/extract", Body: """{"evaluationSetName":"Main","configurationId":1,"evaluationId":3}""");
        Path("E40 L121 invalid argument", post, "api/v1/cosmic-latte/imports/extract", 400, "Invalid dates.",
            Body: """{"evaluationSetName":"Main","configurationId":1,"evaluationId":3}""",
            Arrange: Host => Host.Mock<IImportJobService>().Setup(Jobs => Jobs.StartExtractionAsync(
                    It.IsAny<string>(), It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<int>(), It.IsAny<string?>()))
                .ThrowsAsync(new ArgumentException("Invalid dates.")));
        Unexpected("E41", post, "api/v1/cosmic-latte/imports/7/confirm", Body: """{"itemIds":[1]}""");
        Path("E41 L134 no items", post, "api/v1/cosmic-latte/imports/7/confirm", 400, "No items selected to import.", Body: """{"itemIds":[]}""");
        Path("E41 L139 job not found", post, "api/v1/cosmic-latte/imports/7/confirm", 404, "Import job 7 not found", Body: """{"itemIds":[1]}""",
            Arrange: Host => Host.Mock<IImportJobService>().Setup(Jobs => Jobs.ConfirmImportAsync(7, It.IsAny<List<int>>())).ReturnsAsync(false));
        Unexpected("E42", get, "api/v1/cosmic-latte/imports/7");
        Path("E42 L150 job not found", get, "api/v1/cosmic-latte/imports/7", 404, "Import job 7 not found",
            Arrange: Host => Host.Mock<IImportJobService>().Setup(Jobs => Jobs.GetStatusAsync(7)).ReturnsAsync((ImportJobStatusDTO?)null));
        Unexpected("E43", get, "api/v1/cosmic-latte/imports/7/items");
        Path("E43 L161 job not found", get, "api/v1/cosmic-latte/imports/7/items", 404, "Import job 7 not found",
            Arrange: Host => Host.Mock<IImportJobService>().Setup(Jobs => Jobs.GetStatusAsync(7)).ReturnsAsync((ImportJobStatusDTO?)null));
        Unexpected("E44", post, "api/v1/cosmic-latte/imports/7/retry", Body: """{"itemIds":[1]}""");
        Path("E44 L171 no items", post, "api/v1/cosmic-latte/imports/7/retry", 400, "No items provided to retry.", Body: """{"itemIds":[]}""");
        Path("E44 L176 job not found", post, "api/v1/cosmic-latte/imports/7/retry", 404, "Import job 7 not found", Body: """{"itemIds":[1]}""",
            Arrange: Host => Host.Mock<IImportJobService>().Setup(Jobs => Jobs.RetryItemsAsync(7, It.IsAny<List<int>>())).ReturnsAsync(false));
        Unexpected("E45", get, "api/v1/cosmic-latte/polls/names?ConfigurationId=1");

        // DashboardController
        Unexpected("E46", get, "api/v1/dashboard/kpis");
        Path("E46 L27 failed", get, "api/v1/dashboard/kpis", 400, "Could not compute the KPIs.", Arrange: MediatorFails("Could not compute the KPIs."));

        // EvaluationDetailsController
        const string filters = "evaluationId=3&ComponentNames=a&CohortIds=1&VariableIds=1&RiskLevels=1";
        Unexpected("E47", get, $"api/v1/evaluations/StudentsByFilters?{filters}");
        Path("E47 L42 not found", get, $"api/v1/evaluations/StudentsByFilters?{filters}", 404, Arrange: MediatorAnswersNull());
        Unexpected("E48", get, $"api/v1/evaluations/StudentsByEvaluationId?{filters}");
        Path("E48 L61 not found", get, $"api/v1/evaluations/StudentsByEvaluationId?{filters}", 404, Arrange: MediatorAnswersNull());
        Unexpected("E49", get, "api/v1/evaluations/alerts");

        // EvaluationsController
        Unexpected("E50", delete, "api/v1/evaluations/5");
        Unexpected("E51", put, "api/v1/evaluations/5", Body: evaluation);
        Path("E51 L46 id mismatch", put, "api/v1/evaluations/6", 400, "ID mismatch between URL and body", Body: evaluation);
        Unexpected("E52", post, "api/v1/evaluations/parent-1", Body: evaluation);
        Unexpected("E53", get, "api/v1/evaluations/5");
        Path("E53 L78 not found", get, "api/v1/evaluations/5", 404, "Evaluation not found.", Arrange: MediatorFails("Evaluation not found."));
        Unexpected("E54", get, "api/v1/evaluations");
        Unexpected("E55", get, "api/v1/evaluations/ByDateRange?StartDate=2026-01-01&EndDate=2026-02-01");

        // FeatureFlagController
        Unexpected("E56", get, "api/v1/feature-flags/dark-mode");
        Path("E56 L41 not found", get, "api/v1/feature-flags/dark-mode", 404, Arrange: MediatorThrows(new NotFoundException("Feature flag not found.")));
        Unexpected("E57", get, "api/v1/feature-flags");
        Unexpected("E58", post, "api/v1/feature-flags", Body: featureFlag);
        Path("E58 L68 conflict", post, "api/v1/feature-flags", 409, "Feature flag dark-mode already exists.", Body: featureFlag,
            Arrange: MediatorThrows(new InvalidOperationException("Feature flag dark-mode already exists.")));
        Unexpected("E59", put, "api/v1/feature-flags/4", Body: featureFlag);
        Unexpected("E60", delete, "api/v1/feature-flags/4");
        Path("E60 L98 not found", delete, "api/v1/feature-flags/4", 404, Arrange: MediatorThrows(new KeyNotFoundException()));

        // HeatMapController
        Unexpected("E61", get, $"api/v1/heat-map/polls/{PollUuid}");
        Path("E61 L36 failed", get, $"api/v1/heat-map/polls/{PollUuid}", 400, "No heat map.", Arrange: MediatorFails("No heat map."));
        Unexpected("E62", get, $"api/v1/heat-map/polls/{PollUuid}/summary");
        Path("E62 L45 failed", get, $"api/v1/heat-map/polls/{PollUuid}/summary", 400, "No heat map.", Arrange: MediatorFails("No heat map."));
        Unexpected("E63", get, "api/v1/heat-map/cohorts/1/summary?Days=7");
        Path("E63 L74 failed", get, "api/v1/heat-map/cohorts/1/summary?Days=7", 400, "No heat map.", Arrange: MediatorFails("No heat map."));
        Unexpected("E64", get, "api/v1/heat-map/details?Component=a&Limit=5");
        Unexpected("E65", get, "api/v1/heat-map/cohorts/1/top");
        Unexpected("E66", post, "api/v1/heat-map", Body: $$"""{"pollInstanceUuid":"{{PollUuid}}","variablesIds":[1]}""");

        // ProfessionalsController, JUServiceController, ServiceProvidersController
        Unexpected("E67", get, "api/v1/professionals");
        Unexpected("E68", post, "api/v1/professionals", Body: professional);
        Path("E68 L39 no body", post, "api/v1/professionals", 400, Body: "null");
        Path("E68 L52 failed", post, "api/v1/professionals", 400, "Name already used.", Body: professional, Arrange: MediatorFails("Name already used."));
        Unexpected("E69", get, "api/v1/ju_services");
        Unexpected("E70", post, "api/v1/ju_services", Body: service);
        Path("E70 L39 no body", post, "api/v1/ju_services", 400, Body: "null");
        Path("E70 L52 failed", post, "api/v1/ju_services", 400, "Name already used.", Body: service, Arrange: MediatorFails("Name already used."));
        Unexpected("E83", get, "api/v1/service-providers");
        Unexpected("E84", post, "api/v1/service-providers", Body: provider);
        Path("E84 L39 no body", post, "api/v1/service-providers", 400, Body: "null");
        Path("E84 L52 failed", post, "api/v1/service-providers", 400, "Name already used.", Body: provider, Arrange: MediatorFails("Name already used."));

        // PollInstancesController, PollsController
        Unexpected("E71", get, $"api/v1/poll-instances/{PollUuid}?CohortId=1&Days=7");
        Unexpected("E72", get, $"api/v1/poll-instances/{PollUuid}/cohorts/avg");
        Unexpected("E73", get, "api/v1/poll-instances/3/avg?StudentId=1");
        Path("E73 L68 not found", get, "api/v1/poll-instances/3/avg?StudentId=1", 404, "Student not found", Arrange: MediatorAnswersEmpty());
        Unexpected("E74", get, "api/v1/polls?CohortId=1");
        Path("E74 L31 two filters", get, "api/v1/polls?CohortId=1&StudentId=2", 400, "Only filter by StudentId or CohortId");
        Unexpected("E75", get, "api/v1/polls/3?CohortId=1");
        Unexpected("E76", get, $"api/v1/polls/{PollUuid}/variables?Component=a");

        // ReportsController (catch-alls removed: an unexpected exception is a generic 500)
        Unexpected("E77", get, "api/v1/reports/students/top?CohortName=c&PollName=p&Take=5");
        Path("E77 L61 failed", get, "api/v1/reports/students/top?CohortName=c&PollName=p&Take=5", 400, "No students.",
            Arrange: MediatorFails("No students."));
        Unexpected("E78", get, $"api/v1/reports/polls/{PollUuid}/top?VariableIds=1");
        Path("E78 invalid poll id", get, "api/v1/reports/polls/not-a-guid/top?VariableIds=1", 400, "The poll id is not a valid UUID.");
        Path("E78 invalid variable ids", get, $"api/v1/reports/polls/{PollUuid}/top?VariableIds=a", 400,
            "VariableIds must be a comma-separated list of numbers.");
        Unexpected("E79", get, $"api/v1/reports/polls/{PollUuid}/avg?CohortIds=1&evaluationId=3");
        Path("E79 invalid poll id", get, "api/v1/reports/polls/not-a-guid/avg?CohortIds=1&evaluationId=3", 400, "The poll id is not a valid UUID.");
        Path("E79 L113 wrong cohort ids", get, $"api/v1/reports/polls/{PollUuid}/avg?CohortIds=x&evaluationId=3", 400, "Wrong format for cohortIds");
        Path("E79 L123 failed", get, $"api/v1/reports/polls/{PollUuid}/avg?CohortIds=1&evaluationId=3", 400, "No averages.",
            Arrange: MediatorFails("No averages."));
        Unexpected("E80", get, $"api/v1/reports/polls/{PollUuid}/count?evaluationId=3&CohortIds=1&VariableIds=1");
        Path("E80 invalid variable ids", get, $"api/v1/reports/polls/{PollUuid}/count?evaluationId=3&CohortIds=1&VariableIds=a", 400,
            "VariableIds must be a comma-separated list of numbers.");
        Path("E80 L150 failed", get, $"api/v1/reports/polls/{PollUuid}/count?evaluationId=3&CohortIds=1&VariableIds=1", 400, "No counts.",
            Arrange: MediatorFails("No counts."));
        Unexpected("E81", get, $"api/v1/reports/polls/{PollUuid}/risk-count");
        Path("E81 L170 not found", get, $"api/v1/reports/polls/{PollUuid}/risk-count", 404, "No risk counts.",
            Arrange: MediatorFails("No risk counts."));
        Path("E81 invalid poll id", get, "api/v1/reports/polls/not-a-guid/risk-count", 400, "The poll id is not a valid UUID.");
        Unexpected("E82", get, "api/v1/reports/count");

        // StudentInterventionsController
        const string entry = """{"kind":"RiskIdentified","type":"Academic","description":"x","entryDate":"2026-01-01"}""";
        Unexpected("E85", get, "api/v1/students/1/interventions");
        Unexpected("E86", post, "api/v1/students/1/interventions", Body: entry);
        Unexpected("E87", put, "api/v1/students/1/interventions/2", Body: entry);
        Unexpected("E88", delete, "api/v1/students/1/interventions/2");

        // StudentsController
        Unexpected("E89", post, "api/v1/students", Body: "[]");
        Path("E89 L51 no body", post, "api/v1/students", 400, Body: "null");
        Path("E89 L70 failed", post, "api/v1/students", 400, "An error occurred during the import process", Body: "[]",
            Arrange: MediatorFails("Duplicated student."));
        Unexpected("E90", get, "api/v1/students");
        Unexpected("E91", get, "api/v1/students/999999");
        Path("E91 L99 not found", get, "api/v1/students/999999", 404, "Student not found", Arrange: MediatorFails("Student not found"));
        Unexpected("E92", get, $"api/v1/students/poll/{PollUuid}?Days=7");
        Unexpected("E93", get, $"api/v1/students/average?CohortIds=1&PollUuid={PollUuid}");
        Unexpected("E94", get, $"api/v1/students/polls/{PollUuid}/sum?CohortId=1");
        Unexpected("E95", get, $"api/v1/students/polls/{PollUuid}/top?CohortId=1");
        Unexpected("E96", get, $"api/v1/students/polls/{PollUuid}/components/top?ComponentName=a&CohortId=1");
        Unexpected("E97", get, "api/v1/students/1/polls/2/answers");
        Path("E97 non-positive id", get, "api/v1/students/0/polls/2/answers", 400, "The student id and the poll id must be positive numbers.");
        Path("E97 not found", get, "api/v1/students/1/polls/2/answers", 404, "Student not found",
            Arrange: MediatorThrows(new NotFoundException("Student not found")));
        Unexpected("E98", get, "api/v1/students/light");
        Unexpected("E99", post, "api/v1/students/manual", Body: """{"name":"Ana","email":"ana@eras.local"}""");
        Unexpected("E100", get, "api/v1/students/1/profile");
        Unexpected("E101", put, "api/v1/students/1/profile", Body: """{"name":"Ana","email":"ana@eras.local"}""");
        Unexpected("E102", delete, "api/v1/students/1");

        // UserManualsController
        Unexpected("E103", get, "api/v1/manuals");
        Unexpected("E104", get, "api/v1/manuals/guide/download");

        // UsersController
        Unexpected("E105", post, "api/v1/users/sync");
        Path("E105 L39 no email", post, "api/v1/users/sync", 401, Arrange: NoEmail());
        Unexpected("E106", get, "api/v1/users/me/role");
        Unexpected("E107", get, "api/v1/users");
        Unexpected("E108", get, "api/v1/users/me/profile");
        Path("E108 L87 no email", get, "api/v1/users/me/profile", 401, Arrange: NoEmail());
        Path("E108 L96 not found", get, "api/v1/users/me/profile", 404,
            Arrange: SignedIn(MediatorThrows(new NotFoundException("User not found."))));
        Unexpected("E109", put, "api/v1/users/me/profile", Body: "{}");
        Path("E109 L111 no email", put, "api/v1/users/me/profile", 401, Body: "{}", Arrange: NoEmail());
        Path("E109 L130 not found", put, "api/v1/users/me/profile", 404, Body: "{}",
            Arrange: SignedIn(MediatorThrows(new NotFoundException("User not found."))));
        Unexpected("E110", get, "api/v1/users/me/professional-profile", Professional);
        Path("E110 L143 no email", get, "api/v1/users/me/professional-profile", 401, Role: Professional, Arrange: NoEmail());
        Path("E110 L152 not found", get, "api/v1/users/me/professional-profile", 404, Role: Professional,
            Arrange: SignedIn(MediatorThrows(new NotFoundException("User not found."))));
        Unexpected("E111", put, "api/v1/users/me/professional-profile", Professional, "{}");
        Path("E111 L165 no email", put, "api/v1/users/me/professional-profile", 401, Role: Professional, Body: "{}", Arrange: NoEmail());
        Path("E111 L175 not found", put, "api/v1/users/me/professional-profile", 404, Role: Professional, Body: "{}",
            Arrange: SignedIn(MediatorThrows(new NotFoundException("User not found."))));

        return rows;
    }

    /// <summary>Matches any MediatR request without a response.</summary>
    [TypeMatcher]
    private sealed class AnyRequest : ITypeMatcher, IRequest
    {
        public bool Matches(Type TypeArgument) => typeof(IRequest).IsAssignableFrom(TypeArgument);
    }

    private sealed record ErrorCase(
        HttpMethod Method,
        string Url,
        string Role,
        int Status,
        string? Detail = null,
        string? Body = null,
        Action<ErrorPipelineHost>? Arrange = null);
}
