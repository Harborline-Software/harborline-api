using Harborline.Api.LocalNodeHost.Data.ContentStore;
using Harborline.Foundation.ContentStore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Xunit;

namespace Harborline.Api.LocalNodeHost.Tests.ContentStore;

// T-1353: the node persists the staged item's authenticated put actor and restores it, so the platform's promotion check
// (ADR 0142 decision 3 and Consequences, platform #452) works over the durable backing.
// Oracles: literals named here (the principal strings, the table and column names, the migration id), and the platform README's
// rule that a principal mismatch, a consumed stage and a stage with no principal all refuse "content.staging-expired". No expected
// value is read from the code under test.
public sealed partial class NodeContentStoreTests
{
    private const string Uploader = "principal.uploader";

    private static ValueTask<Guid> PutAs(InMemoryContentStore store, string actor) =>
        store.PutAsync(Tenant, new MemoryStream("hello"u8.ToArray()), "text/plain", null, Write(actor));

    private static ValueTask<ContentReference> CommitAs(InMemoryContentStore store, Guid stage, string actor) =>
        store.CommitReferenceAsync(Tenant, stage, new("record", "one"), "x.txt", Write(actor));

    private async Task<string?> StoredPrincipal(Guid stage)
    {
        await using var context = await _node.Contexts.CreateDbContextAsync();
        return await context.Set<ContentStagedRow>().Where(row => row.ItemKey == stage).Select(row => row.StagingPrincipal).SingleAsync();
    }

    [Fact]
    public async Task Staging_principal_the_uploader_finishes_its_upload_after_a_restart()
    {
        var stage = await PutAs(Store(), Uploader);
        Assert.Equal("principal.uploader", await StoredPrincipal(stage));

        using var restarted = _node.Restart();
        var rebuilt = Store(storage: restarted.Storage);
        var reference = await CommitAs(rebuilt, stage, Uploader);

        Assert.Equal("hello"u8.ToArray(), await ReadAll(rebuilt, reference));
        Assert.Equal(0, restarted.Storage.Bookkeeping.StagedCount);
        Assert.Equal(1, restarted.Storage.Bookkeeping.CommittedCount);
    }

    // The comparison is exact: a case variant of the uploader is another principal, and so is a worker acting on its own.
    [Theory]
    [InlineData("principal.other")]
    [InlineData("Principal.Uploader")]
    [InlineData("sys.records-worker")]
    public async Task Staging_principal_another_caller_cannot_consume_the_upload_and_the_uploader_still_can(string caller)
    {
        var stage = await PutAs(Store(), Uploader);

        using var restarted = _node.Restart();
        var rebuilt = Store(storage: restarted.Storage);
        var refusal = await Assert.ThrowsAsync<ContentRefusedException>(async () => await CommitAs(rebuilt, stage, caller));

        Assert.Equal("content.staging-expired", refusal.Code);
        Assert.Equal(1, restarted.Storage.Bookkeeping.StagedCount);
        Assert.Equal(0, restarted.Storage.Bookkeeping.CommittedCount);
        await using (var context = await restarted.Contexts.CreateDbContextAsync())
        {
            Assert.Equal("principal.uploader", await context.Set<ContentStagedRow>().Where(row => row.ItemKey == stage).Select(row => row.StagingPrincipal).SingleAsync());
            Assert.Equal(0, await context.Set<ContentQuotaRow>().Where(row => row.TenantGrain).Select(row => row.Bytes).SingleOrDefaultAsync());
        }

        var reference = await CommitAs(rebuilt, stage, Uploader);
        Assert.Equal("hello"u8.ToArray(), await ReadAll(rebuilt, reference));
        Assert.Equal(0, restarted.Storage.Bookkeeping.StagedCount);
    }

    // A row staged before the column existed names no uploader. The migration adds the column as nullable with no default, so
    // such a row reads back null, and nothing the node does invents a principal for it.
    [Fact]
    public void Staging_principal_the_migration_adds_a_nullable_column_and_backfills_nothing()
    {
        var operation = Assert.IsType<AddColumnOperation>(Assert.Single(new Harborline.Api.LocalNodeHost.Data.Migrations.AddContentStagingPrincipal().UpOperations));

        Assert.Equal("content_store_staged", operation.Table);
        Assert.Equal("StagingPrincipal", operation.Name);
        Assert.True(operation.IsNullable);
        Assert.Null(operation.DefaultValue);
        Assert.Null(operation.DefaultValueSql);
        Assert.Null(operation.ComputedColumnSql);
    }

    [Fact]
    public async Task Staging_principal_a_legacy_row_with_no_known_uploader_stays_refused_until_the_sweep_reclaims_it()
    {
        var stage = await PutAs(Store(), Uploader);
        await using (var context = await _node.Contexts.CreateDbContextAsync())
        {
            // The state the migration leaves a row staged before it: the column exists and holds NULL.
            Assert.Equal(1, await context.Set<ContentStagedRow>().Where(row => row.ItemKey == stage)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.StagingPrincipal, (string?)null)));
        }

        using var restarted = _node.Restart();
        var rebuilt = Store(storage: restarted.Storage);
        foreach (var caller in new[] { "principal.uploader", "principal.other", "principal.writer" })
        {
            var refusal = await Assert.ThrowsAsync<ContentRefusedException>(async () => await CommitAs(rebuilt, stage, caller));
            Assert.Equal("content.staging-expired", refusal.Code);
        }

        Assert.Equal(1, restarted.Storage.Bookkeeping.StagedCount);
        Assert.Equal(0, restarted.Storage.Bookkeeping.CommittedCount);
        await using (var context = await restarted.Contexts.CreateDbContextAsync())
            Assert.Null(await context.Set<ContentStagedRow>().Where(row => row.ItemKey == stage).Select(row => row.StagingPrincipal).SingleAsync());

        _clock.Advance(Expiry + TimeSpan.FromSeconds(1));
        Assert.Equal(1, await Sweep(rebuilt));
        Assert.Equal(0, restarted.Storage.Bookkeeping.StagedCount);
        Assert.Equal(0, restarted.Storage.Bookkeeping.CommittedCount);
    }
}
