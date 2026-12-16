using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Harborline.Api.LocalNodeHost.Tests.ArchTests;

public sealed class DurableWriteFileScanTests
{
    [Fact]
    public void FindsActualFilesystemAndEncryptedStoreWritesButNotReads()
    {
        var sample = """
        using System.IO;
        using Files = System.IO.File;
        using Harborline.Api.Foundation.Recovery.TenantKey;
        class Example {
          void Run(string path, Harborline.Api.Foundation.LocalFirst.Encryption.IEncryptedStore store, IStoredTenantKeyStore keys) {
            Files.WriteAllBytes(path, new byte[0]);
            using var writing = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write);
            using var reading = new FileStream(path, FileMode.Open, FileAccess.Read);
            using var fileWrite = File.Open(path, FileMode.Open, FileAccess.Write);
            using var fileRead = File.Open(path, FileMode.Open, FileAccess.Read);
            _ = store.CompareExchangeAsync(path, null, new byte[0], default);
            _ = store.GetAsync(path, default);
            _ = keys.TryCreate(path, new byte[0], default);
            _ = keys.Read(path, default);
            Fake.File.TryCreate(path);
            writing.WriteByte(1);
            using var memory = new MemoryStream();
            memory.WriteByte(1);
            memory.CopyTo(writing);
            reading.CopyTo(memory);
            using var text = File.CreateText(path);
            using var pathWriter = new StreamWriter(path, append: false);
            using var memoryWriter = new StreamWriter(memory);
            using var readOrCreate = File.Open(path, FileMode.OpenOrCreate, FileAccess.Read);
            using var streamReadOrCreate = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Read);
            using var deleteOnClose = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None, 4096, FileOptions.DeleteOnClose | FileOptions.SequentialScan);
            using var sequentialRead = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None, 4096, FileOptions.SequentialScan);
            using var deletingHandle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, options: FileOptions.DeleteOnClose);
            using var readHandle = File.OpenHandle(path, FileMode.Open, FileAccess.Read);
            Fake.File.CreateText(path);
            Fake.File.Delete(path);
          }
        }
        namespace Fake { static class File { public static void Delete(string path) {} public static void CreateText(string path) {} public static void TryCreate(string path) {} } }
        """;
        var tree = CSharpSyntaxTree.ParseText(sample);
        var refs = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create("sample", [tree], refs.Append(MetadataReference.CreateFromFile(typeof(Harborline.Api.Foundation.LocalFirst.Encryption.IEncryptedStore).Assembly.Location)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.Empty(errors);
        string[] expected = ["Files.WriteAllBytes(path, new byte[0])", "new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write)", "File.Open(path, FileMode.Open, FileAccess.Write)", "store.CompareExchangeAsync(path, null, new byte[0], default)", "keys.TryCreate(path, new byte[0], default)", "writing.WriteByte(1)", "memory.CopyTo(writing)",
            "File.CreateText(path)", "new StreamWriter(path, append: false)",
            "File.Open(path, FileMode.OpenOrCreate, FileAccess.Read)",
            "new FileStream(path, FileMode.OpenOrCreate, FileAccess.Read)",
            "new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None, 4096, FileOptions.DeleteOnClose | FileOptions.SequentialScan)",
            "File.OpenHandle(path, FileMode.Open, FileAccess.Read, options: FileOptions.DeleteOnClose)"];
        var actual = DurableWriteFileScan.FindSites(compilation.GetSemanticModel(tree)).Select(node => node.ToString()).ToArray();
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void KeepsDistinctSameLineWritesInPackagesAndExcludesTestSources()
    {
        const string sample = "class Fixture { void Save(string source, string path) { System.IO.File.Copy(source, path); System.IO.File.WriteAllBytes(path, new byte[0]); } }";
        const string expectedPath = "packages/defensive-inventory-fixture/Fixture.cs";
        var root = Path.GetTempPath();
        var production = CSharpSyntaxTree.ParseText(sample, path: Path.Combine(root, expectedPath));
        var excluded = CSharpSyntaxTree.ParseText(sample.Replace("class Fixture", "class TestFixture", StringComparison.Ordinal),
            path: Path.Combine(root, "packages/defensive-inventory-fixture/tests/Fixture.cs"));
        var refs = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create("planted-package-write", [production, excluded], refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.DoesNotContain(compilation.GetDiagnostics(), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

        // A linked source may be scanned in multiple projects. Preserve separate
        // calls on the same line, but count the same syntax site only once.
        var sites = DurableWriteSemanticScan.FindInventorySites(root, compilation, [production, excluded, production])
            .Distinct().ToArray();
        Assert.Equal(2, sites.Length);
        Assert.All(sites, site => Assert.Equal((expectedPath, 1), (site.Path, site.Line)));
        Assert.True(sites[0].Column < sites[1].Column);
    }
}
