using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Harborline.Api.LocalNodeHost.Tests.ContentStore;

// T-521/epoch-key-store-proofs acceptance 1. Reads the migrated local-node.db through SQLite's own PRAGMAs. Oracle: the
// epoch-key-store slice's schema clause, written as literals: an EpochId TEXT NOT NULL column defaulting to the all-zero GUID on
// both item tables, a (TenantId, EpochId) index on each, and content_store_epochs keyed by (TenantId, EpochId).
public sealed partial class NodeContentStoreTests
{
    [Theory]
    [InlineData("content_store_items")]
    [InlineData("content_store_staged")]
    public async Task Epoch_clause_2_the_migrated_item_tables_carry_a_required_EpochId_and_its_tenant_index(string table)
    {
        await using var context = await _node.Contexts.CreateDbContextAsync();
        await context.Database.OpenConnectionAsync();
        var connection = context.Database.GetDbConnection();

        var column = Assert.Single(Rows(connection, $"PRAGMA table_info(\"{table}\")"), row => (string)row["name"]! == "EpochId");
        Assert.Equal("TEXT", column["type"]);
        Assert.Equal(1L, column["notnull"]);
        Assert.Equal("'00000000-0000-0000-0000-000000000000'", column["dflt_value"]);

        var index = $"IX_{table}_TenantId_EpochId";
        Assert.Contains(Rows(connection, $"PRAGMA index_list(\"{table}\")"), row => (string)row["name"]! == index);
        Assert.Equal(new[] { "TenantId", "EpochId" },
            Rows(connection, $"PRAGMA index_info(\"{index}\")").OrderBy(row => (long)row["seqno"]!).Select(row => (string)row["name"]!).ToArray());
    }

    [Fact]
    public async Task Epoch_clause_2_the_migrated_epoch_table_is_keyed_by_tenant_then_epoch()
    {
        await using var context = await _node.Contexts.CreateDbContextAsync();
        await context.Database.OpenConnectionAsync();
        var connection = context.Database.GetDbConnection();

        var key = Rows(connection, "PRAGMA table_info(\"content_store_epochs\")").Where(row => (long)row["pk"]! > 0)
            .OrderBy(row => (long)row["pk"]!).Select(row => (string)row["name"]!).ToArray();

        Assert.Equal(new[] { "TenantId", "EpochId" }, key);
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
