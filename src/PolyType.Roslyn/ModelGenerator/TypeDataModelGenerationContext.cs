using Microsoft.CodeAnalysis;
using System.Collections.Immutable;
using System.Diagnostics;

#nullable enable

namespace PolyType.Roslyn;

/// <summary>
/// Defines an immutable struct encapsulating a snapshot of the current generation state.
/// Used for rolling back the state whenever an unsupported type is encountered in the graph.
/// </summary>
#if POLYTYPE_ROSLYN_PUBLIC
public
#else
internal
#endif
readonly ref struct TypeDataModelGenerationContext
{
    internal TypeDataModelGenerationContext(ImmutableStack<ITypeSymbol> stack, ImmutableDictionary<ITypeSymbol, TypeDataModel> generatedModels)
        : this(stack, generatedModels, new TypeDataModelTraversalState(), 0)
    {
    }

    private TypeDataModelGenerationContext(
        ImmutableStack<ITypeSymbol> stack,
        ImmutableDictionary<ITypeSymbol, TypeDataModel> generatedModels,
        TypeDataModelTraversalState state,
        int depth)
    {
        Stack = stack;
        GeneratedModels = generatedModels;
        State = state;
        Depth = depth;
    }

    internal ImmutableStack<ITypeSymbol> Stack { get; }
    internal ImmutableDictionary<ITypeSymbol, TypeDataModel> GeneratedModels { get; }
    internal TypeDataModelTraversalState State { get; }
    internal int Depth { get; }

    internal TypeDataModelGenerationContext Push(ITypeSymbol type) => new(Stack.Push(type), GeneratedModels, State, Depth + 1);
    internal TypeDataModelGenerationContext Commit(TypeDataModel type)
    {
        Debug.Assert(GeneratedModels.KeyComparer.Equals(type.Type, Stack.Peek()));
        return new(Stack.Pop(), GeneratedModels.SetItem(type.Type, type), State, Depth - 1);
    }
}

internal sealed class TypeDataModelTraversalState
{
    internal bool DepthLimitExceeded { get; set; }
}