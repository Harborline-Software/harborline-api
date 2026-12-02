using System.Collections.Concurrent;
using System.Text.Json.Nodes;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace Harborline.Api.LocalNodeHost.MockData;

/// <summary>
/// T-1311 — the v7 mock dataset the node serves while the platform has no page, record or account service:
/// page definitions, the records of each list page's kind, the signed-in account and the navigation feed.
/// The JSON under <c>MockData/</c> is the content harborline-app kept as fixtures, embedded as resources.
/// </summary>
/// <remarks>
/// Off by default. <c>LocalNode:MockData:Enabled=true</c> turns it on, and only in the Development environment:
/// the node refuses to start with it on anywhere else, so a real install can never serve mock data.
/// </remarks>
public sealed class LocalNodeMockData
{
    /// <summary>The configuration switch.</summary>
    public const string EnabledKey = "LocalNode:MockData:Enabled";

    private const string ResourcePrefix = "Harborline.Api.LocalNodeHost.MockData.";

    // Kept as text and parsed per request: a parsed JsonNode materializes lazily and is not safe to share.
    private readonly Dictionary<string, string> _pages;
    private readonly string _account;
    private readonly string[] _organizationIds;
    // The current organization per session. A caller with no session (the dev single-host node, the desktop bearer)
    // shares one entry.
    // ponytail: one entry per session ever seen, never evicted; fine for a dev-only mock, bound it if that changes.
    private readonly ConcurrentDictionary<string, string> _currentOrganization = new(StringComparer.Ordinal);
    private const string NoSession = "";

    /// <summary>Loads the embedded dataset.</summary>
    public LocalNodeMockData()
    {
        var assembly = typeof(LocalNodeMockData).Assembly;
        _pages = assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(ResourcePrefix + "pages.", StringComparison.Ordinal))
            .Select(name => (Name: name, Text: Read(name)))
            // A page is addressed by its id; the settings catalogue has none and goes by its file name.
            .ToDictionary(
                item => (string?)JsonNode.Parse(item.Text)!["id"] ?? item.Name[(ResourcePrefix + "pages.").Length..^".json".Length],
                item => item.Text,
                StringComparer.Ordinal);
        _account = Read(ResourcePrefix + "account.json");
        Navigation = Read(ResourcePrefix + "navigation-workspaces.json");
        _organizationIds = JsonNode.Parse(_account)!["organizations"]!.AsArray().Select(org => (string)org!["id"]!).ToArray();
    }

    /// <summary>The navigation feed, in the <c>/api/local-node/navigation/workspaces</c> response shape.</summary>
    public string Navigation { get; }

    /// <summary>The page with this id as JSON text, or null.</summary>
    public string? Page(string id) => _pages.GetValueOrDefault(id);

    /// <summary>The list page whose records are of this kind (its <c>list</c>), or null.</summary>
    public JsonObject? ListPage(string kind) =>
        _pages.Values.Select(text => JsonNode.Parse(text)!.AsObject()).FirstOrDefault(page => (string?)page["list"] == kind);

    /// <summary>The account with this session's current organization (the first one until the session switches).</summary>
    public JsonObject Account(string? session) =>
        WithCurrent(_currentOrganization.GetValueOrDefault(session ?? NoSession, _organizationIds[0]));

    /// <summary>
    /// Makes an organization current for this session and returns the account with it; null when the account has no
    /// organization with this id.
    /// </summary>
    public JsonObject? SwitchOrganization(string? session, string organizationId)
    {
        if (!_organizationIds.Contains(organizationId, StringComparer.Ordinal))
            return null;
        _currentOrganization[session ?? NoSession] = organizationId;
        return WithCurrent(organizationId);
    }

    private JsonObject WithCurrent(string organizationId)
    {
        var account = JsonNode.Parse(_account)!.AsObject();
        account["currentOrganizationId"] = organizationId;
        return account;
    }

    /// <summary>
    /// The dataset when <see cref="EnabledKey"/> is true, else null. Throws when it is true outside Development.
    /// </summary>
    public static LocalNodeMockData? FromConfiguration(IConfiguration configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);
        if (!configuration.GetValue<bool>(EnabledKey))
            return null;
        if (!environment.IsDevelopment())
            throw new InvalidOperationException(
                $"{EnabledKey} is set in the '{environment.EnvironmentName}' environment. Mock data is served only in Development.");
        return new LocalNodeMockData();
    }

    private static string Read(string resource)
    {
        using var stream = typeof(LocalNodeMockData).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"Missing mock data resource '{resource}'.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
