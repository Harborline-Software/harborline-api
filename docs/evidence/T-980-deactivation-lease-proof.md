# T-980 deactivation lease proof

The PR base is API `a58ae1b3642498e16bcb1801ceec742e8b314cab`. Its audited feed build stops at NU1903 for Microsoft.Extensions.Validation 10.0.10 on Platform `c9787df2b2b1daf38d7971c85b9b073962919293`. This is a local integration run with API #555 (`acb59db61d90fd6cf10da6b3ed216f9f7032d68a`). To reproduce, apply only the test commit below to #555, set HARBORLINE_PLATFORM_REPO to a clean checkout of Platform `b6b754d0fbaa81df418c398fdf2738a7ea35313c` and run `node eng/build-local-feed.mjs`. The build passed with SDK 11.0.100 and runtime 11.0.0 on Windows. No audit settings changed. Repeat after the dependency update lands for exact PR qualification.

Test commit `73fe0b6c10f121ac97a6a99c87bc46d2186fd979` produced local integration revision `f07281632532ba7c792efa804951fcfab8d5d5c3`. PackDeactivationLeaseTests.cs SHA-256 was `cae1d31a112c66c93d5cdd89cee27fdc251f6c9b27c88eaed202ad4dce484269`. Build the Release host tests first to populate the project references.

## Fixture check

Before wiring PrepareAuthorizedAsync, the focused runner exited 1 with both observations missing. The race failed with `Missing activation commit observation`. The control saw only `["activated"]` instead of `["prepared", "activated"]`. The synchronous observer records the commit thread just before the installer enters the write transaction. The test waits for that thread to block with deactivation paused inside the admission store. The deadline only bounds failure and cleanup.

## Focused run

```powershell
dotnet test apps/local-node-host/tests/tests.csproj -c Release --no-restore --filter FullyQualifiedName~PackDeactivationLeaseTests -p:BuildProjectReferences=false --logger 'console;verbosity=detailed'
```

Exit 0. Both tests executed and passed, with zero failures or skips. The fixture uses the same 1.0.0 pin and Active platform preload in both cases.

```text
  Passed Harborline.Api.LocalNodeHost.Tests.Packs.PackDeactivationLeaseTests.Dependent_writer_waits_until_deactivation_has_written_the_pointer [186 ms]
  Standard Output Messages:
 Base Active, dependent Draft
 paused > prepared > waiting > written
 pack.install.activate.dependency_inactive closure path 'test.dependent > test.base': 'test.base' is installed but not active.
 Base Inactive, dependent Draft


  Passed Harborline.Api.LocalNodeHost.Tests.Packs.PackDeactivationLeaseTests.Uncontended_dependent_acquires_writer_and_activates [6 ms]
  Standard Output Messages:
 Base Active, dependent Draft
 prepared > activated
 Base Active, dependent Active



Test Run Successful.
Total tests: 2
     Passed: 2
 Total time: 2.2339 Seconds
```

DES-0029 ck-2 D2 and D4 supply the expected refusal, dependency path and pointer states. This proves the S3 handoff only. The fixture failure above does not establish the parent ticket's historical production failure or the S9 candidate evidence.
