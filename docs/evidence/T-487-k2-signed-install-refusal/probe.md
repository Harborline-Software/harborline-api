# T-487 K2 signed install refusal

Tested API `d412aef373bfb2b321fc481a329af5358fc2adbd` on main `dd79e8913ce3b83c2aac82b3022ac5fd20b5c5fe` after #555. The Release run used SDK 11.0.100 and runtime 11.0.0 on Windows with normal NuGet audit.

Set HARBORLINE_PLATFORM_REPO to a clean checkout of Platform `b6b754d0fbaa81df418c398fdf2738a7ea35313c`. The local feed came from `node eng/build-local-feed.mjs` with the same pin and 35 producers. The prior integration receipt remains at [b8eb7a54](https://github.com/Harborline-Software/harborline-api/blob/b8eb7a54b87cdbf460402c5d1331d5fb9715c6c2/docs/evidence/T-487-k2-signed-install-refusal/probe.md).

```powershell
$receipt = Join-Path (Get-Location) 'docs/evidence/T-487-k2-signed-install-refusal'
dotnet test apps/local-node-host/tests/tests.csproj -c Release --filter 'FullyQualifiedName=Harborline.Api.LocalNodeHost.Tests.Packs.PackConformanceCorpusTests.Committed_standards_catalog_install_reports_its_content_pointer|FullyQualifiedName=Harborline.Api.LocalNodeHost.Tests.Packs.UnsupportedPackContentKindInstallTests.Install_refuses_standards_catalog_with_a_stated_reason' --logger 'trx;LogFileName=results.trx' --results-directory "$receipt"
```

Exit 0. The [original TRX](results.trx) records 2 executed, 2 passed, 0 failed and 0 skipped.

- `Harborline.Api.LocalNodeHost.Tests.Packs.PackConformanceCorpusTests.Committed_standards_catalog_install_reports_its_content_pointer` signed the committed recipe and checked the single refusal reason and code against expected.json, including the exact pointer `/contents/0/contentBase64`.
- `Harborline.Api.LocalNodeHost.Tests.Packs.UnsupportedPackContentKindInstallTests.Install_refuses_standards_catalog_with_a_stated_reason` independently checked that the tenant's installed store remained empty.

Both source files under `_shared/conformance/packs/must-refuse/standards-catalog` matched their copies under `bin/Release/net11.0/Conformance/Packs/must-refuse/standards-catalog` by SHA-256.

| File | SHA-256 |
| --- | --- |
| standards-catalog-pack.export.json | fd51c2606aa3cdb7aa8da1610f50eab6c287a2829ba6c16266ce8e9996ba8399 |
| expected.json | aa10324c97e0e2d4a824f81ee1c66b33c0a1c6481619a91a05920edd04323e2f |
| results.trx | 76899dc556c3d28f240d7886c5bd7e401985860aab1e46a0296a5ef72232ad46 |
