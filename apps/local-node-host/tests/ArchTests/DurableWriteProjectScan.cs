using System.Text.Json;

namespace Harborline.Api.LocalNodeHost.Tests.ArchTests;

// Use the host's restored dependency graph, not the test project's references.
// Package-only dependencies with no checked-out project do not have local source to scan.
internal static class DurableWriteProjectScan
{
    private const string HostProject = "apps/local-node-host/Harborline.LocalNodeHost.csproj";
    private const string HostAssets = "apps/local-node-host/obj/project.assets.json";

    internal static string[] FindProductionProjects(string root)
    {
        var host = Path.Combine(root, HostProject);
        var path = Path.Combine(root, HostAssets);
        using var assets = JsonDocument.Parse(File.ReadAllBytes(path));
        var projects = new HashSet<string>(StringComparer.Ordinal) { HostProject };

        foreach (var entry in assets.RootElement.GetProperty("libraries").EnumerateObject())
        {
            if (entry.Value.GetProperty("type").GetString() != "project")
                continue;

            var item = entry.Value.TryGetProperty("msbuildProject", out var buildProject)
                ? buildProject.GetString()
                : entry.Value.GetProperty("path").GetString();
            if (string.IsNullOrWhiteSpace(item))
                throw new InvalidDataException($"Missing source project path for {entry.Name}.");

            var fullPath = Path.GetFullPath(item, Path.GetDirectoryName(host)!);
            var relative = Path.GetRelativePath(root, fullPath).Replace('\\', '/');
            if (!relative.StartsWith("packages/", StringComparison.Ordinal))
                continue;

            if (!File.Exists(fullPath))
                throw new FileNotFoundException($"Restored source project is missing: {relative}", fullPath);

            projects.Add(relative);
        }

        return projects.Order(StringComparer.Ordinal).ToArray();
    }
}
