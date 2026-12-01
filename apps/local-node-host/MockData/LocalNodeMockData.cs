using System.Text.Json.Nodes;

using Microsoft.Extensions.Configuration;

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
    // ponytail: one process-wide current organization, the single mock user's; per-session state when a real
    // account service replaces this.
    private volatile string _currentOrganizationId;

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
        _currentOrganizationId = _organizationIds[0];
    }

    /// <summary>The navigation feed, in the <c>/api/local-node/navigation/workspaces</c> response shape.</summary>
    public string Navigation { get; }

    /// <summary>The page with this id as JSON text, or null.</summary>
    public string? Page(string id) => _pages.GetValueOrDefault(id);

    /// <summary>The list page whose records are of this kind (its <c>list</c>), or null.</summary>
    public JsonObject? ListPage(string kind) =>
        _pages.Values.Select(text => JsonNode.Parse(text)!.AsObject()).FirstOrDefault(page => (string?)page["list"] == kind);

    /// <summary>The account with the current organization's id.</summary>
    public JsonObject Account()
    {
        var account = JsonNode.Parse(_account)!.AsObject();
        account["currentOrganizationId"] = _currentOrganizationId;
        return account;
    }

    /// <summary>Makes an organization of the account current; false when the account has none with this id.</summary>
    public bool SwitchOrganization(string organizationId)
    {
        if (!_organizationIds.Contains(organizationId, StringComparer.Ordinal))
            return false;
        _currentOrganizationId = organizationId;
        return true;
    }

    /// <summary>
    /// The dataset when <see cref="EnabledKey"/> is true, else null. Throws when it is true outside Development.
    /// </summary>
    public static LocalNodeMockData? FromConfiguration(IConfiguration configuration, string environmentName)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (!configuration.GetValue<bool>(EnabledKey))
            return null;
        if (!string.Equals(environmentName, "Development", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"{EnabledKey} is set in the '{environmentName}' environment. Mock data is served only in Development.");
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
