using PolyType.Roslyn;

namespace PolyType.FastPathMessagePack.SourceGenerator;

internal enum CodecKind
{
    Scalar,
    Binary,
    Object,
    Array,
    List,
    Dictionary,
    Optional,
    Enum,
}

internal sealed record TypeRef(string Name, string Identifier, string QualifiedIdentifier, string? ScalarToken);

internal sealed record MemberModel(string Name, string Identifier, string Type, TypeRef Codec, bool CanSet);

internal sealed record CodecModel(TypeRef Type, bool CanBeNull, CodecKind Kind)
{
    public TypeRef? Element { get; init; }
    public TypeRef? Key { get; init; }
    public ImmutableEquatableArray<MemberModel> Members { get; init; } = ImmutableEquatableArray<MemberModel>.Empty;
    public ImmutableEquatableArray<int> ConstructorMembers { get; init; } = ImmutableEquatableArray<int>.Empty;
}

internal sealed record WitnessModel(
    TypeRef Type, string Namespace, string Name, ImmutableEquatableArray<TypeRef> Roots, ImmutableEquatableArray<CodecModel> Codecs);

internal sealed record RootModel(string Identifier, string Namespace, string WitnessName, TypeRef Type);

internal sealed record GenerationModel(ImmutableEquatableArray<CodecModel> Codecs, ImmutableEquatableArray<RootModel> Roots);
