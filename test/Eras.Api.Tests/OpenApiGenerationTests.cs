using System.Reflection;
using System.Reflection.Emit;

using Xunit;

namespace Eras.Api.Tests;

/// <summary>
/// The Swashbuckle CLI (dotnet-swagger) runs Program.cs to read the OpenAPI document, so the
/// startup data migrations are skipped only when it is the process entry assembly.
/// </summary>
public class OpenApiGenerationTests
{
    [Theory]
    [InlineData("dotnet-swagger", true)]
    [InlineData("Eras.Api", false)]
    [InlineData("Dotnet-Swagger", false)]
    public void IsRunningUnderOpenApiTool_EntryAssemblyName_ReturnsTrueOnlyForSwaggerCli(string assemblyName, bool expected)
    {
        // Arrange
        Assembly entryAssembly = AssemblyBuilder.DefineDynamicAssembly(
            new AssemblyName(assemblyName), AssemblyBuilderAccess.Run);

        // Act
        bool result = OpenApiGeneration.IsRunningUnderOpenApiTool(entryAssembly);

        // Assert
        Assert.Equal(expected, result);
    }

    [Fact]
    public void IsRunningUnderOpenApiTool_NullEntryAssembly_ReturnsFalse()
    {
        // Act
        bool result = OpenApiGeneration.IsRunningUnderOpenApiTool(null);

        // Assert
        Assert.False(result);
    }
}
