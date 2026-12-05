using Harborline.Api.Blocks.AccessGrant;
using Harborline.Api.Blocks.AccessGrant.DependencyInjection;
using Harborline.Api.Foundation.Assets.Common;
using Harborline.Api.Foundation.Authorization;
using Harborline.Api.Foundation.CapabilityAdmission.Authorization;
using Harborline.Api.Foundation.IdentityAtlas;
using Harborline.Api.Foundation.IdentityAtlas.Permissions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Harborline.Api.LocalNodeHost.Tests.Authorization;

public sealed class DocumentTemplateSeedOfferTests
{
    [Fact]
    public async Task Documents_seed_offers_only_the_two_reviewed_operations_to_the_two_reviewed_roles()
    {
        var tenant = new TenantId("document-offers-fresh");
        var services = new ServiceCollection();
        services.AddSingleton(TestAuthorization.AllowGate());
        services.AddAccessGrantModule();
        await using var provider = services.BuildServiceProvider();
        var grants = provider.GetRequiredService<IGrantStore>();
        var configuration = provider.GetRequiredService<IAuthorizationDefinitionCatalogueReader>();
        var instant = AdmittedInstant.FromRecordedAct(new DateTimeOffset(2026, 11, 19, 12, 0, 0, TimeSpan.Zero));
        var seed = provider.GetRequiredService<AccessGrantAuthorizationSeed>();
        await seed.InstallAsync(tenant, instant, AuthorizationSeedProfile.Production, TestDesktopOperator.Actor);

        var administrator = new ActorId("document-test-admin");
        var member = new ActorId("document-test-member");
        await GrantRole(administrator, RoleReference.Administrator);
        await GrantRole(member, AccessGrantAuthorizationSeed.MemberRole);
        await seed.InstallAsync(tenant, instant, AuthorizationSeedProfile.Production, TestDesktopOperator.Actor);

        var actual = (await configuration.ListAsync(tenant)).Select(row => row.Definition)
            .Where(definition => definition.Operation.Value.StartsWith("documents:", StringComparison.Ordinal))
            .OrderBy(definition => definition.Operation.Value, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "documents:issue", "documents:preview" }, actual.Select(definition => definition.Operation.Value));
        foreach (var definition in actual)
        {
            Assert.Equal("harborline.access-grant", definition.PublisherPackageId);
            Assert.Equal(1, definition.Revision);
            Assert.Equal(RoleBindingSet.From([RoleReference.Administrator, new RoleReference("tax.roles", "node-operator")]),
                definition.OfferedRoles);
            Assert.Equal("/", definition.Atom.Scope.ToString());
        }
        var gate = new AuthorizationGate(
            provider.GetRequiredService<IAuthorizationClosureSnapshotReader>(),
            provider.GetRequiredService<IRecordStandingResolver>(),
            provider.GetRequiredService<IAuthorizationDefinitionAtomReader>());
        foreach (var principal in new[] { TestDesktopOperator.Actor, administrator })
        {
            foreach (var operation in new[] { "documents:preview", "documents:issue" })
                Assert.Equal(AuthorizationVerdict.Allowed, await Decide(principal, operation));
        }
        Assert.Equal(AuthorizationVerdict.Allowed, await Decide(member, "records:read"));
        foreach (var operation in new[] { "documents:preview", "documents:issue" })
            Assert.NotEqual(AuthorizationVerdict.Allowed, await Decide(member, operation));

        Assert.True(PermissionVocabulary.IsInstallWide(AuthorizationOperation.Parse("documents:preview")));
        Assert.False(PermissionVocabulary.IsInstallWide(AuthorizationOperation.Parse("documents:issue")));

        async ValueTask<AuthorizationVerdict> Decide(ActorId principal, string name)
        {
            var operation = AuthorizationOperation.Parse(name);
            var request = new AuthorizationWriteContext(principal, tenant, instant)
                .Request(operation, AuthorizationGate.RecordKindFor(operation), "document-fixture-invoice");
            return (await gate.DecideAsync(request)).Verdict;
        }

        Task GrantRole(ActorId actor, RoleReference role)
        {
            var at = instant.Value.AddMinutes(-1);
            var granter = new ActorId("document-test-granter");
            return grants.AppendAsync(tenant, new AccessGrant(
                GrantId.New(), tenant, actor, role, ScopeExpression.Parse("/"), GrantResidency.Cache,
                new GrantValidity(at), GranterKind.Person, granter, at,
                new GrantProvenance(GrantSourceKind.Manual, new GrantReason(GrantReasonCodes.Manual), granter), at),
                "fixture:" + actor.Value);
        }

    }
}
