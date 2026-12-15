using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Harborline.Api.Blocks.FinancialAp.Data;
using Harborline.Api.Blocks.FinancialAr.Data;
using Harborline.Api.Blocks.Banking.Data;
using Harborline.Api.Blocks.Docs.Data;
using Harborline.Api.Blocks.FinancialLedger.Data;
using Harborline.Api.Blocks.FinancialPayments.Data;
using Harborline.Api.Blocks.People.Foundation.Data;
using Harborline.Api.Blocks.FinancialPayments.Models;
using Harborline.Api.Foundation.Persistence;
using Harborline.Api.LocalNodeHost.Data;
using Harborline.Api.LocalNodeHost.Data.ContentStore;
using Xunit;

namespace Harborline.Api.LocalNodeHost.Tests.ArchTests;

/// <summary>
/// Council condition C2 (ADR 0114): every shared EF entity module must compile and
/// produce a correct, non-diverged model on BOTH the Npgsql (Bridge) and the SQLite
/// (local-node-host) providers.
/// </summary>
/// <remarks>
/// <para>
/// The test builds the EF model twice — once against a Npgsql provider and once
/// against a SQLite provider — using the same set of <see cref="IHarborlineEntityModule"/>
/// instances. It then asserts:
/// <list type="number">
///   <item>Both models contain the same set of entity types (no type lost in the
///     post-config sweep).</item>
///   <item>Both models contain the same set of column names per entity type (no
///     column renamed or dropped in the sweep).</item>
///   <item>jsonb columns in the Npgsql model are rewritten to TEXT on SQLite;
///     bytea columns are rewritten to BLOB on SQLite.</item>
///   <item>No remaining PG-quoted filter predicates (double-quoted identifiers)
///     survive on the SQLite model.</item>
/// </list>
/// </para>
/// <para>
/// This test does NOT run migrations or touch a real database. It is a pure
/// model-compilation and metadata-inspection test.
/// </para>
/// </remarks>
public sealed class BothProviderModelDriftTests
{
    // ── Shared module set ──────────────────────────────────────────────────

    private static IReadOnlyList<IHarborlineEntityModule> AllModules() =>
    [
        new FinancialLedgerEntityModule(),
        new Harborline.Api.Blocks.FinancialPeriods.Data.FinancialPeriodsEntityModule(),
        new ArEntityModule(),
        new ApEntityModule(),
        new PaymentsEntityModule(),
        new BankingEntityModule(),
        new PeopleEntityModule(),
        new DocsEntityModule(),
        new Harborline.Api.LocalNodeHost.Data.ContentStore.ContentStoreEntityModule(),
        new Harborline.Api.LocalNodeHost.Data.ExecutionRuntime.ExecutionReceiptEntityModule(),
    ];

    // ── Model builders ─────────────────────────────────────────────────────

    /// <summary>
    /// Builds the EF model using the SQLite provider (the local-node-host path).
    /// </summary>
    private static IModel BuildSqliteModel()
    {
        var modules = AllModules();
        var options = new DbContextOptionsBuilder<LocalNodeDbContext>()
            .UseSqlite("Data Source=:memory:")
            .Options;
        using var ctx = new LocalNodeDbContext(options, modules);
        return ctx.Model;
    }

    /// <summary>
    /// Builds the EF model using the Npgsql provider (the Bridge path).
    /// This mirrors what <c>DesignTimeDbContextFactory</c> in signal-bridge does.
    /// </summary>
    private static IModel BuildNpgsqlModel()
    {
        var modules = AllModules();
        // Use a fake connection string — Npgsql reads it only to determine the
        // server version; model compilation doesn't open a real connection.
        var options = new DbContextOptionsBuilder<NpgsqlProbeContext>()
            .UseNpgsql("Host=localhost;Database=probe;Username=probe;Password=probe")
            .Options;
        using var ctx = new NpgsqlProbeContext(options, modules);
        return ctx.Model;
    }

    // ── Tests ──────────────────────────────────────────────────────────────

    [Fact(DisplayName = "C2: shared modules compile on both SQLite and Npgsql providers")]
    public void SharedModules_CompileOnBothProviders()
    {
        // This test simply asserts that both model builds succeed (no exception).
        var sqliteModel = BuildSqliteModel();
        var npgsqlModel = BuildNpgsqlModel();

        Assert.NotNull(sqliteModel);
        Assert.NotNull(npgsqlModel);
    }

    [Fact(DisplayName = "C2: both-provider models contain the same entity types")]
    public void BothModels_ContainSameEntityTypes()
    {
        var sqliteModel = BuildSqliteModel();
        var npgsqlModel = BuildNpgsqlModel();

        // Compare by CLR type FullName — stable across providers.
        var sqliteTypes = sqliteModel.GetEntityTypes()
            .Select(e => e.ClrType.FullName!)
            .Order()
            .ToList();

        var npgsqlTypes = npgsqlModel.GetEntityTypes()
            .Select(e => e.ClrType.FullName!)
            .Order()
            .ToList();

        Assert.Equal(npgsqlTypes, sqliteTypes);
    }

    [Fact(DisplayName = "C2: both-provider models contain the same columns per entity type")]
    public void BothModels_ContainSameColumnsPerEntityType()
    {
        var sqliteModel = BuildSqliteModel();
        var npgsqlModel = BuildNpgsqlModel();

        var drifts = new List<string>();

        foreach (var npgsqlEntity in npgsqlModel.GetEntityTypes())
        {
            var sqliteEntity = sqliteModel.FindEntityType(npgsqlEntity.ClrType);
            if (sqliteEntity is null)
            {
                drifts.Add($"{npgsqlEntity.ClrType.Name}: entity missing from SQLite model");
                continue;
            }

            // Use property CLR name (stable across providers) to detect added/missing properties.
            var npgsqlCols = npgsqlEntity.GetProperties()
                .Select(p => p.Name)
                .Order()
                .ToList();

            var sqliteCols = sqliteEntity.GetProperties()
                .Select(p => p.Name)
                .Order()
                .ToList();

            if (!npgsqlCols.SequenceEqual(sqliteCols))
            {
                drifts.Add(
                    $"{npgsqlEntity.ClrType.Name}: property set differs.\n" +
                    $"  Npgsql:  {string.Join(", ", npgsqlCols)}\n" +
                    $"  SQLite:  {string.Join(", ", sqliteCols)}");
            }
        }

        if (drifts.Count > 0)
        {
            throw new InvalidOperationException(
                $"C2 column-drift detected ({drifts.Count} entities):\n\n" +
                string.Join("\n\n", drifts));
        }
    }

    [Fact(DisplayName = "C2: SQLite post-config sweep rewrites jsonb → TEXT")]
    public void SqliteModel_JsonbColumnsAreText()
    {
        var sqliteModel = BuildSqliteModel();
        var npgsqlModel = BuildNpgsqlModel();

        var violations = new List<string>();

        // Every jsonb column in the Npgsql model must be TEXT in the SQLite model.
        foreach (var npgsqlEntity in npgsqlModel.GetEntityTypes())
        {
            var sqliteEntity = sqliteModel.FindEntityType(npgsqlEntity.ClrType);
            if (sqliteEntity is null) continue;

            foreach (var npgsqlProp in npgsqlEntity.GetProperties())
            {
                if (!"jsonb".Equals(npgsqlProp.GetColumnType(), StringComparison.OrdinalIgnoreCase))
                    continue;

                var sqliteProp = sqliteEntity.FindProperty(npgsqlProp.Name);
                var sqliteColType = sqliteProp?.GetColumnType();

                if (!"TEXT".Equals(sqliteColType, StringComparison.OrdinalIgnoreCase))
                {
                    violations.Add(
                        $"{npgsqlEntity.ClrType.Name}.{npgsqlProp.Name}: " +
                        $"Npgsql=jsonb → SQLite={sqliteColType ?? "(null)"} (expected TEXT)");
                }
            }
        }

        if (violations.Count > 0)
        {
            throw new InvalidOperationException(
                $"C2 jsonb→TEXT sweep failed ({violations.Count} columns):\n" +
                string.Join("\n", violations));
        }
    }

    /// <summary>
    /// C2 bytea→BLOB sweep over the module-owned bytea columns.
    /// </summary>
    /// <remarks>
    /// Until T-521 no shared entity module owned a <c>HasColumnType("bytea")</c> column, so this
    /// assertion iterated an empty set and was annotated forward-coverage (.NET-architect spot-check,
    /// 2026-06-13, condition 1). T-521/content-store-bookkeeping-in-node-model adds the first eight:
    /// <c>WrappedDataKey</c>, <c>WrapNonce</c>, <c>WrapTag</c> and <c>NoncePrefix</c> on each of
    /// <c>content_store_staged</c> and <c>content_store_items</c> (ADR 0114 decision 1). The explicit
    /// count below keeps the set from silently going back to empty.
    /// </remarks>
    [Fact(DisplayName = "C2: SQLite post-config sweep rewrites bytea → BLOB")]
    public void SqliteModel_ByteaColumnsAreBlob()
    {
        var sqliteModel = BuildSqliteModel();
        var npgsqlModel = BuildNpgsqlModel();

        var violations = new List<string>();
        var byteaColumnsObserved = 0;

        // Every bytea column in the Npgsql model must be BLOB in the SQLite model.
        foreach (var npgsqlEntity in npgsqlModel.GetEntityTypes())
        {
            var sqliteEntity = sqliteModel.FindEntityType(npgsqlEntity.ClrType);
            if (sqliteEntity is null) continue;

            foreach (var npgsqlProp in npgsqlEntity.GetProperties())
            {
                if (!"bytea".Equals(npgsqlProp.GetColumnType(), StringComparison.OrdinalIgnoreCase))
                    continue;

                byteaColumnsObserved++;

                var sqliteProp = sqliteEntity.FindProperty(npgsqlProp.Name);
                var sqliteColType = sqliteProp?.GetColumnType();

                if (!"BLOB".Equals(sqliteColType, StringComparison.OrdinalIgnoreCase))
                {
                    violations.Add(
                        $"{npgsqlEntity.ClrType.Name}.{npgsqlProp.Name}: " +
                        $"Npgsql=bytea → SQLite={sqliteColType ?? "(null)"} (expected BLOB)");
                }
            }
        }

        if (violations.Count > 0)
        {
            throw new InvalidOperationException(
                $"C2 bytea→BLOB sweep failed ({violations.Count} columns):\n" +
                string.Join("\n", violations));
        }

        // The content store's two item tables each own four: the wrapped key, its nonce and tag, and the nonce prefix.
        Assert.Equal(8, byteaColumnsObserved);
    }

    [Fact(DisplayName = "C2: SQLite model has no PG-quoted filter predicates")]
    public void SqliteModel_HasNoPgQuotedIndexFilters()
    {
        var sqliteModel = BuildSqliteModel();

        var violations = new List<string>();

        foreach (var entityType in sqliteModel.GetEntityTypes())
        {
            foreach (var index in entityType.GetIndexes())
            {
                var filter = index.GetFilter();
                if (filter is not null && filter.Contains('"'))
                {
                    violations.Add(
                        $"{entityType.ClrType.Name} index {index.GetDatabaseName()}: " +
                        $"PG-quoted filter not stripped: {filter}");
                }
            }
        }

        if (violations.Count > 0)
        {
            throw new InvalidOperationException(
                $"C2 PG-quoted index filter found on SQLite model ({violations.Count}):\n" +
                string.Join("\n", violations));
        }
    }

    [Fact(DisplayName = "C2: payment reversal uniqueness filter is provider-consistent")]
    public void PaymentReversalUniqueIndex_FilterMatchesProvider()
    {
        const string indexName = "ux_payment_applications_tenant_reverses";
        const string npgsqlFilter = "\"ReversesApplicationId\" IS NOT NULL";

        var sqliteIndex = BuildSqliteModel()
            .FindEntityType(typeof(PaymentApplication))!
            .GetIndexes()
            .Single(index => index.GetDatabaseName() == indexName);
        var npgsqlIndex = BuildNpgsqlModel()
            .FindEntityType(typeof(PaymentApplication))!
            .GetIndexes()
            .Single(index => index.GetDatabaseName() == indexName);

        Assert.Null(sqliteIndex.GetFilter());
        Assert.Equal(npgsqlFilter, npgsqlIndex.GetFilter());
    }

    // T-521/epoch-key-store-proofs acceptance 2. Oracle: the epoch-key-store slice's schema clause as literals: EpochId is a
    // required uuid on the Npgsql model, and both item tables carry a (TenantId, EpochId) index on both providers. The PostgreSQL
    // migration set is open work under T-456 (ADR 0105 decision 4), so the Npgsql side is checked on the model.
    // Named mutation: removing `entity.HasIndex(row => new { row.TenantId, row.EpochId })` from ContentStoreEntityModule.cs:159
    // (ContentItemRow; line 151 before T-1353 added StagingPrincipal) makes this test fail.
    [Fact(DisplayName = "C2: Epoch_clause_2 content-store EpochId is a required uuid with its tenant index on both providers")]
    public void Epoch_clause_2_ContentStoreEpochId_IsMappedAndIndexedOnBothProviders()
    {
        var sqliteModel = BuildSqliteModel();
        var npgsqlModel = BuildNpgsqlModel();

        foreach (var (type, table) in new[] { (typeof(ContentItemRow), "content_store_items"), (typeof(ContentStagedRow), "content_store_staged") })
        {
            foreach (var model in new[] { sqliteModel, npgsqlModel })
            {
                var entity = model.FindEntityType(type)!;
                Assert.NotNull(entity.FindProperty("EpochId"));
                Assert.Contains(entity.GetIndexes(), index =>
                    index.Properties.Select(property => property.Name).SequenceEqual(new[] { "TenantId", "EpochId" }));
            }

            var column = npgsqlModel.GetRelationalModel().Tables.Single(candidate => candidate.Name == table).FindColumn("EpochId")!;
            Assert.Equal("uuid", column.StoreType);
            Assert.False(column.IsNullable);
        }
    }

    // Oracle: the tables, keys and indexes the content-store migrations create (20261106000000_AddContentStoreBookkeeping and
    // 20261108000000_AddContentStoreEpochs), written as literals. The model the epoch clause extends must map every content-store
    // row to them on both providers, or the next generated migration would differ from the shipped ones.
    [Fact(DisplayName = "C2: Epoch_clause_2 every content-store row maps to its migrated table, key and indexes on both providers")]
    public void Epoch_clause_2_ContentStoreRows_MapToTheirMigratedTablesKeysAndIndexes_OnBothProviders()
    {
        var expected = new (Type Row, string Table, string[] Key, string[] Indexes)[]
        {
            (typeof(ContentItemRow), "content_store_items", ["ItemKey"], ["TenantId,ContentId unique", "TenantId,EpochId"]),
            (typeof(ContentStagedRow), "content_store_staged", ["ItemKey"], ["CreatedUtcTicks", "TenantId,EpochId"]),
            (typeof(ContentOwnerRow), "content_store_owners", ["Id"], ["ItemKey"]),
            (typeof(ContentQuotaRow), "content_store_quota", ["TenantId", "TenantGrain", "Record"], []),
            (typeof(ContentReclamationRow), "content_store_reclamations", ["Id"], []),
            (typeof(ContentIntegrityRow), "content_store_integrity", ["TenantId", "ItemKey"], []),
            (typeof(ContentEpochRow), "content_store_epochs", ["TenantId", "EpochId"], []),
            (typeof(ContentOperationRow), "content_store_operations", ["IdempotencyKey"], []),
        };

        foreach (var model in new[] { BuildSqliteModel(), BuildNpgsqlModel() })
        {
            foreach (var (row, table, key, indexes) in expected)
            {
                var entity = model.FindEntityType(row);
                Assert.True(entity is not null, $"{row.Name} is not in the model.");
                Assert.Equal(table, entity.GetTableName());
                Assert.Equal(key, entity.FindPrimaryKey()!.Properties.Select(property => property.Name).ToArray());
                Assert.Equal(indexes.Order(StringComparer.Ordinal), entity.GetIndexes()
                    .Select(index => string.Join(",", index.Properties.Select(property => property.Name)) + (index.IsUnique ? " unique" : ""))
                    .Order(StringComparer.Ordinal));
            }
        }
    }

    // Oracle: the .NET argument-validation guideline (CA1062) — a null model builder is the caller's error, named as such.
    [Fact(DisplayName = "C2: Epoch_clause_2 the content-store module refuses a null model builder")]
    public void Epoch_clause_2_ContentStoreModule_RefusesANullModelBuilder()
    {
        var thrown = Assert.Throws<ArgumentNullException>(() => new ContentStoreEntityModule().Configure(null!));
        Assert.Equal("modelBuilder", thrown.ParamName);
    }

    // ── Npgsql probe context ───────────────────────────────────────────────

    /// <summary>
    /// Minimal DbContext for Npgsql model-build. Does NOT reference SQLite.
    /// Accepts the same <see cref="IHarborlineEntityModule"/> set as
    /// <see cref="LocalNodeDbContext"/> but skips the SQLite post-config sweep.
    /// </summary>
    private sealed class NpgsqlProbeContext : DbContext
    {
        private readonly IEnumerable<IHarborlineEntityModule> _modules;

        public NpgsqlProbeContext(
            DbContextOptions<NpgsqlProbeContext> options,
            IEnumerable<IHarborlineEntityModule> modules) : base(options)
        {
            _modules = modules;
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            // Apply every module — same as SignalBridgeDbContext, no sweep.
            foreach (var module in _modules)
            {
                module.Configure(modelBuilder);
            }
        }
    }
}
