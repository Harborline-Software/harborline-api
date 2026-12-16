using System.Data.Common;
using Harborline.Api.LocalNodeHost.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Harborline.Api.LocalNodeHost.Tests.ContentStore;

// T-521/epoch-key-store-proofs acceptance 1, on a local-node.db each test migrates itself, so the epoch migration runs inside the
// test rather than once per process for the shared template. Oracles, written as literals: the epoch-key-store slice's schema
// clause (content_store_epochs holds TenantId and EpochId as required TEXT, keyed by both) and the bookkeeping migration that
// precedes it (20261106000000_AddContentStoreBookkeeping), whose schema a rollback of the epoch migration must give back.
[Collection("Node content store")]
public sealed class NodeContentEpochMigrationTests : IDisposable
{
    private const string Bookkeeping = "20261106000000_AddContentStoreBookkeeping";
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "t521-migrate-" + Guid.NewGuid().ToString("N"));
    private readonly ServiceProvider _provider;

    public NodeContentEpochMigrationTests()
    {
        Directory.CreateDirectory(_directory);
        _provider = NodeContentTestStore.Compose(_directory);
    }

    [Fact]
    public async Task Epoch_clause_2_a_fresh_migration_creates_the_epoch_table_with_required_text_columns()
    {
        await using var context = await Migrate(null);
        var connection = context.Database.GetDbConnection();

        var columns = Rows(connection, "PRAGMA table_info(\"content_store_epochs\")").OrderBy(row => (long)row["cid"]!)
            .Select(row => ((string)row["name"]!, (string)row["type"]!, (long)row["notnull"]!, (long)row["pk"]!)).ToArray();
        Assert.Equal(new[] { ("TenantId", "TEXT", 1L, 1L), ("EpochId", "TEXT", 1L, 2L) }, columns);
        foreach (var table in new[] { "content_store_items", "content_store_staged" })
        {
            var column = Assert.Single(Rows(connection, $"PRAGMA table_info(\"{table}\")"), row => (string)row["name"]! == "EpochId");
            Assert.Equal(("TEXT", 1L), ((string)column["type"]!, (long)column["notnull"]!));
            Assert.Contains(Rows(connection, $"PRAGMA index_list(\"{table}\")"), row => (string)row["name"]! == $"IX_{table}_TenantId_EpochId");
        }
    }

    [Fact]
    public async Task Epoch_clause_2_rolling_the_epoch_migration_back_restores_the_bookkeeping_schema()
    {
        await (await Migrate(null)).DisposeAsync();
        await using var context = await Migrate(Bookkeeping);
        var connection = context.Database.GetDbConnection();

        Assert.Equal(Bookkeeping, (await context.Database.GetAppliedMigrationsAsync()).Last());
        Assert.Empty(Rows(connection, "SELECT name FROM sqlite_master WHERE name = 'content_store_epochs'"));
        foreach (var table in new[] { "content_store_items", "content_store_staged" })
        {
            Assert.DoesNotContain(Rows(connection, $"PRAGMA table_info(\"{table}\")"), row => (string)row["name"]! == "EpochId");
            Assert.DoesNotContain(Rows(connection, $"PRAGMA index_list(\"{table}\")"), row => ((string)row["name"]!).Contains("EpochId", StringComparison.Ordinal));
        }
        // The bookkeeping indexes the rollback must keep.
        Assert.Contains(Rows(connection, "PRAGMA index_list(\"content_store_items\")"), row => (string)row["name"]! == "IX_content_store_items_TenantId_ContentId");
        Assert.Contains(Rows(connection, "PRAGMA index_list(\"content_store_staged\")"), row => (string)row["name"]! == "IX_content_store_staged_CreatedUtcTicks");
    }

    public void Dispose()
    {
        _provider.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }

    private async Task<LocalNodeDbContext> Migrate(string? target)
    {
        var context = await _provider.GetRequiredService<IDbContextFactory<LocalNodeDbContext>>().CreateDbContextAsync();
        await context.GetService<IMigrator>().MigrateAsync(target);
        await context.Database.OpenConnectionAsync();
        return context;
    }

    private static List<Dictionary<string, object?>> Rows(DbConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        var rows = new List<Dictionary<string, object?>>();
        while (reader.Read())
        {
            var row = new Dictionary<string, object?>(StringComparer.Ordinal);
            for (var field = 0; field < reader.FieldCount; field++) row[reader.GetName(field)] = reader.IsDBNull(field) ? null : reader.GetValue(field);
            rows.Add(row);
        }
        return rows;
    }
}
