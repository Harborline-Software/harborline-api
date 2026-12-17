using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;

using Harborline.Api.Foundation.Assets.Common;
using Harborline.Api.Foundation.Authorization;
using Harborline.Api.LocalNodeHost.Data.Identity;

using Harborline.Api.LocalNodeHost.Capabilities;
using Harborline.Api.LocalNodeHost.Health;
using Harborline.Api.LocalNodeHost.MockData;

using Xunit;

namespace Harborline.Api.LocalNodeHost.Tests.MockData;

/// <summary>
/// T-1311 — the v7 mock dataset served under <c>LocalNode:MockData:Enabled</c>. Expected values are literals
/// from the app's fixtures (harborline-app <c>shared/blocks/*.json</c> at 423fd37; <c>end-sidebar</c> and <c>empty-pane</c>
/// at 9d35b7d, T-1317), the content this dataset moves into the API (T-724 ruling 121). The page parity tests pin
/// every page to the app's <c>tests/fixtures/blocks/pages/</c> at <c>AppFixtureRevision</c>.
/// </summary>
public sealed class MockDataRoutesTests
{
    [Fact]
    public async Task Page_by_id_returns_the_definition_in_the_registry_shape()
    {
        using var json = await GetJsonAsync("/api/local-node/pages/todo.list");
        var page = json.RootElement;
        Assert.Equal("todo.list", page.GetProperty("id").GetString());
        Assert.Equal("page.header", page.GetProperty("blocks")[0].GetProperty("kind").GetString());
        Assert.Equal("layout.views", page.GetProperty("blocks")[1].GetProperty("kind").GetString());
        Assert.Equal(5, page.GetProperty("records").GetArrayLength());
        Assert.Equal("Tasks", page.GetProperty("many").GetString());
        Assert.Equal("Location", page.GetProperty("trees").GetProperty("loc").GetProperty("label").GetString());
    }

    [Theory]
    [InlineData("todo.record", "record.details")]
    [InlineData("navigation", "nav.rail")]
    [InlineData("banner", "nav.bar")]
    [InlineData("end-panel", "nav.bar")]
    [InlineData("end-sidebar", "nav.bar")]
    [InlineData("not-found", "page.header")]
    [InlineData("settings-navigation", "nav.shortcuts")]
    [InlineData("settings.profile", "people.profile")]
    [InlineData("settings.section", "page.header")]
    public async Task Every_app_page_is_served_by_its_id(string id, string firstOrLastKind)
    {
        using var json = await GetJsonAsync($"/api/local-node/pages/{id}");
        Assert.Equal(id, json.RootElement.GetProperty("id").GetString());
        var kinds = json.RootElement.GetProperty("blocks").EnumerateArray()
            .Select(block => block.GetProperty("kind").GetString()!).ToArray();
        Assert.Contains(firstOrLastKind, kinds);
    }

    [Fact]
    public async Task Empty_pane_and_settings_catalogue_are_served()
    {
        using var empty = await GetJsonAsync("/api/local-node/pages/empty-pane");
        var surfaces = Assert.Single(empty.RootElement.GetProperty("blocks").EnumerateArray());
        Assert.Equal("nav.shortcuts", surfaces.GetProperty("kind").GetString());
        Assert.Equal("Open a surface", surfaces.GetProperty("title").GetString());
        Assert.Equal(["query", "pane.surfaces"], surfaces.GetProperty("bind").EnumerateArray().Select(part => part.GetString()));

        using var settings = await GetJsonAsync("/api/local-node/pages/settings");
        Assert.Equal("Settings", settings.RootElement.GetProperty("label").GetString());
        Assert.Equal(13, settings.RootElement.GetProperty("sections").GetArrayLength());
        // Only the Pilot name saves through the API, so the catalogue makes no saving claim for all of Settings.
        Assert.False(settings.RootElement.TryGetProperty("footer", out _));
    }

    // T-1317/api-mock-settings-footer-parity — the page fixtures harborline-app keeps at tests/fixtures/blocks/pages/
    // on its main at AppFixtureRevision, by page id (its file name there), with the SHA-256 of each file's bytes.
    // Computed from the app repository with `git show <rev>:<path> | shasum -a 256`, never from this dataset.
    private const string AppFixtureRevision = "dbba005bf2bd867b31dcb9d70cec2e68a020833a";

    [Theory]
    [InlineData("banner", "4b156a1c86c3ddf8d71351829f048064525f2bacb3b3c77037e27db8e2429825")]
    [InlineData("empty-pane", "7e776e31068dcf273c0ac5fdebc6bd69dea6cfb2ba881eec7d0f8bf97ff2c494")]
    [InlineData("end-panel", "46595d2e23532d4b218561cf26a19c974da9b20ec2d2faee65335f29dc85cf7f")]
    [InlineData("end-sidebar", "222db5583d8cc9bbe8bae47002cb2cf1b3a1eac2713ad2366705c6753c18ecfe")]
    [InlineData("navigation", "4d1477d939a11365184975bb143d395b3cf0d76e3da95ce5893fb0d92fa46e64")]
    [InlineData("not-found", "042a3d9aa11129a8706a26ad1972dd1c175beb55f9e0ab051278c3b14a5addbb")]
    [InlineData("settings", "0e25cbe8acd4dc31f8a4eeaa3f0ba6ec179d93b6d96410ce7957906c492b34f7")]
    [InlineData("settings-navigation", "048c0e9cee4e8d9f2ff026a23db012b2bf25359f737ce15be40c25e50dd0b3dc")]
    [InlineData("settings.profile", "633b2ab7811e8c242ad4c3c79184458b04bc734f9cbb0356bfc9fbfd5e8d1e55")]
    [InlineData("settings.section", "c433748cf8f7d78d380261c07e40a7caa54ee0cb70677c8b4642c6b2f473874c")]
    [InlineData("todo.list", "ba37b35673afc821a7831105a5bafcc8f44f11c198011c72377ef28fe6392433")]
    [InlineData("todo.record", "bf4e56b8eb73dff52ae3870f7f00368145b1eaf1c08e8e5c45628384f2878a9a")]
    public async Task Each_page_is_the_app_fixture_byte_for_byte_at_the_pinned_app_revision(string id, string sha256)
    {
        using var response = await SendAsync(new HttpRequestMessage(HttpMethod.Get, $"/api/local-node/pages/{id}"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var served = await response.Content.ReadAsByteArrayAsync();
        Assert.True(
            sha256 == Convert.ToHexStringLower(SHA256.HashData(served)),
            $"pages/{id} differs from harborline-app {AppFixtureRevision} tests/fixtures/blocks/pages/{id}.json");
    }

    [Fact]
    public void The_dataset_holds_exactly_the_app_s_twelve_pages()
    {
        // The twelve files under the app's tests/fixtures/blocks/pages/ at AppFixtureRevision: no page the app lacks.
        var pages = typeof(LocalNodeMockData).Assembly.GetManifestResourceNames()
            .Count(name => name.StartsWith("Harborline.Api.LocalNodeHost.MockData.pages.", StringComparison.Ordinal));
        Assert.Equal(12, pages);
    }

    [Fact]
    public async Task The_settings_catalogue_claims_no_saving_while_one_field_of_one_section_persists()
    {
        // The write contract admits the Pilot name on settings.profile alone (app fixture settings.profile.json's one
        // control row); the catalogue lists thirteen sections. A footer such as the prototype's "Changes save as you
        // make them." would claim persistence for all of them, so the app fixture at AppFixtureRevision carries none
        // and the app asserts the same (apps/react/src/__tests__/settings.test.tsx, "makes no saving claim").
        using (var settings = await GetJsonAsync("/api/local-node/account/settings"))
            Assert.Equal(
                new string?[] { "settings.profile" },
                settings.RootElement.GetProperty("fields").EnumerateArray().Select(field => field.GetProperty("page").GetString()).Distinct().ToArray());

        using var response = await SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/local-node/pages/settings"));
        var text = await response.Content.ReadAsStringAsync();
        using var catalogue = JsonDocument.Parse(text);
        Assert.Equal(13, catalogue.RootElement.GetProperty("sections").GetArrayLength());
        Assert.False(catalogue.RootElement.TryGetProperty("footer", out _));
        Assert.DoesNotContain("save", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task End_sidebar_holds_the_phone_back_row_and_the_surfaces()
    {
        using var json = await GetJsonAsync("/api/local-node/pages/end-sidebar");
        var blocks = json.RootElement.GetProperty("blocks");
        Assert.Equal(2, blocks.GetArrayLength());
        Assert.Equal("back", blocks[0].GetProperty("id").GetString());
        Assert.Equal("phone", blocks[0].GetProperty("options").GetProperty("showWhen").GetString());
        Assert.Equal(["query", "panel.back"], blocks[0].GetProperty("bind").EnumerateArray().Select(part => part.GetString()));
        Assert.Equal("surfaces", blocks[1].GetProperty("id").GetString());
        Assert.Equal("nav.shortcuts", blocks[1].GetProperty("kind").GetString());
    }

    [Fact]
    public async Task Unknown_page_is_not_found()
    {
        using var response = await SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/local-node/pages/nope"));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("mock-data.page.not_found", await CodeAsync(response));
    }

    [Fact]
    public async Task Records_list_returns_the_kind_records()
    {
        using var json = await GetJsonAsync("/api/local-node/records/todo");
        Assert.Equal("todo", json.RootElement.GetProperty("kind").GetString());
        var records = json.RootElement.GetProperty("records");
        Assert.Equal(
            ["task-1", "task-2", "task-3", "task-4", "task-5"],
            records.EnumerateArray().Select(record => record.GetProperty("id").GetString()!).ToArray());
        Assert.Equal("Inspect air handler", records[0].GetProperty("title").GetString());
        Assert.Equal("In progress", records[2].GetProperty("status").GetString());
    }

    [Fact]
    public async Task Records_list_filters_to_a_place()
    {
        using var json = await GetJsonAsync("/api/local-node/records/todo?tree=loc&path=North%20Campus&path=Library");
        Assert.Equal(
            ["task-2", "task-4"],
            json.RootElement.GetProperty("records").EnumerateArray()
                .Select(record => record.GetProperty("id").GetString()!).ToArray());
    }

    [Fact]
    public async Task Records_list_refuses_a_path_without_a_tree()
    {
        using var response = await SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/local-node/records/todo?path=North%20Campus"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("mock-data.tree.required", await CodeAsync(response));
    }

    [Fact]
    public async Task Records_list_treats_an_empty_tree_as_omitted()
    {
        using var json = await GetJsonAsync("/api/local-node/records/todo?tree=");
        Assert.Equal(5, json.RootElement.GetProperty("records").GetArrayLength());
    }

    [Fact]
    public async Task One_record_by_id()
    {
        using var json = await GetJsonAsync("/api/local-node/records/todo/task-5");
        Assert.Equal("Check boiler", json.RootElement.GetProperty("title").GetString());
        Assert.Equal(
            ["South Campus", "Science Center"],
            json.RootElement.GetProperty("loc").EnumerateArray().Select(key => key.GetString()!).ToArray());
        Assert.Equal("Heating", json.RootElement.GetProperty("sys")[0].GetString());
    }

    [Theory]
    [InlineData("/api/local-node/records/todo/task-9", "mock-data.record.not_found")]
    [InlineData("/api/local-node/records/nope", "mock-data.kind.not_found")]
    [InlineData("/api/local-node/records/nope/task-1", "mock-data.kind.not_found")]
    [InlineData("/api/local-node/records/todo/by-tree/zone", "mock-data.tree.not_found")]
    public async Task Unknown_record_kind_or_tree_is_not_found(string path, string code)
    {
        using var response = await SendAsync(new HttpRequestMessage(HttpMethod.Get, path));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(code, await CodeAsync(response));
    }

    [Fact]
    public async Task By_tree_groups_the_top_level_of_loc()
    {
        using var json = await GetJsonAsync("/api/local-node/records/todo/by-tree/loc");
        var root = json.RootElement;
        Assert.Equal("loc", root.GetProperty("tree").GetString());
        Assert.Equal("Location", root.GetProperty("label").GetString());
        Assert.Equal(["Campus", "Building"], root.GetProperty("levels").EnumerateArray().Select(l => l.GetString()!).ToArray());
        Assert.Equal([("North Campus", 4), ("South Campus", 1)], Groups(root));
    }

    [Fact]
    public async Task By_tree_groups_the_level_below_a_place()
    {
        using var json = await GetJsonAsync("/api/local-node/records/todo/by-tree/loc?path=North%20Campus");
        Assert.Equal(["North Campus"], json.RootElement.GetProperty("path").EnumerateArray().Select(k => k.GetString()!).ToArray());
        Assert.Equal([("North Hall", 2), ("Library", 2)], Groups(json.RootElement));
    }

    [Fact]
    public async Task By_tree_groups_sys()
    {
        using var json = await GetJsonAsync("/api/local-node/records/todo/by-tree/sys");
        Assert.Equal("System", json.RootElement.GetProperty("label").GetString());
        Assert.Equal([("HVAC", 2), ("Electrical", 2), ("Heating", 1)], Groups(json.RootElement));
    }

    [Fact]
    public async Task Account_returns_the_user_and_their_organizations()
    {
        using var json = await GetJsonAsync("/api/local-node/account");
        var account = json.RootElement;
        Assert.Equal("Morgan Ortiz", account.GetProperty("name").GetString());
        Assert.Equal("Facilities manager", account.GetProperty("role").GetString());
        Assert.Equal("MO", account.GetProperty("initials").GetString());
        Assert.Equal(
            ["meridian", "lakeside"],
            account.GetProperty("organizations").EnumerateArray().Select(org => org.GetProperty("id").GetString()!).ToArray());
        Assert.Equal("online", account.GetProperty("organizations")[0].GetProperty("presence").GetString());
        Assert.Equal("/api/local-node/avatars/faces/morgan.png", account.GetProperty("organizations")[0].GetProperty("photo").GetString());
        Assert.Equal("Shenandoah Residential Campus", account.GetProperty("profile").GetProperty("site").GetString());
        Assert.Equal("meridian", account.GetProperty("currentOrganizationId").GetString());
    }

    [Fact]
    public async Task Switching_the_current_organization_is_kept()
    {
        var data = new LocalNodeMockData();
        using var put = await SendAsync(
            new HttpRequestMessage(HttpMethod.Put, "/api/local-node/account/current-organization")
            {
                Content = JsonContent.Create(new { organizationId = "lakeside" }),
            },
            data);
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        using (var body = JsonDocument.Parse(await put.Content.ReadAsStringAsync()))
            Assert.Equal("lakeside", body.RootElement.GetProperty("currentOrganizationId").GetString());

        using var json = await GetJsonAsync("/api/local-node/account", data);
        Assert.Equal("lakeside", json.RootElement.GetProperty("currentOrganizationId").GetString());
    }

    [Fact]
    public async Task Each_session_keeps_its_own_current_organization()
    {
        var data = new LocalNodeMockData();
        using var put = await SendAsync(SwitchTo("lakeside"), data, session: "session-a");
        using (var body = JsonDocument.Parse(await put.Content.ReadAsStringAsync()))
            Assert.Equal("lakeside", body.RootElement.GetProperty("currentOrganizationId").GetString());

        using (var a = await GetJsonAsync("/api/local-node/account", data, session: "session-a"))
            Assert.Equal("lakeside", a.RootElement.GetProperty("currentOrganizationId").GetString());
        using (var b = await GetJsonAsync("/api/local-node/account", data, session: "session-b"))
            Assert.Equal("meridian", b.RootElement.GetProperty("currentOrganizationId").GetString());
        // A caller with no session (the dev single-host node) shares one default, untouched by session-a.
        using var shared = await GetJsonAsync("/api/local-node/account", data);
        Assert.Equal("meridian", shared.RootElement.GetProperty("currentOrganizationId").GetString());
    }

    [Fact]
    public void A_switch_returns_the_organization_it_set_not_a_later_one()
    {
        var data = new LocalNodeMockData();
        var first = data.SwitchOrganization(null, "lakeside");
        data.SwitchOrganization(null, "meridian");
        Assert.Equal("lakeside", (string?)first!["currentOrganizationId"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("null")]
    [InlineData("{}")]
    public async Task A_switch_without_an_organization_is_refused_with_its_code(string? body)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, "/api/local-node/account/current-organization");
        if (body is not null) request.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        using var response = await SendAsync(request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("mock-data.organization.required", await CodeAsync(response));
    }

    [Fact]
    public async Task Switching_to_an_unknown_organization_is_refused_and_keeps_the_current_one()
    {
        var data = new LocalNodeMockData();
        using var put = await SendAsync(
            new HttpRequestMessage(HttpMethod.Put, "/api/local-node/account/current-organization")
            {
                Content = JsonContent.Create(new { organizationId = "elsewhere" }),
            },
            data);
        Assert.Equal(HttpStatusCode.NotFound, put.StatusCode);
        Assert.Equal("mock-data.organization.not_found", await CodeAsync(put));

        using var missing = await SendAsync(
            new HttpRequestMessage(HttpMethod.Put, "/api/local-node/account/current-organization")
            {
                Content = JsonContent.Create(new { }),
            },
            data);
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);

        using var json = await GetJsonAsync("/api/local-node/account", data);
        Assert.Equal("meridian", json.RootElement.GetProperty("currentOrganizationId").GetString());
    }

    [Fact]
    public async Task Unknown_person_is_refused_and_the_account_is_unchanged()
    {
        var data = new LocalNodeMockData();
        using var response = await SendAsync(new HttpRequestMessage(HttpMethod.Put, "/api/local-node/account/mock-person")
        { Content = JsonContent.Create(new { personId = "unknown" }) }, data, session: "s");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("mock-data.person.not_found", await CodeAsync(response));
        using var account = await GetJsonAsync("/api/local-node/account", data, "s");
        Assert.Equal("Morgan Ortiz", account.RootElement.GetProperty("name").GetString());
    }

    [Fact]
    public async Task Selecting_a_person_changes_their_navigation()
    {
        var data = new LocalNodeMockData();
        using var response = await SendAsync(new HttpRequestMessage(HttpMethod.Put, "/api/local-node/account/mock-person")
        { Content = JsonContent.Create(new { personId = "alex" }) }, data, session: "s");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var nav = await GetJsonAsync("/api/local-node/navigation/workspaces", data, "s");
        Assert.Equal("portfolio", Assert.Single(nav.RootElement.GetProperty("pack").GetProperty("seedWorkspaces").EnumerateArray()).GetProperty("id").GetString());
    }

    [Fact]
    public async Task Settings_read_publishes_the_admitted_fields_of_the_settings_pages_with_their_values()
    {
        // The settings.profile page's one row with a control (app fixture settings.profile.json), the prototype's
        // maxlength="40" on that input, and Morgan's call from account.json.
        using var json = await GetJsonAsync("/api/local-node/account/settings");
        var field = Assert.Single(json.RootElement.GetProperty("fields").EnumerateArray());
        Assert.Equal("profile.call", field.GetProperty("field").GetString());
        Assert.Equal("settings.profile", field.GetProperty("page").GetString());
        Assert.Equal("prof-call", field.GetProperty("row").GetString());
        Assert.Equal("profCall", field.GetProperty("control").GetString());
        Assert.Equal(40, field.GetProperty("maxLength").GetInt32());
        Assert.Equal("Morgan", field.GetProperty("value").GetString());
    }

    [Fact]
    public async Task An_admitted_profile_change_is_read_back_and_no_other_session_sees_it()
    {
        var data = new LocalNodeMockData();
        using var write = await SendAsync(Change("""{"profile.call":"Mo"}"""), data, session: "session-a");
        Assert.Equal(HttpStatusCode.OK, write.StatusCode);
        using (var body = JsonDocument.Parse(await write.Content.ReadAsStringAsync()))
            Assert.Equal("Mo", Assert.Single(body.RootElement.GetProperty("fields").EnumerateArray()).GetProperty("value").GetString());

        using (var account = await GetJsonAsync("/api/local-node/account", data, "session-a"))
        {
            Assert.Equal("Mo", account.RootElement.GetProperty("profile").GetProperty("call").GetString());
            Assert.Equal("Shenandoah Residential Campus", account.RootElement.GetProperty("profile").GetProperty("site").GetString());
        }
        using (var settings = await GetJsonAsync("/api/local-node/account/settings", data, "session-a"))
            Assert.Equal("Mo", settings.RootElement.GetProperty("fields")[0].GetProperty("value").GetString());

        using (var other = await GetJsonAsync("/api/local-node/account", data, "session-b"))
            Assert.Equal("Morgan", other.RootElement.GetProperty("profile").GetProperty("call").GetString());
        using (var otherSettings = await GetJsonAsync("/api/local-node/account/settings", data, "session-b"))
            Assert.Equal("Morgan", otherSettings.RootElement.GetProperty("fields")[0].GetProperty("value").GetString());
        // A caller with no session (the dev single-host node) keeps its own default, untouched by session-a.
        using var shared = await GetJsonAsync("/api/local-node/account", data);
        Assert.Equal("Morgan", shared.RootElement.GetProperty("profile").GetProperty("call").GetString());
    }

    [Fact]
    public async Task A_change_belongs_to_the_person_it_was_made_for()
    {
        var data = new LocalNodeMockData();
        using (var write = await SendAsync(Change("""{"profile.call":"Mo"}"""), data, session: "s"))
            Assert.Equal(HttpStatusCode.OK, write.StatusCode);
        using (var alex = await SendAsync(new HttpRequestMessage(HttpMethod.Put, "/api/local-node/account/mock-person")
        { Content = JsonContent.Create(new { personId = "alex" }) }, data, session: "s"))
        using (var body = JsonDocument.Parse(await alex.Content.ReadAsStringAsync()))
            Assert.Equal("Alex", body.RootElement.GetProperty("profile").GetProperty("call").GetString());
        using (var settings = await GetJsonAsync("/api/local-node/account/settings", data, "s"))
            Assert.Equal("Alex", settings.RootElement.GetProperty("fields")[0].GetProperty("value").GetString());
        using (var back = await SendAsync(new HttpRequestMessage(HttpMethod.Put, "/api/local-node/account/mock-person")
        { Content = JsonContent.Create(new { personId = "morgan" }) }, data, session: "s"))
        using (var body = JsonDocument.Parse(await back.Content.ReadAsStringAsync()))
            Assert.Equal("Mo", body.RootElement.GetProperty("profile").GetProperty("call").GetString());
        // An organization switch returns the account with the change as well.
        using var switched = await SendAsync(SwitchTo("lakeside"), data, session: "s");
        using var switchedBody = JsonDocument.Parse(await switched.Content.ReadAsStringAsync());
        Assert.Equal("Mo", switchedBody.RootElement.GetProperty("profile").GetProperty("call").GetString());
    }

    [Theory]
    [InlineData("""{"profile.site":"Elsewhere"}""")]
    [InlineData("""{"profile.call":"Mo","profile.site":"Elsewhere"}""")]
    [InlineData("""{"preferences.theme":"dark"}""")]
    [InlineData("""{"name":"Someone"}""")]
    [InlineData("""{"call":"Mo"}""")]
    [InlineData("""{"profile":"Mo"}""")]
    [InlineData("""{"profile.call.x":"Mo"}""")]
    [InlineData("""{"profCall":"Mo"}""")]
    public async Task A_field_outside_the_admitted_list_is_refused_and_nothing_changes(string body)
    {
        var data = new LocalNodeMockData();
        using var write = await SendAsync(Change(body), data, session: "s");
        Assert.Equal(HttpStatusCode.BadRequest, write.StatusCode);
        Assert.Equal("mock-data.field.not_admitted", await CodeAsync(write));
        using var account = await GetJsonAsync("/api/local-node/account", data, "s");
        Assert.Equal("Morgan", account.RootElement.GetProperty("profile").GetProperty("call").GetString());
        Assert.Equal("Shenandoah Residential Campus", account.RootElement.GetProperty("profile").GetProperty("site").GetString());
        Assert.Equal("Morgan Ortiz", account.RootElement.GetProperty("name").GetString());
        Assert.False(account.RootElement.TryGetProperty("preferences", out _));
    }

    [Theory]
    [InlineData("""{"profile.call":5}""")]
    [InlineData("""{"profile.call":null}""")]
    [InlineData("""{"profile.call":["Mo"]}""")]
    [InlineData("""{"profile.call":""}""")]
    [InlineData("""{"profile.call":"   "}""")]
    [InlineData("""{"profile.call":"12345678901234567890123456789012345678901"}""")]
    public async Task An_invalid_value_is_refused_and_nothing_changes(string body)
    {
        var data = new LocalNodeMockData();
        using var write = await SendAsync(Change(body), data, session: "s");
        Assert.Equal(HttpStatusCode.BadRequest, write.StatusCode);
        Assert.Equal("mock-data.field.invalid", await CodeAsync(write));
        using var account = await GetJsonAsync("/api/local-node/account", data, "s");
        Assert.Equal("Morgan", account.RootElement.GetProperty("profile").GetProperty("call").GetString());
    }

    [Theory]
    [InlineData("M")]
    [InlineData("María 李")]
    [InlineData("1234567890123456789012345678901234567890")]
    public async Task A_value_of_one_to_forty_characters_is_kept_as_written(string value)
    {
        var data = new LocalNodeMockData();
        using var write = await SendAsync(Change(JsonSerializer.Serialize(new Dictionary<string, string> { ["profile.call"] = value })), data);
        Assert.Equal(HttpStatusCode.OK, write.StatusCode);
        using var account = await GetJsonAsync("/api/local-node/account", data);
        Assert.Equal(value, account.RootElement.GetProperty("profile").GetProperty("call").GetString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("\"Mo\"")]
    [InlineData("{\"profile.call\":")]
    [InlineData("{\"profile.call\":\"A\",\"profile.call\":\"B\"}")]
    public async Task A_write_without_changes_is_refused_with_its_code(string? body)
    {
        var data = new LocalNodeMockData();
        var request = new HttpRequestMessage(HttpMethod.Patch, "/api/local-node/account/settings");
        if (body is not null) request.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        using var write = await SendAsync(request, data);
        Assert.Equal(HttpStatusCode.BadRequest, write.StatusCode);
        Assert.Equal("mock-data.settings.required", await CodeAsync(write));
        using var account = await GetJsonAsync("/api/local-node/account", data);
        Assert.Equal("Morgan", account.RootElement.GetProperty("profile").GetProperty("call").GetString());
    }

    [Fact]
    public async Task A_write_that_is_not_json_is_refused_as_unsupported()
    {
        var data = new LocalNodeMockData();
        using var write = await SendAsync(new HttpRequestMessage(HttpMethod.Patch, "/api/local-node/account/settings")
        {
            Content = new StringContent("""{"profile.call":"Mo"}""", System.Text.Encoding.UTF8, "text/plain"),
        }, data);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, write.StatusCode);
        using var account = await GetJsonAsync("/api/local-node/account", data);
        Assert.Equal("Morgan", account.RootElement.GetProperty("profile").GetProperty("call").GetString());
    }

    [Theory]
    [InlineData("""{"profile.call":"Mo"}""")]
    [InlineData("profile.call=Mo")]
    public async Task A_write_without_a_json_content_type_is_refused_as_unsupported(string body)
    {
        // A body with no Content-Type at all, as the sibling PUT routes refuse it.
        var data = new LocalNodeMockData();
        var content = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(body));
        Assert.Null(content.Headers.ContentType);
        using var write = await SendAsync(new HttpRequestMessage(HttpMethod.Patch, "/api/local-node/account/settings") { Content = content }, data);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, write.StatusCode);
        using var account = await GetJsonAsync("/api/local-node/account", data);
        Assert.Equal("Morgan", account.RootElement.GetProperty("profile").GetProperty("call").GetString());
        using var settings = await GetJsonAsync("/api/local-node/account/settings", data);
        Assert.Equal("Morgan", settings.RootElement.GetProperty("fields")[0].GetProperty("value").GetString());
    }

    [Fact]
    public void Admitted_fields_come_from_the_controls_the_pages_declare()
    {
        static JsonNode Page(string id, params string?[] controls) => JsonNode.Parse(JsonSerializer.Serialize(new
        {
            id,
            blocks = new object[]
            {
                new { id = "head", kind = "page.header" },
                new { id = "rows", kind = "form.section", options = new { rows = controls.Select((control, i) => control is null
                    ? (object)new { row = $"r{i}", label = "Fixed" }
                    : new { row = $"r{i}", label = "Row", control }).ToArray() } },
            },
        }))!;

        Assert.Empty(LocalNodeMockData.AdmittedFields([Page("settings.profile", null, "profHours")]));
        Assert.Empty(LocalNodeMockData.AdmittedFields([JsonNode.Parse("""{"label":"Settings","groups":[]}""")!]));
        var admitted = Assert.Single(LocalNodeMockData.AdmittedFields(
            [Page("settings.section"), Page("settings.other", "profHours", null, "profCall"), Page("settings.profile", "profCall")]));
        Assert.Equal(new LocalNodeMockData.AdmittedField("profile.call", "settings.other", "r2", "profCall", 40), admitted);
    }

    [Theory]
    [InlineData("GET", "/api/local-node/avatars/faces/morgan.png")]
    [InlineData("PUT", "/api/local-node/account/mock-person")]
    [InlineData("GET", "/api/local-node/account/settings")]
    [InlineData("PATCH", "/api/local-node/account/settings")]
    public async Task Lan_device_cannot_access_new_mock_routes(string method, string path)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method == "PUT") request.Content = JsonContent.Create(new { personId = "alex" });
        if (method == "PATCH") request.Content = new StringContent("""{"profile.call":"Mo"}""", System.Text.Encoding.UTF8, "application/json");
        using var response = await SendAsync(request, lanDevice: true);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Photo_uses_the_api_prefix_and_security_headers()
    {
        using var account = await GetJsonAsync("/api/local-node/account");
        var path = account.RootElement.GetProperty("organizations")[0].GetProperty("photo").GetString();
        Assert.Equal("/api/local-node/avatars/faces/morgan.png", path);
        using var response = await SendAsync(new HttpRequestMessage(HttpMethod.Get, path));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"personId\":\" \"}")]
    public async Task Selecting_a_person_without_an_id_is_refused(string? body)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, "/api/local-node/account/mock-person");
        if (body is not null) request.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        using var response = await SendAsync(request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("mock-data.person.required", await CodeAsync(response));
    }

    [Fact]
    public void Concurrent_person_selection_cannot_be_overwritten_by_an_organization_switch()
    {
        var data = new LocalNodeMockData();
        for (var i = 0; i < 20000; i++)
        {
            data.SelectPerson("s", "morgan");
            Parallel.Invoke(() => data.SwitchOrganization("s", "meridian"), () => data.SelectPerson("s", "alex"));
            Assert.Equal("Alex Kim", (string?)data.Account("s")["name"]);
        }
    }

    [Fact]
    public async Task Account_photo_is_served_as_an_image()
    {
        var data = new LocalNodeMockData();
        using var account = await GetJsonAsync("/api/local-node/account", data);
        var path = account.RootElement.GetProperty("organizations")[0].GetProperty("photo").GetString();
        Assert.Equal("/api/local-node/avatars/faces/morgan.png", path);
        using var response = await SendAsync(new HttpRequestMessage(HttpMethod.Get, path), data);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/png", response.Content.Headers.ContentType?.MediaType);
        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, bytes[..8]);
    }

    [Fact]
    public async Task A_session_can_choose_a_one_organization_person_without_changing_another_session()
    {
        var data = new LocalNodeMockData();
        using var put = await SendAsync(new HttpRequestMessage(HttpMethod.Put, "/api/local-node/account/mock-person")
        {
            Content = JsonContent.Create(new { personId = "alex" }),
        }, data, session: "session-a");
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        using var one = await GetJsonAsync("/api/local-node/account", data, "session-a");
        Assert.Equal("Alex Kim", one.RootElement.GetProperty("name").GetString());
        Assert.Equal("lakeside", Assert.Single(one.RootElement.GetProperty("organizations").EnumerateArray()).GetProperty("id").GetString());
        Assert.Equal("lakeside", one.RootElement.GetProperty("currentOrganizationId").GetString());
        using var refused = await SendAsync(SwitchTo("meridian"), data, session: "session-a");
        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
        using var two = await GetJsonAsync("/api/local-node/account", data, "session-b");
        Assert.Equal("Morgan Ortiz", two.RootElement.GetProperty("name").GetString());
        Assert.Equal(2, two.RootElement.GetProperty("organizations").GetArrayLength());
    }

    [Fact]
    public async Task Switching_organization_changes_navigation_for_that_session()
    {
        var data = new LocalNodeMockData();
        using var before = await GetJsonAsync("/api/local-node/navigation/workspaces", data, "session-a");
        Assert.Equal(2, before.RootElement.GetProperty("pack").GetProperty("seedWorkspaces").GetArrayLength());
        using var switched = await SendAsync(SwitchTo("lakeside"), data, session: "session-a");
        Assert.Equal(HttpStatusCode.OK, switched.StatusCode);
        using var after = await GetJsonAsync("/api/local-node/navigation/workspaces", data, "session-a");
        var workspaces = after.RootElement.GetProperty("pack").GetProperty("seedWorkspaces");
        Assert.Equal("portfolio", Assert.Single(workspaces.EnumerateArray()).GetProperty("id").GetString());
        using var other = await GetJsonAsync("/api/local-node/navigation/workspaces", data, "session-b");
        Assert.Equal(2, other.RootElement.GetProperty("pack").GetProperty("seedWorkspaces").GetArrayLength());
    }

    [Fact]
    public async Task Navigation_feed_declares_portfolio_and_campus_tasks()
    {
        using var json = await GetJsonAsync("/api/local-node/navigation/workspaces");
        Assert.True(json.RootElement.GetProperty("configured").GetBoolean());
        var workspaces = json.RootElement.GetProperty("pack").GetProperty("seedWorkspaces");
        Assert.Equal(["portfolio", "campus"], workspaces.EnumerateArray().Select(w => w.GetProperty("id").GetString()!).ToArray());
        Assert.Equal(
            ["assets", "run-report", "admin-authorization"],
            workspaces[0].GetProperty("groups")[0].GetProperty("itemIds").EnumerateArray().Select(i => i.GetString()!).ToArray());
        Assert.Equal("tasks", workspaces[1].GetProperty("groups")[0].GetProperty("itemIds")[0].GetString());
        Assert.Equal("pilot", json.RootElement.GetProperty("pack").GetProperty("panelSet")[0].GetProperty("id").GetString());
    }

    [Fact]
    public async Task A_lan_device_caller_is_refused_the_mock_product_routes()
    {
        using var response = await SendAsync(
            new HttpRequestMessage(HttpMethod.Get, "/api/local-node/account"), lanDevice: true);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public void Mock_data_is_off_unless_configured()
    {
        Assert.Null(LocalNodeMockData.FromConfiguration(Configuration(null), Environment("Development")));
        Assert.Null(LocalNodeMockData.FromConfiguration(Configuration("false"), Environment("Development")));
        Assert.NotNull(LocalNodeMockData.FromConfiguration(Configuration("true"), Environment("Development")));
    }

    [Fact]
    public void Mock_data_refuses_to_start_outside_development()
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => LocalNodeMockData.FromConfiguration(Configuration("true"), Environment("Production")));
        Assert.Contains("LocalNode:MockData:Enabled", error.Message, StringComparison.Ordinal);
        Assert.Null(LocalNodeMockData.FromConfiguration(Configuration(null), Environment("Production")));
    }

    [Fact]
    public void Host_appsettings_declares_mock_data_off()
    {
        var configuration = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: false)
            .Build();
        Assert.Equal("False", configuration["LocalNode:MockData:Enabled"], ignoreCase: true);
    }

    [Fact]
    public void Mock_routes_carry_their_route_fences()
    {
        var builder = WebApplication.CreateBuilder();
        var app = builder.Build();
        MockDataRoutes.Map(app, new LocalNodeMockData());
        var endpoints = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .ToArray();
        // The settings route has a read and a write; every endpoint on a pattern carries the same fence.
        var fences = endpoints
            .GroupBy(endpoint => endpoint.RoutePattern.RawText!)
            .ToDictionary(
                pattern => pattern.Key,
                pattern => Assert.Single(pattern.Select(endpoint => endpoint.Metadata.GetMetadata<RouteFenceMetadata>()?.Kind).Distinct()));
        Assert.Equal(
            ["GET", "PATCH"],
            endpoints.Where(endpoint => endpoint.RoutePattern.RawText == "/api/local-node/account/settings")
                .SelectMany(endpoint => endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods).Order().ToArray());
        Assert.Equal(11, endpoints.Length);
        Assert.Equal(RouteFenceKind.SelectedSessionProduct, fences["/api/local-node/account/settings"]);
        Assert.Equal(RouteFenceKind.DeviceReachableProductData, fences["/api/local-node/navigation/workspaces"]);
        Assert.Equal(RouteFenceKind.SelectedSessionProduct, fences["/api/local-node/pages/{id}"]);
        Assert.Equal(RouteFenceKind.SelectedSessionProduct, fences["/api/local-node/account"]);
        Assert.Equal(RouteFenceKind.SelectedSessionProduct, fences["/api/local-node/records/{kind}"]);
        Assert.Equal(RouteFenceKind.SelectedSessionProduct, fences["/api/local-node/records/{kind}/{id}"]);
        Assert.Equal(RouteFenceKind.SelectedSessionProduct, fences["/api/local-node/records/{kind}/by-tree/{tree}"]);
        Assert.Equal(RouteFenceKind.SelectedSessionProduct, fences["/api/local-node/account/current-organization"]);
        Assert.Equal(RouteFenceKind.SelectedSessionProduct, fences["/api/local-node/account/mock-person"]);
        Assert.Equal(RouteFenceKind.SelectedSessionProduct, fences["/api/local-node/avatars/faces/morgan.png"]);
        Assert.Equal(10, fences.Count);
    }

    private static HttpRequestMessage Change(string body) =>
        new(HttpMethod.Patch, "/api/local-node/account/settings")
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
        };

    private static HttpRequestMessage SwitchTo(string organizationId) =>
        new(HttpMethod.Put, "/api/local-node/account/current-organization")
        {
            Content = JsonContent.Create(new { organizationId }),
        };

    private static IHostEnvironment Environment(string name) => new HostingEnvironment { EnvironmentName = name };

    private static IConfiguration Configuration(string? enabled) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(enabled is null ? [] : [new("LocalNode:MockData:Enabled", enabled)])
            .Build();

    private static (string Key, int Count)[] Groups(JsonElement root) =>
        root.GetProperty("groups").EnumerateArray()
            .Select(group => (group.GetProperty("key").GetString()!, group.GetProperty("count").GetInt32()))
            .ToArray();

    private static async Task<string?> CodeAsync(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("code").GetString();
    }

    private static async Task<JsonDocument> GetJsonAsync(string path, LocalNodeMockData? data = null, string? session = null)
    {
        using var response = await SendAsync(new HttpRequestMessage(HttpMethod.Get, path), data, session: session);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        LocalNodeMockData? data = null,
        bool lanDevice = false,
        string? session = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        app.Use(async (http, next) =>
        {
            if (lanDevice) http.Features.Set(LanListenerRequestFeature.Instance);
            else if (session is not null)
                http.Features.Set(new SelectedSessionRequestPrincipal("account", new TenantId("43300000-0000-4000-8000-000000000000"),
                    new PrincipalUserId("holder"), new CanonicalPartyReference("party"), "membership", 1,
                    [new PinnedGrantOwnerVersion("grant", 1)], 1, session, "coordination"));
            else http.Features.Set(SingleHostTrustedRequestFeature.Instance);
            await next(http);
        });
        MockDataRoutes.Map(app, data ?? new LocalNodeMockData());

        await app.StartAsync();
        try
        {
            var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>();
            using var client = new HttpClient { BaseAddress = new Uri(addresses!.Addresses.First()) };
            using (request)
            {
                var response = await client.SendAsync(request);
                await response.Content.LoadIntoBufferAsync();
                return response;
            }
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }
}
