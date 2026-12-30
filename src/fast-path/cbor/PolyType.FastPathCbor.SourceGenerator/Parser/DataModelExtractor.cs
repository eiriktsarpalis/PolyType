using Microsoft.CodeAnalysis;
using PolyType.Roslyn;
using PolyType.Roslyn.Helpers;
using System.Collections.Immutable;
using System.Reflection;

namespace PolyType.FastPathCbor.SourceGenerator;

internal sealed class DataModelExtractor(Compilation compilation, CancellationToken token)
    : TypeDataModelGenerator(compilation.Assembly, new KnownSymbols(compilation), cancellationToken: token)
{
    public List<string> Errors { get; } = [];

    protected override ITypeSymbol NormalizeType(ITypeSymbol type) => type.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
    protected override bool IsSupportedType(ITypeSymbol type) =>
        base.IsSupportedType(type) && !type.IsRefLikeType && !type.IsStatic && type.TypeKind is not TypeKind.FunctionPointer;

    protected override bool OnTypeTraversalStarting(ITypeSymbol type)
    {
        if (type.SpecialType is SpecialType.System_Object || type.TypeKind is TypeKind.Delegate ||
            type.ContainingNamespace?.ToDisplayString().StartsWith("Microsoft.FSharp", StringComparison.Ordinal) is true ||
            type.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() is
                "PolyType.TypeShapeAttribute" or "PolyType.DerivedTypeShapeAttribute" or
                "PolyType.Examples.CborSerializer.CborConverterAttribute" or
                "System.Runtime.CompilerServices.UnionAttribute" or "System.Runtime.Serialization.DataContractAttribute"))
        {
            Errors.Add($"'{type}' requires polymorphism, custom conversion, or shape overrides outside this prototype");
            return false;
        }

        if (type.TypeKind is TypeKind.Enum)
        {
            string[] names = type.GetMembers().OfType<IFieldSymbol>().Where(f => f.HasConstantValue).Select(GetEnumValueName).ToArray();
            if (names.Distinct(StringComparer.Ordinal).Count() != names.Length)
            {
                Errors.Add($"'{type}' has duplicate CBOR enum names");
                return false;
            }
        }

        return true;
    }

    protected override string GetEnumValueName(IFieldSymbol field) =>
        NamedValue(FindAttribute(field, "PolyType.EnumMemberShapeAttribute"), "Name") as string ?? base.GetEnumValueName(field);

    protected override TypeDataModelGenerationStatus MapType(
        ITypeSymbol type, TypeDataKind? requestedKind, BindingFlags? methodBindingFlags,
        ImmutableArray<AssociatedTypeModel> associatedTypes, ref TypeDataModelGenerationContext ctx,
        TypeShapeRequirements requirements, out TypeDataModel? model)
    {
        if (ScalarTypes.Get(type) is not null)
        {
            model = new TypeDataModel { Type = type, Requirements = requirements };
            return TypeDataModelGenerationStatus.Success;
        }

        return base.MapType(type, requestedKind, methodBindingFlags, associatedTypes, ref ctx, requirements, out model);
    }

    protected override bool IncludeProperty(IPropertySymbol property, out string? customName, out int order, out bool includeGetter, out bool includeSetter)
    {
        bool included = base.IncludeProperty(property, out customName, out order, out includeGetter, out includeSetter);
        included = ApplyMetadata(property, included, ref customName, ref order);
        CheckMemberType(property, property.Type, included);
        return included;
    }

    protected override bool IncludeField(IFieldSymbol field, out string? customName, out int order, out bool includeGetter, out bool includeSetter)
    {
        bool included = base.IncludeField(field, out customName, out order, out includeGetter, out includeSetter);
        included = ApplyMetadata(field, included, ref customName, ref order);
        CheckMemberType(field, field.Type, included);
        return included;
    }

    protected override bool? IsRequiredByPolicy(IPropertySymbol member) => Required(member);
    protected override bool? IsRequiredByPolicy(IFieldSymbol member) => Required(member);

    protected override IEnumerable<IMethodSymbol> ResolveConstructors(ITypeSymbol type, ImmutableArray<PropertyDataModel> properties)
    {
        IMethodSymbol[] constructors = base.ResolveConstructors(type, properties).ToArray();
        IMethodSymbol[] annotated = constructors.Where(c => FindAttribute(c, "PolyType.ConstructorShapeAttribute") is not null).ToArray();
        if (annotated.Length > 0)
        {
            if (annotated.Length != 1)
            {
                Errors.Add($"'{type}' has multiple annotated constructors");
            }

            return annotated.Take(1);
        }

        return constructors.Where(c => c.DeclaredAccessibility is Accessibility.Public)
            .OrderByDescending(c =>
            {
                int unmatched = 0, readOnly = 0;
                foreach (IParameterSymbol parameter in c.Parameters)
                {
                    PropertyDataModel? match = FindProperty(properties, parameter);
                    unmatched += match is null && !parameter.IsOptional ? 1 : 0;
                    readOnly += match is { IncludeGetter: true, IncludeSetter: false } ? 1 : 0;
                }

                return (-unmatched, readOnly, -c.Parameters.Length);
            }).Take(1);
    }

    private bool ApplyMetadata(ISymbol member, bool included, ref string? name, ref int order)
    {
        AttributeData? attribute = FindAttribute(member, "PolyType.PropertyShapeAttribute");
        name = NamedValue(attribute, "Name") as string;
        order = NamedValue(attribute, "Order") as int? ?? 0;
        if (NamedValue(attribute, "Ignore") is true)
        {
            return false;
        }

        if (attribute is not null && member.DeclaredAccessibility is not Accessibility.Public)
        {
            Errors.Add($"'{member}' requires non-public member access outside this prototype");
        }

        if (FindAttribute(member, "PolyType.Examples.CborSerializer.CborConverterAttribute") is not null)
        {
            Errors.Add($"'{member}' requests a custom converter outside this prototype");
        }

        return included || attribute is not null;
    }

    private static bool? Required(ISymbol member) =>
        NamedValue(FindAttribute(member, "PolyType.PropertyShapeAttribute"), "IsRequired") as bool?;

    private void CheckMemberType(ISymbol member, ITypeSymbol type, bool included)
    {
        if (included && (!IsSupportedType(type) || !IsAccessibleSymbol(type)))
        {
            Errors.Add($"'{member}' has an unsupported or inaccessible type");
        }
    }

    public static AttributeData? FindAttribute(ISymbol symbol, string name) =>
        symbol.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == name);

    public static object? NamedValue(AttributeData? attribute, string name) =>
        attribute?.NamedArguments.FirstOrDefault(p => p.Key == name).Value.Value;

    public static PropertyDataModel? FindProperty(IEnumerable<PropertyDataModel> properties, IParameterSymbol parameter)
    {
        foreach (PropertyDataModel property in properties)
        {
            if (SymbolEqualityComparer.Default.Equals(property.PropertyType, parameter.Type) &&
                property.Name.Length == parameter.Name.Length &&
                char.ToUpperInvariant(property.Name[0]) == char.ToUpperInvariant(parameter.Name[0]) &&
                string.Equals(property.Name.Substring(1), parameter.Name.Substring(1), StringComparison.Ordinal))
            {
                return property;
            }
        }

        return null;
    }
}
