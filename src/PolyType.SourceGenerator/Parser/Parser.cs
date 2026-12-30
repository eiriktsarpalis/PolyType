using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using PolyType.Roslyn;
using PolyType.Roslyn.Helpers;
using PolyType.SourceGenerator.Helpers;
using PolyType.SourceGenerator.Model;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace PolyType.SourceGenerator;

public sealed partial class Parser : TypeDataModelGenerator
{
    private const LanguageVersion MinimumSupportedLanguageVersion = LanguageVersion.CSharp9;

    private static readonly IEqualityComparer<(ITypeSymbol Type, string Name)> s_ctorParamComparer =
        CommonHelpers.CreateTupleComparer<ITypeSymbol, string>(
            SymbolEqualityComparer.Default,
            CommonHelpers.CamelCaseInvariantComparer.Instance);

    private readonly PolyTypeKnownSymbols _knownSymbols;
    private readonly IReadOnlyDictionary<ITypeSymbol, TypeExtensionModel> _typeShapeExtensions;
    private readonly bool _usesUpdatedMemorySafetyRules;
    private readonly HashSet<ISymbol> _observedDiagnosticSymbols = new(SymbolEqualityComparer.Default);
    private readonly Dictionary<ISymbol, PropertySkipPolicyModel?> _propertySkipPolicies = new(SymbolEqualityComparer.Default);
    private HashSet<string>? _suppressedDiagnosticIds;

    private Parser(ISymbol generationScope, IReadOnlyDictionary<ITypeSymbol, TypeExtensionModel> typeShapeExtensions, PolyTypeKnownSymbols knownSymbols, CancellationToken cancellationToken)
        : base(generationScope, knownSymbols, cancellationToken: cancellationToken)
    {
        _knownSymbols = knownSymbols;
        _typeShapeExtensions = typeShapeExtensions;
        _usesUpdatedMemorySafetyRules = knownSymbols.Compilation.UsesUpdatedMemorySafetyRules();
    }

    protected override void OnMemberAccessed(ISymbol symbol) => CollectDiagnosticIdsToSuppress(symbol);

    private void CollectDiagnosticIdsToSuppress(ISymbol symbol)
    {
        if (symbol is ITypeSymbol type)
        {
            CollectTypeDiagnosticIds(type);
            return;
        }

        foreach (ISymbol accessedSymbol in EnumerateAccessedSymbols(symbol))
        {
            if (!_observedDiagnosticSymbols.Add(accessedSymbol))
            {
                continue;
            }

            CollectDiagnosticIdsFromAttributesCore(accessedSymbol);
            CollectTypeDiagnosticIds(accessedSymbol.ContainingType);

            if (accessedSymbol is IMethodSymbol method)
            {
                CollectTypeDiagnosticIds(method.ReturnType);
                foreach (IParameterSymbol parameter in method.Parameters)
                {
                    CollectTypeDiagnosticIds(parameter.Type);
                }

                foreach (ITypeSymbol typeArgument in method.TypeArguments)
                {
                    CollectTypeDiagnosticIds(typeArgument);
                }
            }
        }

        void CollectTypeDiagnosticIds(ITypeSymbol? referencedType)
        {
            if (referencedType is null || !_observedDiagnosticSymbols.Add(referencedType))
            {
                return;
            }

            CollectDiagnosticIdsFromAttributesCore(referencedType);
            CollectDiagnosticIdsFromAttributes(referencedType.ContainingModule);
            CollectDiagnosticIdsFromAttributes(referencedType.ContainingAssembly);

            switch (referencedType)
            {
                case IArrayTypeSymbol arrayType:
                    CollectTypeDiagnosticIds(arrayType.ElementType);
                    break;

                case IPointerTypeSymbol pointerType:
                    CollectTypeDiagnosticIds(pointerType.PointedAtType);
                    break;

                case INamedTypeSymbol namedType:
                    foreach (ITypeSymbol typeArgument in namedType.TypeArguments)
                    {
                        CollectTypeDiagnosticIds(typeArgument);
                    }

                    CollectTypeDiagnosticIds(namedType.ContainingType);
                    break;
            }
        }

        void CollectDiagnosticIdsFromAttributes(ISymbol? attributedSymbol)
        {
            if (attributedSymbol is null || !_observedDiagnosticSymbols.Add(attributedSymbol))
            {
                return;
            }

            CollectDiagnosticIdsFromAttributesCore(attributedSymbol);
        }

        void CollectDiagnosticIdsFromAttributesCore(ISymbol attributedSymbol)
        {
            foreach (AttributeData attribute in attributedSymbol.GetAttributes())
            {
                string? diagnosticId = null;
                if (IsExperimentalAttribute(attribute.AttributeClass))
                {
                    diagnosticId = attribute.ConstructorArguments is [{ Value: string id }, ..] ? id : null;
                }
                else if (IsObsoleteAttribute(attribute.AttributeClass) &&
                    attribute.ConstructorArguments is not [_, { Value: true }, ..])
                {
                    diagnosticId = attribute.NamedArguments
                        .FirstOrDefault(argument => argument.Key is "DiagnosticId")
                        .Value.Value as string;
                }

                if (diagnosticId is not null && SyntaxFacts.IsValidIdentifier(diagnosticId))
                {
                    (_suppressedDiagnosticIds ??= new(StringComparer.Ordinal)).Add(diagnosticId);
                }
            }
        }
    }

    private static ISymbol? GetUnsuppressibleObsoleteMember(ISymbol? symbol)
    {
        foreach (ISymbol accessedSymbol in EnumerateAccessedSymbols(symbol))
        {
            if (HasUnsuppressibleObsoleteAttribute(accessedSymbol))
            {
                return accessedSymbol;
            }
        }

        return null;

        static bool HasUnsuppressibleObsoleteAttribute(ISymbol? symbol)
        {
            foreach (AttributeData attribute in symbol?.GetAttributes() ?? ImmutableArray<AttributeData>.Empty)
            {
                if (IsObsoleteAttribute(attribute.AttributeClass) &&
                    attribute.ConstructorArguments is [_, { Value: true }, ..])
                {
                    return true;
                }
            }

            return false;
        }
    }

    private static ISymbol? GetUnsuppressibleObsoleteMember(AttributeData attribute)
    {
        if (GetUnsuppressibleObsoleteMember(attribute.AttributeConstructor) is { } obsoleteConstructor)
        {
            return obsoleteConstructor;
        }

        foreach (KeyValuePair<string, TypedConstant> argument in attribute.NamedArguments)
        {
            ISymbol? member = ResolveAttributeNamedArgument(attribute.AttributeClass!, argument.Key);
            if (member is IPropertySymbol property)
            {
                // Reconstruction writes the property; its getter is not accessed.
                member = property.SetMethod;
            }

            if (GetUnsuppressibleObsoleteMember(member) is { } obsoleteMember)
            {
                return obsoleteMember;
            }
        }

        return null;
    }

    private static IEnumerable<ISymbol> EnumerateAccessedSymbols(ISymbol? symbol)
    {
        for (ISymbol? current = symbol; current is not null; current = GetOverriddenSymbol(current))
        {
            yield return current;

            switch (current)
            {
                case IPropertySymbol property:
                    if (property.GetMethod is not null)
                    {
                        yield return property.GetMethod;
                    }

                    if (property.SetMethod is not null)
                    {
                        yield return property.SetMethod;
                    }

                    break;

                case IEventSymbol @event:
                    if (@event.AddMethod is not null)
                    {
                        yield return @event.AddMethod;
                    }

                    if (@event.RemoveMethod is not null)
                    {
                        yield return @event.RemoveMethod;
                    }

                    if (@event.RaiseMethod is not null)
                    {
                        yield return @event.RaiseMethod;
                    }

                    break;

                case IMethodSymbol { AssociatedSymbol: { } associatedSymbol }:
                    yield return associatedSymbol;
                    break;
            }
        }
    }

    private static ISymbol? GetOverriddenSymbol(ISymbol current) =>
        current switch
        {
            IPropertySymbol property => property.OverriddenProperty,
            IMethodSymbol method => method.OverriddenMethod,
            IEventSymbol @event => @event.OverriddenEvent,
            _ => null,
        };

    private static ISymbol? ResolveAttributeNamedArgument(INamedTypeSymbol attributeType, string memberName)
    {
        for (INamedTypeSymbol? current = attributeType; current is not null; current = current.BaseType)
        {
            if (current.GetMembers(memberName).FirstOrDefault(member => member is IPropertySymbol or IFieldSymbol) is { } member)
            {
                return member;
            }
        }

        return null;
    }

    private static bool IsObsoleteAttribute(INamedTypeSymbol? attributeType) =>
        attributeType is
        {
            Name: "ObsoleteAttribute",
            ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true },
        };

    private static bool IsExperimentalAttribute(INamedTypeSymbol? attributeType) =>
        attributeType is
        {
            Name: "ExperimentalAttribute",
            ContainingNamespace:
            {
                Name: "CodeAnalysis",
                ContainingNamespace:
                {
                    Name: "Diagnostics",
                    ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true },
                },
            },
        };

    public static (TypeShapeProviderModel Model, ImmutableArray<Diagnostic> Diagnostics)? ParseFromGenerateShapeAttributes(
        ImmutableArray<TypeWithAttributeDeclarationContext> generateShapeDeclarations,
        PolyTypeKnownSymbols knownSymbols,
        CancellationToken cancellationToken)
    {
        if (generateShapeDeclarations.IsEmpty)
        {
            return null;
        }

        Dictionary<ITypeSymbol, TypeExtensionModel> typeShapeExtensions = DiscoverTypeShapeExtensions(generateShapeDeclarations, knownSymbols, cancellationToken);
        Parser parser = new(knownSymbols.Compilation.Assembly, typeShapeExtensions, knownSymbols, cancellationToken);
        TypeDeclarationModel shapeProviderDeclaration = CreateShapeProviderDeclaration(knownSymbols.Compilation);
        ImmutableEquatableArray<TypeDeclarationModel> generateShapeTypes = parser.IncludeTypesUsingGenerateShapeAttributes(generateShapeDeclarations);
        return (parser.ExportTypeShapeProviderModel(shapeProviderDeclaration, generateShapeTypes), parser.Diagnostics.ToImmutableArray());
    }

    private static Dictionary<ITypeSymbol, TypeExtensionModel> DiscoverTypeShapeExtensions(
        ImmutableArray<TypeWithAttributeDeclarationContext> generateShapeDeclarations,
        PolyTypeKnownSymbols knownSymbols,
        CancellationToken cancellationToken)
    {
        Dictionary<ITypeSymbol, TypeExtensionModel> typeShapeExtensions = new(SymbolEqualityComparer.Default);

        // The compilation itself.
        DiscoverTypeShapeExtensionsInAssembly(knownSymbols.Compilation.Assembly, isCurrentCompilation: true);

        // Full referenced assemblies.
        foreach (MetadataReference metadataReference in knownSymbols.Compilation.References)
        {
            if (knownSymbols.Compilation.GetAssemblyOrModuleSymbol(metadataReference) is IAssemblySymbol referencedAssembly)
            {
                DiscoverTypeShapeExtensionsInAssembly(referencedAssembly, isCurrentCompilation: false);
            }
        }

        // In combining extensions from multiple sources, type extensions may be merged.
        // Non-mergeable details (e.g. the marshaler to use) will be resolved by preferring
        // the first definition found. We always scan the compilation itself first, so the
        // project always has the ability to resolve a conflict by defining the attribute directly.
        return typeShapeExtensions;

        void DiscoverTypeShapeExtensionsInAssembly(IAssemblySymbol assembly, bool isCurrentCompilation)
        {
            if (isCurrentCompilation)
            {
                List<(Helpers.GlobPatternMatcher Matcher, AttributeData Attribute)>? inferencePatterns = null;
                // If processing the current compilation, also incorporate all configuration from
                // the [GenerateShape(For)] attributes applied to types in the compilation.
                foreach (TypeWithAttributeDeclarationContext typeWithAttr in generateShapeDeclarations)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    foreach (AttributeData attributeData in typeWithAttr.GetGenerationAttributes())
                    {
                        if (SymbolEqualityComparer.Default.Equals(attributeData.AttributeClass, knownSymbols.GenerateShapeAttribute) ||
                            SymbolEqualityComparer.Default.Equals(attributeData.AttributeClass, knownSymbols.GenerateShapeAttributeAttribute))
                        {
                            ProcessExtensionAttribute(typeWithAttr.TypeSymbol, attributeData, assembly);
                        }
                        else if (
                            SymbolEqualityComparer.Default.Equals(attributeData.AttributeClass, knownSymbols.GenerateShapeForAttribute) &&
                            attributeData.ConstructorArguments is [{ Kind: TypedConstantKind.Type, Value: ITypeSymbol nonGenericTypeArgument }])
                        {
                            ProcessExtensionAttribute(nonGenericTypeArgument, attributeData, assembly);
                        }
                        else if (
                            SymbolEqualityComparer.Default.Equals(attributeData.AttributeClass, knownSymbols.GenerateShapeForAttribute) &&
                            attributeData.ConstructorArguments is [{ Kind: TypedConstantKind.Primitive, Value: string pattern }] &&
                            attributeData.NamedArguments.Any(argument => argument.Key == nameof(TypeExtensionModel.InferClosedTypePolymorphism)))
                        {
                            (inferencePatterns ??= []).Add((new Helpers.GlobPatternMatcher([(pattern, attributeData)]), attributeData));
                        }
                        else if (
                            attributeData.AttributeClass is { TypeArguments: [ITypeSymbol typeArgument] } &&
                            SymbolEqualityComparer.Default.Equals(attributeData.AttributeClass.ConstructedFrom, knownSymbols.GenerateShapeForAttributeOfT))
                        {
                            ProcessExtensionAttribute(typeArgument, attributeData, assembly);
                        }
                    }
                }

                if (inferencePatterns is not null)
                {
                    foreach (INamedTypeSymbol type in GetAllAccessibleTypes(knownSymbols.Compilation))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (type.IsGenericTypeDefinition() || type.IsRefLikeType || type.IsStatic)
                        {
                            continue;
                        }

                        foreach ((Helpers.GlobPatternMatcher matcher, AttributeData attribute) in inferencePatterns)
                        {
                            if (matcher.Matches(type))
                            {
                                ProcessExtensionAttribute(type, attribute, assembly);
                            }
                        }
                    }
                }
            }

            foreach (AttributeData attribute in assembly.GetAttributes())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, knownSymbols.TypeShapeExtensionAttribute))
                {
                    continue;
                }

                if (attribute.ConstructorArguments is not [{ Value: ITypeSymbol targetType }])
                {
                    continue;
                }

                ProcessExtensionAttribute(targetType, attribute, assembly);
            }
        }

        void ProcessExtensionAttribute(ITypeSymbol targetType, AttributeData attribute, IAssemblySymbol assembly)
        {
            TypeShapeKind? kind = null;
            MethodShapeFlags? includeMethodFlags = null;
            TypeShapeRequirements requirements = TypeShapeRequirements.Full;
            ImmutableArray<TypedConstant>? associatedTypesExpr = null;
            INamedTypeSymbol? marshaler = null;
            bool? inferClosedTypePolymorphism = null;
            ImmutableArray<Location> locations = attribute.GetLocation() is Location loc
                ? ImmutableArray.Create(loc)
                : ImmutableArray<Location>.Empty;

            foreach (KeyValuePair<string, TypedConstant> namedArgument in attribute.NamedArguments)
            {
                switch (namedArgument.Key)
                {
                    case "Kind":
                        kind = (TypeShapeKind)namedArgument.Value.Value!;
                        break;
                    case "Marshaler":
                        if (namedArgument.Value.Value is INamedTypeSymbol m)
                        {
                            marshaler = m;
                        }
                        break;
                    case "IncludeMethods":
                        includeMethodFlags = (MethodShapeFlags)namedArgument.Value.Value!;
                        break;
                    case "AssociatedTypes":
                        associatedTypesExpr = namedArgument.Value.Values!;
                        break;
                    case "Requirements":
                        requirements = (TypeShapeRequirements)namedArgument.Value.Value!;
                        break;
                    case nameof(TypeExtensionModel.InferClosedTypePolymorphism):
                        inferClosedTypePolymorphism = (bool)namedArgument.Value.Value!;
                        break;
                }
            }

            ImmutableArray<AssociatedTypeModel> associatedTypeModels;
            if (associatedTypesExpr is not null)
            {
                ImmutableArray<AssociatedTypeModel>.Builder builder = ImmutableArray.CreateBuilder<AssociatedTypeModel>(associatedTypesExpr?.Length ?? 0);
                foreach (TypedConstant tc in associatedTypesExpr ?? ImmutableArray<TypedConstant>.Empty)
                {
                    if (tc.Value is INamedTypeSymbol associatedType)
                    {
                        builder.Add(new AssociatedTypeModel(associatedType, assembly, attribute.GetLocation(), requirements));
                    }
                }

                associatedTypeModels = builder.ToImmutable();
            }
            else
            {
                associatedTypeModels = ImmutableArray<AssociatedTypeModel>.Empty;
            }

            // Merge with any pre-existing models for the same type.
            typeShapeExtensions.TryGetValue(targetType, out TypeExtensionModel? existing);
            TypeExtensionModel extensionModel = new()
            {
                Kind = existing?.Kind ?? kind,
                IncludeMethods = includeMethodFlags ?? existing?.IncludeMethods,
                Marshaler = existing?.Marshaler ?? marshaler,
                InferClosedTypePolymorphism = existing?.InferClosedTypePolymorphism ?? inferClosedTypePolymorphism,
                HasConflictingClosedTypePolymorphism = existing?.HasConflictingClosedTypePolymorphism is true ||
                    (existing?.InferClosedTypePolymorphism is { } existingInference &&
                     inferClosedTypePolymorphism is { } newInference &&
                     existingInference != newInference),
                HasNonUnionKind = existing?.HasNonUnionKind is true || kind is not (null or TypeShapeKind.Union),
                AssociatedTypes = existing?.AssociatedTypes.AddRange(associatedTypeModels) ?? associatedTypeModels,
                Locations = existing?.Locations.AddRange(locations) ?? locations,
            };

            typeShapeExtensions[targetType] = extensionModel;
        }
    }

    // Provide no location for diagnostics by default.
    public override Location? DefaultLocation => null;

    // We want to flatten System.Tuple types for consistency with
    // the reflection-based provider (which caters to F# model types).
    protected override bool FlattenSystemTupleTypes => true;

    // Full types used as generic parameters so we must exclude ref structs.
    protected override bool IsSupportedType(ITypeSymbol type) =>
        base.IsSupportedType(type) && !type.IsRefLikeType && !type.IsStatic;

    protected override bool OnTypeTraversalStarting(ITypeSymbol type)
    {
        if (_usesUpdatedMemorySafetyRules && type.HasUnsafeMembers(_knownSymbols.Compilation))
        {
            ReportDiagnostic(UnsafeMembersNotSupported, type.Locations.FirstOrDefault(), type.ToDisplayString());
            return false;
        }

        return true;
    }

    // Erase nullable annotations and tuple labels from generated types.
    protected override ITypeSymbol NormalizeType(ITypeSymbol type) =>
        KnownSymbols.Compilation.EraseCompilerMetadata(type);

    // Include delegate parameter types into generated shapes.
    protected override bool IncludeDelegateParameters => true;

    protected override bool IncludeProperty(IPropertySymbol property, out string? customName, out int order, out bool includeGetter, out bool includeSetter)
    {
        if (ParsePropertyShapeAttribute(property, out customName, out order, out bool ignore))
        {
            if (ignore)
            {
                includeGetter = includeSetter = false;
                return false;
            }

            // Use the signature of the base property to determine shape.
            property = property.GetBaseProperty();
            includeGetter = property.GetMethod is not null;
            includeSetter = property.SetMethod is not null;
            return true;
        }

        return base.IncludeProperty(property, out customName, out order, out includeGetter, out includeSetter);
    }

    protected override bool IncludeField(IFieldSymbol field, out string? customName, out int order, out bool includeGetter, out bool includeSetter)
    {
        if (ParsePropertyShapeAttribute(field, out customName, out order, out bool ignore))
        {
            if (ignore)
            {
                includeGetter = includeSetter = false;
                return false;
            }

            includeGetter = true;
            includeSetter = !field.IsReadOnly;
            return true;
        }

        return base.IncludeField(field, out customName, out order, out includeGetter, out includeSetter);
    }

    protected override IEnumerable<ResolvedPropertySymbol> ResolveProperties(ITypeSymbol type)
    {
        HashSet<string>? propertyNames = null;

        foreach (var resolvedProperty in base.ResolveProperties(type))
        {
            string name = resolvedProperty.CustomName ?? resolvedProperty.Symbol.Name;
            if (!(propertyNames ??= new()).Add(name))
            {
                ReportDiagnostic(DuplicateMemberName, resolvedProperty.Symbol.Locations.FirstOrDefault(), name, type.ToDisplayString(), "PropertyShape");
                continue;
            }

            yield return resolvedProperty;
        }
    }

    protected override bool? IsRequiredByPolicy(IPropertySymbol member)
    {
        if (member.ContainingType.HasAttribute(_knownSymbols.DataContractAttribute) &&
            member.GetAttribute(_knownSymbols.DataMemberAttribute) is AttributeData dataMemberAttribute &&
            dataMemberAttribute.TryGetNamedArgument("IsRequired", out bool isRequiredDataMember))
        {
            return isRequiredDataMember;
        }

        if (member.GetAttribute(_knownSymbols.PropertyShapeAttribute) is AttributeData shapeAttribute &&
            shapeAttribute.TryGetNamedArgument("IsRequired", out bool isRequiredValue))
        {
            return isRequiredValue;
        }

        return base.IsRequiredByPolicy(member);
    }

    protected override bool? IsRequiredByPolicy(IFieldSymbol member)
    {
        if (member.ContainingType.HasAttribute(_knownSymbols.DataContractAttribute) &&
            member.GetAttribute(_knownSymbols.DataMemberAttribute) is AttributeData dataMemberAttribute &&
            dataMemberAttribute.TryGetNamedArgument("IsRequired", out bool isRequiredDataMember))
        {
            return isRequiredDataMember;
        }

        if (member.GetAttribute(_knownSymbols.PropertyShapeAttribute) is AttributeData shapeAttribute && shapeAttribute.TryGetNamedArgument("IsRequired", out bool isRequiredValue))
        {
            return isRequiredValue;
        }

        return base.IsRequiredByPolicy(member);
    }

    // Resolve constructors with the [ConstructorShape] attribute.
    protected override IEnumerable<IMethodSymbol> ResolveConstructors(ITypeSymbol type, ImmutableArray<PropertyDataModel> properties)
    {
        if (type.IsAbstract || type.TypeKind is TypeKind.Interface)
        {
            return [];
        }

        // Search for constructors that have the [ConstructorShape] attribute. Ignore accessibility modifiers in this step.
        IMethodSymbol[] constructors = type.GetMembers()
            .OfType<IMethodSymbol>()
            .Where(ctor => ctor is { IsStatic: false, MethodKind: MethodKind.Constructor })
            .Where(ctor => ctor.HasAttribute(_knownSymbols.ConstructorShapeAttribute))
            .ToArray();

        if (constructors.Length == 1)
        {
            return constructors; // Found a unique match, return that.
        }

        if (constructors.Length > 1)
        {
            // We have a conflict, report a diagnostic and pick one using the default heuristic.
            ReportDiagnostic(DuplicateConstructorShape, constructors[^1].Locations.FirstOrDefault(), type.ToDisplayString());
        }
        else
        {
            // Otherwise, just resolve the public constructors on the type.
            constructors = base.ResolveConstructors(type, properties)
                .Where(ctor => ctor.DeclaredAccessibility is Accessibility.Public)
                .ToArray();
        }

        // If the type defines more than one constructors, pick one using the following rules:
        // 1. Minimize the number of required parameters not corresponding to any readable property/field.
        // 2. Maximize the number of parameters that match read-only properties/fields.
        // 3. Minimize the total number of constructor parameters.

        Dictionary<(ITypeSymbol, string), bool> readableProperties = new(s_ctorParamComparer);
        foreach (var prop in properties)
        {
            if (prop.IncludeGetter)
            {
                var key = (prop.PropertyType, prop.Name);
                // For each property, check if it's read-only.
                // If we've already seen this property (by type and name), keep it marked as read-only
                // only if ALL occurrences are read-only (e.g., handling shadowing/overrides).
                bool isCurrentPropertyReadOnly = !prop.IncludeSetter;
                
                if (readableProperties.TryGetValue(key, out bool isReadOnly))
                {
                    // If already exists, AND with current property's read-only status
                    readableProperties[key] = isReadOnly && isCurrentPropertyReadOnly;
                }
                else
                {
                    // First occurrence, just set to current property's read-only status
                    readableProperties[key] = isCurrentPropertyReadOnly;
                }
            }
        }

        return constructors
            .OrderByDescending(ctor =>
            {
                int matchingReadOnlyMemberParamCount = 0;
                int unmatchedRequiredParamCount = 0;
                foreach (IParameterSymbol param in ctor.Parameters)
                {
                    if (readableProperties.TryGetValue((param.Type, param.Name), out bool isReadOnly))
                    {
                        // Do not count settable members as they can be set after any constructor.
                        if (isReadOnly)
                        {
                            matchingReadOnlyMemberParamCount++;
                        }
                    }
                    else if (!param.IsOptional)
                    {
                        unmatchedRequiredParamCount++;
                    }
                }

                return (-unmatchedRequiredParamCount, matchingReadOnlyMemberParamCount, -ctor.Parameters.Length);
            })
            .Take(1);
    }

    protected override IEnumerable<ResolvedMethodSymbol> ResolveMethods(ITypeSymbol type, BindingFlags bindingFlags)
    {
        if (type is not INamedTypeSymbol namedType)
        {
            yield break;
        }

        HashSet<string>? methodNames = null;
        foreach ((IMethodSymbol method, bool isAmbiguous) in type.ResolveVisibleMembers<IMethodSymbol>())
        {
            if (IncludeMethod(method, out string? customName))
            {
                // To account for overloads, method identifiers include the method name and parameter types but not the return type.
                string name = customName ?? method.Name;
                string identifier = $"{customName ?? method.Name}({string.Join(", ", method.Parameters.Select(p => p.Type.GetFullyQualifiedName()))})";
                if (!(methodNames ??= new()).Add(identifier))
                {
                    ReportDiagnostic(DuplicateMemberName, method.Locations.FirstOrDefault(), name, type.ToDisplayString(), "MethodShape");
                    continue;
                }

                yield return new() { CustomName = customName, MethodSymbol = method, IsAmbiguous = isAmbiguous };
            }
        }

        bool IncludeMethod(IMethodSymbol method, out string? customName)
        {
            customName = null;

            if (method.MethodKind is not MethodKind.Ordinary ||
                !SyntaxFacts.IsValidIdentifier(method.Name) ||
                method.IsImplicitlyDeclared ||
                method.HasAttribute(KnownSymbols.CompilerGeneratedAttribute))
            {
                return false; // Skip methods that are special names (getters, setters, events) or compiler-generated.
            }

            if (ParseMethodShapeAttribute(method, out customName, out bool? ignore))
            {
                return ignore is null or false; // Skip methods explicitly marked as ignored.
            }

            if (method.DeclaredAccessibility is not Accessibility.Public || method.MethodKind is not MethodKind.Ordinary)
            {
                return false; // Skip methods that are not public when not annotated.
            }

            if (SymbolEqualityComparer.Default.Equals(method.ContainingType, KnownSymbols.Compilation.ObjectType) ||
                SymbolEqualityComparer.Default.Equals(method.ContainingType, KnownSymbols.SystemValueType))
            {
                return false; // Skip GetHashCode, ToString, Equals, and other object methods.
            }

            BindingFlags requiredFlags = method.IsStatic ? BindingFlags.Public | BindingFlags.Static : BindingFlags.Public | BindingFlags.Instance;
            if ((bindingFlags & requiredFlags) == 0)
            {
                return false; // Skip methods that are not included in the shape by default.
            }

            return true;
        }

        bool ParseMethodShapeAttribute(IMethodSymbol method, out string? name, out bool? ignore)
        {
            name = null;
            ignore = null;
            if (method.GetAttribute(_knownSymbols.MethodShapeAttribute) is not AttributeData methodShapeAttr)
            {
                return false;
            }

            foreach (KeyValuePair<string, TypedConstant> namedArgument in methodShapeAttr.NamedArguments)
            {
                switch (namedArgument.Key)
                {
                    case "Name":
                        name = (string)namedArgument.Value.Value!;
                        break;
                    case "Ignore":
                        ignore = (bool)namedArgument.Value.Value!;
                        break;
                }
            }

            return true;
        }
    }

    protected override IEnumerable<ResolvedEventSymbol> ResolveEvents(ITypeSymbol type, BindingFlags bindingFlags)
    {
        if (type is not INamedTypeSymbol namedType)
        {
            yield break;
        }

        HashSet<string>? eventNames = null;
        foreach ((IEventSymbol eventSymbol, bool isAmbiguous) in namedType.ResolveVisibleMembers<IEventSymbol>())
        {
            if (IncludeEvent(eventSymbol, out string? customName))
            {
                string name = customName ?? eventSymbol.Name;
                if (!(eventNames ??= new()).Add(name))
                {
                    ReportDiagnostic(DuplicateMemberName, eventSymbol.Locations.FirstOrDefault(), name, type.ToDisplayString(), "EventShape");
                    continue;
                }

                yield return new() { CustomName = customName, Event = eventSymbol, IsAmbiguous = isAmbiguous };
            }
        }

        bool IncludeEvent(IEventSymbol eventSymbol, out string? customName)
        {
            customName = null;

            if (!SyntaxFacts.IsValidIdentifier(eventSymbol.Name) ||
                eventSymbol.IsImplicitlyDeclared ||
                eventSymbol.HasAttribute(KnownSymbols.CompilerGeneratedAttribute))
            {
                return false; // Skip events that are explicit interface implementations or compiler-generated.
            }

            if (ParseEventShapeAttribute(eventSymbol, out customName, out bool? ignore))
            {
                return ignore is not true; // Skip events explicitly marked as ignored.
            }

            if (eventSymbol.DeclaredAccessibility is not Accessibility.Public)
            {
                return false; // Skip events that are not public when not annotated.
            }

            BindingFlags requiredFlags = eventSymbol.IsStatic ? BindingFlags.Public | BindingFlags.Static : BindingFlags.Public | BindingFlags.Instance;
            if ((bindingFlags & requiredFlags) == 0)
            {
                return false; // Skip events that are not included in the shape by default.
            }

            return true;
        }

        bool ParseEventShapeAttribute(IEventSymbol eventSymbol, out string? name, out bool? ignore)
        {
            name = null;
            ignore = null;
            if (eventSymbol.GetAttribute(_knownSymbols.EventShapeAttribute) is not AttributeData methodShapeAttr)
            {
                return false;
            }

            foreach (KeyValuePair<string, TypedConstant> namedArgument in methodShapeAttr.NamedArguments)
            {
                switch (namedArgument.Key)
                {
                    case "Name":
                        name = (string)namedArgument.Value.Value!;
                        break;
                    case "Ignore":
                        ignore = (bool)namedArgument.Value.Value!;
                        break;
                }
            }

            return true;
        }
    }

    protected override TypeDataModelGenerationStatus MapMethod(ResolvedMethodSymbol resolvedMethod, ref TypeDataModelGenerationContext ctx, out MethodDataModel result)
    {
        if (resolvedMethod.MethodSymbol is { IsGenericMethod: true, IsDefinition: true } method)
        {
            ReportDiagnostic(GenericMethodShapesNotSupported, method.Locations.FirstOrDefault(), [method.ToDisplayString()]);
            result = default;
            return TypeDataModelGenerationStatus.UnsupportedType;
        }

        TypeDataModelGenerationStatus status = base.MapMethod(resolvedMethod, ref ctx, out result);
        if (status is not TypeDataModelGenerationStatus.Success)
        {
            ReportDiagnostic(MethodParametersNotSupported, resolvedMethod.MethodSymbol.Locations.FirstOrDefault(), [resolvedMethod.MethodSymbol.ToDisplayString()]);
            return status;
        }

        if (result.ReturnedValueType is null)
        {
            // Include the unit type if the method does not return a value.
            status = IncludeNestedType(_knownSymbols.UnitType!, ref ctx);
        }

        return status;
    }

    protected override IEnumerable<DerivedTypeModel> ResolveDerivedTypes(ITypeSymbol type)
    {
        // DerivedTypeShapeAttribute takes precedence over KnownTypeAttribute when both are present.
        bool hasDerivedTypeShapeAttribute = type.HasAttribute(_knownSymbols.DerivedTypeShapeAttribute);
        if (!hasDerivedTypeShapeAttribute)
        {
            foreach (AttributeData attribute in type.GetAttributes())
            {
                if (SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, _knownSymbols.KnownTypeAttribute) &&
                    attribute.ConstructorArguments is [{ Type.SpecialType: SpecialType.System_String }])
                {
                    ReportDiagnostic(MethodBasedKnownTypesNotSupported, attribute.GetLocation(), type.ToDisplayString());
                }
            }
        }

        if (type.TypeKind is not (TypeKind.Class or TypeKind.Interface))
        {
            yield break;
        }

        int registrationIndex = 0;
        int derivedTypeIndex = 0;
        HashSet<ITypeSymbol> types = new(SymbolEqualityComparer.Default);
        HashSet<int> tags = new();
        HashSet<string> names = new(StringComparer.Ordinal);

        foreach (AttributeData attribute in type.GetAttributes())
        {
            ITypeSymbol? derivedType = null;
            string? name = null;
            int tag = -1;

            if (SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, _knownSymbols.DerivedTypeShapeAttribute))
            {
                ParseDerivedTypeShapeAttribute(attribute, out derivedType, out name, out tag);
            }
            else if (!hasDerivedTypeShapeAttribute &&
                     SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, _knownSymbols.KnownTypeAttribute))
            {
                if (attribute.ConstructorArguments is not [{ Value: ITypeSymbol dt }])
                {
                    continue;
                }

                derivedType = dt;
            }
            else
            {
                continue;
            }

            int currentRegistrationIndex = registrationIndex++;
            if (TryCreateDerivedTypeModel(
                    type,
                    attribute.GetLocation(),
                    derivedType,
                    name,
                    tag,
                    currentRegistrationIndex,
                    derivedTypeIndex,
                    types,
                    tags,
                    names,
                    out DerivedTypeModel? model))
            {
                derivedTypeIndex++;
                yield return model;
            }
        }
    }

    private bool TryCreateDerivedTypeModel(
        ITypeSymbol baseType,
        Location? location,
        ITypeSymbol declaredDerivedType,
        string? name,
        int tag,
        int registrationIndex,
        int derivedTypeIndex,
        HashSet<ITypeSymbol> types,
        HashSet<int> tags,
        HashSet<string> names,
        [NotNullWhen(true)] out DerivedTypeModel? model)
    {
        ITypeSymbol? resolvedDerivedType = declaredDerivedType;
        bool isValid = true;

        // Match reflection's attribute semantics by deriving the default name from the declared
        // type rather than from a closed specialization produced below.
        name ??= declaredDerivedType.GetDerivedTypeShapeName();

        if (declaredDerivedType is INamedTypeSymbol { IsUnboundGenericType: true } namedDerivedType)
        {
            if (!TryResolveOpenGenericDerivedType(namedDerivedType, baseType, out INamedTypeSymbol? specializedDerivedType, out OpenGenericResolutionFailure? failure, out string? failedDetail))
            {
                ReportDiagnostic(
                    DerivedTypeUnsupportedGenerics,
                    location,
                    declaredDerivedType.ToDisplayString(),
                    baseType.ToDisplayString(),
                    FormatOpenGenericFailureReason(failure!.Value, failedDetail));

                resolvedDerivedType = null;
                isValid = false;
            }
            else
            {
                resolvedDerivedType = specializedDerivedType;
            }
        }

        if (resolvedDerivedType is not null && !baseType.IsAssignableFrom(resolvedDerivedType))
        {
            ReportDiagnostic(DerivedTypeNotAssignableToBase, location, resolvedDerivedType.ToDisplayString(), baseType.ToDisplayString());
            isValid = false;
        }

        bool isTagSpecified = tag >= 0;
        tag = isTagSpecified ? tag : registrationIndex;

        // Run every metadata check even if type resolution or assignability failed. This keeps
        // diagnostics independent of whether the registration required generic specialization.
        ITypeSymbol metadataType = resolvedDerivedType ?? declaredDerivedType;
        if (!types.Add(metadataType))
        {
            ReportDiagnostic(DerivedTypeDuplicateMetadata, location, baseType.ToDisplayString(), "type", metadataType.ToDisplayString());
            isValid = false;
        }

        if (!tags.Add(tag))
        {
            ReportDiagnostic(DerivedTypeDuplicateMetadata, location, baseType.ToDisplayString(), "tag", tag);
            isValid = false;
        }

        if (!names.Add(name))
        {
            ReportDiagnostic(DerivedTypeDuplicateMetadata, location, baseType.ToDisplayString(), "name", name);
            isValid = false;
        }

        if (!isValid)
        {
            model = null;
            return false;
        }

        model = new DerivedTypeModel
        {
            Type = resolvedDerivedType!,
            Name = name,
            Tag = tag,
            IsTagSpecified = isTagSpecified,
            Index = derivedTypeIndex,
            IsBaseType = SymbolEqualityComparer.Default.Equals(resolvedDerivedType, baseType),
        };

        return true;
    }

    /// <summary>
    /// Closes <paramref name="unboundDerived"/> against <paramref name="baseType"/> via
    /// structural unification at compile time. Returns <see langword="true"/> when the
    /// registration can be closed to a unique concrete type. Returns <see langword="false"/>
    /// with a <see cref="OpenGenericResolutionFailure"/> classification when the derived type
    /// cannot be resolved against this particular base.
    /// </summary>
    /// <remarks>
    /// This implementation mirrors the reflection-side resolver
    /// <c>PolyType.ReflectionProvider.OpenGenericDerivedTypeResolver.TryResolveOpenGenericDerivedType</c>.
    /// Both implementations -- the structural unbound pre-check, the per-ancestor unification, and
    /// the ambiguity detection -- must be kept in lockstep so that source-gen and reflection
    /// produce the same closed type for the same registration. Any algorithmic change here
    /// must be applied in the reflection mirror as well.
    ///
    /// Known intentional asymmetry: source-gen rejects a managed value type (e.g. a struct
    /// containing reference fields) supplied for a <c>where T : unmanaged</c> constraint because
    /// emitting such a closed type would produce a C# compile error (CS8377). The reflection
    /// resolver delegates constraint validation to <see cref="System.Type.MakeGenericType"/>,
    /// which only enforces the underlying value-type part of the constraint at runtime.
    /// </remarks>
    private bool TryResolveOpenGenericDerivedType(
        INamedTypeSymbol unboundDerived,
        ITypeSymbol baseType,
        [NotNullWhen(true)] out INamedTypeSymbol? resolvedType,
        [NotNullWhen(false)] out OpenGenericResolutionFailure? failure,
        out string? failureDetail)
    {
        resolvedType = null;
        failure = null;
        failureDetail = null;

        if (baseType is not INamedTypeSymbol { IsGenericType: true } constructedBase)
        {
            failure = OpenGenericResolutionFailure.NotAssignable;
            return false;
        }

        INamedTypeSymbol derivedDefinition = unboundDerived.OriginalDefinition;
        INamedTypeSymbol baseDefinition = constructedBase.OriginalDefinition;

        List<INamedTypeSymbol> matchingBases = derivedDefinition
            .GetCompatibleGenericBaseTypes(baseDefinition)
            .ToList();

        if (matchingBases.Count == 0)
        {
            failure = OpenGenericResolutionFailure.NotAssignable;
            return false;
        }

        List<ITypeParameterSymbol> requiredParams = derivedDefinition.GetAllTypeParameters();
        ImmutableArray<ITypeSymbol> constructedBaseArgs = constructedBase.TypeArguments;

        // Structural unbound pre-check: every required parameter must appear at least once
        // in some matching ancestor's type arguments. If a parameter never appears at all,
        // no closed base could ever bind it.
        HashSet<ITypeParameterSymbol> referencedParams = new(SymbolEqualityComparer.Default);
        foreach (INamedTypeSymbol mb in matchingBases)
        {
            foreach (ITypeSymbol arg in mb.TypeArguments)
            {
                OpenGenericDerivedTypeHelpers.CollectReferencedParameters(arg, referencedParams);
            }
        }
        foreach (ITypeParameterSymbol required in requiredParams)
        {
            if (!referencedParams.Contains(required))
            {
                failure = OpenGenericResolutionFailure.UnboundParameter;
                failureDetail = required.Name;
                return false;
            }
        }

        Dictionary<ITypeParameterSymbol, ITypeSymbol>? successfulSubstitution = null;
        int successCount = 0;

        foreach (INamedTypeSymbol matchingBase in matchingBases)
        {
            ImmutableArray<ITypeSymbol> matchingBaseArgs = matchingBase.TypeArguments;
            Debug.Assert(matchingBaseArgs.Length == constructedBaseArgs.Length,
                "matchingBase and constructedBase share the same generic definition, so arity must match.");

            var substitution = new Dictionary<ITypeParameterSymbol, ITypeSymbol>(requiredParams.Count, SymbolEqualityComparer.Default);
            bool unified = true;
            for (int i = 0; i < matchingBaseArgs.Length; i++)
            {
                if (!matchingBaseArgs[i].TryUnifyWith(constructedBaseArgs[i], substitution))
                {
                    unified = false;
                    break;
                }
            }

            if (!unified)
            {
                continue;
            }

            // Unification succeeded for every position. Every required parameter must be
            // bound; otherwise the resulting closed type would have unbound type arguments.
            // A sibling ancestor may still bind this parameter, so failure here is not fatal.
            bool allBound = true;
            foreach (ITypeParameterSymbol p in requiredParams)
            {
                if (!substitution.ContainsKey(p))
                {
                    allBound = false;
                    break;
                }
            }

            if (!allBound)
            {
                continue;
            }

            successCount++;
            if (successCount == 1)
            {
                successfulSubstitution = substitution;
            }
            else
            {
                failure = OpenGenericResolutionFailure.AmbiguousMatch;
                return false;
            }
        }

        if (successCount == 0 || successfulSubstitution is null)
        {
            failure = OpenGenericResolutionFailure.UnificationFailed;
            return false;
        }

        if (!_knownSymbols.Compilation.TryValidateGenericConstraints(requiredParams, successfulSubstitution, out ITypeParameterSymbol? failedParam, out ITypeSymbol? failedArg))
        {
            failure = OpenGenericResolutionFailure.ConstraintViolation;
            failureDetail = $"{failedParam.Name}|{failedArg?.ToDisplayString() ?? string.Empty}";
            return false;
        }

        ITypeSymbol[] closedArgs = new ITypeSymbol[requiredParams.Count];
        for (int i = 0; i < requiredParams.Count; i++)
        {
            closedArgs[i] = successfulSubstitution[requiredParams[i]];
        }

        resolvedType = derivedDefinition.ConstructWithEnclosingTypeArguments(closedArgs);
        return true;
    }

    private static string FormatOpenGenericFailureReason(OpenGenericResolutionFailure failure, string? detail)
    {
        return failure switch
        {
            OpenGenericResolutionFailure.NotAssignable
                => "the derived type is not assignable to the base type",
            OpenGenericResolutionFailure.UnificationFailed
                => "the base type's arguments do not match the derived type's base specification",
            OpenGenericResolutionFailure.UnboundParameter
                => $"the type parameter '{detail}' of the derived type is not bound by the base type's arguments",
            OpenGenericResolutionFailure.AmbiguousMatch
                => "the derived type matches the base type through multiple ancestors",
            OpenGenericResolutionFailure.ConstraintViolation
                => FormatConstraintFailure(detail),
            _ => "the open generic derived type could not be resolved",
        };

        static string FormatConstraintFailure(string? detail)
        {
            if (string.IsNullOrEmpty(detail))
            {
                return "the closed derived type would violate one of its declared generic constraints";
            }

            string[] parts = detail!.Split(['|'], 2);
            string paramName = parts[0];
            string argName = parts.Length > 1 ? parts[1] : string.Empty;
            return string.IsNullOrEmpty(argName)
                ? $"the constraint on type parameter '{paramName}' is not satisfied"
                : $"the constraint on type parameter '{paramName}' is not satisfied by '{argName}'";
        }
    }

    protected override TypeDataModelGenerationStatus MapType(ITypeSymbol type, TypeDataKind? requestedKind, BindingFlags? methodBindingFlags, ImmutableArray<AssociatedTypeModel> associatedTypes, ref TypeDataModelGenerationContext ctx, TypeShapeRequirements requirements, out TypeDataModel? model)
    {
        Debug.Assert(requestedKind is null);

        ParseTypeShapeAttribute(type,
            out TypeShapeKind? attrDeclaredKind,
            out ITypeSymbol? marshaler,
            out MethodShapeFlags? attrMethodBindingFlags,
            out bool? inferClosedTypePolymorphism,
            out Location? typeShapeLocation);

        TypeExtensionModel? typeExtensionModel = GetExtensionModel(type);
        Location? inferenceLocation = typeShapeLocation ?? typeExtensionModel?.Locations.FirstOrDefault();
        if (typeExtensionModel?.HasConflictingClosedTypePolymorphism is true ||
            (inferClosedTypePolymorphism is { } directInference &&
             typeExtensionModel?.InferClosedTypePolymorphism is { } extensionInference &&
             directInference != extensionInference))
        {
            ReportDiagnostic(ConflictingClosedTypeInference, inferenceLocation, type.ToDisplayString(), "explicit true and false settings disagree");
            model = null;
            return TypeDataModelGenerationStatus.UnsupportedType;
        }

        if (typeExtensionModel is not null)
        {
            // Merge shape configuration with any extension model that targets the type.
            attrDeclaredKind ??= typeExtensionModel.Kind;
            marshaler ??= typeExtensionModel.Marshaler;
            attrMethodBindingFlags ??= typeExtensionModel.IncludeMethods;
            inferClosedTypePolymorphism ??= typeExtensionModel.InferClosedTypePolymorphism;
        }

        ImmutableArray<DerivedTypeModel>? inferredTypes = null;
        if (inferClosedTypePolymorphism is true &&
            !TryConfigureClosedTypeInference(type, attrDeclaredKind, marshaler, typeExtensionModel?.HasNonUnionKind is true,
                inferenceLocation, !ctx.GeneratedModels.ContainsKey(type), out inferredTypes))
        {
            model = null;
            return TypeDataModelGenerationStatus.UnsupportedType;
        }

        ParseCustomAssociatedTypeAttributes(type, out ImmutableArray<AssociatedTypeModel> customAssociatedTypes);
        ImmutableArray<AssociatedTypeModel> associatedTypeShapes = ParseAssociatedTypeShapeAttributes(type);
        ImmutableArray<AssociatedTypeModel> typeExtensionAssociatedTypes = typeExtensionModel?.AssociatedTypes ?? ImmutableArray<AssociatedTypeModel>.Empty;

        // Aggregate the associated types from all sources, and aggregate flags specified for the same type.
        associatedTypes =
            associatedTypes.Concat(associatedTypeShapes).Concat(customAssociatedTypes).Concat(typeExtensionAssociatedTypes)
            .GroupBy(at => at.AssociatedType, SymbolEqualityComparer.Default)
            .Select(g => g.Aggregate((left, right) => new AssociatedTypeModel(left.AssociatedType, left.AssociatingAssembly, left.Location, left.Requirements | right.Requirements)))
            .ToImmutableArray();

        methodBindingFlags ??= MapMethodShapeFlagsToBindingFlags(attrMethodBindingFlags);
        if (methodBindingFlags is null && requirements.HasFlag(TypeShapeRequirements.Methods))
        {
            methodBindingFlags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;
        }

        if (marshaler is not null || attrDeclaredKind is TypeShapeKind.Surrogate)
        {
            return MapSurrogateType(type, marshaler, associatedTypes, ref ctx, requirements, methodBindingFlags, out model);
        }

        if (_knownSymbols.ResolveFSharpUnionMetadata(type) is FSharpUnionInfo unionInfo)
        {
            IncludeAssociatedShapes(type, associatedTypes, ref ctx);
            return unionInfo switch
            {
                FSharpOptionInfo optionInfo => MapFSharpOptionDataModel(optionInfo, ref ctx, requirements, methodBindingFlags, out model),
                _ => MapFSharpUnionDataModel((GenericFSharpUnionInfo)unionInfo, ref ctx, methodBindingFlags, out model),
            };
        }

        if (SymbolEqualityComparer.Default.Equals(type, _knownSymbols.FSharpUnitType))
        {
            IncludeAssociatedShapes(type, associatedTypes, ref ctx);
            return MapFSharpUnitDataModel(type, ref ctx, out model);
        }

        if (type is INamedTypeSymbol { IsGenericType: true } namedType && SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, _knownSymbols.FSharpFunc))
        {
            IncludeAssociatedShapes(type, associatedTypes, ref ctx);
            return MapFSharpFunctionDataModel(namedType, ref ctx, out model);
        }

        requestedKind = MapTypeShapeKindToDataKind(inferClosedTypePolymorphism is true ? null : attrDeclaredKind);
        TypeDataKind? effectiveKind = requestedKind;
        bool inferCSharpUnion = requestedKind is null && type.IsCSharpUnion(CancellationToken);
        if (inferCSharpUnion &&
            (inferClosedTypePolymorphism is true ||
             type.HasAttribute(_knownSymbols.DerivedTypeShapeAttribute) ||
             type.HasAttribute(_knownSymbols.KnownTypeAttribute)))
        {
            // Hierarchy configuration describes the wrapper, not its union payload.
            effectiveKind = GetCSharpUnionHierarchyKind(type);
            inferCSharpUnion = false;
        }

        TypeDataModelGenerationStatus status = MapTypeCore(
            type, effectiveKind, methodBindingFlags, associatedTypes, inferredTypes, ref ctx, requirements, out model);

        if (model is not null && inferredTypes is { } registrations &&
            model.DerivedTypes.Length != registrations.Length)
        {
            ImmutableArray<DerivedTypeModel> actualTypes = model.DerivedTypes;
            DerivedTypeModel missingType = registrations.First(inferred =>
                !actualTypes.Any(actual => SymbolEqualityComparer.Default.Equals(actual.Type, inferred.Type)));
            ReportDiagnostic(ClosedTypeInferenceFailed, inferenceLocation, type.ToDisplayString(),
                $"inferred derived type '{missingType.Type.ToDisplayString()}' does not support shape generation");
            model = null;
            return TypeDataModelGenerationStatus.UnsupportedType;
        }

        if (model is not null)
        {
            model.IsPolymorphic = inferClosedTypePolymorphism is true;
        }

        if (inferCSharpUnion && model is null)
        {
            ReportDiagnostic(InvalidCSharpUnion, type.Locations.FirstOrDefault(), type.ToDisplayString());
        }
        else if (model is CSharpUnionDataModel union && !ValidateCSharpUnionModel(union))
        {
            model = null;
            status = TypeDataModelGenerationStatus.UnsupportedType;
        }

        if (requestedKind is not null && model is { Kind: TypeDataKind actualKind } && requestedKind != actualKind)
        {
            ReportDiagnostic(InvalidTypeShapeKind, typeShapeLocation, requestedKind.Value, type.ToDisplayString());
        }

        return status;
    }

    private bool TryConfigureClosedTypeInference(
        ITypeSymbol type,
        TypeShapeKind? kind,
        ITypeSymbol? marshaler,
        bool hasNonUnionExtensionKind,
        Location? location,
        bool reportSuppressedInference,
        out ImmutableArray<DerivedTypeModel>? inferredTypes)
    {
        inferredTypes = null;
        if (type is not INamedTypeSymbol namedType || !namedType.IsClosedType())
        {
            ReportDiagnostic(ClosedTypeInferenceOnNonClosedType, location, type.ToDisplayString());
            return false;
        }

        if (marshaler is not null || kind is not (null or TypeShapeKind.Union) || hasNonUnionExtensionKind)
        {
            ReportDiagnostic(ConflictingClosedTypeInference, location, type.ToDisplayString(), "a marshaler or a non-union shape kind was specified");
            return false;
        }

        bool hasDerivedTypeShapeAttribute = type.HasAttribute(_knownSymbols.DerivedTypeShapeAttribute);
        bool hasKnownTypeAttribute = type.HasAttribute(_knownSymbols.KnownTypeAttribute);
        if (hasDerivedTypeShapeAttribute || hasKnownTypeAttribute)
        {
            if (!hasDerivedTypeShapeAttribute)
            {
                bool hasMethodBasedKnownTypes = false;
                foreach (AttributeData attribute in type.GetAttributes())
                {
                    if (SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, _knownSymbols.KnownTypeAttribute) &&
                        attribute.ConstructorArguments is [{ Type.SpecialType: SpecialType.System_String }])
                    {
                        ReportDiagnostic(MethodBasedKnownTypesNotSupported, attribute.GetLocation(), type.ToDisplayString());
                        hasMethodBasedKnownTypes = true;
                    }
                }

                if (hasMethodBasedKnownTypes)
                {
                    return false;
                }
            }

            if (reportSuppressedInference)
            {
                ReportDiagnostic(ClosedTypeInferenceSuppressed, location, type.ToDisplayString());
            }

            return true;
        }

        ImmutableArray<INamedTypeSymbol> candidates = namedType.GetClosedDerivedTypes(_knownSymbols.Compilation, CancellationToken);
        var models = ImmutableArray.CreateBuilder<DerivedTypeModel>(candidates.Length);
        HashSet<ITypeSymbol> types = new(SymbolEqualityComparer.Default);
        HashSet<int> tags = [];
        HashSet<string> names = new(StringComparer.Ordinal);
        bool isValid = true; // Continue after failures to report all candidate diagnostics before rejecting the hierarchy.
        for (int i = 0; i < candidates.Length; i++)
        {
            INamedTypeSymbol candidate = candidates[i];
            bool isVisible = candidate.OriginalDefinition.IsAtLeastAsVisibleAs(namedType.OriginalDefinition);
            if (!isVisible)
            {
                ReportDiagnostic(InferredDerivedTypeNotAccessible, location, candidate.ToDisplayString(), type.ToDisplayString());
                isValid = false;
            }

            if (!TryCreateDerivedTypeModel(type, location, candidate, candidate.OriginalDefinition.GetDerivedTypeShapeName(), -1,
                i, models.Count, types, tags, names, out DerivedTypeModel? derivedModel))
            {
                isValid = false;
            }
            else if (!IsAccessibleSymbol(derivedModel.Type))
            {
                if (isVisible)
                {
                    ReportDiagnostic(InferredDerivedTypeNotAccessible, location, derivedModel.Type.ToDisplayString(), type.ToDisplayString());
                }

                isValid = false;
            }
            else
            {
                models.Add(derivedModel);
            }
        }

        if (!isValid)
        {
            return false;
        }

        inferredTypes = models.ToImmutable();
        return true;
    }

    private bool ValidateCSharpUnionModel(CSharpUnionDataModel union)
    {
        HashSet<ITypeSymbol> caseTypes = new(SymbolEqualityComparer.Default);
        HashSet<string> names = new(StringComparer.Ordinal);
        bool isValid = true;
        foreach (UnionCaseDataModel unionCase in union.UnionCases)
        {
            ITypeSymbol caseType = NormalizeType(unionCase.Type);
            if (!caseTypes.Add(caseType))
            {
                ReportDiagnostic(
                    CSharpUnionDuplicateMetadata, unionCase.CreationMember.Locations.FirstOrDefault(),
                    union.Type.ToDisplayString(), "type", unionCase.Type.ToDisplayString());
                isValid = false;
            }

            string name = caseType.GetDerivedTypeShapeName();
            if (!names.Add(name))
            {
                ReportDiagnostic(
                    CSharpUnionDuplicateMetadata, unionCase.CreationMember.Locations.FirstOrDefault(),
                    union.Type.ToDisplayString(), "name", name);
                isValid = false;
            }
        }

        return isValid;
    }

    private TypeDataKind GetCSharpUnionHierarchyKind(ITypeSymbol type)
    {
        if (type.GetCompatibleGenericBaseType(_knownSymbols.IReadOnlyDictionaryOfTKeyTValue) is not null ||
            type.GetCompatibleGenericBaseType(_knownSymbols.IDictionaryOfTKeyTValue) is not null ||
            _knownSymbols.IDictionary.IsAssignableFrom(type))
        {
            return TypeDataKind.Dictionary;
        }

        if (type.GetCompatibleGenericBaseType(_knownSymbols.IAsyncEnumerableOfT) is not null ||
            _knownSymbols.IEnumerable.IsAssignableFrom(type) ||
            type.HasAttribute(_knownSymbols.Compilation.GetTypeByMetadataName("System.Runtime.CompilerServices.InlineArrayAttribute")))
        {
            return TypeDataKind.Enumerable;
        }

        return TypeDataKind.Object;
    }

    private TypeDataModelGenerationStatus MapSurrogateType(ITypeSymbol type, ITypeSymbol? marshaler, ImmutableArray<AssociatedTypeModel> associatedTypes, ref TypeDataModelGenerationContext ctx, TypeShapeRequirements requirements, BindingFlags? methodFlags, out TypeDataModel? model)
    {
        model = null;

        if (marshaler is not INamedTypeSymbol namedMarshaler)
        {
            return ReportInvalidMarshalerAndExit();
        }

        if (namedMarshaler.IsUnboundGenericType)
        {
            // If the marshaler type is an unbound generic,
            // apply type arguments from the declaring type.
            ITypeSymbol[] typeArgs = ((INamedTypeSymbol)type).GetRecursiveTypeArguments();
            INamedTypeSymbol? specializedMarshaler = namedMarshaler.OriginalDefinition.ConstructRecursive(typeArgs);
            if (specializedMarshaler is null)
            {
                return ReportInvalidMarshalerAndExit();
            }

            namedMarshaler = specializedMarshaler;
        }

        if (!OnTypeTraversalStarting(namedMarshaler))
        {
            return TypeDataModelGenerationStatus.UnsupportedType;
        }

        IMethodSymbol? defaultCtor = namedMarshaler.GetMembers()
            .OfType<IMethodSymbol>()
            .FirstOrDefault(method => method is { MethodKind: MethodKind.Constructor, IsStatic: false, Parameters: [] });

        if (defaultCtor is null || !IsAccessibleSymbol(defaultCtor))
        {
            return ReportInvalidMarshalerAndExit();
        }

        OnMemberAccessed(defaultCtor);

        // Check that the surrogate marshaler implements exactly one IMarshaler<,> for the source type.
        ITypeSymbol? surrogateType = null;
        foreach (INamedTypeSymbol interfaceType in namedMarshaler.AllInterfaces)
        {
            if (interfaceType.IsGenericType &&
                SymbolEqualityComparer.Default.Equals(interfaceType.OriginalDefinition, _knownSymbols.MarshalerType))
            {
                var typeArgs = interfaceType.TypeArguments;
                if (SymbolEqualityComparer.Default.Equals(typeArgs[0], type))
                {
                    if (surrogateType is not null)
                    {
                        // We have conflicting implementations.
                        return ReportInvalidMarshalerAndExit();
                    }

                    surrogateType = typeArgs[1];
                }
            }
        }

        if (surrogateType is null)
        {
            return ReportInvalidMarshalerAndExit();
        }

        // Generate the shape for the surrogate type.
        TypeDataModelGenerationStatus status = IncludeNestedType(surrogateType, ref ctx, requirements);
        if (status is TypeDataModelGenerationStatus.Success)
        {
            model = new SurrogateTypeDataModel
            {
                Type = type,
                Requirements = TypeShapeRequirements.Full,
                SurrogateType = surrogateType,
                MarshalerType = namedMarshaler,
                Methods = MapMethods(type, ref ctx, methodFlags),
                Events = MapEvents(type, ref ctx, methodFlags),
                AssociatedTypes = associatedTypes,
            };
        }

        // Include any associated shapes.
        IncludeAssociatedShapes(type, associatedTypes, ref ctx);
        return status;

        TypeDataModelGenerationStatus ReportInvalidMarshalerAndExit()
        {
            ReportDiagnostic(InvalidMarshaler, type.Locations.FirstOrDefault(), type.ToDisplayString());
            return TypeDataModelGenerationStatus.UnsupportedType;
        }
    }

    private TypeDataModelGenerationStatus MapFSharpOptionDataModel(FSharpOptionInfo optionInfo, ref TypeDataModelGenerationContext ctx, TypeShapeRequirements requirements, BindingFlags? methodFlags, out TypeDataModel? model)
    {
        TypeDataModelGenerationStatus status = IncludeNestedType(optionInfo.ElementType, ref ctx, requirements);
        if (status is not TypeDataModelGenerationStatus.Success)
        {
            model = null;
            return status;
        }

        model = new OptionalDataModel
        {
            Type = optionInfo.Type,
            Requirements = TypeShapeRequirements.Full,
            ElementType = optionInfo.ElementType,
            Methods = MapMethods(optionInfo.Type, ref ctx, methodFlags),
            Events = MapEvents(optionInfo.Type, ref ctx, methodFlags),
        };

        return status;
    }

    private TypeDataModelGenerationStatus MapFSharpUnionDataModel(GenericFSharpUnionInfo unionInfo, ref TypeDataModelGenerationContext ctx, BindingFlags? methodFlags, out TypeDataModel? model)
    {
        List<FSharpUnionCaseDataModel> unionCaseModels = new(unionInfo.UnionCases.Length);
        foreach (FSharpUnionCaseInfo unionCaseInfo in unionInfo.UnionCases)
        {
            TypeDataModelGenerationStatus status = MapUnionCaseModel(unionCaseInfo, ref ctx, out ObjectDataModel? unionCaseModel);
            if (status is not TypeDataModelGenerationStatus.Success)
            {
                model = null;
                return status;
            }

            Debug.Assert(unionCaseInfo.Tag == unionCaseModels.Count);
            unionCaseModels.Add(
                new FSharpUnionCaseDataModel
                {
                    Name = unionCaseInfo.Name,
                    Tag = unionCaseInfo.Tag,
                    Type = unionCaseModel!,
                });
        }

        model = new FSharpUnionDataModel
        {
            Type = unionInfo.Type,
            Requirements = TypeShapeRequirements.Full,
            UnionCases = unionCaseModels.ToImmutableArray(),
            Methods = MapMethods(unionInfo.Type, ref ctx, methodFlags),
            Events = MapEvents(unionInfo.Type, ref ctx, methodFlags),
            TagReader = unionInfo.TagReader,
        };

        OnMemberAccessed(unionInfo.TagReader);
        return TypeDataModelGenerationStatus.Success;
    }

    private TypeDataModelGenerationStatus MapUnionCaseModel(
        FSharpUnionCaseInfo unionCaseInfo,
        ref TypeDataModelGenerationContext ctx,
        out ObjectDataModel? model)
    {
        List<PropertyDataModel> properties = new(unionCaseInfo.Properties.Length);
        foreach (IPropertySymbol property in unionCaseInfo.Properties)
        {
            TypeDataModelGenerationStatus status = IncludeNestedType(property.Type, ref ctx);
            if (status is not TypeDataModelGenerationStatus.Success)
            {
                model = null;
                return status;
            }

            OnMemberAccessed(property);
            PolyType.Roslyn.Helpers.RoslynHelpers.ResolveNullableAnnotation(property, out bool isGetterNonNullable, out bool _);
            properties.Add(new PropertyDataModel(property)
            {
                IncludeGetter = true,
                IsGetterNonNullable = isGetterNonNullable,
                IsGetterAccessible = true,
                IncludeSetter = false,
                IsSetterAccessible = false,
                IsSetterNonNullable = false,
            });
        }

        Debug.Assert(unionCaseInfo.Constructor is IPropertySymbol { IsStatic: true } or IMethodSymbol { IsStatic: true });
        ImmutableArray<IParameterSymbol> parameters = unionCaseInfo.Constructor switch
        {
            IMethodSymbol constructor => constructor.Parameters,
            _ => ImmutableArray<IParameterSymbol>.Empty,
        };

        ConstructorDataModel constructorDataModel = new()
        {
            Constructor = unionCaseInfo.Constructor,
            Parameters = parameters
                .Select(p => new ParameterDataModel { Parameter = p })
                .ToImmutableArray(),
            MemberInitializers = ImmutableArray<PropertyDataModel>.Empty,
        };

        OnMemberAccessed(unionCaseInfo.Constructor);
        model = new ObjectDataModel
        {
            Type = unionCaseInfo.DeclaringType,
            Requirements = TypeShapeRequirements.Full,
            Properties = properties.ToImmutableArray(),
            Constructors = ImmutableArray.Create(constructorDataModel),
        };

        return TypeDataModelGenerationStatus.Success;
    }

    private static TypeDataModelGenerationStatus MapFSharpUnitDataModel(ITypeSymbol type, ref TypeDataModelGenerationContext ctx, out TypeDataModel? model)
    {
        model = new FSharpUnitDataModel
        {
            Type = type,
            Requirements = TypeShapeRequirements.Full,
        };

        return TypeDataModelGenerationStatus.Success;
    }

    private TypeDataModelGenerationStatus MapFSharpFunctionDataModel(INamedTypeSymbol type, ref TypeDataModelGenerationContext ctx, out TypeDataModel? model)
    {
        Debug.Assert(type.IsGenericType && SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, _knownSymbols.FSharpFunc));

        var uncurriedTypes = ImmutableArray.CreateBuilder<ITypeSymbol>();
        INamedTypeSymbol currentFunc = type;
        ITypeSymbol returnType;
        while (true)
        {
            ITypeSymbol argType = currentFunc.TypeArguments[0];
            returnType = currentFunc.TypeArguments[1];
            OnMemberAccessed(currentFunc.GetMethods("Invoke", isStatic: false).First());
            TypeDataModelGenerationStatus status = IncludeNestedType(argType, ref ctx);
            if (status is not TypeDataModelGenerationStatus.Success)
            {
                model = null;
                return status;
            }

            uncurriedTypes.Add(argType);

            if (returnType is not INamedTypeSymbol { IsGenericType: true } namedReturnType ||
                !SymbolEqualityComparer.Default.Equals(returnType.OriginalDefinition, _knownSymbols.FSharpFunc))
            {
                break;
            }

            currentFunc = namedReturnType;
        }

        ITypeSymbol? effectiveReturnType = GetEffectiveReturnType(currentFunc.GetMethods("Invoke", isStatic: false).First(), out MethodReturnTypeKind methodReturnTypeKind);
        if (effectiveReturnType is not null && SymbolEqualityComparer.Default.Equals(effectiveReturnType, _knownSymbols.FSharpUnitType))
        {
            TypeDataModelGenerationStatus status = IncludeNestedType(_knownSymbols.UnitType!, ref ctx);
            if (status is not TypeDataModelGenerationStatus.Success)
            {
                model = null;
                return status;
            }

            effectiveReturnType = null;
            methodReturnTypeKind = FSharpFunctionDataModel.FSharpUnitReturnTypeKind;
        }

        if (effectiveReturnType is not null)
        {
            TypeDataModelGenerationStatus status = IncludeNestedType(effectiveReturnType, ref ctx);
            if (status is not TypeDataModelGenerationStatus.Success)
            {
                model = null;
                return status;
            }
        }

        model = new FSharpFunctionDataModel
        {
            Type = type,
            ReturnType = returnType,
            ReturnedValueType = effectiveReturnType,
            Parameters = uncurriedTypes.ToImmutableArray(),
            ReturnTypeKind = methodReturnTypeKind,
            Requirements = TypeShapeRequirements.Full,
        };

        return TypeDataModelGenerationStatus.Success;
    }

    private TypeShapeProviderModel ExportTypeShapeProviderModel(TypeDeclarationModel providerDeclaration, ImmutableEquatableArray<TypeDeclarationModel> generateShapeTypes)
    {
        ImmutableEquatableDictionary<TypeId, TypeShapeModel> providedTypes = GetGeneratedTypesAndIdentifiers()
            .ToImmutableEquatableDictionary(
                keySelector: kvp => kvp.Key,
                valueSelector: kvp => MapModel(kvp.Value.Model, kvp.Value.TypeId, kvp.Value.SourceIdentifier));

        return new TypeShapeProviderModel
        {
            ProviderDeclaration = providerDeclaration,
            ProvidedTypes = providedTypes,
            AnnotatedTypes = generateShapeTypes,
            SuppressedDiagnosticIds = _suppressedDiagnosticIds is { Count: > 0 } diagnosticIds
                ? diagnosticIds.OrderBy(id => id, StringComparer.Ordinal).ToImmutableEquatableArray()
                : [],
            TargetSupportsIShapeableOfT = _knownSymbols.Compilation.GetTypeByMetadataName("PolyType.IShapeable`1") is not null,
            UsesUpdatedMemorySafetyRules = _usesUpdatedMemorySafetyRules,
            SupportsDoNotWrapExceptions = _knownSymbols.Compilation.GetTypeByMetadataName("System.Reflection.BindingFlags")?.GetMembers("DoNotWrapExceptions").Length > 0,
            SupportsMemoryMarshalCreateSpan = _knownSymbols.Compilation.GetTypeByMetadataName("System.Runtime.InteropServices.MemoryMarshal")?.GetMembers("CreateSpan").Length > 0,
        };
    }

    private ImmutableEquatableArray<TypeDeclarationModel> IncludeTypesUsingGenerateShapeAttributes(ImmutableArray<TypeWithAttributeDeclarationContext> generateShapeDeclarations)
    {
        if (_knownSymbols.Compilation.GetLanguageVersion() is null or < MinimumSupportedLanguageVersion)
        {
            ReportDiagnostic(UnsupportedLanguageVersion, location: null);
            return [];
        }

        List<TypeDeclarationModel>? typeDeclarations = null;
        foreach (TypeWithAttributeDeclarationContext ctx in generateShapeDeclarations)
        {
            if (IncludeTypeUsingGenerateShapeAttributes(ctx) is { } typeDeclaration)
            {
                (typeDeclarations ??= []).Add(typeDeclaration);
            }
        }

        return typeDeclarations?.ToImmutableEquatableArray() ?? [];
    }

    private TypeDeclarationModel? IncludeTypeUsingGenerateShapeAttributes(TypeWithAttributeDeclarationContext context)
    {
        if (context.TypeSymbol.IsGenericTypeDefinition())
        {
            ReportDiagnostic(GenericTypeDefinitionsNotSupported, context.Declarations.First().Syntax.GetLocation(), context.TypeSymbol.ToDisplayString());
            return null;
        }

        (BaseTypeDeclarationSyntax? declarationSyntax, SemanticModel? semanticModel) = context.Declarations.First();
        string typeDeclarationHeader = FormatTypeDeclarationHeader(declarationSyntax, context.TypeSymbol, out bool isPartialHierarchy);

        Stack<string>? parentStack = null;
        for (SyntaxNode? parentNode = declarationSyntax.Parent; parentNode is BaseTypeDeclarationSyntax parentType; parentNode = parentNode.Parent)
        {
            ITypeSymbol parentSymbol = semanticModel.GetDeclaredSymbol(parentType, CancellationToken)!;
            string parentHeader = FormatTypeDeclarationHeader(parentType, parentSymbol, out bool isPartialType);
            (parentStack ??= new()).Push(parentHeader);
            isPartialHierarchy &= isPartialType;
        }

        if (!isPartialHierarchy)
        {
            ReportDiagnostic(GeneratedTypeNotPartial, declarationSyntax.GetLocation(), context.TypeSymbol.ToDisplayString());
            return null;
        }

        if (context.TypeSymbol.IsStatic)
        {
            ReportDiagnostic(GeneratedTypeIsStatic, declarationSyntax.GetLocation(), context.TypeSymbol.ToDisplayString());
            return null;
        }

        TypeId typeId = CreateTypeId(context.TypeSymbol);
        HashSet<TypeId>? shapeableImplementations = null;
        bool isWitnessTypeDeclaration = false;
        List<(string Pattern, AttributeData AttributeData)>? patternList = null;

        foreach (AttributeData attributeData in context.GetGenerationAttributes())
        {
            if (SymbolEqualityComparer.Default.Equals(attributeData.AttributeClass, _knownSymbols.GenerateShapeAttribute) ||
                SymbolEqualityComparer.Default.Equals(attributeData.AttributeClass, _knownSymbols.GenerateShapeAttributeAttribute))
            {
                // [GenerateShape] on the type itself
                ITypeSymbol typeToInclude = context.TypeSymbol;
                TypeId typeIdToInclude = typeId;

                switch (IncludeType(typeToInclude))
                {
                    case TypeDataModelGenerationStatus.TraversalDepthExceeded:
                        ReportDiagnostic(TypeGraphTooDeep, attributeData.GetLocation(), typeToInclude.ToDisplayString(), MaxTraversalDepth);
                        continue;

                    case TypeDataModelGenerationStatus.UnsupportedType:
                        ReportDiagnostic(TypeNotSupported, attributeData.GetLocation(), typeToInclude.ToDisplayString());
                        continue;

                    case TypeDataModelGenerationStatus.InaccessibleType:
                        ReportDiagnostic(TypeNotAccessible, attributeData.GetLocation(), typeToInclude.ToDisplayString());
                        continue;
                }

                (shapeableImplementations ??= new()).Add(typeIdToInclude);
            }
            else if (
                SymbolEqualityComparer.Default.Equals(attributeData.AttributeClass, _knownSymbols.GenerateShapeForAttribute) &&
                attributeData.ConstructorArguments is [{ Kind: TypedConstantKind.Type, Value: ITypeSymbol nonGenericTypeArgument }])
            {
                // [GenerateShapeFor(typeof(T))]
                ITypeSymbol typeToInclude = nonGenericTypeArgument;
                TypeId typeIdToInclude = CreateTypeId(nonGenericTypeArgument);
                isWitnessTypeDeclaration = true;

                switch (IncludeType(typeToInclude))
                {
                    case TypeDataModelGenerationStatus.TraversalDepthExceeded:
                        ReportDiagnostic(TypeGraphTooDeep, attributeData.GetLocation(), typeToInclude.ToDisplayString(), MaxTraversalDepth);
                        continue;

                    case TypeDataModelGenerationStatus.UnsupportedType:
                        ReportDiagnostic(TypeNotSupported, attributeData.GetLocation(), typeToInclude.ToDisplayString());
                        continue;

                    case TypeDataModelGenerationStatus.InaccessibleType:
                        ReportDiagnostic(TypeNotAccessible, attributeData.GetLocation(), typeToInclude.ToDisplayString());
                        continue;
                }

                (shapeableImplementations ??= new()).Add(typeIdToInclude);
            }
            else if (
                SymbolEqualityComparer.Default.Equals(attributeData.AttributeClass, _knownSymbols.GenerateShapeForAttribute) &&
                attributeData.ConstructorArguments is
                [
                    { Kind: TypedConstantKind.Primitive, Value: string pattern },
                ])
            {
                // [GenerateShapeFor("pattern")] - collect patterns to process together
                isWitnessTypeDeclaration = true;
                (patternList ??= new()).Add((pattern, attributeData));
            }
            else if (
                attributeData.AttributeClass is { TypeArguments: [ITypeSymbol typeArgument] } &&
                SymbolEqualityComparer.Default.Equals(attributeData.AttributeClass.ConstructedFrom, _knownSymbols.GenerateShapeForAttributeOfT))
            {
                // [GenerateShapeFor<T>()]
                ITypeSymbol typeToInclude = typeArgument;
                TypeId typeIdToInclude = CreateTypeId(typeArgument);
                isWitnessTypeDeclaration = true;

                switch (IncludeType(typeToInclude))
                {
                    case TypeDataModelGenerationStatus.TraversalDepthExceeded:
                        ReportDiagnostic(TypeGraphTooDeep, attributeData.GetLocation(), typeToInclude.ToDisplayString(), MaxTraversalDepth);
                        continue;

                    case TypeDataModelGenerationStatus.UnsupportedType:
                        ReportDiagnostic(TypeNotSupported, attributeData.GetLocation(), typeToInclude.ToDisplayString());
                        continue;

                    case TypeDataModelGenerationStatus.InaccessibleType:
                        ReportDiagnostic(TypeNotAccessible, attributeData.GetLocation(), typeToInclude.ToDisplayString());
                        continue;
                }

                (shapeableImplementations ??= new()).Add(typeIdToInclude);
            }
        }

        // Process all collected patterns together with a single matcher
        if (patternList is not null)
        {
            IncludeTypesMatchingPatterns(patternList, ref shapeableImplementations);
        }

        return new TypeDeclarationModel
        {
            Id = typeId,
            Name = context.TypeSymbol.Name,
            TypeDeclarationHeader = typeDeclarationHeader,
            ContainingTypes = parentStack?.ToImmutableEquatableArray() ?? [],
            Namespace = FormatNamespace(context.TypeSymbol),
            SourceFilenamePrefix = context.TypeSymbol.ToDisplayString(Helpers.RoslynHelpers.QualifiedNameOnlyFormat),
            IsWitnessTypeDeclaration = isWitnessTypeDeclaration,
            ShapeableImplementations = shapeableImplementations?.ToImmutableEquatableSet() ?? [],
        };

        static string FormatTypeDeclarationHeader(BaseTypeDeclarationSyntax typeDeclaration, ITypeSymbol typeSymbol, out bool isPartialType)
        {
            StringBuilder stringBuilder = new();
            isPartialType = false;

            foreach (SyntaxToken modifier in typeDeclaration.Modifiers)
            {
                stringBuilder.Append(modifier.Text);
                stringBuilder.Append(' ');
                isPartialType |= modifier.IsKind(SyntaxKind.PartialKeyword);
            }

            stringBuilder.Append(typeDeclaration.GetTypeKindKeyword());
            stringBuilder.Append(' ');

            string typeName = typeSymbol.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            stringBuilder.Append(typeName);

            return stringBuilder.ToString();
        }
    }

    private void IncludeTypesMatchingPatterns(List<(string Pattern, AttributeData AttributeData)> patterns, ref HashSet<TypeId>? shapeableImplementations)
    {
        // Get all types from the compilation including referenced assemblies
        IEnumerable<INamedTypeSymbol> allTypes = GetAllAccessibleTypes(_knownSymbols.Compilation);

        // Create single matcher for all patterns
        var matcher = new Helpers.GlobPatternMatcher(patterns);

        // Report warnings for invalid or overly broad patterns
        foreach ((string pattern, AttributeData attributeData) in matcher.GetInvalidPatterns())
        {
            ReportDiagnostic(InvalidOrOverlyBroadPattern, attributeData.GetLocation(), pattern);
        }

        foreach (INamedTypeSymbol type in allTypes)
        {
            // Skip types that are generic definitions or otherwise unsupported
            if (type.IsGenericTypeDefinition() || !IsSupportedType(type))
            {
                continue;
            }

            if (matcher.Matches(type))
            {
                switch (IncludeType(type))
                {
                    case TypeDataModelGenerationStatus.TraversalDepthExceeded:
                        ReportDiagnostic(TypeGraphTooDeep, type.Locations.FirstOrDefault(), type.ToDisplayString(), MaxTraversalDepth);
                        continue;

                    case TypeDataModelGenerationStatus.UnsupportedType:
                        // Silently skip unsupported types when using patterns
                        continue;

                    case TypeDataModelGenerationStatus.InaccessibleType:
                        // Silently skip inaccessible types when using patterns
                        continue;
                }

                TypeId typeIdToInclude = CreateTypeId(type);
                (shapeableImplementations ??= new()).Add(typeIdToInclude);
            }
        }
        
        // Report warnings for patterns that matched no types
        foreach ((string pattern, AttributeData attributeData) in matcher.GetUnmatchedPatterns())
        {
            ReportDiagnostic(PatternMatchesNoTypes, attributeData.GetLocation(), pattern);
        }
    }

    private static IEnumerable<INamedTypeSymbol> GetAllAccessibleTypes(Compilation compilation)
    {
        // Include types from the current assembly
        foreach (INamedTypeSymbol type in GetTypesFromAssembly(compilation.Assembly))
        {
            yield return type;
        }

        // Include types from referenced assemblies
        foreach (IAssemblySymbol referencedAssembly in compilation.References
            .Select(r => compilation.GetAssemblyOrModuleSymbol(r))
            .OfType<IAssemblySymbol>())
        {
            foreach (INamedTypeSymbol type in GetTypesFromAssembly(referencedAssembly))
            {
                yield return type;
            }
        }

        static IEnumerable<INamedTypeSymbol> GetTypesFromAssembly(IAssemblySymbol assembly)
        {
            foreach (INamedTypeSymbol type in GetTypesFromNamespace(assembly.GlobalNamespace))
            {
                yield return type;
            }
        }
        static IEnumerable<INamedTypeSymbol> GetTypesFromNamespace(INamespaceSymbol namespaceSymbol)
        {
            foreach (INamespaceOrTypeSymbol member in namespaceSymbol.GetMembers())
            {
                if (member is INamedTypeSymbol namedType)
                {
                    yield return namedType;
                    
                    // Recursively get nested types
                    foreach (INamedTypeSymbol nestedType in GetNestedTypes(namedType))
                    {
                        yield return nestedType;
                    }
                }
                else if (member is INamespaceSymbol childNamespace)
                {
                    foreach (INamedTypeSymbol childType in GetTypesFromNamespace(childNamespace))
                    {
                        yield return childType;
                    }
                }
            }
        }

        static IEnumerable<INamedTypeSymbol> GetNestedTypes(INamedTypeSymbol type)
        {
            foreach (INamedTypeSymbol nestedType in type.GetTypeMembers())
            {
                yield return nestedType;
                
                foreach (INamedTypeSymbol deeplyNestedType in GetNestedTypes(nestedType))
                {
                    yield return deeplyNestedType;
                }
            }
        }
    }

    private Dictionary<TypeId, (TypeDataModel Model, TypeId TypeId, string SourceIdentifier)> GetGeneratedTypesAndIdentifiers()
    {
        Dictionary<TypeId, (TypeDataModel Model, TypeId TypeId, string SourceIdentifier)> results = new(GeneratedModels.Count);
        Dictionary<string, TypeId?> shortIdentifiers = new(GeneratedModels.Count);
        ReadOnlySpan<string> reservedIdentifiers = SourceFormatter.ReservedIdentifiers;

        foreach (KeyValuePair<ITypeSymbol, TypeDataModel> entry in GeneratedModels)
        {
            entry.Value.AssociatedTypes = AssociatedTypes.GetValueOrDefault(entry.Key, ImmutableArray<AssociatedTypeModel>.Empty);

            TypeId typeId = CreateTypeId(entry.Value.Type);
            if (results.ContainsKey(typeId))
            {
                // We can't have duplicate types with the same fully qualified name.
                ReportDiagnostic(TypeNameConflict, location: null, typeId.FullyQualifiedName);
                continue;
            }

            // Generate a property name for the type. Start with a short-form name that
            // doesn't include namespaces or containing types. If there is a conflict,
            // we will update the identifiers to incorporate fully qualified names.
            // Fully qualified names should not have conflicts since we've already checked

            string sourceIdentifier = entry.Value.Type.CreateTypeIdentifier(reservedIdentifiers, includeNamespaces: false);
            if (!shortIdentifiers.TryGetValue(sourceIdentifier, out TypeId? conflictingIdentifier))
            {
                // This is the first occurrence of the short-form identifier.
                // Add to the index including the typeId in case of a later conflict.
                shortIdentifiers.Add(sourceIdentifier, typeId);
            }
            else
            {
                // We have a conflict, update the identifiers of both types to long-form.
                if (conflictingIdentifier is { } cId)
                {
                    // Update the identifier of the conflicting type since it hasn't been already.
                    var conflictingResults = results[cId];
                    conflictingResults.SourceIdentifier = conflictingResults.Model.Type.CreateTypeIdentifier(reservedIdentifiers, includeNamespaces: true);
                    results[cId] = conflictingResults;

                    // Mark the short-form identifier as updated.
                    shortIdentifiers[sourceIdentifier] = null;
                }

                // Update the identifier of the current type and store the new key.
                sourceIdentifier = entry.Value.Type.CreateTypeIdentifier(reservedIdentifiers, includeNamespaces: true);
            }

            results.Add(typeId, (entry.Value, typeId, sourceIdentifier));
        }

        return results;
    }

    private static void ParseDerivedTypeShapeAttribute(
        AttributeData attributeData,
        out ITypeSymbol derivedType,
        out string? name,
        out int tag)
    {
        derivedType = (ITypeSymbol)attributeData.ConstructorArguments.First().Value!;
        name = null;
        tag = -1;

        foreach (KeyValuePair<string, TypedConstant> namedArgument in attributeData.NamedArguments)
        {
            switch (namedArgument.Key)
            {
                case "Name":
                    name = (string)namedArgument.Value.Value!;
                    break;
                case "Tag":
                    tag = (int)namedArgument.Value.Value!;
                    break;
            }
        }
    }

    private AssociatedTypeId CreateAssociatedTypeId(INamedTypeSymbol open, INamedTypeSymbol closed)
    {
        TypeId closedTypeId = CreateTypeId(closed);
        string closedName = open.GetReflectionToStringName();
        (TypeId, string)? openTypeInfo = !SymbolEqualityComparer.Default.Equals(open, closed)
            ? (CreateTypeId(open), closed.GetReflectionToStringName())
            : null;

        return new AssociatedTypeId(closedTypeId, closedName, openTypeInfo);
    }

    private TypeId CreateTypeId(ITypeSymbol type)
    {
        type = KnownSymbols.Compilation.EraseCompilerMetadata(type, useForSymbolDisplayOnly: true);
        return new TypeId
        {
            FullyQualifiedName = type.GetFullyQualifiedName(),
            IsValueType = type.IsValueType,
            SpecialType = type.OriginalDefinition.SpecialType,
        };
    }

    private static string? FormatNamespace(ITypeSymbol type)
    {
        if (type.ContainingNamespace is { IsGlobalNamespace: false } ns)
        {
            return ns.ToDisplayString(Helpers.RoslynHelpers.QualifiedNameOnlyFormat);
        }

        return null;
    }

    private static TypeDeclarationModel CreateShapeProviderDeclaration(Compilation compilation)
    {
        string typeName = !string.IsNullOrWhiteSpace(compilation.AssemblyName)
            ? "TypeShapeProvider_" + s_escapeAssemblyName.Replace(compilation.AssemblyName!, "_")
            : "TypeShapeProvider_AnonAssembly";

        return new()
        {
            Id = new()
            {
                FullyQualifiedName = $"global::PolyType.SourceGenerator.{typeName}",
                IsValueType = false,
                SpecialType = SpecialType.None,
            },
            Name = typeName,
            Namespace = "PolyType.SourceGenerator",
            SourceFilenamePrefix = "PolyType.SourceGenerator.TypeShapeProvider",
            TypeDeclarationHeader = $"internal sealed partial class {typeName}",
            IsWitnessTypeDeclaration = false,
            ContainingTypes = [],
            ShapeableImplementations = [],
        };
    }

    private static readonly Regex s_escapeAssemblyName = new(@"\W+", RegexOptions.Compiled);
}
