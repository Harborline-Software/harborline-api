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
    private readonly Dictionary<string, string> _accounts;
    private readonly Dictionary<string, string> _navigation;
    private readonly object _sessionLock = new();
    internal byte[] Photo { get; }
    // The current organization per session. A caller with no session (the dev single-host node, the desktop bearer)
    // shares one entry.
    // shortcut: sessions are never evicted, bound this if mock data is used beyond development.
    private readonly ConcurrentDictionary<string, (string Person, string Organization)> _sessions = new(StringComparer.Ordinal);
    private const string NoSession = "";

    /// <summary>Loads the embedded dataset.</summary>
    public LocalNodeMockData()
    {
        var assembly = typeof(LocalNodeMockData).Assembly;
        using (var photo = assembly.GetManifestResourceStream(ResourcePrefix + "avatars.morgan.png")
            ?? throw new InvalidOperationException("Missing mock avatar resource."))
        using (var bytes = new MemoryStream())
        {
            photo.CopyTo(bytes);
            Photo = bytes.ToArray();
        }
        _pages = assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(ResourcePrefix + "pages.", StringComparison.Ordinal))
            .Select(name => (Name: name, Text: Read(name)))
            // A page is addressed by its id; the settings catalogue has none and goes by its file name.
            .ToDictionary(
                item => (string?)JsonNode.Parse(item.Text)!["id"] ?? item.Name[(ResourcePrefix + "pages.").Length..^".json".Length],
                item => item.Text,
                StringComparer.Ordinal);
        _accounts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["morgan"] = Read(ResourcePrefix + "account.json"),
            ["alex"] = Read(ResourcePrefix + "account-alex.json"),
        };
        _navigation = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["meridian"] = Read(ResourcePrefix + "navigation-workspaces.json"),
            ["lakeside"] = Read(ResourcePrefix + "navigation-lakeside.json"),
        };
    }

    /// <summary>The current organization's navigation feed.</summary>
    public string Navigation(string? session) => _navigation[(string)Account(session)["currentOrganizationId"]!];

    /// <summary>The page with this id as JSON text, or null.</summary>
    public string? Page(string id) => _pages.GetValueOrDefault(id);

    /// <summary>The list page whose records are of this kind (its <c>list</c>), or null.</summary>
    public JsonObject? ListPage(string kind) =>
        _pages.Values.Select(text => JsonNode.Parse(text)!.AsObject()).FirstOrDefault(page => (string?)page["list"] == kind);

    /// <summary>The account with this session's current organization (the first one until the session switches).</summary>
    public JsonObject Account(string? session)
    {
        var state = _sessions.GetValueOrDefault(session ?? NoSession, (Person: "morgan", Organization: "meridian"));
        return WithCurrent(state.Person, state.Organization);
    }

    /// <summary>Selects a mock person for this session, or returns null if unknown.</summary>
    public JsonObject? SelectPerson(string? session, string personId)
    {
        if (!_accounts.TryGetValue(personId, out var text)) return null;
        var organization = (string)JsonNode.Parse(text)!["organizations"]![0]!["id"]!;
        lock (_sessionLock) _sessions[session ?? NoSession] = (personId, organization);
        return WithCurrent(personId, organization);
    }

    /// <summary>
    /// Makes an organization current for this session and returns the account with it; null when the account has no
    /// organization with this id.
    /// </summary>
    public JsonObject? SwitchOrganization(string? session, string organizationId)
    {
        lock (_sessionLock)
        {
            var key = session ?? NoSession;
            var state = _sessions.GetValueOrDefault(key, (Person: "morgan", Organization: "meridian"));
            var account = JsonNode.Parse(_accounts[state.Person])!;
            if (!account["organizations"]!.AsArray().Any(org => (string?)org!["id"] == organizationId))
                return null;
            _sessions[key] = (state.Person, organizationId);
            return WithCurrent(state.Person, organizationId);
        }
    }

    private JsonObject WithCurrent(string personId, string organizationId)
    {
        var account = JsonNode.Parse(_accounts[personId])!.AsObject();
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
