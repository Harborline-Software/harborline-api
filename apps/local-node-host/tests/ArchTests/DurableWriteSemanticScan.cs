using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Harborline.Api.LocalNodeHost.Tests.ArchTests;

// Resolve the actual sources and metadata references selected by MSBuild. The scanner
// never guesses that a method named Write belongs to the BCL or to a storage port.
internal static class DurableWriteSemanticScan
{
    internal static async Task<(string Path, int Line, int Column)[]> FindProjectSitesAsync(string root, string project)
    {
        var start = new ProcessStartInfo
        {
            FileName = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host
                ? host : "dotnet",
            WorkingDirectory = root,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        // Do not leave background build nodes holding the redirected pipes open.
        start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        start.Environment["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
        var configuration = typeof(DurableWriteSemanticScan).Assembly
            .GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration;
        if (string.IsNullOrWhiteSpace(configuration))
            throw new InvalidOperationException("The durable scanner test assembly must declare its build configuration.");
        foreach (var argument in new[] { "msbuild", project, "-nologo", "-nodeReuse:false", "-t:ResolveReferences;FindReferenceAssembliesForReferences",
                     "-p:BuildProjectReferences=false", $"-p:Configuration={configuration}", "-getItem:Compile,ReferencePathWithRefAssemblies,Using",
                     "-getProperty:LangVersion,DefineConstants" })
            start.ArgumentList.Add(argument);

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start MSBuild.");
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        string json, error;
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            json = await output.WaitAsync(timeout.Token);
            error = await errors.WaitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            throw new TimeoutException($"Resolving durable scanner inputs timed out for {project}.");
        }

        if (process.ExitCode != 0)
            throw new InvalidOperationException($"MSBuild could not resolve durable scanner inputs for {project}: {error} {json}");

        using var document = JsonDocument.Parse(json);
        var properties = document.RootElement.GetProperty("Properties");
        var items = document.RootElement.GetProperty("Items");
        var languageText = properties.GetProperty("LangVersion").GetString();
        if (!LanguageVersionFacts.TryParse(languageText, out var language))
            throw new InvalidDataException($"Unrecognized C# language version for {project}: {languageText}");
        var defines = (properties.GetProperty("DefineConstants").GetString() ?? "")
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var parseOptions = new CSharpParseOptions(language, preprocessorSymbols: defines);
        // Use the same reference-assembly items Csc consumes, not the runtime bin outputs.
        var references = Paths(items, "ReferencePathWithRefAssemblies").Select(path => MetadataReference.CreateFromFile(path)).ToArray();
        if (references.Length == 0)
            throw new InvalidDataException($"No compile references found for {project}.");
        var sources = Paths(items, "Compile").Select(path =>
            CSharpSyntaxTree.ParseText(File.ReadAllText(path), parseOptions, path)).ToArray();

        var globalUsings = string.Join("\n", items.GetProperty("Using").EnumerateArray().Select(entry =>
        {
            var name = entry.GetProperty("Identity").GetString();
            if (entry.TryGetProperty("Alias", out var alias) && alias.GetString() is { Length: > 0 } aliasName)
                return $"global using {aliasName} = global::{name};";
            return entry.TryGetProperty("Static", out var isStatic)
                && string.Equals(isStatic.GetString(), "true", StringComparison.OrdinalIgnoreCase)
                ? $"global using static global::{name};" : $"global using global::{name};";
        }));
        var globals = CSharpSyntaxTree.ParseText(globalUsings, parseOptions);
        var compilation = CSharpCompilation.Create("DurableWriteInspection", [.. sources, globals], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
        // Keep all inputs for binding, but do not bind writes in non-inventory source trees.
        return FindInventorySites(root, compilation, sources);
    }

    internal static (string Path, int Line, int Column)[] FindInventorySites(
        string root, CSharpCompilation compilation, IEnumerable<SyntaxTree> sources)
    {
        return sources.Select(tree => (Tree: tree, Path: Path.GetRelativePath(root, tree.FilePath).Replace('\\', '/')))
            .Where(source => IsInventoryPath(source.Path))
            .SelectMany(source => DurableWriteFileScan.FindSites(compilation.GetSemanticModel(source.Tree))
                .Select(site =>
                {
                    var start = site.GetLocation().GetLineSpan().StartLinePosition;
                    return (source.Path, start.Line + 1, start.Character + 1);
                })).ToArray();
    }

    private static bool IsInventoryPath(string path)
        => (path.StartsWith("apps/local-node-host/", StringComparison.Ordinal)
                || path.StartsWith("packages/", StringComparison.Ordinal))
            && !path.Split('/').Any(segment =>
                segment is "tests" or "bin" or "obj" or ".git" or ".claude" or "Migrations")
            && !path.EndsWith(".g.cs", StringComparison.Ordinal)
            && !path.EndsWith(".Designer.cs", StringComparison.Ordinal);

    private static IEnumerable<string> Paths(JsonElement items, string kind) => items.GetProperty(kind)
        .EnumerateArray().Select(entry => entry.GetProperty("FullPath").GetString()
            ?? throw new InvalidDataException($"Missing path for a {kind} item."))
        .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
}
