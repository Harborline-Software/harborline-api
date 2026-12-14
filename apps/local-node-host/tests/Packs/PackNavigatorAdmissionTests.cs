using System.Text.Json.Nodes;
using Harborline.Api.Foundation.Assets.Common;
using Harborline.Api.Foundation.Authorization;
using Harborline.Api.Foundation.Crypto;
using Harborline.Api.Foundation.Packs.Dcp;
using Harborline.Api.Foundation.Packs.Export;
using Harborline.Api.Foundation.Packs.Install;
using Harborline.Api.Foundation.Packs.Install.Admission;
using Harborline.Api.Foundation.Packs.Install.Audit;
using Harborline.Api.Foundation.Packs.Install.Trust;
using Harborline.Api.Foundation.Packs.Model;
using Harborline.Api.Foundation.Packs.Serialization;
using Harborline.Api.Foundation.Packs.Trust;
using Harborline.Api.Foundation.Packs.Validation;
using Harborline.Api.Foundation.Packs.Verify;
using Xunit;

namespace Harborline.Api.LocalNodeHost.Tests.Packs;

/// <summary>Oracles: literal fixtures and literal refusal codes from T-1229/navigator-admission.</summary>
public sealed class PackNavigatorAdmissionTests
{
    private static readonly TenantId Tenant = new("aaaaaaaa-0000-0000-0000-000000000155");
    private const string Navigation = """
        {
          "seedWorkspaces": [
            {"id":"sites","labelKey":"workspaces.sites","navigatorBinding":{"navigator":"places","recordType":"places.site","scope":"node-and-descendants"}},
            {"id":"buildings","labelKey":"workspaces.buildings","navigatorBinding":{"navigator":"places","recordType":"places.building","scope":"through-reference","references":["site"]}},
            {"id":"inspections","labelKey":"workspaces.inspections","navigatorBinding":{"navigator":"places","recordType":"places.inspection","scope":"through-any-reference","references":["site","building"]}}
          ],
          "navigators": [
            {"key":"places","labelKey":"nav.places","rootLabelKey":"nav.allPlaces",
             "hierarchy":[{"recordType":"places.site","label":"name","order":"name"},{"recordType":"places.building","parent":"site","label":"name"}],
             "presentations":["tree"],"default":"tree"}
          ]
        }
        """;
    private const string Site = """
        {"class_id":"places.assets","envelope":{"contract":{"major":1,"minor":0},"package_id":"test.places","section":"places","tenant":"author"},"fields":[{"display_name":"Name","field_key":"name"}],"name":"Site","record_class":"master","record_type_id":"places.site"}
        """;
    private const string Building = """
        {"class_id":"places.assets","envelope":{"contract":{"major":1,"minor":0},"package_id":"test.places","section":"places","tenant":"author"},"fields":[{"display_name":"Name","field_key":"name"},{"display_name":"Site","field_key":"site","reference":{"cardinality":"one","on_delete":"block","parent":true,"target_type_id":"places.site"}}],"name":"Building","record_class":"master","record_type_id":"places.building"}
        """;
    private const string Inspection = """
        {"class_id":"places.assets","envelope":{"contract":{"major":1,"minor":0},"package_id":"test.places","section":"places","tenant":"author"},"fields":[{"display_name":"Name","field_key":"name"},{"display_name":"Site","field_key":"site","reference":{"cardinality":"one","on_delete":"block","parent":false,"target_type_id":"places.site"}},{"display_name":"Building","field_key":"building","reference":{"cardinality":"one","on_delete":"block","parent":false,"target_type_id":"places.building"}}],"name":"Inspection","record_class":"transactional","record_type_id":"places.inspection"}
        """;
    private const string Legacy = """{"seedWorkspaces":[{"id":"legacy","labelKey":"workspaces.legacy"}]}""";

    [Fact]
    public async Task Own_pack_hierarchy_and_all_three_binding_scopes_install()
    {
        using var fixture = new Fixture();
        var result = await fixture.InstallAsync(Navigation, "test.places", Site, Building, Inspection);
        Assert.True(result.Installed, Describe(result));
        var installed = Assert.Single(fixture.Store.ListInstalled(Tenant));
        Assert.Equal("test.places", installed.PackKey);
        Assert.Equal(4, installed.SeedItems.Count);
    }

    [Theory]
    [InlineData("duplicate", "pack.nav.duplicate_navigator")]
    [InlineData("type", "pack.nav.navigator_type_unresolved")]
    [InlineData("binding-type", "pack.nav.navigator_type_unresolved")]
    [InlineData("label", "pack.nav.navigator_field_unresolved")]
    [InlineData("order", "pack.nav.navigator_field_unresolved")]
    [InlineData("reference-field", "pack.nav.navigator_field_unresolved")]
    [InlineData("parent", "pack.nav.navigator_edge_not_parent")]
    [InlineData("edge-target", "pack.nav.navigator_edge_target_outside")]
    [InlineData("class-target", "pack.nav.navigator_edge_target_outside")]
    [InlineData("map", "pack.nav.navigator_presentation_unsupported")]
    [InlineData("default", "pack.nav.navigator_default_not_offered")]
    [InlineData("navigator", "pack.nav.binding_navigator_unresolved")]
    [InlineData("relation-type", "pack.nav.binding_relation_unresolved")]
    [InlineData("relation-count", "pack.nav.binding_relation_unresolved")]
    [InlineData("relation-target", "pack.nav.binding_relation_unresolved")]
    [InlineData("bounds", "pack.nav.bounds_exceeded")]
    [InlineData("malformed", "pack.nav.malformed")]
    public async Task Navigator_refusal_leaves_installed_inventory_and_active_seed_unchanged(string fault, string code)
    {
        using var fixture = new Fixture();
        var active = await InstallActiveLegacyPack(fixture);
        var nav = JsonNode.Parse(Navigation)!;
        var navigators = nav["navigators"]!.AsArray();
        var navigator = navigators[0]!;
        var root = navigator["hierarchy"]![0]!;
        var child = navigator["hierarchy"]![1]!;
        var nodeBinding = nav["seedWorkspaces"]![0]!["navigatorBinding"]!;
        var referenceBinding = nav["seedWorkspaces"]![1]!["navigatorBinding"]!;
        var building = JsonNode.Parse(Building)!;
        var parent = building["fields"]![1]!["reference"]!;
        switch (fault)
        {
            case "duplicate": navigators.Add(navigator.DeepClone()); break;
            case "type": root["recordType"] = "places.missing"; break;
            case "binding-type": nodeBinding["recordType"] = "places.missing"; break;
            case "label": root["label"] = "missing"; break;
            case "order": root["order"] = "missing"; break;
            case "reference-field": referenceBinding["references"]![0] = "missing"; break;
            case "parent": parent["parent"] = false; break;
            case "edge-target": parent["target_type_id"] = "places.inspection"; break;
            case "class-target":
                parent.AsObject().Remove("target_type_id");
                parent["target_class_id"] = "places.assets";
                break;
            case "map": navigator["presentations"]![0] = "map"; navigator["default"] = "map"; break;
            case "default": navigator["default"] = "map"; break;
            case "navigator": nodeBinding["navigator"] = "missing"; break;
            case "relation-type": nodeBinding["recordType"] = "places.inspection"; break;
            case "relation-count": referenceBinding["references"] = new JsonArray("site", "name"); break;
            case "relation-target": referenceBinding["references"]![0] = "name"; break;
            case "bounds": navigator["hierarchy"] = new JsonArray(Enumerable.Range(0, 17).Select(_ => child.DeepClone()).ToArray()); break;
            case "malformed": navigator["selectable"] = true; break;
            default: throw new ArgumentOutOfRangeException(nameof(fault));
        }

        var result = await fixture.InstallAsync(nav.ToJsonString(), "test.places", [Site, building.ToJsonString(), Inspection], uncheckedExport: fault == "class-target");
        Assert.False(result.Installed);
        Assert.Equal(code, Assert.Single(result.Preview.AdmissionRefusals).Code);
        Assert.Equal(active, Assert.Single(fixture.Store.ListInstalled(Tenant)));
        Assert.Equal(active, fixture.Store.GetActive(Tenant, "test.legacy"));
        Assert.Null(fixture.Store.GetActive(Tenant, "test.places"));
    }

    [Fact]
    public async Task Duplicate_navigator_across_packs_refuses_before_inventory_changes()
    {
        using var fixture = new Fixture();
        var first = await fixture.InstallAsync(Navigation, "test.places", Site, Building, Inspection);
        Assert.True(first.Installed, Describe(first));
        fixture.Store.Activate(Tenant, "test.places", "1.0.0");
        var active = fixture.Store.GetActive(Tenant, "test.places");
        Assert.NotNull(active);

        var nav = Navigation.Replace("places.", "others.", StringComparison.Ordinal)
            .Replace("\"sites\"", "\"other-sites\"", StringComparison.Ordinal)
            .Replace("\"buildings\"", "\"other-buildings\"", StringComparison.Ordinal)
            .Replace("\"inspections\"", "\"other-inspections\"", StringComparison.Ordinal);
        static string Others(string body) => body.Replace("places.", "others.", StringComparison.Ordinal)
            .Replace("\"places\"", "\"others\"", StringComparison.Ordinal)
            .Replace("test.places", "test.others", StringComparison.Ordinal);
        var result = await fixture.InstallAsync(nav, "test.others", Others(Site), Others(Building), Others(Inspection));
        Assert.False(result.Installed);
        Assert.Equal("pack.nav.duplicate_navigator", Assert.Single(result.Preview.AdmissionRefusals).Code);
        Assert.Equal(active, Assert.Single(fixture.Store.ListInstalled(Tenant)));
        Assert.Equal(active, fixture.Store.GetActive(Tenant, "test.places"));
    }

    [Fact]
    public async Task An_installed_packs_record_type_does_not_resolve_for_another_pack()
    {
        using var fixture = new Fixture();
        var first = await fixture.InstallAsync(Legacy, "test.places", Site);
        Assert.True(first.Installed, Describe(first));
        fixture.Store.Activate(Tenant, "test.places", "1.0.0");
        var active = fixture.Store.GetActive(Tenant, "test.places");
        Assert.NotNull(active);

        var result = await fixture.InstallAsync("""
            {"seedWorkspaces":[{"id":"others","labelKey":"workspaces.others"}],
             "navigators":[{"key":"others","labelKey":"nav.others","rootLabelKey":"nav.allOthers",
             "hierarchy":[{"recordType":"places.site","label":"name"}],"presentations":["tree"],"default":"tree"}]}
            """, "test.others");
        Assert.False(result.Installed);
        Assert.Equal("pack.nav.navigator_type_unresolved", Assert.Single(result.Preview.AdmissionRefusals).Code);
        Assert.Equal(active, Assert.Single(fixture.Store.ListInstalled(Tenant)));
        Assert.Equal(active, fixture.Store.GetActive(Tenant, "test.places"));
    }

    private static async Task<InstalledPack> InstallActiveLegacyPack(Fixture fixture)
    {
        var baseline = await fixture.InstallAsync(Legacy, "test.legacy");
        Assert.True(baseline.Installed, Describe(baseline));
        fixture.Store.Activate(Tenant, "test.legacy", "1.0.0");
        return Assert.IsType<InstalledPack>(fixture.Store.GetActive(Tenant, "test.legacy"));
    }

    private static string Describe(PackInstallOutcome result)
        => string.Join(", ", result.RefusalCodes);

    private sealed class Fixture : IDisposable
    {
        private readonly KeyPair _key = KeyPair.Generate();
        private readonly PackFileCodec _codec = new();
        public InMemoryPackInstallStore Store { get; } = new();

        public Task<PackInstallOutcome> InstallAsync(string navigation, string packageKey, params string[] records)
            => InstallAsync(navigation, packageKey, records, uncheckedExport: false);

        public async Task<PackInstallOutcome> InstallAsync(string navigation, string packageKey, string[] records, bool uncheckedExport)
        {
            IPackExporter exporter = uncheckedExport
                ? new RecordsTypeReferenceUncheckedExporter()
                : new PackExporter(new PackContentCanonicalizer(), new PackDcpCanonicalizer(),
                new PackValidator(new PackContentPiiScanner()), new DcpValidator(DcpCounselRegister.FromEmbeddedResource()),
                _codec, timeProvider: TimeProvider.System);
            // Content keys intentionally differ from record_type_id. Admit by Records body identity.
            var sources = records.Select((body, index) => new PackContentSource(
                $"{packageKey}/type-{index}", PackContentKind.AssetTypeDefinition, "1.0.0", JsonNode.Parse(body)!))
                .Append(new PackContentSource($"{packageKey}/nav", PackContentKind.NavWorkspaceConfig, "1.0.0", JsonNode.Parse(navigation)!))
                .ToArray();
            var exported = await exporter.ExportAsync(new PackExportRequest(
                packageKey, "1.0.0", "Places", "Navigator admission fixture", PackScopeTier.Vertical,
                sources, [], [], Epoch: 1, Dcp: DomainComplianceProfile.General("test-author")), new Ed25519Signer(_key));
            Assert.True(exported.Succeeded, string.Join("; ", exported.Validation.Errors.Select(error => error.Message)));

            var definitions = RecordsInstallClosureGateTests.Records();
            var installer = new PackInstaller(new PackVerifier(new Ed25519Verifier(), _codec), Store,
                new WorkflowRefusingPackContentAdmission(), new InMemoryPackInstallAudit(), TestPackGate.AllowAll())
            {
                RecordsAdmission = RecordsInstallClosureGateTests.Bind(definitions),
            };
            var trust = new InMemoryPackTrustStore([new PackTrustRoot(TrustScope.OwnRoster, _key.PrincipalId, 1, TrustRootStatus.Current)]);
            return await installer.InstallAsync(exported.FileBytes!, new PackInstallContext(Tenant, trust, PackRevocationList.Empty,
                AdmittedInstant.FromRecordedAct(new DateTimeOffset(2026, 10, 10, 12, 0, 0, TimeSpan.Zero)),
                TimeSpan.FromDays(30), Principal: "test-operator"));
        }

        public void Dispose() => _key.Dispose();
    }
}
