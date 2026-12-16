namespace Harborline.Api.LocalNodeHost.Tests.ArchTests;

internal static class DurableWriteSemanticScanInventory
{
    internal readonly record struct Row(string Path, int Count, string Disposition, string Rationale);

    internal static IReadOnlyList<Row> Reviewed { get; } = Array.AsReadOnly<Row>(
    [
        new("apps/local-node-host/Data/Comms/DmContentSeal.cs", 1, "n/a", "AAD assembly helper writes to its caller's in-memory buffer."),
        new("apps/local-node-host/Data/ContentStore/NodeContentByteStore.cs", 9, "existing", "S04/H13: staged and committed content bytes, including cleanup."),
        new("apps/local-node-host/Data/ContentStore/NodeContentEpochKeyStore.cs", 6, "existing", "S05/H13: epoch and current-key durable file lifecycle."),
        new("apps/local-node-host/Data/ContentStore/NodeContentKeyRotation.cs", 2, "existing", "S06/H13: durable rotation marker lifecycle."),
        new("apps/local-node-host/Data/Governance/FileTenantConsentStore.cs", 2, "existing", "S01/H53: tenant consent authority state."),
        new("apps/local-node-host/Data/Governance/FileTenantGovernanceStateStore.cs", 2, "existing", "S02: phase-only setup progression; not consent or unlock authority."),
        new("apps/local-node-host/Data/Identity/NodeRunLock.cs", 1, "n/a", "Process liveness lock, not a durable user or authority record."),
        new("apps/local-node-host/Data/Identity/TenantMembershipAuthorityStore.cs", 1, "existing", "S03: tenant membership authority mutation."),
        new("apps/local-node-host/Health/NodeMutationIdempotency.cs", 2, "n/a", "Captured response and reply bytes go to the HTTP response stream."),
        new("packages/foundation-localfirst/Encryption/WindowsDpapiKeystore.cs", 3, "handback", "W01: local key-store file writes, removals and renames."),
        new("packages/foundation-localfirst/Installation/FileInstallFootprintProvider.cs", 2, "handback", "W02: stable installation footprint persistence."),
        new("packages/foundation-localfirst/Installation/FileInstallIdentityProvider.cs", 4, "handback", "W02: durable installation identity and temporary file lifecycle."),
        new("packages/foundation-recovery/LegalHold/FileSystemLegalHoldStore.cs", 1, "handback", "W03: append to the retained legal hold journal."),
        new("packages/foundation-recovery/RecoveryCoordinator.cs", 2, "n/a", "Event-signing input formatting writes to an in-memory buffer."),
        new("packages/foundation-recovery/TenantKey/FileSystemTenantKeyStore.cs", 7, "handback", "W04: wrapped tenant key persistence, promotion and cleanup."),
        new("packages/foundation-recovery/TenantKey/InMemoryTenantKeyStore.cs", 1, "n/a", "Async wrapper calls the in-memory dictionary-only synchronous create."),
        new("packages/foundation-recovery/TenantKey/StoredTenantKeyProvider.cs", 6, "handback", "W04/S07: stored tenant key creation and scoped removal through the port."),
        new("packages/foundation-transport/Mdns/TcpDuplexStream.cs", 1, "n/a", "TCP transport egress only."),
        new("packages/foundation-transport/Relay/WebSocketDuplexStream.cs", 1, "n/a", "WebSocket transport egress only."),
        new("packages/foundation/Blobs/FileSystemBlobStore.cs", 11, "handback", "W05: content-addressed blob writes and tombstones."),
        new("packages/kernel-event-bus/FileBackedEventLog.cs", 11, "handback", "W06: event journal, checkpoint replacement and truncated-tail repair."),
        new("packages/kernel-runtime/Teams/TeamStoreActivator.cs", 3, "handback", "W07: team encrypted-store open/create and key rotation."),
        new("packages/kernel-security/Keys/KeystoreRootSeedProvider.cs", 5, "handback", "W01: root seed persistence and legacy slot relocation."),
        new("packages/kernel-security/Keys/RoleKeyManager.cs", 1, "handback", "W01: role-key slot persistence through the key-store port."),
        new("packages/kernel-sync/Protocol/StreamSyncDaemonConnection.cs", 2, "n/a", "Writes framed messages to the sync connection, not durable records."),
        new("packages/kernel-sync/Protocol/UnixSocketSyncDaemonTransport.cs", 2, "n/a", "Deletes the socket endpoint during startup or shutdown."),
        new("packages/kernel-sync/Restore/PublishedPositionStore.cs", 3, "handback", "W08: persisted sync publication position and atomic replacement."),
    ]);
}
