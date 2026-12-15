# T-519 durable scanner reach

The supplemental semantic inventory inspects the restored host compilation and its checked-out production package graph. It recognizes filesystem writes, write-capable streams and exact encrypted or stored-key interfaces. It does not run the writers. Existing EF and ADO counts, and the reviewed S01–S07 map, remain unchanged.

The exact counts and reviewed dispositions live in `apps/local-node-host/tests/ArchTests/Fixtures/DurableWriteSemanticScanInventory.cs`. This is additional coverage, not acceptance of any write-path migration. A stream without a provably in-memory destination stays visible for classification. Operational and non-durable rows are pinned separately so a new path or count cannot turn into a silent exemption.

## Existing dispositions

Six named file or port rows reuse S01–S06. S07 remains a pinned host adapter: it calls a key provider rather than one of the durable interfaces directly, and its downstream stored-key implementation is now inventoried under W04. Nothing in this change converts an existing gap to executor coverage.

## Proposed handbacks

The following are proposed Control work, not filed tickets or claims of an executor bypass. The next slice should verify the real host caller and authority boundary before making any product change.

| Ref | Paths (see TSV for exact names and counts) | Suggested fixture and outcome |
| --- | --- | --- |
| W01 | WindowsDpapiKeystore, KeystoreRootSeedProvider, RoleKeyManager | Synthetic install namespace and throwaway role: trace first save, reopen, relocation, and removal to the owning key-store receipt without exposing key material. |
| W02 | FileInstallFootprintProvider, FileInstallIdentityProvider | Fresh scratch installation and restart: prove exactly one identity persists, with incomplete staging clean and a repeated initialization preserving identity. |
| W03 | FileSystemLegalHoldStore | Scratch tenant and synthetic hold: prove the owning authorized operation and its durable audit evidence survive reopen together. |
| W04 | FileSystemTenantKeyStore, StoredTenantKeyProvider | Scratch tenant and disposable wrapped-key slots: trace first creation, repeat, and authorized scoped removal to the owner’s durable evidence. Preserve S07’s adapter mapping. |
| W05 | FileSystemBlobStore | Scratch blob repository: trace committed put and tombstone through the business caller, with correct cleanup after an abandoned staged write. |
| W06 | FileBackedEventLog | Scratch event log with a synthetic event: prove append/reopen, checkpoint provenance, and recovery of a truncated tail without claiming an additional business decision. |
| W07 | TeamStoreActivator | Scratch team store: separate operational open from first durable creation and migration, and prove the latter has a recorded owner and authority. |
| W08 | PublishedPositionStore | Scratch sync stream: show a committed watermark reopens at the exact published position; distinguish tracking metadata from a business write and retain its owner trace. |

The existing coverage counts and proposed outcome IDs in [the durable-write map](T-519-durable-write-map.md) are not replaced by this supplementary table.
