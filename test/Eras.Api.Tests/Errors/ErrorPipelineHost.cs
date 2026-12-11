using System.Reflection;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

using Eras.Api.Errors;
using Eras.Api.Middleware;
using Eras.Domain.Entities.UserManagement;
using Eras.Infrastructure.Authorization;

using Keycloak.AuthServices.Authorization;

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;

using Moq;

namespace Eras.Api.Tests.Errors;

/// <summary>
/// An in-memory host with the real controllers, the real error pipeline, the real policies and the 403 handler,
/// without a database or the startup of Program.cs. Every controller dependency is a strict Moq double: a call
/// that a test did not set up throws, which is how a test produces an unexpected exception.
/// </summary>
internal sealed class ErrorPipelineHost : IAsyncDisposable
{
    /// <summary>The request header that carries the caller's ERAS roles, comma-separated. No header: no token.</summary>
    public const string RolesHeader = "X-Test-Roles";

    public const string RolesResource = "public-client";
    public const string Administrator = "ERAS Administrator";
    public const string Officer = "ERAS Student Services Officer";
    public const string Professional = "ERAS Professional";

    private readonly WebApplication _app;
    private readonly Dictionary<Type, Mock> _mocks;

    private ErrorPipelineHost(WebApplication App, Dictionary<Type, Mock> Mocks, ListLoggerProvider Logs)
    {
        _app = App;
        _mocks = Mocks;
        this.Logs = Logs;
        Client = App.GetTestClient();
    }

    public HttpClient Client { get; }

    public ListLoggerProvider Logs { get; }

    /// <summary>The double registered for a controller dependency, to set up what it returns or throws.</summary>
    public Mock<T> Mock<T>() where T : class => (Mock<T>)_mocks[typeof(T)];

    /// <summary>How many calls reached the controller dependencies, set up or not.</summary>
    public int DependencyCalls => _mocks.Values.Sum(Mock => Mock.Invocations.Count);

    public static async Task<ErrorPipelineHost> StartAsync()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();

        var logs = new ListLoggerProvider();
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(logs);

        Assembly api = typeof(OpenApiGeneration).Assembly;
        builder.Services.AddControllers()
            .AddApplicationPart(api)
            .AddJsonOptions(Options => Options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));

        builder.Services.AddErasProblemDetails();
        builder.Services.AddAuthentication(TestAuthHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, null);
        builder.Services.AddKeycloakAuthorization(Options =>
        {
            Options.EnableRolesMapping = RolesClaimTransformationSource.ResourceAccess;
            Options.RolesResource = RolesResource;
        });
        builder.Services.AddAuthorization(Options => ErasPolicies.Configure(Options, RolesResource, null));
        builder.Services.AddSingleton<IAuthorizationMiddlewareResultHandler, ErasAuthorizationMiddlewareResultHandler>();
        builder.Services.AddSingleton(new KeycloakRoleNames());

        Dictionary<Type, Mock> mocks = RegisterControllerDoubles(builder.Services, api);

        WebApplication app = builder.Build();
        app.UseErasProblemDetails();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();

        return new ErrorPipelineHost(app, mocks, logs);
    }

    /// <summary>Builds a request with the given roles; no roles means no token.</summary>
    public static HttpRequestMessage Request(HttpMethod Method, string Url, string? JsonBody = null, params string[] Roles)
    {
        var request = new HttpRequestMessage(Method, Url);
        if (Roles.Length > 0)
        {
            request.Headers.Add(RolesHeader, string.Join(',', Roles));
        }

        if (JsonBody is not null)
        {
            request.Content = new StringContent(JsonBody, System.Text.Encoding.UTF8, "application/json");
        }

        return request;
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _app.DisposeAsync();
    }

    /// <summary>Registers one strict double for every interface a controller constructor takes.</summary>
    private static Dictionary<Type, Mock> RegisterControllerDoubles(IServiceCollection Services, Assembly Api)
    {
        var mocks = new Dictionary<Type, Mock>();
        IEnumerable<Type> dependencies = Api.GetTypes()
            .Where(Type => typeof(ControllerBase).IsAssignableFrom(Type) && !Type.IsAbstract)
            .SelectMany(Type => Type.GetConstructors().SelectMany(Constructor => Constructor.GetParameters()))
            .Select(Parameter => Parameter.ParameterType)
            .Where(Type => Type.IsInterface && !(Type.IsGenericType && Type.GetGenericTypeDefinition() == typeof(ILogger<>)))
            .Distinct();

        foreach (Type dependency in dependencies)
        {
            var mock = (Mock)Activator.CreateInstance(typeof(Mock<>).MakeGenericType(dependency), MockBehavior.Strict)!;
            mocks[dependency] = mock;
            Services.AddSingleton(dependency, mock.Object);
        }

        return mocks;
    }

    /// <summary>Signs in a caller shaped like a Keycloak token when the roles header is present.</summary>
    private sealed class TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> Options,
        ILoggerFactory Logger,
        UrlEncoder Encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(Options, Logger, Encoder)
    {
        public const string SchemeName = "Test";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue(RolesHeader, out Microsoft.Extensions.Primitives.StringValues header))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            string[] roles = header.ToString().Split(',', StringSplitOptions.RemoveEmptyEntries);
            string resourceAccess = JsonSerializer.Serialize(new Dictionary<string, object>
            {
                [RolesResource] = new { roles },
            });
            var identity = new ClaimsIdentity(
                [
                    new Claim("sub", "test-sub"),
                    new Claim("email", "test@eras.local"),
                    new Claim("resource_access", resourceAccess, JsonClaimValueTypes.Json),
                ],
                SchemeName);
            var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName);
            return Task.FromResult(AuthenticateResult.Success(ticket));
        }
    }
}

/// <summary>Keeps every log entry written through the host, with its structured values.</summary>
internal sealed class ListLoggerProvider : ILoggerProvider
{
    private readonly List<LogEntry> _entries = [];

    public IReadOnlyList<LogEntry> Entries
    {
        get
        {
            lock (_entries)
            {
                return _entries.ToList();
            }
        }
    }

    public ILogger CreateLogger(string CategoryName) => new ListLogger(CategoryName, this);

    public void Dispose()
    {
    }

    private void Add(LogEntry Entry)
    {
        lock (_entries)
        {
            _entries.Add(Entry);
        }
    }

    internal sealed record LogEntry(
        string Category,
        LogLevel Level,
        string Message,
        Exception? Exception,
        IReadOnlyDictionary<string, object?> Values);

    private sealed class ListLogger(string Category, ListLoggerProvider Provider) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState State) where TState : notnull => null;

        public bool IsEnabled(LogLevel LogLevel) => true;

        public void Log<TState>(
            LogLevel LogLevel,
            EventId EventId,
            TState State,
            Exception? Exception,
            Func<TState, Exception?, string> Formatter)
        {
            var values = new Dictionary<string, object?>();
            if (State is IEnumerable<KeyValuePair<string, object?>> pairs)
            {
                foreach (KeyValuePair<string, object?> pair in pairs)
                {
                    values[pair.Key] = pair.Value;
                }
            }

            Provider.Add(new LogEntry(Category, LogLevel, Formatter(State, Exception), Exception, values));
        }
    }
}
