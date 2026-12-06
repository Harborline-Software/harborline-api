using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using Harborline.Api.Foundation.Packs.Graph;
using Harborline.Api.Foundation.Packs.Model;
using Harborline.Api.Foundation.Packs.Navigation;
using Harborline.Blocks.BuilderDefinitions;
using Harborline.Kernel.SchemaValidation.Records;

namespace Harborline.Api.Foundation.Packs.Install.Admission;

/// <summary>Resolves navigator fields and edges against only the Records types carried by the declaring pack.</summary>
internal static class PackNavigatorRecordAdmission
{
    internal static PackNavigationRefusal? FindRefusal(PackNavigationDeclaration declaration,
        string packageKey, IReadOnlyList<PackComposedItem> composed)
    {
        if (declaration.Navigators.Count == 0)
            return null;

        var types = ReadOwnTypes(packageKey, composed);
        var hierarchies = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var navigator in declaration.Navigators)
        {
            var hierarchy = navigator.Hierarchy.Select(entry => entry.RecordType).ToHashSet(StringComparer.Ordinal);
            hierarchies.Add(navigator.Key, hierarchy);
            foreach (var entry in navigator.Hierarchy)
            {
                if (!types.TryGetValue(entry.RecordType, out var type) || type is null)
                    return UnresolvedType(entry.RecordType);
                if (FindField(type, entry.Label) is null)
                    return UnresolvedField(type, entry.Label);
                if (entry.Order is not null && FindField(type, entry.Order) is null)
                    return UnresolvedField(type, entry.Order);
                if (entry.Parent is null)
                    continue;

                var edge = FindField(type, entry.Parent)?.Reference;
                if (edge is null || !edge.Parent)
                    return new(PackNavigationAdmissionCodes.NavigatorEdgeNotParent,
                        $"'{type.RecordTypeId}.{entry.Parent}' is not a Records parent reference.");
                if (!TargetsHierarchy(edge, hierarchy))
                    return new(PackNavigationAdmissionCodes.NavigatorEdgeTargetOutside,
                        $"'{type.RecordTypeId}.{entry.Parent}' does not target an own-pack type in the navigator hierarchy.");
            }
        }

        foreach (var workspace in declaration.SeedWorkspaces)
        {
            var binding = workspace.NavigatorBinding;
            if (binding is null)
                continue;
            if (!types.TryGetValue(binding.RecordType, out var type) || type is null)
                return UnresolvedType(binding.RecordType);

            // The shared parser already requires the key to be declared in this navigation content.
            var hierarchy = hierarchies[binding.Navigator];
            if (binding.Scope == PackNavigatorScope.NodeAndDescendants && !hierarchy.Contains(binding.RecordType))
                return new(PackNavigationAdmissionCodes.BindingRelationUnresolved,
                    $"Workspace '{workspace.Id}' must bind to a hierarchy type for node-and-descendants.");

            foreach (var fieldKey in binding.References)
            {
                var field = FindField(type, fieldKey);
                if (field is null)
                    return UnresolvedField(type, fieldKey);
                if (field.Reference is null || !TargetsHierarchy(field.Reference, hierarchy))
                    return new(PackNavigationAdmissionCodes.BindingRelationUnresolved,
                        $"'{type.RecordTypeId}.{fieldKey}' does not reference an own-pack type in the navigator hierarchy.");
            }
        }
        return null;
    }

    private static Dictionary<string, RecordTypeDocument?> ReadOwnTypes(
        string packageKey, IReadOnlyList<PackComposedItem> composed)
    {
        var types = new Dictionary<string, RecordTypeDocument?>(StringComparer.Ordinal);
        foreach (var item in composed)
        {
            if (item.Kind != PackContentKind.AssetTypeDefinition || item.PackageKey != packageKey)
                continue;

            string? id = null;
            RecordTypeDocument? document = null;
            try
            {
                id = PackContentReferenceExtractor.RecordsId(item.Kind, JsonNode.Parse(item.CanonicalJson));
                if (id is null)
                    continue;
                var parsed = RecordTypeDefinitionJson.Deserialize(Encoding.UTF8.GetBytes(item.CanonicalJson));
                if (parsed.Envelope is not null && RecordTypeDefinitionJson.FirstMissing(parsed) is null)
                    document = parsed;
            }
            catch (JsonException)
            {
                // A legacy Asset Type or unreadable Records body cannot resolve a navigator type.
            }

            if (id is not null && !types.TryAdd(id, document))
                types[id] = null; // An ambiguous body identity cannot resolve by source ordering.
        }
        return types;
    }

    private static FieldDefinition? FindField(RecordTypeDocument type, string key)
        => type.Fields.FirstOrDefault(field => field.FieldKey == key);

    private static bool TargetsHierarchy(RecordReferenceDefinition edge, HashSet<string> hierarchy)
        => edge.TargetTypeId is not null && edge.TargetClassId is null
            && edge.Pin is null && hierarchy.Contains(edge.TargetTypeId);

    private static PackNavigationRefusal UnresolvedType(string recordType)
        => new(PackNavigationAdmissionCodes.NavigatorTypeUnresolved,
            $"'{recordType}' does not identify one Records type carried by the declaring pack.");

    private static PackNavigationRefusal UnresolvedField(RecordTypeDocument type, string field)
        => new(PackNavigationAdmissionCodes.NavigatorFieldUnresolved,
            $"'{field}' is not a field on '{type.RecordTypeId}'.");
}
