using Microsoft.CodeAnalysis;

namespace PolyType.SourceGenerator;

public sealed partial class Parser
{
    private static DiagnosticDescriptor TypeNotSupported { get; } = new DiagnosticDescriptor(
        id: "PT0001",
        title: "Type shape generation not supported for type.",
        messageFormat: "The type '{0}' is not supported for PolyType generation.",
        category: "PolyType.SourceGenerator",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    private static DiagnosticDescriptor TypeGraphTooDeep { get; } = new DiagnosticDescriptor(
        id: "PT0034",
        title: "Type graph exceeds the maximum traversal depth",
        messageFormat: "The type graph for '{0}' exceeds the maximum traversal depth of {1}. It may contain expanding generic recursion.",
        category: "PolyType.SourceGenerator",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        customTags: WellKnownDiagnosticTags.NotConfigurable);

    private static DiagnosticDescriptor GeneratedTypeNotPartial { get; } = new DiagnosticDescriptor(
        id: "PT0002",
        title: "Type annotated with GenerateShapeAttribute is not partial.",
        messageFormat: "The type '{0}' has been annotated with GenerateShapeAttribute but it or one of its parent types are not partial.",
        category: "PolyType.SourceGenerator",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static DiagnosticDescriptor TypeNameConflict { get; } = new DiagnosticDescriptor(
        id: "PT0003",
        title: "Transitive type graph contains types with conflicting fully qualified names.",
        messageFormat: "The transitive type graph contains multiple types named '{0}'.",
        category: "PolyType.SourceGenerator",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static DiagnosticDescriptor GenericTypeDefinitionsNotSupported { get; } = new DiagnosticDescriptor(
        id: "PT0004",
        title: "PolyType generation not supported for generic types.",
        messageFormat: "The type '{0}' is a generic type which is not supported for PolyType generation.",
        category: "PolyType.SourceGenerator",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    private static DiagnosticDescriptor TypeNotAccessible { get; } = new DiagnosticDescriptor(
        id: "PT0005",
        title: "Type not accessible for generation.",
        messageFormat: "The type '{0}' is not accessible for PolyType generation.",
        category: "PolyType.SourceGenerator",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    private static DiagnosticDescriptor DuplicateConstructorShape { get; } = new DiagnosticDescriptor(
        id: "PT0006",
        title: "Duplicate ConstructorShapeAttribute annotation.",
        messageFormat: "The type '{0}' contains multiple constructors with a ConstructorShapeAttribute.",
        category: "PolyType.SourceGenerator",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    private static DiagnosticDescriptor GeneratedTypeIsStatic { get; } = new DiagnosticDescriptor(
        id: "PT0007",
        title: "Types annotated with GenerateShapeAttribute cannot be static.",
        messageFormat: "The type '{0}' that has been annotated with GenerateShapeAttribute cannot be static.",
        category: "PolyType.SourceGenerator",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static DiagnosticDescriptor UnsupportedLanguageVersion { get; } = new DiagnosticDescriptor(
        id: "PT0008",
        title: "PolyType requires C# version 9 or newer.",
        messageFormat: "The PolyType source generator requires C# version 9 or newer.",
        category: "PolyType.SourceGenerator",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static DiagnosticDescriptor InvalidTypeShapeKind { get; } = new DiagnosticDescriptor(
        id: "PT0009",
        title: "The specified TypeShapeKind is not supported for the type.",
        messageFormat: "The TypeShapeKind '{0}' is not supported for type '{1}'.",
        category: "PolyType.SourceGenerator",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static DiagnosticDescriptor InvalidMarshaler { get; } = new DiagnosticDescriptor(
        id: "PT0010",
        title: "Type contains invalid marshaler configuration.",
        messageFormat:
            "The type '{0}' contains invalid marshaler configuration. " +
            "A valid marshaler must be an accessible type with a default constructor and exactly one IMarshaler<,> implementation for the current type.",

        category: "PolyType.SourceGenerator",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static DiagnosticDescriptor DerivedTypeNotAssignableToBase { get; } = new DiagnosticDescriptor(
        id: "PT0011",
        title: "Derived type is not a valid subtype.",
        messageFormat: "The declared derived type '{0}' is not a valid subtype of '{1}'.",
        category: "PolyType.SourceGenerator",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        customTags: WellKnownDiagnosticTags.NotConfigurable);

    private static DiagnosticDescriptor DerivedTypeDuplicateMetadata { get; } = new DiagnosticDescriptor(
        id: "PT0012",
        title: "Derived type contains conflicting metadata.",
        messageFormat: "Polymorphic type '{0}' uses duplicate assignments for {1} '{2}'.",
        category: "PolyType.SourceGenerator",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        customTags: WellKnownDiagnosticTags.NotConfigurable);

    private static DiagnosticDescriptor DerivedTypeUnsupportedGenerics { get; } = new DiagnosticDescriptor(
        id: "PT0013",
        title: "Open generic derived type could not be resolved.",
        messageFormat: "The open generic derived type '{0}' could not be resolved for the polymorphic base type '{1}': {2}.",
        category: "PolyType.SourceGenerator",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        customTags: WellKnownDiagnosticTags.NotConfigurable);

    private static DiagnosticDescriptor PatternMatchesNoTypes { get; } = new DiagnosticDescriptor(
        id: "PT0014",
        title: "Pattern matches no types.",
        messageFormat: "The pattern '{0}' did not match any types in the compilation.",
        category: "PolyType.SourceGenerator",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    private static DiagnosticDescriptor InvalidOrOverlyBroadPattern { get; } = new DiagnosticDescriptor(
        id: "PT0015",
        title: "Pattern is invalid or overly broad.",
        messageFormat: "The pattern '{0}' is invalid or too broad. Patterns must contain at least one non-wildcard character (besides periods) to prevent matching thousands of types.",
        category: "PolyType.SourceGenerator",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    private static DiagnosticDescriptor AssociatedTypeArityMismatch { get; } = new DiagnosticDescriptor(
        id: "PT0016",
        title: "Associated type arity mismatch.",
        messageFormat: "The associated type '{0}' has arity {1} which must be 0 or match the target type, which has arity {2}.",
        category: "PolyType.SourceGenerator",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static DiagnosticDescriptor ConflictingMarshalers { get; } = new DiagnosticDescriptor(
        id: "PT0018",
        title: "Multiple marshalers specified.",
        messageFormat: "Multiple TypeShapeExtensionAttribute attributes specified for target type '{0}' with conflicting Marshalers specified. At most one Marshaler can be specified.",
        category: "Usage",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static DiagnosticDescriptor UnsanctionedShape { get; } = new DiagnosticDescriptor(
        id: "PT0019",
        title: "No external shape implementations.",
        messageFormat: "The type '{0}' implements '{1}', which is a reserved interface that should only be implemented by PolyType itself.",
        category: "Usage",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static DiagnosticDescriptor GenericMethodShapesNotSupported { get; } = new DiagnosticDescriptor(
        id: "PT0020",
        title: "Generic method shapes not supported.",
        messageFormat: "The method '{0}' is generic and does not support shape generation. Consider moving the generic parameter to the type level.",
        category: "PolyType.SourceGenerator",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    internal static DiagnosticDescriptor MethodParametersNotSupported { get; } = new DiagnosticDescriptor(
        id: "PT0021",
        title: "Method parameters not supported.",
        messageFormat: "The method '{0}' contains parameters that do not support shape generation.",
        category: "PolyType.SourceGenerator",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    internal static DiagnosticDescriptor DuplicateMemberName { get; } = new DiagnosticDescriptor(
        id: "PT0022",
        title: "Duplicate member name.",
        messageFormat: 
            "Conflicting members named '{0}' were found on type '{1}'. " +
            "This member will not be included in the generated shape. " +
            "Consider renaming one of them or disambiguating via the {2} attribute.",

        category: "PolyType.SourceGenerator",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    private static DiagnosticDescriptor AttributeNotSupported { get; } = new DiagnosticDescriptor(
        id: "PT0023",
        title: "Attribute cannot be included in generated shape.",
        messageFormat:
            "The attribute '{0}' on '{1}' cannot be included in the generated shape because '{2}' is marked obsolete as an error.",

        category: "PolyType.SourceGenerator",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    private static DiagnosticDescriptor UnsafeMembersNotSupported { get; } = new DiagnosticDescriptor(
        id: "PT0024",
        title: "Caller-unsafe members not supported.",
        messageFormat: "Type '{0}' contains caller-unsafe members and does not support shape generation.",
        category: "PolyType.SourceGenerator",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static DiagnosticDescriptor InvalidCSharpUnion { get; } = new DiagnosticDescriptor(
        id: "PT0025",
        title: "C# union member pattern is not supported.",
        messageFormat: "Type '{0}' does not have a supported C# union member pattern or contains an unsupported case type.",
        category: "PolyType.SourceGenerator",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static DiagnosticDescriptor CSharpUnionDuplicateMetadata { get; } = new DiagnosticDescriptor(
        id: "PT0026",
        title: "C# union cases contain conflicting metadata.",
        messageFormat: "C# union '{0}' contains duplicate case {1} '{2}'.",
        category: "PolyType.SourceGenerator",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static DiagnosticDescriptor MethodBasedKnownTypesNotSupported { get; } = new DiagnosticDescriptor(
        id: "PT0027",
        title: "Method-based known types not supported.",
        messageFormat:
            "Method-based KnownTypeAttribute declarations are not supported for type '{0}'. " +
            "Specify known types using KnownTypeAttribute(Type) or DerivedTypeShapeAttribute instead.",

        category: "PolyType.SourceGenerator",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        customTags: WellKnownDiagnosticTags.NotConfigurable);

    private static DiagnosticDescriptor ClosedTypeInferenceOnNonClosedType { get; } = new DiagnosticDescriptor(
        id: "PT0032",
        title: "Closed-type inference requires a closed class.",
        messageFormat: "InferClosedTypePolymorphism can only be enabled for a closed class, but '{0}' is not closed.",
        category: "PolyType.SourceGenerator",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        customTags: WellKnownDiagnosticTags.NotConfigurable);

    private static DiagnosticDescriptor ConflictingClosedTypeInference { get; } = new DiagnosticDescriptor(
        id: "PT0028",
        title: "Conflicting closed-type inference configuration.",
        messageFormat: "The type '{0}' has conflicting InferClosedTypePolymorphism configuration: {1}.",
        category: "PolyType.SourceGenerator",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        customTags: WellKnownDiagnosticTags.NotConfigurable);

    private static DiagnosticDescriptor InferredDerivedTypeNotAccessible { get; } = new DiagnosticDescriptor(
        id: "PT0029",
        title: "Inferred derived type is not accessible.",
        messageFormat: "Inferred derived type '{0}' must be at least as accessible as the closed base type '{1}' and accessible for PolyType generation.",
        category: "PolyType.SourceGenerator",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        customTags: WellKnownDiagnosticTags.NotConfigurable);

    private static DiagnosticDescriptor ClosedTypeInferenceSuppressed { get; } = new DiagnosticDescriptor(
        id: "PT0030",
        title: "Explicit derived-type registrations suppress inference.",
        messageFormat: "InferClosedTypePolymorphism has no effect on '{0}' because explicit derived-type registrations take precedence.",
        category: "PolyType.SourceGenerator",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    private static DiagnosticDescriptor ClosedTypeInferenceFailed { get; } = new DiagnosticDescriptor(
        id: "PT0031",
        title: "Closed-type hierarchy could not be inferred.",
        messageFormat: "The closed hierarchy of '{0}' could not be inferred: {1}.",
        category: "PolyType.SourceGenerator",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        customTags: WellKnownDiagnosticTags.NotConfigurable);

    private static DiagnosticDescriptor InvalidPropertySkipPolicy { get; } = new DiagnosticDescriptor(
        id: "PT0035",
        title: "Invalid property skip policy.",
        messageFormat: "The member '{0}' has invalid property skip configuration: {1}.",
        category: "PolyType.SourceGenerator",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);
}
