using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using PolyType.Roslyn;
using PolyType.Roslyn.Helpers;
using System.Collections.Immutable;
using System.Globalization;

namespace PolyType.FastPathCbor.SourceGenerator;

internal static class Parser
{
    private static readonly DiagnosticDescriptor s_invalidDeclaration = new(
        "FC0001", "Invalid CBOR declaration", "Cannot generate CBOR for '{0}': {1}",
        "FastPathCbor", DiagnosticSeverity.Error, isEnabledByDefault: true);
    private static readonly DiagnosticDescriptor s_unsupportedType = new(
        "FC0002", "Unsupported CBOR contract", "Cannot generate CBOR for '{0}': {1}",
        "FastPathCbor", DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static (GenerationModel Model, ImmutableArray<Diagnostic> Diagnostics) Parse(
        Compilation compilation, ImmutableArray<TypeDeclarationSyntax> candidates, CancellationToken token)
    {
        Dictionary<ITypeSymbol, TypeDataModel> models = new(SymbolEqualityComparer.Default);
        Dictionary<INamedTypeSymbol, List<ITypeSymbol>> roots = new(SymbolEqualityComparer.Default);
        HashSet<INamedTypeSymbol> visited = new(SymbolEqualityComparer.Default);
        List<Diagnostic> diagnostics = [];
        foreach (TypeDeclarationSyntax candidate in candidates)
        {
            token.ThrowIfCancellationRequested();
            if (compilation.GetSemanticModel(candidate.SyntaxTree).GetDeclaredSymbol(candidate, token) is not INamedTypeSymbol holder ||
                !visited.Add(holder))
            {
                continue;
            }

            foreach (AttributeData attribute in holder.GetAttributes())
            {
                string? name = attribute.AttributeClass?.OriginalDefinition.MetadataName;
                if (attribute.AttributeClass?.ContainingNamespace.ToDisplayString() != "PolyType.FastPathCbor" ||
                    name is not ("GenerateCborAttribute" or "GenerateCborForAttribute" or "GenerateCborForAttribute`1"))
                {
                    continue;
                }

                ITypeSymbol? root = name switch
                {
                    "GenerateCborAttribute" => holder,
                    "GenerateCborForAttribute`1" => attribute.AttributeClass!.TypeArguments[0],
                    _ => attribute.ConstructorArguments.FirstOrDefault().Value as ITypeSymbol,
                };
                Location location = attribute.ApplicationSyntaxReference?.GetSyntax(token).GetLocation() ?? candidate.GetLocation();
                if (!ValidDeclaration(holder, token) || root is null)
                {
                    diagnostics.Add(Diagnostic.Create(s_invalidDeclaration, location, holder.Name,
                        "the witness and containing types must be non-generic, non-static, non-file-local partial classes or structs"));
                    continue;
                }

                DataModelExtractor extractor = new(compilation, token);
                TypeDataModelGenerationStatus status = extractor.IncludeType(root);
                string? error = extractor.Errors.FirstOrDefault();
                if (status is not TypeDataModelGenerationStatus.Success)
                {
                    error ??= status is TypeDataModelGenerationStatus.TraversalDepthExceeded
                        ? $"The type graph exceeds the maximum traversal depth of {extractor.MaxTraversalDepth}. It may contain expanding generic recursion."
                        : $"type is unsupported or inaccessible ({status})";
                }

                error ??= extractor.GeneratedModels.Values
                    .OrderBy(m => m.Type.GetFullyQualifiedName(), StringComparer.Ordinal)
                    .Select(m => ValidateModel(m, compilation)).FirstOrDefault(e => e is not null);
                if (error is not null)
                {
                    diagnostics.Add(Diagnostic.Create(s_unsupportedType, location, root.ToDisplayString(), error));
                    continue;
                }

                if (!roots.TryGetValue(holder, out List<ITypeSymbol>? holderRoots))
                {
                    roots.Add(holder, holderRoots = []);
                }

                if (!holderRoots.Contains(root, SymbolEqualityComparer.Default))
                {
                    holderRoots.Add(root);
                }

                foreach (var entry in extractor.GeneratedModels)
                {
                    models[entry.Key] = entry.Value;
                }
            }
        }

        TypeDataModel[] ordered = models.Values.OrderBy(m => m.Type.GetFullyQualifiedName(), StringComparer.Ordinal).ToArray();
        Dictionary<ITypeSymbol, string> typeIdentifiers = CreateTypeIdentifiers(ordered.Select(m => m.Type));
        Dictionary<ITypeSymbol, TypeRef> types = new(SymbolEqualityComparer.Default);
        foreach (TypeDataModel model in ordered)
        {
            ITypeSymbol type = model.Type;
            types.Add(type, new(type.GetFullyQualifiedName(),
                $"global::PolyType.FastPathCbor.Generated.CborConverters.{typeIdentifiers[type]}Converter", type.IsValueType));
        }

        var orderedRoots = roots.OrderBy(r => r.Key.GetFullyQualifiedName(), StringComparer.Ordinal).ToArray();
        Dictionary<ITypeSymbol, string> holderIdentifiers = CreateTypeIdentifiers(orderedRoots.Select(r => r.Key));
        List<RootModel> rootModels = [];
        foreach (var entry in orderedRoots)
        {
            List<string> declarations = [];
            for (INamedTypeSymbol? current = entry.Key; current is not null; current = current.ContainingType)
            {
                var syntax = (TypeDeclarationSyntax)current.DeclaringSyntaxReferences[0].GetSyntax(token);
                string kind = syntax is RecordDeclarationSyntax record
                    ? "record" + (record.ClassOrStructKeyword.IsKind(SyntaxKind.StructKeyword) ? " struct" : "")
                    : syntax.Keyword.Text;
                declarations.Add($"{syntax.Modifiers} {kind} {syntax.Identifier.Text}".Trim());
            }

            declarations.Reverse();
            string? ns = entry.Key.ContainingNamespace.IsGlobalNamespace ? null : entry.Key.ContainingNamespace.ToDisplayString();
            var typeDeclarations = declarations.ToImmutableEquatableArray();
            string holderIdentifier = holderIdentifiers[entry.Key];
            foreach (ITypeSymbol root in entry.Value.OrderBy(t => t.GetFullyQualifiedName(), StringComparer.Ordinal))
            {
                string identifier = SymbolEqualityComparer.Default.Equals(entry.Key, root)
                    ? holderIdentifier
                    : $"{holderIdentifier}.{typeIdentifiers[root]}";
                rootModels.Add(new(identifier, ns, typeDeclarations, types[root]));
            }
        }

        return (new(ordered.Select(m => MapModel(m, types)).ToImmutableEquatableArray(), rootModels.ToImmutableEquatableArray()),
            diagnostics.ToImmutableArray());
    }

    private static Dictionary<ITypeSymbol, string> CreateTypeIdentifiers(IEnumerable<ITypeSymbol> orderedTypes)
    {
        var shortNames = orderedTypes.Select(type => (Type: type, Name: type.CreateTypeIdentifier([], includeNamespaces: false))).ToArray();
        var nameCounts = shortNames.GroupBy(t => t.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        HashSet<string> usedNames = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<ITypeSymbol, string> identifiers = new(SymbolEqualityComparer.Default);
        foreach (var (type, name) in shortNames)
        {
            string baseName = nameCounts[name] == 1 ? name : type.CreateTypeIdentifier([], includeNamespaces: true);
            string identifier = baseName;
            int suffix = 1;
            while (!usedNames.Add(identifier))
            {
                identifier = $"{baseName}_{(suffix++).ToString(CultureInfo.InvariantCulture)}";
            }

            identifiers.Add(type, identifier);
        }

        return identifiers;
    }

    private static bool ValidDeclaration(INamedTypeSymbol holder, CancellationToken token)
    {
        if (holder.ContainsGenericParameters() || holder.IsStatic || holder.TypeKind is not (TypeKind.Class or TypeKind.Struct))
        {
            return false;
        }

        for (INamedTypeSymbol? current = holder; current is not null; current = current.ContainingType)
        {
            if (current.DeclaringSyntaxReferences.Any(r => r.GetSyntax(token) is not TypeDeclarationSyntax syntax ||
                !syntax.Modifiers.Any(SyntaxKind.PartialKeyword) || syntax.Modifiers.Any(m => m.ValueText == "file")))
            {
                return false;
            }
        }

        return true;
    }

    private static string? ValidateModel(TypeDataModel model, Compilation compilation)
    {
        string Unsupported(string reason) => $"'{model.Type}': {reason}";
        if (ScalarTypes.Get(model.Type) is not null ||
            model is OptionalDataModel && model.Type.OriginalDefinition.SpecialType is SpecialType.System_Nullable_T)
        {
            return null;
        }

        switch (model)
        {
            case EnumDataModel e when e.UnderlyingType.SpecialType is SpecialType.System_Int32 && e.Members.Values.Distinct().Count() == e.Members.Count:
                return null;
            case EnumerableDataModel e when e.EnumerableKind is EnumerableKind.ArrayOfT || IsDefinition(e.Type, "System.Collections.Generic.List<T>"):
                return null;
            case DictionaryDataModel d when IsDefinition(d.Type, "System.Collections.Generic.Dictionary<TKey, TValue>"):
                return null;
            case ObjectDataModel obj:
                if (obj.Type.IsAbstract || obj.Type.TypeKind is TypeKind.Interface || obj.Constructors.IsEmpty || !obj.DerivedTypes.IsEmpty)
                {
                    return Unsupported("a concrete object with an accessible constructor is required");
                }

                if (obj.Properties.Any(p => p.IsAmbiguous || p.IncludeGetter && !p.IsGetterAccessible || p.IncludeSetter && !p.IsSetterAccessible))
                {
                    return Unsupported("inaccessible or ambiguous members are outside this prototype");
                }

                if (obj.Properties.GroupBy(p => p.LogicalName ?? p.Name, StringComparer.Ordinal).Any(g => g.Count() > 1))
                {
                    return Unsupported("duplicate CBOR member names");
                }

                if (obj.Constructors.Any(c => !compilation.IsSymbolAccessibleWithin(c.Constructor, compilation.Assembly) ||
                    c.Constructor.Parameters.Any(p => p.RefKind is not RefKind.None)))
                {
                    return Unsupported("inaccessible constructors and ref/in/out parameters are unsupported");
                }

                if (obj.Constructors.Any(c => c.MemberInitializers.Any(p =>
                    (p.IsInitOnly || p.IsRequiredBySyntax) && !(p.IsRequiredByPolicy ?? p.IsRequiredBySyntax))))
                {
                    return Unsupported("optional init-only members must be constructor-bound to preserve initializer values");
                }

                return null;
            default:
                return Unsupported("only scalars, int-backed enums without aliases, nullable values, arrays, List<T>, Dictionary<TKey,TValue>, and concrete objects are supported");
        }
    }

    private static bool IsDefinition(ITypeSymbol type, string name) => type.OriginalDefinition.ToDisplayString() == name;

    private static ConverterModel MapModel(TypeDataModel model, Dictionary<ITypeSymbol, TypeRef> types)
    {
        TypeRef type = types[model.Type];
        if (ScalarTypes.Get(model.Type) is { } scalar)
        {
            return new(type, model.Type.ToDisplayString() == "System.Uri" ? "Uri" : "Scalar", scalar.Write, scalar.Read);
        }

        return model switch
        {
            OptionalDataModel optional => new(type, "Nullable", Element: types[optional.ElementType]),
            EnumerableDataModel enumerable => new(type, enumerable.EnumerableKind is EnumerableKind.ArrayOfT ? "Array" : "List", Element: types[enumerable.ElementType]),
            DictionaryDataModel dictionary => new(type, "Dictionary", Element: types[dictionary.ValueType], Key: types[dictionary.KeyType]),
            EnumDataModel e => MapEnum(e, type),
            ObjectDataModel obj => new(type, "Object", Object: MapObject(obj, type, types)),
            _ => throw new InvalidOperationException("Unvalidated CBOR model."),
        };
    }

    private static ConverterModel MapEnum(EnumDataModel model, TypeRef type)
    {
        string Cases(bool write) => string.Join("\n", model.Members.Select(kv => write
            ? $"case ({type.Name}){Convert.ToString(kv.Value, CultureInfo.InvariantCulture)}: writer.WriteTextString({SymbolDisplay.FormatLiteral(kv.Key, true)}); break;"
            : $"{SymbolDisplay.FormatLiteral(kv.Key, true)} => ({type.Name}){Convert.ToString(kv.Value, CultureInfo.InvariantCulture)},"));
        return new(type, "Scalar",
            $"switch (value) {{ {Cases(true)} default: writer.WriteInt32((int)value); break; }}",
            $"if (reader.PeekState() is CborReaderState.TextString) return reader.ReadTextString() switch {{ {Cases(false)} _ => throw new CborContentException(\"Unknown enum name.\") }}; return ({type.Name})reader.ReadInt32();");
    }

    private static ObjectModel MapObject(ObjectDataModel model, TypeRef type, Dictionary<ITypeSymbol, TypeRef> types)
    {
        string Access(PropertyDataModel p, string instance) =>
            $"(({p.DeclaringType.GetFullyQualifiedName()}){instance}).{TypeIdentifierHelpers.EscapeKeywordIdentifier(p.Name)}";
        var properties = model.Properties.OrderBy(p => p.Order).Where(p => p.IncludeGetter)
            .Select(p => new WriteProperty(p.LogicalName ?? p.Name, Access(p, "value"), types[p.PropertyType])).ToImmutableEquatableArray();
        ConstructorDataModel constructor = model.Constructors[0];
        List<ReadSlot> slots = [];
        List<string> arguments = [], initializers = [];
        List<MemberAssignment> assignments = [];
        foreach (ParameterDataModel parameter in constructor.Parameters)
        {
            PropertyDataModel? property = DataModelExtractor.FindProperty(model.Properties, parameter.Parameter);
            AttributeData? attribute = DataModelExtractor.FindAttribute(parameter.Parameter, "PolyType.ParameterShapeAttribute");
            string name = DataModelExtractor.NamedValue(attribute, "Name") as string ??
                property?.LogicalName ?? property?.Name ?? parameter.Parameter.Name;
            bool required = property?.IsRequiredByPolicy is true ||
                (DataModelExtractor.NamedValue(attribute, "IsRequired") as bool? ?? !parameter.HasDefaultValue);
            arguments.Add($"arg{slots.Count}!");
            slots.Add(new(name, types[parameter.Parameter.Type], parameter.DefaultValueExpr ?? "default", required));
        }

        foreach (PropertyDataModel property in constructor.MemberInitializers)
        {
            string name = property.LogicalName ?? property.Name;
            int slot = slots.FindIndex(s => s.Name == name);
            if (slot < 0)
            {
                slot = slots.Count;
                slots.Add(new(name, types[property.PropertyType], "default", property.IsRequiredByPolicy ?? property.IsRequiredBySyntax));
            }

            if (property.IsInitOnly || property.IsRequiredBySyntax)
            {
                initializers.Add($"{TypeIdentifierHelpers.EscapeKeywordIdentifier(property.Name)} = arg{slot}!");
            }
            else
            {
                assignments.Add(new(model.Type.IsValueType
                    ? $"result.{TypeIdentifierHelpers.EscapeKeywordIdentifier(property.Name)}" : Access(property, "result"), slot));
            }
        }

        string construction = $"new {type.Name}({string.Join(", ", arguments)})";
        if (initializers.Count > 0)
        {
            construction += " { " + string.Join(", ", initializers) + " }";
        }

        return new(properties, slots.ToImmutableEquatableArray(), construction, assignments.ToImmutableEquatableArray());
    }
}
