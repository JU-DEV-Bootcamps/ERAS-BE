using System.Reflection;

namespace Eras.Api;

/// <summary>
/// Detects when the Swashbuckle CLI (<c>dotnet swagger tofile</c>) runs Program.cs to generate the
/// OpenAPI document, so startup work that needs a database can be skipped in that case only.
/// </summary>
public static class OpenApiGeneration
{
    public const string SwaggerCliAssemblyName = "dotnet-swagger";

    public static bool IsRunningUnderOpenApiTool(Assembly? entryAssembly) =>
        string.Equals(entryAssembly?.GetName().Name, SwaggerCliAssemblyName, StringComparison.Ordinal);
}
