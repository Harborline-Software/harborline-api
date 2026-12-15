using Harborline.Api.Foundation.Assets.Common;
using Harborline.Api.Foundation.Authorization;
using Harborline.Api.Foundation.Crypto;
using Harborline.Api.Foundation.Definitions;
using Harborline.Api.Foundation.Packs.Install;
using Harborline.Api.Foundation.Packs.Install.Admission;
using Harborline.Api.Foundation.Packs.Install.Audit;
using Harborline.Api.Foundation.Packs.Install.Trust;
using Harborline.Api.Foundation.Packs.Model;
using Harborline.Api.Foundation.Packs.Serialization;
using Harborline.Api.Foundation.Packs.Trust;
using Harborline.Api.Foundation.Packs.Verify;
using Xunit.Abstractions;

namespace Harborline.Api.LocalNodeHost.Tests.Packs;

[Collection(PackProjectionBarrierCollection.Name)]
public sealed class PackDeactivationLeaseTests
{
    private static readonly TenantId Tenant = new("aaaaaaaa-0000-0000-0000-000000000980");
    private static readonly DateTimeOffset Now = new(2026, 10, 1, 12, 0, 0, TimeSpan.Zero);
    private const string BaseKey = "test.base";
    private const string Dependent = "test.dependent";
    private const string Version = "1.0.0";
    private readonly InMemoryPackInstallStore store = new();
    private readonly PackInstallContext context = new(Tenant, new InMemoryPackTrustStore([]),
        PackRevocationList.Empty, AdmittedInstant.FromRecordedAct(Now), TimeSpan.FromHours(1), Principal: "test-operator");

    private readonly ITestOutputHelper output;

    public PackDeactivationLeaseTests(ITestOutputHelper output)
    {
        this.output = output;
        PlatformPackTestPreload.Activate(store, Tenant);
        Seed(BaseKey, PlatformPackTestPreload.PackKey, PlatformPackTestPreload.Version);
        store.Activate(Tenant, BaseKey, Version);
        Seed(Dependent, BaseKey, Version);
        Check(PackLifecycleState.Active, PackLifecycleState.Draft);
    }

    private void Seed(string key, string dependency, string pin) =>
        store.Commit(new PackInstallTransaction(Tenant,
            new InstalledPack(key, Version, PackScopeTier.Horizontal, PackLifecycleState.Draft, [],
                new Dictionary<string, int>(), Now, PrincipalId.FromBytes(new byte[PrincipalId.LengthInBytes]), 1,
                TrustScope.OwnRoster, [new PackDependencyRef(dependency, pin)]),
            new PackInstallWatermark(key, Version, new Dictionary<string, int>()), []));

    private void Check(PackLifecycleState basis, PackLifecycleState dependent)
    {
        var actualBase = store.GetVersion(Tenant, BaseKey, Version)?.Lifecycle;
        var actualDependent = store.GetVersion(Tenant, Dependent, Version)?.Lifecycle;
        output.WriteLine($"Base {actualBase}, dependent {actualDependent}");
        Assert.Equal(basis, actualBase);
        Assert.Equal(dependent, actualDependent);
    }

    private PackInstaller Installer(Probe probe) => new(new PackVerifier(new Ed25519Verifier(), new PackFileCodec()),
        store, store, probe, new WorkflowRefusingPackContentAdmission(), probe, TestAuthorization.AllowGate());

    private static Task<T> Worker<T>(Func<Task<T>> work)
    {
        using (ExecutionContext.SuppressFlow())
            return Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();
    }

    [Fact]
    public async Task Uncontended_dependent_acquires_writer_and_activates()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var release = new ManualResetEventSlim(true);
        var probe = new Probe(store, release, deadline.Token);
        var result = await Worker(() => Installer(probe).ActivateAsync(context, Dependent, Version, deadline.Token))
            .WaitAsync(deadline.Token);
        Assert.True(result.Activated, result.Detail);
        output.WriteLine(string.Join(" > ", probe.Order));
        Assert.Equal(["prepared", "activated"], probe.Order.ToArray());
        Check(PackLifecycleState.Active, PackLifecycleState.Active);
    }

    [Fact]
    public async Task Dependent_writer_waits_until_deactivation_has_written_the_pointer()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var release = new ManualResetEventSlim();
        var probe = new Probe(store, release, deadline.Token);
        var installer = Installer(probe);
        var deactivation = Worker(() => installer.DeactivateAsync(context, BaseKey, Version, deadline.Token));
        Task<PackActivationOutcome>? activation = null;
        try
        {
            await probe.Paused.Task.WaitAsync(deadline.Token);
            activation = Worker(() => installer.ActivateAsync(context, Dependent, Version, deadline.Token));
            Assert.True(await Task.WhenAny(probe.Prepared.Task, Task.Delay(TimeSpan.FromSeconds(5), deadline.Token)) == probe.Prepared.Task,
                "Missing activation commit observation");
            var thread = await probe.Prepared.Task;
            Assert.True(SpinWait.SpinUntil(() => (thread.ThreadState & ThreadState.WaitSleepJoin) != 0,
                TimeSpan.FromSeconds(5)));
            Assert.False(activation.IsCompleted);
            probe.Order.Enqueue("waiting");
            release.Set();
            var result = await deactivation.WaitAsync(deadline.Token);
            Assert.True(result.Deactivated, result.Error);
            var refused = await activation.WaitAsync(deadline.Token);
            output.WriteLine(string.Join(" > ", probe.Order));
            output.WriteLine($"{refused.Error} {refused.Detail}");
            Assert.False(refused.Activated);
            Assert.Equal("pack.install.activate.dependency_inactive", refused.Error);
            Assert.Contains("'test.dependent > test.base'", refused.Detail, StringComparison.Ordinal);
            Assert.Equal(["paused", "prepared", "waiting", "written"], probe.Order.ToArray());
            Check(PackLifecycleState.Inactive, PackLifecycleState.Draft);
        }
        finally
        {
            release.Set();
            await deadline.CancelAsync();
            var cleanup = Task.WhenAll(deactivation, activation ?? Task.CompletedTask);
            Assert.Same(cleanup, await Task.WhenAny(cleanup, Task.Delay(TimeSpan.FromSeconds(5))));
            await cleanup.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        }
    }

    private sealed class Probe(IPackProjectionAdmissionStore inner, ManualResetEventSlim release, CancellationToken deadline)
        : IPackProjectionAdmissionStore, IPackInstallAudit, IPackProjectionParticipant
    {
        public void StageProjection(PackProjectionTransaction transaction) => transaction.Enlist(inner);
        private readonly InMemoryPackInstallAudit audit = new();
        public TaskCompletionSource Paused { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<Thread> Prepared { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public System.Collections.Concurrent.ConcurrentQueue<string> Order { get; } = new();

        public void DeactivateAndRecordProjectionAdmission(TenantId tenant, string key, string version, PackProjectionAdmission admission)
        {
            Order.Enqueue("paused");
            Paused.SetResult();
            release.Wait(deadline);
            inner.DeactivateAndRecordProjectionAdmission(tenant, key, version, admission);
            Order.Enqueue("written");
        }

        public void ActivateAndRecordProjectionAdmission(TenantId tenant, string key, string version, PackProjectionAdmission admission)
        {
            inner.ActivateAndRecordProjectionAdmission(tenant, key, version, admission);
            Order.Enqueue("activated");
        }

        public IReadOnlyList<PackProjectionAdmission> ListIncompleteProjectionAdmissions() => inner.ListIncompleteProjectionAdmissions();
        public void MarkProjectionCompleted(Guid id) => inner.MarkProjectionCompleted(id);
        // The installer constructs the write transaction immediately after this synchronous callback.
        public ValueTask PrepareAuthorizedAsync(PackInstallAuditEntry entry, AuthorizationDecision decision, CancellationToken ct = default)
        {
            if (entry.Action == PackInstallAuditAction.Activated)
            {
                Order.Enqueue("prepared");
                Prepared.SetResult(Thread.CurrentThread);
            }
            return ValueTask.CompletedTask;
        }

        public void Append(PackInstallAuditEntry entry) => audit.Append(entry);
        public void AppendAuthorized(PackInstallAuditEntry entry, AuthorizationDecision decision) => audit.AppendAuthorized(entry, decision);
        public IReadOnlyList<PackInstallAuditEntry> Query(TenantId tenant) => audit.Query(tenant);
    }
}
