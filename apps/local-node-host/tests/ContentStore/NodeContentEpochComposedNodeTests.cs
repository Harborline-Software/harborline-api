using System.Security.Cryptography;
using System.Text;
using Harborline.Api.Foundation.Authorization;
using Harborline.Api.Foundation.Crypto;
using Harborline.Api.Foundation.IdentityAtlas;
using Harborline.Api.Foundation.Recovery.Erasure;
using Harborline.Api.Foundation.Recovery.TenantKey;
using Harborline.Api.Kernel.Audit;
using Harborline.Api.Kernel.Security.Keys;
using Harborline.Api.Kernel.Sync.Application;
using Harborline.Api.Kernel.Sync.Identity;
using Harborline.Api.Kernel.Sync.Restore;
using Harborline.Api.LocalNodeHost.BackupRestore;
using Harborline.Api.LocalNodeHost.Data;
using Harborline.Api.LocalNodeHost.Data.ContentStore;
using Harborline.Api.LocalNodeHost.Data.HomeEpoch;
using Harborline.Api.LocalNodeHost.Data.Roster;
using Harborline.Api.LocalNodeHost.Health;
using Harborline.Api.LocalNodeHost.Tests.Authorization;
using Harborline.Foundation.Assets.Common;
using Harborline.Foundation.ContentStore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Xunit.Abstractions;

namespace Harborline.Api.LocalNodeHost.Tests.ContentStore;

// T-521/epoch-key-store-proofs acceptance 3, 4 and 5, on the real Program wiring. Only the at-rest hierarchy root and the
// version-1 provider are replaced (and, for the re-host, the ports the composed re-host test replaces); the content store's
// storage, the stored-key store, the rotation and the delta router are the composed ones.
// Oracles: ADR 0116 decision 4 (the content store's key is the version-2 stored key, so no version-1 key is ever asked for)
// and decision 6 (no epoch key leaves the node through sync or re-host). The needles are the epoch's wrapped key in the
// encodings a payload could carry (raw, Base64, upper and lower hex) and the bytes of each .epoch file, read from disk.
[Collection("Node content store")]
public sealed class NodeContentEpochComposedNodeTests(ITestOutputHelper output)
{
    private static readonly byte[] HierarchyRoot = Enumerable.Repeat((byte)0x61, 32).ToArray();
    private static readonly ContentReadContext Reader = new("trace", "operation", "tenant-opaque", "principal.reader");

    [Fact]
    public async Task Epoch_clause_1_the_composed_node_never_asks_the_version_1_provider_across_put_commit_read_and_rotation()
    {
        var run = await RunSourceNodeAsync();

        Assert.Equal(new[] { "first", "second" }, run.ReadsBefore);
        Assert.Equal(new[] { "first", "second" }, run.ReadsAfter);
        Assert.NotEqual(run.FirstEpoch, run.CurrentEpoch);
        Assert.Equal(0, run.LegacyCalls);
    }

    [Fact]
    public async Task Epoch_clause_6_no_outbound_sync_payload_of_the_composed_node_holds_an_epoch_key()
    {
        var run = await RunSourceNodeAsync();

        AssertPayloadsCanHoldANeedle(run);
        Assert.Equal(2, run.EpochFiles);
        foreach (var (documentId, payload) in run.Payloads) output.WriteLine($"payload {documentId}: {payload.Length} bytes, {run.Needles.Count} needles");
        foreach (var (documentId, payload) in run.Payloads)
        {
            foreach (var needle in run.Needles) Assert.True(payload.AsSpan().IndexOf(needle) < 0, $"Payload of '{documentId}' holds an epoch key.");
        }
    }

    [Fact]
    public async Task Epoch_clause_6_a_rehost_into_a_fresh_directory_carries_no_epoch_key()
    {
        var run = await RunSourceNodeAsync();
        AssertPayloadsCanHoldANeedle(run);
        Assert.Equal(2, run.EpochFiles);
        var documents = run.Payloads.Select(pair => new CanonicalReplicaDocument(pair.Key, pair.Value,
            Convert.ToHexStringLower(SHA256.HashData(pair.Value)))).ToArray();
        Assert.NotEmpty(documents);
        var replacement = Path.Combine(Path.GetTempPath(), $"epoch-rehost-{Guid.NewGuid():N}");
        var ports = new RestorePorts(documents);
        var at = DateTimeOffset.Parse("2026-09-08T04:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        IReadOnlyList<CanonicalReplicaDocument> restored = [];
        try
        {
            await Assert.ThrowsAsync<ProbeComplete>(() => global::LocalNodeHostComposition.RunAsync(
                ["--LocalNode:RootSeedHex=" + new string('3', 64), "--urls=http://127.0.0.1:7330"],
                sessionTokenOverride: "epoch-rehost-probe", dataDirectory: replacement,
                installFootprintRootOverride: replacement,
                kernelClock: new MutableClock(at),
                finalServiceRegistration: services =>
                {
                    services.Replace(ServiceDescriptor.Singleton<IRootSeedRestorer>(ports));
                    services.Replace(ServiceDescriptor.Singleton<IHomeEpochStore>(ports));
                    services.Replace(ServiceDescriptor.Singleton(TestAuthorization.Gate(true)));
                    services.Replace(ServiceDescriptor.Singleton(sp => new AuthorizationRefusalAudit(new InMemoryAuditTrail(),
                        sp.GetRequiredService<IOperationSigner>(), NullLogger<AuthorizationRefusalAudit>.Instance)));
                },
                finalServiceProviderProbe: (services, factory) =>
                {
                    var provider = factory.CreateServiceProvider(factory.CreateBuilder(services));
                    try { restored = RestoreAsync(provider, run.Tenant, ports, at).GetAwaiter().GetResult(); }
                    finally { Release(provider); }
                    throw new ProbeComplete();
                }));

            Assert.Equal(documents.Length, restored.Count);
            Assert.All(restored, document => Assert.True(document.Snapshot.Length > 0, $"Re-hosted '{document.DocumentId}' is empty."));
            Assert.Equal(new[] { "recover", "seed", "holders", "promotion", "epoch" }, ports.Calls);
            foreach (var document in restored)
            {
                foreach (var needle in run.Needles) Assert.True(document.Snapshot.AsSpan().IndexOf(needle) < 0, $"Re-hosted '{document.DocumentId}' holds an epoch key.");
            }
            // The replacement directory must exist, or the search below would find nothing for the wrong reason.
            Assert.True(Directory.Exists(replacement), "The replacement node wrote nothing to its data directory.");
            Assert.Empty(Directory.EnumerateFileSystemEntries(replacement, "content-epochs", SearchOption.AllDirectories));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(replacement)) Directory.Delete(replacement, true);
        }
    }

    // Non-vacuity for the absence checks: the router registers documents, every registered document encodes a non-empty payload,
    // and at least one payload is long enough to hold the shortest needle.
    private static void AssertPayloadsCanHoldANeedle(SourceRun run)
    {
        Assert.NotEmpty(run.RegisteredDocumentIds);
        Assert.Equal(run.RegisteredDocumentIds.Order(StringComparer.Ordinal), run.Payloads.Keys.Order(StringComparer.Ordinal));
        Assert.All(run.Payloads, pair => Assert.True(pair.Value.Length > 0, $"Payload of '{pair.Key}' is empty."));
        var shortest = run.Needles.Min(needle => needle.Length);
        Assert.Contains(run.Payloads.Values, payload => payload.Length >= shortest);
    }

    private static async Task<IReadOnlyList<CanonicalReplicaDocument>> RestoreAsync(IServiceProvider provider, string tenant, RestorePorts ports, DateTimeOffset at)
    {
        await provider.GetServices<IHostedService>().OfType<LocalNodeStoreEncryptionGuard>().Single().StartAsync(CancellationToken.None);
        var signer = provider.GetRequiredService<IOperationSigner>();
        await using var db = await provider.GetRequiredService<IDbContextFactory<NodeLocalRosterDbContext>>().CreateDbContextAsync();
        await db.Database.MigrateAsync();
        var roster = MemberRoster.Genesis(Guid.Parse(tenant), "founder", signer, new Ed25519Verifier(), at.AddHours(-1), Guid.NewGuid());
        db.RosterRecords.AddRange(roster.EnumerateAdmissions().Select(a =>
            NodeRosterRecord.FromCrdtState(RosterRecordCrdtState.FromAdmission(a).AttestReceipt(signer, "founder", a.Admission.IssuedAt))));
        await db.SaveChangesAsync();
        var identity = new NodeIdentity("replacement", KeyPair.Generate().PrincipalId.AsSpan().ToArray(), []);
        var grant = await provider.GetRequiredService<IRosterRehostGrantProvider>().ObtainAsync(tenant, "old", identity, ["trustee"]);
        var caller = new Harborline.Api.Foundation.Assets.Common.ActorId(signer.IssuerId.ToBase64Url());
        var result = await provider.GetRequiredService<NodeRehostService>().RestoreAsync(
            new NodeRehostRequest(tenant, "old", caller, grant), new NodeRehostSession(identity, ports, ports, ports));
        return result.Documents;
    }

    // Composes the node at fresh directories, commits two items, reads them, runs one composed rotation, reads them again, and
    // collects every registered doctype's full outbound delta together with the needles of both epochs.
    private static async Task<SourceRun> RunSourceNodeAsync()
    {
        var scratch = Path.Combine(Path.GetTempPath(), $"epoch-composed-{Guid.NewGuid():N}");
        var footprintRoot = Path.Combine(scratch, "footprint");
        var tenantKeys = Path.Combine(footprintRoot, OperatingSystem.IsLinux() ? "local-node" : "LocalNode", "tenant-keys");
        var tenantId = Guid.NewGuid().ToString("D");
        var clock = new MutableClock(new DateTimeOffset(2026, 11, 6, 12, 0, 0, TimeSpan.Zero));
        var legacy = new CountingLegacyKeys();
        SourceRun? run = null;
        try
        {
            await Assert.ThrowsAsync<ProbeComplete>(() => global::LocalNodeHostComposition.RunAsync(
                ["--LocalNode:RootSeedHex=" + new string('2', 64), "--urls=http://127.0.0.1:7330"],
                sessionTokenOverride: "epoch-composed-probe", dataDirectory: Path.Combine(scratch, "data"),
                installFootprintRootOverride: footprintRoot,
                kernelClock: clock,
                finalServiceRegistration: services =>
                {
                    services.RemoveAll<IStoredTenantKeyStore>();
                    services.RemoveAll<StoredTenantKeyProvider>();
                    services.RemoveAll<ITenantKeyProvider>();
                    services.RemoveAll<ITenantKeyDestroyer>();
                    services.RemoveAll<IVersionedTenantKeyProvider>();
                    services.ConfigureStoredTenantKeys(tenantKeys, HierarchyRoot, legacy);
                },
                finalServiceProviderProbe: (services, factory) =>
                {
                    var provider = factory.CreateServiceProvider(factory.CreateBuilder(services));
                    try { run = ExerciseAsync(provider).GetAwaiter().GetResult(); }
                    finally { Release(provider); }
                    throw new ProbeComplete();
                }));
            return run!;
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(scratch)) Directory.Delete(scratch, true);
        }

        async Task<SourceRun> ExerciseAsync(IServiceProvider provider)
        {
            Assert.Same(clock, provider.GetRequiredService<TimeProvider>());
            var hosted = provider.GetServices<IHostedService>().ToArray();
            await hosted.OfType<LocalNodeStoreEncryptionGuard>().Single().StartAsync(CancellationToken.None);

            var tenant = new TenantId(tenantId);
            var storage = provider.GetRequiredService<NodeContentStoreStorage>();
            var store = new InMemoryContentStore(new(300_000, 600_000, 600_000, TimeSpan.FromMinutes(1)),
                provider.GetRequiredService<ITenantContentKeyProvider>(), provider.GetRequiredService<TimeProvider>(),
                provider.GetRequiredService<IContentStoreStorage>());
            var first = await Commit(store, tenant, "first", "one");
            var second = await Commit(store, tenant, "second", "two");
            var readsBefore = new[] { await ReadText(store, tenant, first), await ReadText(store, tenant, second) };

            var firstEpoch = (await storage.Epochs.GetCurrentAsync(tenant))!;
            var epochDirectory = Path.Combine(tenantKeys, "content-epochs", Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(tenantId))));
            File.SetLastWriteTimeUtc(Path.Combine(epochDirectory, firstEpoch.EpochId.ToString("N") + ".epoch"), clock.GetUtcNow().UtcDateTime);
            clock.Advance(TimeSpan.FromDays(90));
            await provider.GetRequiredService<NodeContentKeyRotation>().RunAsync(tenant, store, () => Write("sys.scheduler"));
            var current = (await storage.Epochs.GetCurrentAsync(tenant))!;
            var retired = (await storage.Epochs.GetAsync(tenant, firstEpoch.EpochId))!;
            var readsAfter = new[] { await ReadText(store, tenant, first), await ReadText(store, tenant, second) };

            var epochFiles = Directory.EnumerateFiles(Path.Combine(tenantKeys, "content-epochs"), "*.epoch", SearchOption.AllDirectories).ToArray();
            Assert.Equal(2, epochFiles.Length);
            var needles = new List<byte[]>();
            foreach (var wrapped in new[] { current.WrappedKey, retired.WrappedKey })
            {
                needles.Add(wrapped);
                needles.Add(Encoding.ASCII.GetBytes(Convert.ToBase64String(wrapped)));
                needles.Add(Encoding.ASCII.GetBytes(Convert.ToHexString(wrapped)));
                needles.Add(Encoding.ASCII.GetBytes(Convert.ToHexStringLower(wrapped)));
            }
            var fileBytes = epochFiles.Select(File.ReadAllBytes).ToArray();
            // Positive control: each epoch file holds one of the two wrapped keys, so the needles are the keys that exist.
            Assert.All(fileBytes, bytes => Assert.True(bytes.AsSpan().IndexOf(current.WrappedKey) >= 0 || bytes.AsSpan().IndexOf(retired.WrappedKey) >= 0));
            needles.AddRange(fileBytes);

            // Cold-start hydration runs after the items are committed and the key rotated, so a hydration that pulled content
            // bookkeeping or an epoch key into a synced projection would show in the payloads below.
            await hosted.OfType<ContactSyncBootstrapHostedService>().Single().StartAsync(CancellationToken.None);
            await hosted.OfType<CommsSyncBootstrapHostedService>().Single().StartAsync(CancellationToken.None);
            await hosted.OfType<RosterSyncBootstrapHostedService>().Single().StartAsync(CancellationToken.None);
            var router = provider.GetRequiredService<IDeltaRouter>();
            var registered = router.RegisteredDocumentIds.ToArray();
            var payloads = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (var documentId in registered)
            {
                if (await router.EncodeOutboundDeltaAsync(documentId, ReadOnlyMemory<byte>.Empty, CancellationToken.None) is { } payload)
                    payloads[documentId] = payload.ToArray();
            }

            return new(tenantId, readsBefore, readsAfter, firstEpoch.EpochId, current.EpochId, legacy.Calls, epochFiles.Length, needles,
                registered, payloads);
        }
    }

    // The started sync projections are only asynchronously disposable, so the container is released the asynchronous way.
    private static void Release(IServiceProvider provider) =>
        Assert.IsAssignableFrom<IAsyncDisposable>(provider).DisposeAsync().AsTask().GetAwaiter().GetResult();

    private static async Task<ContentReference> Commit(InMemoryContentStore store, TenantId tenant, string text, string element)
    {
        var stage = await store.PutAsync(tenant, new MemoryStream(Encoding.UTF8.GetBytes(text)), "text/plain", null, Write());
        return await store.CommitReferenceAsync(tenant, stage, new("record", element), element + ".txt", Write());
    }

    private static async Task<string> ReadText(InMemoryContentStore store, TenantId tenant, ContentReference reference)
    {
        await using var body = (await store.ReadAsync(tenant, reference, true, Reader)).Body;
        using var copy = new MemoryStream();
        await body.CopyToAsync(copy);
        return Encoding.UTF8.GetString(copy.ToArray());
    }

    private static ContentStoreWrite Write(string actor = "principal.writer")
    {
        var id = Guid.NewGuid().ToString("N");
        return new(new("command-" + id, "key-" + id, "fingerprint-" + id), new("audit-" + id, actor, DateTimeOffset.UnixEpoch, ReadOnlyMemory<byte>.Empty), null);
    }

    private sealed record SourceRun(string Tenant, string[] ReadsBefore, string[] ReadsAfter, Guid FirstEpoch, Guid CurrentEpoch,
        int LegacyCalls, int EpochFiles, IReadOnlyList<byte[]> Needles, IReadOnlyList<string> RegisteredDocumentIds,
        IReadOnlyDictionary<string, byte[]> Payloads);

    private sealed class ProbeComplete : Exception;

    private sealed class MutableClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan duration) => _now += duration;
    }

    // The version-1 provider. It counts every call and refuses it, so a test sees the call even if a caller swallows the throw.
    private sealed class CountingLegacyKeys : ITenantKeyProvider
    {
        private int _calls;
        public int Calls => Volatile.Read(ref _calls);

        public Task<ReadOnlyMemory<byte>> DeriveKeyAsync(TenantId tenant, string purpose, CancellationToken ct)
        {
            Interlocked.Increment(ref _calls);
            throw new InvalidOperationException("The content store asked for a version-1 derived key.");
        }

        public Task<ReadOnlyMemory<byte>> DeriveSubjectKeyAsync(TenantId tenant, SubjectId subject, string purpose, ISubjectErasureRegistry erasure, CancellationToken ct)
        {
            Interlocked.Increment(ref _calls);
            throw new InvalidOperationException("The content store asked for a version-1 derived subject key.");
        }
    }

    // The re-host ports the composed re-host test replaces (tests/BackupRestore/NodeRehostCompositionTests.cs), with the
    // canonical holders serving the source node's outbound payloads.
    private sealed class RestorePorts(IReadOnlyList<CanonicalReplicaDocument> documents) : ITrusteeKeyRecovery, IRootSeedRestorer,
        ICanonicalRehostSource, IHomeEpochPromotionAuthority, IHomeEpochStore
    {
        private HomeEpochRecord? _epoch;
        public List<string> Calls { get; } = [];

        public ValueTask<RecoveredNodeKeys> RecoverAsync(string replacementNodeId, CancellationToken ct = default)
        { Calls.Add("recover"); return ValueTask.FromResult(new RecoveredNodeKeys(new byte[32], ["trustee"])); }

        public Task RestoreRootSeedAsync(ReadOnlyMemory<byte> seed, CancellationToken ct)
        { Calls.Add("seed"); return Task.CompletedTask; }

        public ValueTask<IReadOnlyList<CanonicalReplicaDocument>> ReConvergeFromHoldersAsync(RosterSignedRehostGrant grant, CancellationToken ct = default)
        { Calls.Add("holders"); return ValueTask.FromResult(documents); }

        public ValueTask<HomeEpochRecord> AuthorizeRecoveryFailoverAsync(string tenantId, string replacementNodeId, CancellationToken ct = default)
        {
            Calls.Add("promotion");
            return ValueTask.FromResult(new HomeEpochRecord { TenantId = tenantId, HomeDeviceId = replacementNodeId,
                EpochNumber = 2, PreviousEpochNumber = 1, PromotionKind = HomePromotionKind.RecoveryFailover,
                IssuedAt = DateTimeOffset.UnixEpoch, Nonce = Guid.Empty, IssuerId = "issuer", Signature = "signature" });
        }

        public Task<HomeEpochRecord?> GetCurrentEpochAsync(string tenantId, CancellationToken ct = default) => Task.FromResult(_epoch);

        public Task AdvanceAsync(HomeEpochRecord proposed, CancellationToken ct = default)
        { Calls.Add("epoch"); _epoch = proposed; return Task.CompletedTask; }
    }
}
