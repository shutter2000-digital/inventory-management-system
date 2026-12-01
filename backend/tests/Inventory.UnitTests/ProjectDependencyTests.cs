using System.Xml.Linq;
using Xunit;

namespace Inventory.UnitTests;

public sealed class ProjectDependencyTests
{
    [Theory]
    [InlineData("Domain", new string[] { })]
    [InlineData("Application", new[] { "Domain" })]
    [InlineData("Infrastructure", new[] { "Application", "Domain" })]
    [InlineData("Api", new[] { "Application", "Infrastructure" })]
    public void ProjectReferencesFollowTheLayerBoundaries(string layer, string[] dependencies)
    {
        var project = LoadProject(layer);
        var projectReferences = project.Descendants("ProjectReference")
            .Select(reference => (string?)reference.Attribute("Include") ?? string.Empty)
            .Select(Path.GetFileNameWithoutExtension)
            .Order(StringComparer.Ordinal);

        Assert.Equal(dependencies.Select(dependency => $"Inventory.{dependency}"), projectReferences);
    }

    [Fact]
    public void DomainDoesNotDependOnHttpOrPersistence()
    {
        var project = LoadProject("Domain");

        Assert.Equal("Microsoft.NET.Sdk", (string?)project.Root?.Attribute("Sdk"));
        Assert.Empty(project.Descendants("FrameworkReference"));
        Assert.Empty(project.Descendants("PackageReference"));
    }

    private static XDocument LoadProject(string layer)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Inventory.slnx")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        var projectName = $"Inventory.{layer}";
        return XDocument.Load(Path.Combine(directory.FullName, "src", projectName, $"{projectName}.csproj"));
    }
}
