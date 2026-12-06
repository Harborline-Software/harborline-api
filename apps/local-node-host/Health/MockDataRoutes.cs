using System.Text.Json;
using System.Text.Json.Nodes;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

using Harborline.Api.LocalNodeHost.Data.Identity;
using Harborline.Api.LocalNodeHost.MockData;

namespace Harborline.Api.LocalNodeHost.Health;

/// <summary>
/// T-1311 — serves the v7 mock dataset (<see cref="LocalNodeMockData"/>) to harborline-app: page definitions,
/// records with their <c>by-tree</c> grouping, the account and its current organization, and, in place of the
/// pack composition, the navigation feed. Mapped only while <c>LocalNode:MockData:Enabled</c> is on.
/// </summary>
/// <remarks>
/// The navigation feed keeps the real route's device-reachable audience. Everything else is new and goes on the
/// selected-session product audience, so a LAN device is never served it.
/// </remarks>
internal static class MockDataRoutes
{
    internal const string PageRoute = "/api/local-node/pages/{id}";
    internal const string RecordsRoute = "/api/local-node/records/{kind}";
    internal const string RecordRoute = "/api/local-node/records/{kind}/{id}";
    internal const string ByTreeRoute = "/api/local-node/records/{kind}/by-tree/{tree}";
    internal const string AccountRoute = "/api/local-node/account";
    internal const string CurrentOrganizationRoute = "/api/local-node/account/current-organization";
    internal const string PhotoRoute = "/api/local-node/avatars/faces/morgan.png";
    internal const string PersonRoute = "/api/local-node/account/mock-person";
    internal const string SettingsRoute = "/api/local-node/account/settings";

    /// <summary>The body of a switch of the current organization.</summary>
    internal sealed record OrganizationSwitch(string? OrganizationId);
    internal sealed record PersonSelection(string? PersonId);

    internal static void Map(IEndpointRouteBuilder app, LocalNodeMockData data)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(data);

        app.MapDeviceReachableProductDataGroup().MapGet(PackNavigationRoutes.NavigationRoute, (HttpContext http) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Text(data.Navigation(Session(http)), "application/json");
        });

        var product = app.MapSelectedSessionProductGroup();

        product.MapGet(PhotoRoute, (HttpContext http) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            http.Response.Headers.XContentTypeOptions = "nosniff";
            return Results.Bytes(data.Photo, "image/png");
        });

        product.MapGet(PageRoute, (string id) =>
            data.Page(id) is { } page ? Results.Text(page, "application/json") : NotFound("mock-data.page.not_found"));

        product.MapGet(RecordsRoute, (string kind, [FromQuery] string? tree, [FromQuery] string[]? path) =>
        {
            if (string.IsNullOrEmpty(tree)) tree = null;
            if (tree is null && path is { Length: > 0 })
                return Results.Json(new { code = "mock-data.tree.required" }, statusCode: StatusCodes.Status400BadRequest);
            if (data.ListPage(kind) is not { } page) return NotFound("mock-data.kind.not_found");
            if (tree is not null && page["trees"]?[tree] is null) return NotFound("mock-data.tree.not_found");
            var records = Under(page, tree, path ?? []).Select(record => record.DeepClone()).ToArray();
            return Results.Json(new JsonObject { ["kind"] = kind, ["records"] = new JsonArray(records) });
        });

        product.MapGet(RecordRoute, (string kind, string id) =>
        {
            if (data.ListPage(kind) is not { } page) return NotFound("mock-data.kind.not_found");
            var record = page["records"]!.AsArray().FirstOrDefault(candidate => (string?)candidate!["id"] == id);
            return record is null ? NotFound("mock-data.record.not_found") : Results.Json(record);
        });

        // The next level of the tree below a place (path), with how many records sit under each key, in the
        // records' order: the grouping the app's layout.list draws for list.by-tree.
        product.MapGet(ByTreeRoute, (string kind, string tree, [FromQuery] string[]? path) =>
        {
            if (data.ListPage(kind) is not { } page) return NotFound("mock-data.kind.not_found");
            if (page["trees"]?[tree] is not JsonObject definition) return NotFound("mock-data.tree.not_found");
            path ??= [];
            var groups = Under(page, tree, path)
                .Select(record => record[tree]!.AsArray())
                .Where(keys => keys.Count > path.Length)
                .GroupBy(keys => (string)keys[path.Length]!)
                .Select(group => new JsonObject { ["key"] = group.Key, ["count"] = group.Count() })
                .ToArray<JsonNode?>();
            return Results.Json(new JsonObject
            {
                ["kind"] = kind,
                ["tree"] = tree,
                ["label"] = definition["label"]!.DeepClone(),
                ["levels"] = definition["levels"]!.DeepClone(),
                ["path"] = new JsonArray(path.Select(key => (JsonNode?)key).ToArray()),
                ["groups"] = new JsonArray(groups),
            });
        });

        product.MapGet(AccountRoute, (HttpContext http) => Results.Json(data.Account(Session(http))));

        product.MapPut(PersonRoute, (HttpContext http, PersonSelection? body) =>
        {
            if (string.IsNullOrWhiteSpace(body?.PersonId))
                return Results.Json(new { code = "mock-data.person.required" }, statusCode: StatusCodes.Status400BadRequest);
            return data.SelectPerson(Session(http), body.PersonId) is { } account
                ? Results.Json(account)
                : NotFound("mock-data.person.not_found");
        });

        // T-1317 — the account fields the mock settings pages admit, and a change to them: an object of field to
        // value, applied whole or refused whole.
        product.MapGet(SettingsRoute, (HttpContext http) => Results.Json(data.Settings(Session(http))));

        product.MapPatch(SettingsRoute, async (HttpContext http) =>
        {
            // As the sibling PUT routes' binding does: a body must say it is JSON; no body reaches the required check.
            var hasBody = http.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody ?? false;
            var notJson = hasBody && !http.Request.HasJsonContentType();
            if (notJson) return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
            var changes = await ReadChangesAsync(http.Request).ConfigureAwait(false);
            if (changes is null)
                return Results.Json(new { code = "mock-data.settings.required" }, statusCode: StatusCodes.Status400BadRequest);
            var (refusal, settings) = data.ChangeSettings(Session(http), changes);
            return refusal is null
                ? Results.Json(settings)
                : Results.Json(new { code = refusal }, statusCode: StatusCodes.Status400BadRequest);
        });

        product.MapPut(CurrentOrganizationRoute, (HttpContext http, OrganizationSwitch? body) =>
        {
            if (string.IsNullOrWhiteSpace(body?.OrganizationId))
                return Results.Json(new { code = "mock-data.organization.required" }, statusCode: StatusCodes.Status400BadRequest);
            return data.SwitchOrganization(Session(http), body.OrganizationId) is { } account
                ? Results.Json(account)
                : NotFound("mock-data.organization.not_found");
        });
    }

    // The body as a JSON object, or null when it is empty, malformed, repeats a field or is not an object.
    private static async Task<JsonObject?> ReadChangesAsync(HttpRequest request)
    {
        try
        {
            var body = await JsonNode.ParseAsync(
                request.Body,
                documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false },
                cancellationToken: request.HttpContext.RequestAborted).ConfigureAwait(false);
            // JsonObject materializes property names on first access. Do that within the read boundary.
            return body is JsonObject { Count: > 0 } changes ? changes : null;
        }
        catch (JsonException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    // A page's records that sit under a place: on the tree, the path's keys from the top. No tree is every record.
    private static IEnumerable<JsonNode> Under(JsonObject page, string? tree, string[] path) =>
        page["records"]!.AsArray().Select(record => record!).Where(record =>
            tree is null || path.Select((key, index) => (key, index)).All(step =>
                record[tree] is JsonArray keys && keys.Count > step.index && (string?)keys[step.index] == step.key));

    // The caller's signed-in session, as the selected-session fence resolved it; null on the dev single-host node and
    // for the desktop bearer, which then share one current organization.
    private static string? Session(HttpContext http) =>
        http.Features.Get<SelectedSessionRequestPrincipal>()?.SessionCorrelationId;

    private static IResult NotFound(string code) =>
        Results.Json(new { code }, statusCode: StatusCodes.Status404NotFound);
}
