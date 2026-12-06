using System.Runtime.CompilerServices;
using Microsoft.Build.Locator;
using NetDaemon.HassModel.CodeGenerator;
using NuGet.Protocol.Core.Types;

namespace NetDaemon.HassModel.Tests.CodeGenerator;

public class DependencyValidatorTests
{
    [ModuleInitializer]
    internal static void Init()
    {
        MSBuildLocator.RegisterDefaults();
    }

    // Test that pre-release versions are trimmed using the TrimPreReleaseVersion method using theory
    [Theory]
    [InlineData("1.0.0-alpha", "1.0.0")]
    [InlineData("24.17.0-alpha-2", "24.17.0")]
    [InlineData("24.17.0", "24.17.0")]
    public void TrimPreReleaseVersionShouldReturnCorrectVersion(string version, string expected)
    {
        // ARRANGE

        // ACT
        var result = VersionValidator.TrimPreReleaseVersion(version);

        // ASSERT
        result.Should().Be(expected);
    }

    [Theory]
    [InlineData(@"CodeGenerator\TestFiles\RawVersions\RawVersions.csproj")]
    [InlineData(@"CodeGenerator\TestFiles\SubstitutedVersions\SubstitutedVersions.csproj")]
    public void ValidateProjectFileParsed(string projectFile)
    {
        VersionValidator.GetPackageReferences(projectFile)
            .Should().BeEquivalentTo([
                ("NetDaemon.AppModel", "25.6.0"),
                ("NetDaemon.Runtime", "25.6.0"),
                ("NetDaemon.HassModel", "25.6.0"),
                ("NetDaemon.Client", "25.6.0"),
                ("NetDaemon.Extensions.Scheduling", "25.6.0"),
                ("NetDaemon.Extensions.Logging", "25.6.0"),
                ("NetDaemon.Extensions.Tts", "25.6.0")
            ]);
    }

    [Fact]
    public void GetRequiredPackageMetadataResourceShouldReturnAvailableResource()
    {
        var resource = new Mock<PackageMetadataResource>().Object;

        VersionValidator.GetRequiredPackageMetadataResource(resource).Should().BeSameAs(resource);
    }

    [Fact]
    public void GetRequiredPackageMetadataResourceShouldRejectMissingResource()
    {
        var act = () => VersionValidator.GetRequiredPackageMetadataResource(null);

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("NuGet package metadata resource is unavailable.");
    }

    [Fact]
    public void GetProjectsShouldFindNestedProjectsButSkipBuildOutputAndHiddenFolders()
    {
        using var root = new TempFolder();
        var app = root.AddProject("apps/MyApp/MyApp.csproj");
        var lib = root.AddProject("Lib.csproj");
        root.AddProject("apps/MyApp/bin/Debug/Copied.csproj");
        root.AddProject("apps/MyApp/obj/Generated.csproj");
        root.AddProject("node_modules/package/Package.csproj");
        root.AddProject(".git/modules/Sub.csproj");

        VersionValidator.GetProjects(root.Path).Should().BeEquivalentTo([app, lib]);
    }

    [Fact]
    public void GetProjectsShouldStopAtMaxDepth()
    {
        using var root = new TempFolder();
        var atLimit = root.AddProject("1/2/AtLimit.csproj");
        root.AddProject("1/2/3/TooDeep.csproj");

        VersionValidator.GetProjects(root.Path, maxDepth: 2).Should().BeEquivalentTo([atLimit]);
    }

    [Fact]
    public void GetProjectsShouldNotFollowSymlinkedFolders()
    {
        // Creating symlinks needs extra privileges on Windows; CI runs on Linux.
        if (OperatingSystem.IsWindows())
            return;

        using var root = new TempFolder();
        var app = root.AddProject("apps/App.csproj");
        Directory.CreateSymbolicLink(System.IO.Path.Combine(root.Path, "apps", "loop"), root.Path);

        VersionValidator.GetProjects(root.Path).Should().BeEquivalentTo([app]);
    }

    private sealed class TempFolder : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("nd-codegen-test-").FullName;

        public string AddProject(string relativePath)
        {
            var file = System.IO.Path.Combine(Path, relativePath);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "<Project />");
            return file;
        }

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
