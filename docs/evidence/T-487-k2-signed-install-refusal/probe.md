# T-487 K2 signed install refusal

The PR base is API `a58ae1b3642498e16bcb1801ceec742e8b314cab`. Its audited feed build stops at NU1903 for Microsoft.Extensions.Validation 10.0.10 on Platform `c9787df2b2b1daf38d7971c85b9b073962919293`. This is a local integration run with API #555 (`acb59db61d90fd6cf10da6b3ed216f9f7032d68a`). To reproduce, apply only the test commit below to #555, set HARBORLINE_PLATFORM_REPO to a clean checkout of Platform `b6b754d0fbaa81df418c398fdf2738a7ea35313c` and run `node eng/build-local-feed.mjs`. The build passed with SDK 11.0.100 and runtime 11.0.0 on Windows. No audit settings changed. Repeat after the dependency update lands for exact PR qualification.

Test commit `f4d3d942d63df11e38b347ca5c0454481bc8eb14` produced local integration revision `4b7c12db2bf7a1a61a57313cd880825afbdcd360`.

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
| results.trx | 348155a9defcde46ad9749df51fb0ca1d4f05ddcbcf48ac7dbd39cd8e8404006 |
