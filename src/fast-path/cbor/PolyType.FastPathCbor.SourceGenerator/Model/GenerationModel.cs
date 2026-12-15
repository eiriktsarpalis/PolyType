using PolyType.Roslyn;

namespace PolyType.FastPathCbor.SourceGenerator;

internal sealed record GenerationModel(
    ImmutableEquatableArray<ConverterModel> Converters,
    ImmutableEquatableArray<RootModel> Roots);

internal sealed record RootModel(string Identifier, string? Namespace, ImmutableEquatableArray<string> Declarations, TypeRef Type);

internal sealed record TypeRef(string Name, string Converter, bool IsValueType)
{
    public string NullableName => IsValueType ? Name : Name + "?";
}

internal sealed record ConverterModel(
    TypeRef Type, string Kind, string? WriteBody = null, string? ReadBody = null,
    TypeRef? Element = null, TypeRef? Key = null, ObjectModel? Object = null);

internal sealed record ObjectModel(
    ImmutableEquatableArray<WriteProperty> Properties,
    ImmutableEquatableArray<ReadSlot> Slots,
    string Construction,
    ImmutableEquatableArray<MemberAssignment> Assignments);

internal sealed record WriteProperty(string Name, string Access, TypeRef Type);
internal sealed record ReadSlot(string Name, TypeRef Type, string DefaultValue, bool Required);
internal sealed record MemberAssignment(string Access, int Slot);
