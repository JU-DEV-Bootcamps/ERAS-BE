using Eras.Error;
using Eras.Error.Critical;

using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace Eras.Api.Errors;

/// <summary>
/// Decides the error response of every exception the API does not handle (ADR-0018). An Eras.Error exception gives
/// its status and friendly message; a few framework exceptions keep their usual status with no exception text; any
/// other exception is a generic 500. The full exception only goes to the log, with the response's trace id.
/// </summary>
public sealed class ErasExceptionHandler(
    IProblemDetailsService ProblemDetailsService,
    ILogger<ErasExceptionHandler> Logger) : IExceptionHandler
{
    public const string UnexpectedErrorTitle = "An unexpected error occurred";
    public const string CodeKey = "code";

    public async ValueTask<bool> TryHandleAsync(HttpContext Context, Exception Exception, CancellationToken CancellationToken)
    {
        string traceId = ProblemDetailsSetup.TraceIdOf(Context);
        ProblemDetails problem = Describe(Exception, traceId);

        Context.Response.StatusCode = problem.Status!.Value;
        return await ProblemDetailsService.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = Context,
            ProblemDetails = problem,
            Exception = Exception,
        });
    }

    private ProblemDetails Describe(Exception Exception, string TraceId)
    {
        switch (Exception)
        {
            case IErasException erasException:
                Log(erasException, TraceId);
                var problem = new ProblemDetails
                {
                    Status = erasException.StatusCode,
                    Detail = erasException.FriendlyMessage,
                    Title = erasException.StatusCode >= StatusCodes.Status500InternalServerError ? UnexpectedErrorTitle : null,
                };
                if (erasException is IErrorCodeException coded)
                {
                    problem.Extensions[CodeKey] = coded.ErrorCode;
                }

                return problem;
            case KeyNotFoundException:
                return Known(Exception, StatusCodes.Status404NotFound, TraceId);
            case UnauthorizedAccessException:
                return Known(Exception, StatusCodes.Status401Unauthorized, TraceId);
            case ArgumentException:
                return Known(Exception, StatusCodes.Status400BadRequest, TraceId);
            default:
                Logger.LogError(Exception, "Unhandled exception. TraceId {TraceId}", TraceId);
                return new ProblemDetails
                {
                    Status = StatusCodes.Status500InternalServerError,
                    Title = UnexpectedErrorTitle,
                    Detail = new CriticalException(Exception).FriendlyMessage,
                };
        }
    }

    /// <summary>A framework exception with a usual status: the standard title of the status, no exception text.</summary>
    private ProblemDetails Known(Exception Exception, int Status, string TraceId)
    {
        Logger.LogWarning(Exception, "Request failed with {Status}. TraceId {TraceId}", Status, TraceId);
        return new ProblemDetails { Status = Status };
    }

    /// <summary>Logs an Eras.Error exception at its own severity, as its LogException decides, with the trace id.</summary>
    private void Log(IErasException Exception, string TraceId)
    {
        void Write(Severity Severity, string Message)
        {
            LogLevel level = Severity switch
            {
                Severity.DEBUG => LogLevel.Debug,
                Severity.INFORMATION => LogLevel.Information,
                Severity.WARNING => LogLevel.Warning,
                Severity.ERROR => LogLevel.Error,
                _ => LogLevel.Critical,
            };
            Logger.Log(level, "{Message} TraceId {TraceId}", Message, TraceId);
        }

        Exception.OnLoggingException += Write;
        try
        {
            Exception.LogException();
        }
        finally
        {
            Exception.OnLoggingException -= Write;
        }
    }
}
