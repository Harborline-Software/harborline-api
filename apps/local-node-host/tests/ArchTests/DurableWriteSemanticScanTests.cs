using System.Runtime.CompilerServices;

namespace Harborline.Api.LocalNodeHost.Tests.ArchTests;

public sealed class DurableWriteSemanticScanTests
{
    [Fact]
    public async Task BuiltHostInputsResolveContentStoreWritesAndExcludeTheRead()
    {
        var root = SourceRoot();
        const string path = "apps/local-node-host/Data/ContentStore/NodeContentByteStore.cs";
        var lines = await File.ReadAllLinesAsync(Path.Combine(root, path));
        var sites = await DurableWriteSemanticScan.FindProjectSitesAsync(root,
            "apps/local-node-host/Harborline.LocalNodeHost.csproj");
        var entries = sites.Where(site => site.Path == path).Select(site => lines[site.Line - 1]).ToArray();

        Assert.Contains(entries, line => line.Contains("new FileStream(path + Temporary, FileMode.CreateNew, FileAccess.Write", StringComparison.Ordinal));
        Assert.Contains(entries, line => line.Contains("File.Move(path + Temporary, path)", StringComparison.Ordinal));
        Assert.DoesNotContain(entries, line => line.Contains("FileMode.Open, FileAccess.Read,", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EveryHostAndPackageSemanticWriteHasAnExactCount()
    {
        var root = SourceRoot();
        var projects = DurableWriteProjectScan.FindProductionProjects(root);
        var sites = new List<(string Path, int Line)>();
        foreach (var project in projects)
            sites.AddRange(await DurableWriteSemanticScan.FindProjectSitesAsync(root, project));

        var counts = sites.Distinct()
            .GroupBy(site => site.Path, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => $"{group.Key}\t{group.Count()}").ToArray();

        var inventory = Path.Combine(root, "apps/local-node-host/tests/ArchTests/Fixtures/DurableWriteSemanticScan.tsv");
        var reviewed = ReadInventory(inventory);
        var expected = reviewed.Select(columns => $"{columns[0]}\t{columns[1]}").ToArray();
        Assert.True(expected.SequenceEqual(counts, StringComparer.Ordinal),
            "Classify semantic durable writes with exact counts and dispositions. Missing or stale rows:\n"
            + string.Join('\n', counts.Except(expected, StringComparer.Ordinal).Select(row => "+ " + row)
                .Concat(expected.Except(counts, StringComparer.Ordinal).Select(row => "- " + row))));
    }

    [Fact]
    public void ReviewedOperationalAndNonDurableSitesStayPinned()
    {
        // Independent operational/non-durable review set; a new or expanded site cannot opt into n/a.
        string[] known =
        [
            "apps/local-node-host/Data/Comms/DmContentSeal.cs|1",
            "apps/local-node-host/Data/Identity/NodeRunLock.cs|1",
            "apps/local-node-host/Health/NodeMutationIdempotency.cs|2",
            "packages/foundation-recovery/RecoveryCoordinator.cs|2",
            "packages/foundation-transport/Mdns/TcpDuplexStream.cs|1",
            "packages/foundation-transport/Relay/WebSocketDuplexStream.cs|1",
            "packages/kernel-sync/Protocol/StreamSyncDaemonConnection.cs|2",
            "packages/kernel-sync/Protocol/UnixSocketSyncDaemonTransport.cs|2",
        ];
        var root = SourceRoot();
        var rows = ReadInventory(Path.Combine(root, "apps/local-node-host/tests/ArchTests/Fixtures/DurableWriteSemanticScan.tsv"));
        var actual = rows.Where(columns => columns[2] == "n/a").Select(columns => $"{columns[0]}|{columns[1]}");
        Assert.Equal(known, actual.ToArray());
    }

    private static string[][] ReadInventory(string inventory)
    {
        var rows = File.ReadLines(inventory).Where(line => !string.IsNullOrWhiteSpace(line) && !line.StartsWith('#'))
            .Select(line => line.Split('\t', 4)).ToArray();
        Assert.All(rows, columns =>
        {
            Assert.Equal(4, columns.Length);
            Assert.Contains(columns[2], new[] { "existing", "handback", "n/a" });
            Assert.False(string.IsNullOrWhiteSpace(columns[3]));
        });
        return rows;
    }

    private static string SourceRoot([CallerFilePath] string source = "")
    {
        for (var directory = Directory.GetParent(source); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "apps/local-node-host/Harborline.LocalNodeHost.csproj")))
                return directory.FullName;
        throw new DirectoryNotFoundException("Could not locate the API repository.");
    }
}
