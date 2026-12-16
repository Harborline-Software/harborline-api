using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Harborline.Api.LocalNodeHost.Tests.ArchTests;

// The caller supplies a semantic model so unrelated types named File or FileStream are
// not treated as System.IO. This scanner inspects source; it never invokes a writer.
internal static class DurableWriteFileScan
{
    internal static IEnumerable<SyntaxNode> FindSites(SemanticModel model)
    {
        foreach (var node in model.SyntaxTree.GetRoot().DescendantNodes())
        {
            if (node is InvocationExpressionSyntax invocation
                && IsCandidateInvocation(invocation.Expression)
                && model.GetSymbolInfo(invocation).Symbol is IMethodSymbol method
                && (IsFileWrite(method)
                    || IsFileOpenForWrite(model, invocation, method)
                    || IsStoragePortWrite(method)
                    || IsStreamWrite(model, invocation, method)))
            {
                yield return invocation;
            }
            else if (node is BaseObjectCreationExpressionSyntax creation
                && model.GetSymbolInfo(creation).Symbol is IMethodSymbol constructor
                && (IsSystemIo(constructor.ContainingType, "FileStream")
                        && OpensForWrite(model, creation)
                    || IsSystemIo(constructor.ContainingType, "StreamWriter")
                        && constructor.Parameters.FirstOrDefault()?.Type.SpecialType == SpecialType.System_String))
            {
                yield return creation;
            }
        }
    }

    private static bool IsCandidateInvocation(ExpressionSyntax expression)
    {
        var name = expression switch
        {
            MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
            MemberBindingExpressionSyntax binding => binding.Name.Identifier.ValueText,
            SimpleNameSyntax simple => simple.Identifier.ValueText,
            _ => null,
        };
        return name is not null
            && (name.StartsWith("Write", StringComparison.Ordinal)
                || name.StartsWith("Append", StringComparison.Ordinal)
                || name is "Move" or "Copy" or "Delete" or "Replace" or "Create" or "CreateText" or "OpenWrite" or "Open" or "OpenHandle"
                    or "CopyTo" or "CopyToAsync" or "BeginWrite" or "SetLength"
                    or "OpenAsync" or "SetAsync" or "CompareExchangeAsync" or "DeleteAsync" or "RotateKeyAsync"
                    or "SetKeyAsync" or "DeleteKeyAsync" or "TryMoveKeyAsync" or "TryCreate" or "TryCreateAsync" or "DeleteByPrefixAsync");
    }

    private static bool IsFileWrite(IMethodSymbol method) =>
        IsSystemIo(method.ContainingType, "File")
        && (method.Name.StartsWith("Write", StringComparison.Ordinal)
            || method.Name.StartsWith("Append", StringComparison.Ordinal)
            || method.Name is "Move" or "Copy" or "Delete" or "Replace" or "Create" or "CreateText" or "OpenWrite");

    private static bool IsFileOpenForWrite(
        SemanticModel model, InvocationExpressionSyntax invocation, IMethodSymbol method)
    {
        if (!IsSystemIo(method.ContainingType, "File") || method.Name is not ("Open" or "OpenHandle"))
            return false;

        var operation = model.GetOperation(invocation) as Microsoft.CodeAnalysis.Operations.IInvocationOperation;
        return !IsProvenReadOnlyOpen(operation?.Arguments ?? []);
    }

    private static bool IsStreamWrite(
        SemanticModel model, InvocationExpressionSyntax invocation, IMethodSymbol method)
    {
        if (!DerivesFromSystemIo(method.ContainingType, "Stream"))
            return false;

        if (model.GetOperation(invocation) is not Microsoft.CodeAnalysis.Operations.IInvocationOperation call)
            return false;

        if (method.Name is "CopyTo" or "CopyToAsync")
            return MayWriteDurably(call.Arguments.FirstOrDefault(argument => argument.Parameter?.Name == "destination")?.Value);

        return method.Name is "Write" or "WriteAsync" or "WriteByte" or "BeginWrite" or "SetLength"
            && MayWriteDurably(call.Instance);
    }

    private static bool MayWriteDurably(IOperation? operation)
    {
        while (operation is Microsoft.CodeAnalysis.Operations.IConversionOperation conversion)
            operation = conversion.Operand;

        // Exclude known in-memory destinations. Stream-typed calls and wrappers
        // have no general proof of storage at a call site, so retain them for
        // classification instead of quietly assuming they are non-durable.
        return operation?.Type is not INamedTypeSymbol type || !DerivesFromSystemIo(type, "MemoryStream");
    }

    private static bool DerivesFromSystemIo(INamedTypeSymbol type, string name)
    {
        for (INamedTypeSymbol? candidate = type; candidate is not null; candidate = candidate.BaseType)
        {
            if (IsSystemIo(candidate, name))
                return true;
        }

        return false;
    }

    private static bool IsStoragePortWrite(IMethodSymbol method)
    {
        if (IsStoragePortMember(method))
            return true;

        foreach (var contract in method.ContainingType.AllInterfaces)
        {
            foreach (var member in contract.GetMembers(method.Name).OfType<IMethodSymbol>())
            {
                if (IsStoragePortMember(member)
                    && SymbolEqualityComparer.Default.Equals(
                        method.ContainingType.FindImplementationForInterfaceMember(member), method))
                    return true;
            }
        }

        return false;
    }

    private static bool IsStoragePortMember(IMethodSymbol member) =>
        member.ContainingType.ToDisplayString() switch
        {
            "Harborline.Api.Foundation.LocalFirst.Encryption.IEncryptedStore" =>
                member.Name is "OpenAsync" or "SetAsync" or "CompareExchangeAsync" or "DeleteAsync" or "RotateKeyAsync",
            "Harborline.Api.Foundation.LocalFirst.Encryption.IKeystore" =>
                member.Name is "SetKeyAsync" or "DeleteKeyAsync",
            "Harborline.Api.Foundation.LocalFirst.Encryption.IAtomicKeystore" =>
                member.Name is "TryMoveKeyAsync",
            "Harborline.Api.Foundation.Recovery.TenantKey.IStoredTenantKeyStore" =>
                member.Name is "TryCreate" or "TryCreateAsync" or "DeleteAsync" or "DeleteByPrefixAsync",
            _ => false,
        };

    private static bool OpensForWrite(
        SemanticModel model, BaseObjectCreationExpressionSyntax creation)
    {
        // An opaque handle or FileStreamOptions value does not prove the open is read-only.
        var operation = model.GetOperation(creation) as Microsoft.CodeAnalysis.Operations.IObjectCreationOperation;
        return !IsProvenReadOnlyOpen(operation?.Arguments ?? []);
    }

    private static bool IsProvenReadOnlyOpen(
        IEnumerable<Microsoft.CodeAnalysis.Operations.IArgumentOperation> arguments)
    {
        var access = arguments.FirstOrDefault(argument => argument.Parameter?.Name == "access")?.Value.ConstantValue;
        var mode = arguments.FirstOrDefault(argument => argument.Parameter?.Name == "mode")?.Value.ConstantValue;
        if (access is not { HasValue: true, Value: int accessValue } || accessValue != (int)FileAccess.Read
            || mode is not { HasValue: true, Value: int modeValue } || modeValue != (int)FileMode.Open)
            return false;

        var options = arguments.FirstOrDefault(argument => argument.Parameter?.Name == "options");
        return options is null
            || (options.Value.ConstantValue is { HasValue: true, Value: int optionFlags }
                && (optionFlags & (int)FileOptions.DeleteOnClose) == 0);
    }

    private static bool IsSystemIo(INamedTypeSymbol type, string name) =>
        type.Name == name && type.ContainingNamespace.ToDisplayString() == "System.IO";
}
