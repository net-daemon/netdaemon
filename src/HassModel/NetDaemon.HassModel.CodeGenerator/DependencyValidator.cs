using System.Diagnostics.CodeAnalysis;
using System.Xml;
using NuGet.Common;
using NuGet.Protocol;
using NuGet.Protocol.Core.Types;
using Microsoft.Build.Evaluation;
using Microsoft.Build.Locator;

namespace NetDaemon.HassModel.CodeGenerator;

public static class VersionValidator
{
    /// <summary>
    /// Check if the PackageReferences for the NetDameon Nugets match the version of the nd-codegen tool
    /// </summary>
    [SuppressMessage("Design", "CA1031:Do not catch general exception types")]
    public static void ValidatePackageReferences()
    {
        try
        {
            var packages = GetProjects().SelectMany(project => GetPackageReferences(project).Select(package => (project, package)));
            var mismatches = packages.Where(p => p.package.name.StartsWith("NetDaemon.", StringComparison.InvariantCulture) && p.package.version != VersionHelper.GeneratorVersion.ToString(3)).ToList();
            if (mismatches.Any())
            {
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine($"Warning: NetDaemon PackageReferences were found that do not match the version of nd-codegen ({VersionHelper.GeneratorVersion}) " + Environment.NewLine +
                                  "It is advised to keep the ND-codegen tool in sync with the installed versions of the nuget packages");
                Console.ResetColor();

                foreach (var (project, (packagename, packgeversion)) in mismatches)
                {
                    Console.WriteLine($"    Project: {project}, Package: {packagename}:{packgeversion}");
                }
            }
        }
        catch (Exception ex)
        {
            // ignored, we do not want to fail in case something goes wrong in eg. parsing the project files
            Console.WriteLine("Unable to validate PackageReferences");
            Console.WriteLine(ex);
        }
    }

    public static async Task ValidateLatestVersion()
    {
        try
        {
            var repo = Repository.Factory.GetCoreV3("https://api.nuget.org/v3/index.json");
            var packageSearchResource = GetRequiredPackageMetadataResource(await repo.GetResourceAsync<PackageMetadataResource>());
            var metaData = await packageSearchResource.GetMetadataAsync(
                packageId: "NetDaemon.HassModel.CodeGen",
                includePrerelease: false,
                includeUnlisted: false,
                sourceCacheContext: new SourceCacheContext { NoCache = true },
                log: NullLogger.Instance, token: CancellationToken.None);

            var maxVersion = metaData.OfType<PackageSearchMetadata>().Max(m => m.Version.Version);

            if (VersionHelper.GeneratorVersion == maxVersion)
            {
                Console.WriteLine("Cool, you are using the latest version of nd-codegen!");
                return;
            }

#if DEBUG
            // Special case local development
            if (VersionHelper.GeneratorVersion is { Major: 1, Minor: 0, Build: 0 })
            {
                Console.WriteLine("You are using a local development version of nd-codegen.");
                return;
            }
#endif

            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine($$"""
                                You are not using the latest version of nd-codegen ({{maxVersion?.ToString(3) ?? "NA"}}).
                                It is advised to keep the ND-codegen tool and the NetDaemon nuget packages up to date.
                                """);
            Console.ResetColor();

            Console.WriteLine("""
                              When using the local tool update it using:
                              dotnet tool update netdaemon.hassmodel.codegen

                              When using the global tool update it using:
                              dotnet tool update -g netdaemon.hassmodel.codegen

                              """);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Unable to verify if you have the latest version of nd-codegen. '{ex.Message}'");
        }
    }

    internal static PackageMetadataResource GetRequiredPackageMetadataResource(PackageMetadataResource? resource)
    {
        if (resource is null)
        {
            throw new InvalidOperationException("NuGet package metadata resource is unavailable.");
        }

        return resource;
    }

    // The project scan only feeds a warning, so it must stay cheap even when nd-codegen is started
    // from a large folder (e.g. a whole Docker data volume): build output, dependency caches,
    // hidden folders and symlinks (which can form loops) are skipped, and the depth is bounded.
    private const int MaxProjectSearchDepth = 5;
    private static readonly string[] SkippedProjectSearchFolders = ["bin", "obj", "node_modules"];

    private static readonly EnumerationOptions ProjectSearchOptions = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
    };

    public static IEnumerable<string> GetProjects() => GetProjects(".");

    internal static IEnumerable<string> GetProjects(string root, int maxDepth = MaxProjectSearchDepth)
    {
        var pending = new Queue<(string Path, int Depth)>();
        pending.Enqueue((root, 0));

        while (pending.TryDequeue(out var folder))
        {
            foreach (var project in Directory.EnumerateFiles(folder.Path, "*.csproj", ProjectSearchOptions))
                yield return project;

            if (folder.Depth == maxDepth)
                continue;

            foreach (var subFolder in Directory.EnumerateDirectories(folder.Path, "*", ProjectSearchOptions))
            {
                if (!SkippedProjectSearchFolders.Contains(Path.GetFileName(subFolder), StringComparer.OrdinalIgnoreCase))
                    pending.Enqueue((subFolder, folder.Depth + 1));
            }
        }
    }

    /// <summary>
    /// Trims the pre-release information from a version string
    /// </summary>
    internal static string TrimPreReleaseVersion(string version)
    {
        var parts = version.Split('-');
        return parts[0];
    }

    internal static IEnumerable<(string name, string version)> GetPackageReferences(string projectFilePath)
    {
        var project = new Microsoft.Build.Evaluation.Project(projectFilePath);

        foreach (var item in project.GetItems("PackageReference"))
        {
            var packageName = item.EvaluatedInclude;
            var version = TrimPreReleaseVersion(item.GetMetadataValue("Version"));
            yield return (packageName, version);
        }
    }
}
