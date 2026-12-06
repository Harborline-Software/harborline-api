using System.Collections.Concurrent;
using System.Text.Json;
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
    // Every session starts as Morgan in Meridian.
    private static readonly (string Person, string Organization) Start = ("morgan", "meridian");
    // T-1317 — the account fields a mock settings page may change: a row's control, the account value it edits and
    // the input's limit (the v7 prototype's <input id="prof-call" maxlength="40">). A control a page declares but this
    // table lacks, such as the working hours, stays read-only.
    private static readonly Dictionary<string, Editable> Editables = new(StringComparer.Ordinal)
    {
        ["profCall"] = new("profile", "call", 40),
    };
    // Immutable, so one list serves every request; the JSON for a read is built per request.
    private readonly IReadOnlyList<AdmittedField> _admitted;
    // The changes a session made to each person's account, by field. A session's own entry is replaced whole under
    // the session lock, so a read without the lock sees one write or the next.
    private readonly ConcurrentDictionary<(string Session, string Person), IReadOnlyDictionary<string, string>> _changes = new();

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
        _admitted = AdmittedFields(_pages.Values.Select(text => JsonNode.Parse(text)!));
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
        var key = session ?? NoSession;
        var state = _sessions.GetValueOrDefault(key, Start);
        return WithCurrent(key, state.Person, state.Organization);
    }

    /// <summary>
    /// The settings fields this session may change, as the mock pages declare them, each with the current person's
    /// value.
    /// </summary>
    public JsonObject Settings(string? session) => SettingsOf(Account(session));

    /// <summary>
    /// Applies every change or none. Returns the refusal code when a field is not admitted
    /// (<c>mock-data.field.not_admitted</c>) or a value is not a non-blank string within the field's limit
    /// (<c>mock-data.field.invalid</c>); otherwise the settings with the changes.
    /// </summary>
    public (string? Refusal, JsonObject? Settings) ChangeSettings(string? session, JsonObject changes)
    {
        var fields = _admitted.ToDictionary(field => field.Field, StringComparer.Ordinal);
        var unknown = changes.Any(change => !fields.ContainsKey(change.Key));
        if (unknown) return ("mock-data.field.not_admitted", null);
        var accepted = new Dictionary<string, string>(changes.Count, StringComparer.Ordinal);
        foreach (var (field, value) in changes)
        {
            var text = ReadSettingText(value);
            if (string.IsNullOrWhiteSpace(text) || text.Length > fields[field].MaxLength)
                return ("mock-data.field.invalid", null);
            accepted.Add(field, text);
        }
        lock (_sessionLock)
        {
            var key = session ?? NoSession;
            var person = _sessions.GetValueOrDefault(key, Start).Person;
            var merged = new Dictionary<string, string>(
                _changes.GetValueOrDefault((key, person), new Dictionary<string, string>()), StringComparer.Ordinal);
            foreach (var (field, value) in accepted) merged[field] = value;
            _changes[(key, person)] = merged;
            return (null, SettingsOf(Account(session)));
        }
    }

    private static string? ReadSettingText(JsonNode? node)
    {
        if (node is not JsonValue value || value.GetValueKind() != JsonValueKind.String) return null;
        try
        {
            return value.GetValue<string>();
        }
        catch (InvalidOperationException)
        {
            // A JSON-backed string can fail decoding on access. Refuse it before committing any field.
            return null;
        }
    }

    /// <summary>
    /// The fields a set of page definitions admits for change: each row whose control is an editable account field, in
    /// page and row order, once per field.
    /// </summary>
    internal static IReadOnlyList<AdmittedField> AdmittedFields(IEnumerable<JsonNode> pages)
    {
        var admitted = new Dictionary<string, AdmittedField>(StringComparer.Ordinal);
        foreach (var page in pages)
        {
            var blocks = page["blocks"] as JsonArray ?? [];
            foreach (var row in blocks.SelectMany(block => block!["options"]?["rows"] as JsonArray ?? []))
            {
                var control = (string?)row!["control"];
                if (control is null || !Editables.TryGetValue(control, out var editable)) continue;
                admitted.TryAdd(editable.Field,
                    new AdmittedField(editable.Field, (string?)page["id"], (string?)row["row"], control, editable.MaxLength));
            }
        }
        return [.. admitted.Values];
    }

    private JsonObject SettingsOf(JsonObject account) => new()
    {
        ["fields"] = new JsonArray([.. _admitted.Select(field =>
        {
            var editable = Editables[field.Control];
            return (JsonNode)new JsonObject
            {
                ["field"] = field.Field,
                ["page"] = field.Page,
                ["row"] = field.Row,
                ["control"] = field.Control,
                ["maxLength"] = field.MaxLength,
                ["value"] = account[editable.Section]![editable.Key]!.DeepClone(),
            };
        })]),
    };

    /// <summary>Selects a mock person for this session, or returns null if unknown.</summary>
    public JsonObject? SelectPerson(string? session, string personId)
    {
        if (!_accounts.TryGetValue(personId, out var text)) return null;
        var organization = (string)JsonNode.Parse(text)!["organizations"]![0]!["id"]!;
        var key = session ?? NoSession;
        lock (_sessionLock) _sessions[key] = (personId, organization);
        return WithCurrent(key, personId, organization);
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
            var state = _sessions.GetValueOrDefault(key, Start);
            var account = JsonNode.Parse(_accounts[state.Person])!;
            if (!account["organizations"]!.AsArray().Any(org => (string?)org!["id"] == organizationId))
                return null;
            _sessions[key] = (state.Person, organizationId);
            return WithCurrent(key, state.Person, organizationId);
        }
    }

    private JsonObject WithCurrent(string session, string personId, string organizationId)
    {
        var account = JsonNode.Parse(_accounts[personId])!.AsObject();
        account["currentOrganizationId"] = organizationId;
        var changes = _changes.GetValueOrDefault((session, personId), new Dictionary<string, string>());
        foreach (var editable in Editables.Values)
        {
            var changed = changes.TryGetValue(editable.Field, out var value);
            if (changed) account[editable.Section]![editable.Key] = value;
        }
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

    /// <summary>A settings field a mock page admits for change, and the row that declares it.</summary>
    internal sealed record AdmittedField(string Field, string? Page, string? Row, string Control, int MaxLength);

    private sealed record Editable(string Section, string Key, int MaxLength)
    {
        public string Field => $"{Section}.{Key}";
    }

    private static string Read(string resource)
    {
        using var stream = typeof(LocalNodeMockData).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"Missing mock data resource '{resource}'.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
