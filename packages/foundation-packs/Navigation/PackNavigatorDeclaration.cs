namespace Harborline.Api.Foundation.Packs.Navigation;

/// <summary>A shared navigator declared by one pack; section bindings refer to its stable key.</summary>
public sealed record PackNavigatorDeclaration(
    string Key,
    string LabelKey,
    string RootLabelKey,
    IReadOnlyList<PackNavigatorHierarchyEntry> Hierarchy,
    IReadOnlyList<string> Presentations,
    string DefaultPresentation);

public sealed record PackNavigatorHierarchyEntry(string RecordType, string? Parent, string Label, string? Order);

public sealed record PackNavigatorBinding(
    string Navigator,
    string RecordType,
    PackNavigatorScope Scope,
    IReadOnlyList<string> References);

public enum PackNavigatorScope
{
    NodeAndDescendants,
    ThroughReference,
    ThroughAnyReference,
}
