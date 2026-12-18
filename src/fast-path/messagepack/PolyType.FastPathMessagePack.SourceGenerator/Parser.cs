using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using PolyType.Roslyn;
using PolyType.Roslyn.Helpers;
using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;

namespace PolyType.FastPathMessagePack.SourceGenerator;

internal static class Parser
{
    public static (WitnessModel? Model, string? Error, Location Location) Parse(GeneratorAttributeSyntaxContext context, CancellationToken token)
    {
        var witness = (INamedTypeSymbol)context.TargetSymbol;
        var declaration = (TypeDeclarationSyntax)context.TargetNode;
        Location location = declaration.Identifier.GetLocation();
        if (declaration is not ClassDeclarationSyntax || witness.ContainingType is not null || witness.IsGenericType || witness.IsStatic ||
            declaration.Modifiers.Any(modifier => modifier.ValueText == "file") ||
            !declaration.Modifiers.Any(SyntaxKind.PartialKeyword))
        {
            return (null, "The MessagePack witness must be a non-static, non-generic, top-level partial class.", location);
        }

        var extractor = new Extractor(context.SemanticModel.Compilation, token);
        var roots = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        foreach (AttributeData attribute in context.Attributes)
        {
            if (attribute.ConstructorArguments.FirstOrDefault().Value is not ITypeSymbol type || type.ContainsGenericParameters())
            {
                return (null, "A MessagePack root must be a closed type.", location);
            }

            TypeDataModelGenerationStatus status = extractor.IncludeType(type);
            if (status is TypeDataModelGenerationStatus.TraversalDepthExceeded)
            {
                return (null, $"The type graph for '{type}' exceeds the maximum traversal depth of {extractor.MaxTraversalDepth}. It may contain expanding generic recursion.", location);
            }

            if (status is not TypeDataModelGenerationStatus.Success)
            {
                return (null, $"Cannot extract a MessagePack model for '{type}'.", location);
            }

            roots.Add(type);
        }

        TypeDataModel[] types = extractor.GeneratedModels.Values.OrderBy(m => m.Type.GetFullyQualifiedName(), StringComparer.Ordinal).ToArray();
        Dictionary<ITypeSymbol, TypeRef> typeRefs = new(SymbolEqualityComparer.Default);
        foreach (TypeDataModel model in types)
        {
            if (!CanNameType(model.Type))
            {
                return (null, $"'{model.Type}' is not supported by the MessagePack fast path.", location);
            }

            typeRefs.Add(model.Type, CreateTypeRef(model.Type));
        }

        List<CodecModel> codecs = [];
        foreach (TypeDataModel model in types)
        {
            token.ThrowIfCancellationRequested();
            if (Project(model, typeRefs) is not { } codec)
            {
                return (null, $"'{model.Type}' is not supported by the MessagePack fast path.", location);
            }

            codecs.Add(codec);
        }

        string ns = witness.ContainingNamespace.IsGlobalNamespace ? string.Empty : witness.ContainingNamespace.ToDisplayString();
        return (new(CreateTypeRef(witness), ns, TypeIdentifierHelpers.EscapeKeywordIdentifier(witness.Name),
            roots.Select(root => typeRefs[root]).OrderBy(type => type.Name, StringComparer.Ordinal).ToImmutableEquatableArray(),
            codecs.ToImmutableEquatableArray()), null, location);
    }

    public static GenerationModel Combine(ImmutableArray<WitnessModel> witnesses, CancellationToken token)
    {
        CodecModel[] codecs = witnesses.SelectMany(witness => witness.Codecs)
            .GroupBy(codec => codec.Type.Name, StringComparer.Ordinal).Select(group => group.First())
            .OrderBy(codec => codec.Type.Name, StringComparer.Ordinal).ToArray();

        Dictionary<string, TypeRef> types = AssignIdentifiers(codecs.Select(codec => codec.Type), token);
        Dictionary<string, TypeRef> witnessTypes = AssignIdentifiers(witnesses.Select(witness => witness.Type).Distinct(), token);

        var converters = codecs.Select(codec => codec with
        {
            Type = Resolve(codec.Type),
            Element = codec.Element is { } element ? Resolve(element) : null,
            Key = codec.Key is { } key ? Resolve(key) : null,
            Members = codec.Members.Select(member => member with { Codec = Resolve(member.Codec) }).ToImmutableEquatableArray(),
        }).ToImmutableEquatableArray();

        var roots = witnesses.OrderBy(witness => witness.Type.Name, StringComparer.Ordinal)
            .SelectMany(witness => witness.Roots.Select(root => new RootModel(
                $"{witnessTypes[witness.Type.Name].Identifier}.{types[root.Name].Identifier}", witness.Namespace, witness.Name, Resolve(root))))
            .Distinct().ToImmutableEquatableArray();

        return new(converters, roots);

        TypeRef Resolve(TypeRef type) => types[type.Name];
    }

    private static Dictionary<string, TypeRef> AssignIdentifiers(IEnumerable<TypeRef> types, CancellationToken token)
    {
        TypeRef[] ordered = types.OrderBy(type => type.Name, StringComparer.Ordinal).ToArray();
        Dictionary<string, int> nameCounts = ordered.GroupBy(type => type.Identifier, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);
        HashSet<string> usedIdentifiers = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, TypeRef> result = new(StringComparer.Ordinal);
        foreach (TypeRef type in ordered)
        {
            token.ThrowIfCancellationRequested();
            string baseName = nameCounts[type.Identifier] == 1 ? type.Identifier : type.QualifiedIdentifier;
            string identifier = baseName;
            int suffix = 1;
            while (!usedIdentifiers.Add(identifier))
            {
                identifier = baseName + "_" + (suffix++).ToString(CultureInfo.InvariantCulture);
            }

            result.Add(type.Name, type with { Identifier = identifier });
        }

        return result;
    }

    private static TypeRef CreateTypeRef(ITypeSymbol type) =>
        new(type.GetFullyQualifiedName(), type.CreateTypeIdentifier([]), type.CreateTypeIdentifier([], includeNamespaces: true), GetScalarToken(type));

    private static bool CanNameType(ITypeSymbol type) => type switch
    {
        IArrayTypeSymbol array => CanNameType(array.ElementType),
        INamedTypeSymbol named => (named.ContainingType is not { } containing || CanNameType(containing)) &&
            named.TypeArguments.All(CanNameType),
        IDynamicTypeSymbol or ITypeParameterSymbol => true,
        _ => false,
    };

    private static CodecModel? Project(TypeDataModel model, Dictionary<ITypeSymbol, TypeRef> types)
    {
        ITypeSymbol type = model.Type;
        TypeRef typeRef = types[type];
        bool canBeNull = type.IsReferenceType;
        if (typeRef.ScalarToken is not null)
        {
            return new(typeRef, canBeNull, CodecKind.Scalar);
        }

        if (IsBinary(type))
        {
            return new(typeRef, true, CodecKind.Binary);
        }

        switch (model)
        {
            case OptionalDataModel optional when types.TryGetValue(optional.ElementType, out TypeRef? element):
                return new(typeRef, true, CodecKind.Optional) { Element = element };
            case EnumDataModel @enum when types.TryGetValue(@enum.UnderlyingType, out TypeRef? underlying):
                return new(typeRef, false, CodecKind.Enum) { Element = underlying };
            case EnumerableDataModel { EnumerableKind: EnumerableKind.ArrayOfT } array when types.TryGetValue(array.ElementType, out TypeRef? element):
                return new(typeRef, true, CodecKind.Array) { Element = element };
            case EnumerableDataModel list when IsCollection(type, "List`1") && types.TryGetValue(list.ElementType, out TypeRef? element):
                return new(typeRef, true, CodecKind.List) { Element = element };
            case DictionaryDataModel dictionary when IsCollection(type, "Dictionary`2") &&
                types.TryGetValue(dictionary.KeyType, out TypeRef? key) && types.TryGetValue(dictionary.ValueType, out TypeRef? value):
                return new(typeRef, true, CodecKind.Dictionary) { Key = key, Element = value };
            case ObjectDataModel obj when !type.IsAbstract && type.TypeKind is TypeKind.Class or TypeKind.Struct &&
                type.SpecialType != SpecialType.System_Object && obj.DerivedTypes.IsEmpty:
                return ProjectObject(obj, typeRef, types);
            default:
                return null;
        }
    }

    private static CodecModel? ProjectObject(ObjectDataModel model, TypeRef type, Dictionary<ITypeSymbol, TypeRef> types)
    {
        List<MemberModel> members = [];
        var properties = model.Properties.ToArray();
        foreach (PropertyDataModel property in properties)
        {
            if (!property.IncludeGetter || !property.IsGetterAccessible || property.IsRequiredBySyntax ||
                !types.TryGetValue(property.PropertyType, out TypeRef? memberType))
            {
                return null;
            }

            bool canSet = property is { IncludeSetter: true, IsSetterAccessible: true } &&
                property.PropertySymbol is not IPropertySymbol { SetMethod.IsInitOnly: true };
            members.Add(new(property.LogicalName ?? property.Name, property.Name, property.PropertyType.GetFullyQualifiedName(), memberType, canSet));
        }

        if (members.Select(member => member.Name).Distinct(StringComparer.Ordinal).Count() != members.Count)
        {
            return null;
        }

        foreach (ConstructorDataModel constructor in model.Constructors
            .Where(c => c.Constructor is { MethodKind: MethodKind.Constructor, DeclaredAccessibility: Accessibility.Public })
            .OrderBy(c => c.Constructor.Parameters.Length))
        {
            var parameters = constructor.Constructor.Parameters;
            int[] mapping = new int[parameters.Length];
            for (int i = 0; i < parameters.Length; i++)
            {
                IParameterSymbol parameter = parameters[i];
                mapping[i] = parameter is { RefKind: RefKind.None, IsOptional: false }
                    ? Array.FindIndex(properties, p => string.Equals(p.Name, parameter.Name, StringComparison.OrdinalIgnoreCase) &&
                        SymbolEqualityComparer.Default.Equals(p.PropertyType, parameter.Type))
                    : -1;
            }

            if (mapping.All(i => i >= 0) && members.Select((member, index) => member.CanSet || mapping.Contains(index)).All(set => set))
            {
                return new(type, model.Type.IsReferenceType, CodecKind.Object)
                {
                    Members = members.ToImmutableEquatableArray(),
                    ConstructorMembers = mapping.ToImmutableEquatableArray(),
                };
            }
        }

        return null;
    }

    private static bool IsCollection(ITypeSymbol type, string name) =>
        type is INamedTypeSymbol named && named.MetadataName == name &&
        named.ContainingNamespace.ToDisplayString() == "System.Collections.Generic";

    private static bool IsBinary(ITypeSymbol type) =>
        type is IArrayTypeSymbol { IsSZArray: true, ElementType.SpecialType: SpecialType.System_Byte };

    private static string? GetScalarToken(ITypeSymbol type) => type.SpecialType switch
    {
        SpecialType.System_Boolean => "Boolean",
        SpecialType.System_Byte => "Byte",
        SpecialType.System_SByte => "SByte",
        SpecialType.System_Int16 => "Int16",
        SpecialType.System_UInt16 => "UInt16",
        SpecialType.System_Int32 => "Int32",
        SpecialType.System_UInt32 => "UInt32",
        SpecialType.System_Int64 => "Int64",
        SpecialType.System_UInt64 => "UInt64",
        SpecialType.System_Char => "Char",
        SpecialType.System_Single => "Single",
        SpecialType.System_Double => "Double",
        SpecialType.System_String => "String",
        SpecialType.System_DateTime => "Timestamp",
        _ => null,
    };

    private sealed class Extractor(Compilation compilation, CancellationToken token)
        : TypeDataModelGenerator(compilation.Assembly, new KnownSymbols(compilation), cancellationToken: token)
    {
        protected override ITypeSymbol NormalizeType(ITypeSymbol type) => type.WithNullableAnnotation(NullableAnnotation.NotAnnotated);

        protected override bool IncludeProperty(IPropertySymbol property, out string? customName, out int order, out bool includeGetter, out bool includeSetter)
        {
            bool included = base.IncludeProperty(property, out customName, out order, out includeGetter, out includeSetter);
            customName = property.GetAttributes()
                .FirstOrDefault(attribute => attribute.AttributeClass?.ToDisplayString() == "System.Text.Json.Serialization.JsonPropertyNameAttribute")
                ?.ConstructorArguments.FirstOrDefault().Value as string ?? customName;
            return included;
        }

        protected override TypeDataModelGenerationStatus MapType(
            ITypeSymbol type, TypeDataKind? requestedKind, BindingFlags? methodBindingFlags,
            ImmutableArray<AssociatedTypeModel> associatedTypes, ref TypeDataModelGenerationContext context,
            TypeShapeRequirements requirements, out TypeDataModel? model)
        {
            if (GetScalarToken(type) is not null || IsBinary(type))
            {
                model = new TypeDataModel { Type = type, Requirements = requirements };
                return TypeDataModelGenerationStatus.Success;
            }

            return base.MapType(type, requestedKind, methodBindingFlags, associatedTypes, ref context, requirements, out model);
        }
    }
}
